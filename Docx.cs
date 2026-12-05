using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;

namespace ABAConvert;

/// <summary>
/// Word (.docx) to PDF. Uses Microsoft Word or LibreOffice when the PC has one, for an exact layout,
/// and otherwise reads the document itself so that nothing else needs to be installed.
/// </summary>
public static class Docx
{
    public static bool IsDocx(string path)
    {
        if (!Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.GetEntry("word/document.xml") != null;
        }
        catch (InvalidDataException) { return false; }
    }

    public static async Task ToPdfAsync(string source, string dest, int quality, CancellationToken token)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ABA Convert", "word-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var input = Path.Combine(temp, "input.docx");
            var output = Path.Combine(temp, "input.pdf");
            File.Copy(source, input);
            bool done = false;
            try { done = await OnSta(() => WithWord(input, output)).WaitAsync(TimeSpan.FromMinutes(2), token); }
            catch (TimeoutException) { }
            token.ThrowIfCancellationRequested();
            if (!done) { Remove(output); done = await WithLibreOffice(input, temp, output, token); }
            if (!done) { Remove(output); await BuiltInAsync(input, output, quality, token); }
            token.ThrowIfCancellationRequested();
            File.Move(output, dest);
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static Task<T> OnSta<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
            finally { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    // ---------- Installed office programs ----------

    static bool WithWord(string input, string output)
    {
        var type = Type.GetTypeFromProgID("Word.Application");
        if (type == null) return false;
        dynamic? word = null;
        dynamic? document = null;
        try
        {
            word = Activator.CreateInstance(type);
            if (word == null) return false;
            word.Visible = false;
            word.DisplayAlerts = 0;
            word.AutomationSecurity = 3;   // never run macros
            document = word.Documents.Open(input, false, true, false);
            document.ExportAsFixedFormat(output, 17);   // 17 = PDF
            return File.Exists(output);
        }
        catch (Exception) { return false; }   // not activated, busy, damaged install: the next method is used
        finally
        {
            try { if (document != null) document.Close(false); } catch (Exception) { }
            try { if (word != null) word.Quit(false); } catch (Exception) { }
            if (word != null && Marshal.IsComObject((object)word)) Marshal.FinalReleaseComObject((object)word);
        }
    }

    static async Task<bool> WithLibreOffice(string input, string folder, string output, CancellationToken token)
    {
        var office = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), "LibreOffice", "program", "soffice.exe"))
            .FirstOrDefault(File.Exists);
        if (office == null) return false;
        var start = new ProcessStartInfo(office) { UseShellExecute = false, CreateNoWindow = true };
        var profile = new Uri(Path.Combine(folder, "profile")).AbsoluteUri;
        foreach (var a in new[] { "-env:UserInstallation=" + profile, "--headless", "--convert-to", "pdf", "--outdir", folder, input }) start.ArgumentList.Add(a);
        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process == null) return false;
            await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromMinutes(2), token);
            return File.Exists(output);
        }
        catch (Exception e) when (e is TimeoutException or System.ComponentModel.Win32Exception) { return false; }
        finally
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch (Exception) { }
            process?.Dispose();
        }
    }

    // ---------- Built-in reader ----------

    public static async Task BuiltInAsync(string input, string output, int quality, CancellationToken token)
    {
        var pages = await OnSta(() =>
        {
            try
            {
                using var zip = ZipFile.OpenRead(input);
                return new Reader(zip).Render(Math.Max(quality, 85), token);
            }
            catch (Exception e) when (e is InvalidDataException or XmlException)
            { throw new InvalidOperationException("This Word document is damaged or can't be read.", e); }
        });
        PdfWriter.Write(output, pages);
    }

    // XML helpers match on local names, so both kinds of .docx (transitional and strict) are read.
    static XElement? El(XElement? e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
    static IEnumerable<XElement> Els(XElement? e, string name) => e?.Elements().Where(x => x.Name.LocalName == name) ?? [];
    static IEnumerable<XElement> All(XElement e, string name) => e.Descendants().Where(x => x.Name.LocalName == name);
    static string? Attr(XElement? e, string name) => e?.Attributes().FirstOrDefault(a => a.Name.LocalName == name && !a.IsNamespaceDeclaration)?.Value;
    static string? Val(XElement? parent, string name) => Attr(El(parent, name), "val");
    static double? Number(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    static double? Twips(string? s) => Number(s) is double v ? v / 15.0 : null;   // 1440 twips = 96 units
    static bool? Flag(XElement? parent, string name) => El(parent, name) is XElement e ? Attr(e, "val") is not ("0" or "false" or "off" or "none") : null;
    static bool HasRtl(string s) => s.Any(c => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= 'ﻼ');

    static Brush? Color(string? hex)
    {
        if (hex is not { Length: 6 } || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        var b = new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v));
        b.Freeze(); return b;
    }

    static Brush? Highlight(string? name) => name switch
    {
        "yellow" => Brushes.Yellow, "green" => Brushes.Lime, "cyan" => Brushes.Cyan, "magenta" => Brushes.Magenta,
        "red" => Brushes.Red, "blue" => Brushes.Blue, "lightGray" => Brushes.LightGray, "darkGray" => Brushes.DarkGray,
        "darkYellow" => Brushes.Olive, "darkGreen" => Brushes.Green, "darkBlue" => Brushes.Navy, "darkRed" => Brushes.Maroon,
        _ => null
    };

    sealed class RunFormat
    {
        public bool Bold, BoldCs, Italic, ItalicCs, Underline, Strike, Caps, Hidden, Rtl;
        public double Size = 10, SizeCs = 10;   // points
        public string? Font, FontCs, Color, Highlight, Fill, Vertical;

        public RunFormat Copy() => (RunFormat)MemberwiseClone();

        public void Apply(XElement? p)
        {
            if (p == null) return;
            Bold = Flag(p, "b") ?? Bold; BoldCs = Flag(p, "bCs") ?? BoldCs;
            Italic = Flag(p, "i") ?? Italic; ItalicCs = Flag(p, "iCs") ?? ItalicCs;
            if (El(p, "u") is XElement u) Underline = Attr(u, "val") != "none";
            Strike = Flag(p, "strike") ?? Flag(p, "dstrike") ?? Strike;
            Caps = Flag(p, "caps") ?? Caps; Hidden = Flag(p, "vanish") ?? Hidden; Rtl = Flag(p, "rtl") ?? Rtl;
            if (Number(Val(p, "sz")) is double s && s > 0) Size = s / 2;
            if (Number(Val(p, "szCs")) is double c && c > 0) SizeCs = c / 2;
            var fonts = El(p, "rFonts");
            Font = Attr(fonts, "ascii") ?? Attr(fonts, "hAnsi") ?? Font;
            FontCs = Attr(fonts, "cs") ?? FontCs;
            Color = Val(p, "color") ?? Color;
            Highlight = Val(p, "highlight") ?? Highlight;
            Fill = Attr(El(p, "shd"), "fill") ?? Fill;
            Vertical = Val(p, "vertAlign") ?? Vertical;
        }
    }

    sealed class ParaFormat
    {
        public string? Align, LineRule, NumId, Fill;
        public int Level;
        public double Before, After, Left, Right, First;
        public double? Line;
        public bool Bidi, PageBreakBefore;

        public void Apply(XElement? p)
        {
            if (p == null) return;
            Align = Val(p, "jc") ?? Align;
            var spacing = El(p, "spacing");
            Before = Twips(Attr(spacing, "before")) ?? Before;
            After = Twips(Attr(spacing, "after")) ?? After;
            Line = Number(Attr(spacing, "line")) ?? Line;
            LineRule = Attr(spacing, "lineRule") ?? LineRule;
            Indent(El(p, "ind"));
            Bidi = Flag(p, "bidi") ?? Bidi;
            PageBreakBefore = Flag(p, "pageBreakBefore") ?? PageBreakBefore;
            var num = El(p, "numPr");
            NumId = Val(num, "numId") ?? NumId;
            if (Number(Val(num, "ilvl")) is double l) Level = Math.Clamp((int)l, 0, 8);
            Fill = Attr(El(p, "shd"), "fill") ?? Fill;
        }

        public void Indent(XElement? ind)
        {
            if (ind == null) return;
            Left = Twips(Attr(ind, "left") ?? Attr(ind, "start")) ?? Left;
            Right = Twips(Attr(ind, "right") ?? Attr(ind, "end")) ?? Right;
            if (Twips(Attr(ind, "hanging")) is double h) First = -h;
            else First = Twips(Attr(ind, "firstLine")) ?? First;
        }
    }

    sealed class Reader
    {
        readonly ZipArchive zip;
        readonly XElement body;
        readonly XElement? defaults;
        readonly Dictionary<string, XElement> styles = new();
        readonly string? defaultParagraphStyle;
        readonly Dictionary<string, XElement> nums = new(), abstracts = new(), footnotes = new();
        readonly Dictionary<string, int?[]> counters = new();
        readonly List<string> usedFootnotes = new();
        Dictionary<string, string> links;
        double width = 11906 / 15.0, height = 16838 / 15.0, left = 96, right = 96, top = 96, bottom = 96, headerAt = 48, footerAt = 48;
        double ContentWidth => Math.Max(100, width - left - right);
        int pageNumber = 1, pageTotal = 1;
        bool breakNext;

        public Reader(ZipArchive zip)
        {
            this.zip = zip;
            body = El(Part("word/document.xml"), "body") ?? throw new InvalidDataException("no body");
            links = Relations("word/document.xml");
            var sheet = Part("word/styles.xml");
            defaults = El(sheet, "docDefaults");
            foreach (var s in Els(sheet, "style"))
            {
                if (Attr(s, "styleId") is not string id) continue;
                styles[id] = s;
                if (Attr(s, "type") == "paragraph" && Attr(s, "default") is "1" or "true") defaultParagraphStyle = id;
            }
            var numbering = Part("word/numbering.xml");
            foreach (var n in Els(numbering, "num")) if (Attr(n, "numId") is string id) nums[id] = n;
            foreach (var n in Els(numbering, "abstractNum")) if (Attr(n, "abstractNumId") is string id) abstracts[id] = n;
            foreach (var n in Els(Part("word/footnotes.xml"), "footnote"))
                if (Attr(n, "type") == null && Attr(n, "id") is string id) footnotes[id] = n;
            var section = El(body, "sectPr");
            var size = El(section, "pgSz");
            width = Math.Clamp(Twips(Attr(size, "w")) ?? width, 200, 3000);
            height = Math.Clamp(Twips(Attr(size, "h")) ?? height, 200, 3000);
            var margin = El(section, "pgMar");
            double Edge(string name, double fallback, double limit) => Math.Clamp(Math.Abs(Twips(Attr(margin, name)) ?? fallback), 0, limit);
            left = Edge("left", left, width / 3); right = Edge("right", right, width / 3);
            top = Edge("top", top, height / 3); bottom = Edge("bottom", bottom, height / 3);
            headerAt = Edge("header", headerAt, height / 3); footerAt = Edge("footer", footerAt, height / 3);
        }

        XElement? Part(string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null) return null;
            if (entry.Length > 60_000_000) throw new InvalidOperationException("This document is too large.");
            using var s = entry.Open();
            return XDocument.Load(s, LoadOptions.PreserveWhitespace).Root;
        }

        static string Resolve(string part, string target)
        {
            if (target.StartsWith('/')) return target.TrimStart('/');
            var pieces = part.Split('/').SkipLast(1).ToList();
            foreach (var t in target.Split('/'))
            {
                if (t == "..") { if (pieces.Count > 0) pieces.RemoveAt(pieces.Count - 1); }
                else if (t != ".") pieces.Add(t);
            }
            return string.Join("/", pieces);
        }

        Dictionary<string, string> Relations(string part)
        {
            int cut = part.LastIndexOf('/');
            var found = new Dictionary<string, string>();
            foreach (var r in Els(Part($"{part[..cut]}/_rels/{part[(cut + 1)..]}.rels"), "Relationship"))
                if (Attr(r, "Id") is string id && Attr(r, "Target") is string target && Attr(r, "TargetMode") != "External")
                    found[id] = Resolve(part, target);
            return found;
        }

        // ----- styles -----

        List<XElement> Chain(string? id)
        {
            var list = new List<XElement>();
            while (id != null && styles.TryGetValue(id, out var s) && !list.Contains(s)) { list.Insert(0, s); id = Val(s, "basedOn"); }
            return list;
        }

        (ParaFormat, RunFormat, string?) Formats(XElement paragraph)
        {
            var direct = El(paragraph, "pPr");
            var styleId = Val(direct, "pStyle") ?? defaultParagraphStyle;
            var para = new ParaFormat();
            var run = new RunFormat();
            para.Apply(El(El(defaults, "pPrDefault"), "pPr"));
            run.Apply(El(El(defaults, "rPrDefault"), "rPr"));
            var chain = Chain(styleId);
            foreach (var s in chain) { para.Apply(El(s, "pPr")); run.Apply(El(s, "rPr")); }
            para.Apply(direct);
            if (para.NumId != null && Level(para.NumId, para.Level) is XElement level)
            {
                // The list's indent sits between the style and the paragraph's own settings.
                para.Indent(El(El(level, "pPr"), "ind"));
                para.Indent(El(direct, "ind"));
            }
            return (para, run, styleId);
        }

        // ----- document body -----

        List<Block> Blocks(XElement container, double available, int depth = 0)
        {
            var list = new List<Block>();
            if (depth > 12) return list;
            foreach (var e in container.Elements())
            {
                switch (e.Name.LocalName)
                {
                    case "p": list.AddRange(ReadParagraph(e, available, depth)); break;
                    case "tbl":
                        var table = ReadTable(e, available, depth);
                        if (table != null) { if (breakNext) { table.BreakPageBefore = true; breakNext = false; } list.Add(table); }
                        break;
                    case "sdt": if (El(e, "sdtContent") is XElement c) list.AddRange(Blocks(c, available, depth + 1)); break;
                    case "customXml" or "ins" or "moveTo": list.AddRange(Blocks(e, available, depth + 1)); break;
                }
            }
            return list;
        }

        sealed class ParagraphState
        {
            public required ParaFormat Para;
            public required RunFormat Base;
            public required double Available;
            public required int Depth;
            public Paragraph Current = new();
            public readonly List<Block> Done = new();
            public readonly List<Block> Boxes = new();
            public string Instruction = "";
            public int FieldDepth;
            public bool InInstruction, SkipResult;
        }

        IEnumerable<Block> ReadParagraph(XElement element, double available, int depth)
        {
            var (para, run, _) = Formats(element);
            var mark = run.Copy(); mark.Apply(El(El(element, "pPr"), "rPr"));
            var s = new ParagraphState { Para = para, Base = run, Available = available, Depth = depth };
            s.Current = NewParagraph(para, mark);
            if (para.PageBreakBefore || breakNext) { s.Current.BreakPageBefore = true; breakNext = false; }
            AddNumber(s, mark);
            Inline(element, s);
            bool onlyBreak = s.Done.Count > 0 && s.Current.Inlines.Count == 0;
            if (onlyBreak) breakNext = true;
            else
            {
                if (s.Current.Inlines.Count == 0) s.Current.Inlines.Add(new Run(" "));
                s.Done.Add(s.Current);
            }
            var sectionBreak = El(El(element, "pPr"), "sectPr");
            if (sectionBreak != null && Val(sectionBreak, "type") != "continuous") breakNext = true;
            return s.Done.Concat(s.Boxes);
        }

        Paragraph NewParagraph(ParaFormat f, RunFormat mark)
        {
            bool rtl = f.Bidi;
            double size = Math.Clamp((rtl ? mark.SizeCs : mark.Size) * 96 / 72, 2, 400);
            double indent = Math.Clamp(f.Left, 0, ContentWidth * 0.8);
            var p = new Paragraph
            {
                FontSize = size,
                FontFamily = new FontFamily(((rtl ? mark.FontCs : mark.Font) ?? "Calibri") + ", Calibri, Segoe UI"),
                FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                // In a right-to-left paragraph "left" means the starting side, which is what WPF expects too.
                TextAlignment = f.Align switch { "center" => TextAlignment.Center, "right" or "end" => TextAlignment.Right, "both" or "distribute" => TextAlignment.Justify, _ => TextAlignment.Left },
                Margin = new Thickness(indent, Math.Clamp(f.Before, 0, 400), Math.Clamp(f.Right, 0, ContentWidth * 0.5), Math.Clamp(f.After, 0, 400)),
                TextIndent = Math.Clamp(f.First, -indent, ContentWidth * 0.5)
            };
            if (f.Line is double line && line > 0)
            {
                if (f.LineRule is "exact" or "atLeast") p.LineHeight = Math.Clamp(line / 15, f.LineRule == "atLeast" ? size * 1.2 : 2, 1000);
                else if (Math.Abs(line - 240) > 1) p.LineHeight = Math.Clamp(size * 1.22 * line / 240, 2, 1000);
            }
            if (Color(f.Fill) is Brush fill) p.Background = fill;
            return p;
        }

        // ----- lists -----

        XElement? Level(string numId, int level)
        {
            if (!nums.TryGetValue(numId, out var num) || Val(num, "abstractNumId") is not string a || !abstracts.TryGetValue(a, out var abs)) return null;
            return Els(abs, "lvl").FirstOrDefault(l => Attr(l, "ilvl") == level.ToString(CultureInfo.InvariantCulture));
        }

        int Start(string numId, int level)
        {
            var over = Els(nums.GetValueOrDefault(numId), "lvlOverride").FirstOrDefault(o => Attr(o, "ilvl") == level.ToString(CultureInfo.InvariantCulture));
            return (int)(Number(Val(over, "startOverride")) ?? Number(Val(Level(numId, level), "start")) ?? 1);
        }

        void AddNumber(ParagraphState s, RunFormat mark)
        {
            var f = s.Para;
            if (f.NumId is not string id || id == "0" || Level(id, f.Level) is not XElement level) return;
            var key = Val(nums[id], "abstractNumId")!;
            if (!counters.TryGetValue(key, out var count)) counters[key] = count = new int?[9];
            count[f.Level] = count[f.Level] is int n ? n + 1 : Start(id, f.Level);
            for (int i = f.Level + 1; i < 9; i++) count[i] = null;
            var kind = Val(level, "numFmt");
            string label;
            if (kind == "bullet") label = (f.Level % 3) switch { 0 => "•", 1 => "◦", _ => "▪" };
            else if (kind == "none") return;
            else
            {
                label = Val(level, "lvlText") ?? $"%{f.Level + 1}.";
                for (int i = 0; i <= f.Level; i++)
                    label = label.Replace($"%{i + 1}", Format(count[i] ?? Start(id, i), Val(Level(id, i), "numFmt")));
            }
            var format = mark.Copy();
            format.Underline = false; format.Highlight = null;
            var run = Styled(label, format, f.Bidi);
            var measured = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(s.Current.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), s.Current.FontSize, Brushes.Black, 1);
            int spaces = (int)Math.Clamp(Math.Round((-s.Current.TextIndent - measured.WidthIncludingTrailingWhitespace) / (s.Current.FontSize * 0.23)), 2, 40);
            s.Current.Inlines.Add(run);
            s.Current.Inlines.Add(new Run(new string(' ', spaces)));
        }

        static string Format(int n, string? kind)
        {
            if (kind is "lowerLetter" or "upperLetter" && n > 0)
            {
                var t = new string((char)('a' + (n - 1) % 26), Math.Min((n - 1) / 26 + 1, 8));
                return kind == "upperLetter" ? t.ToUpperInvariant() : t;
            }
            if (kind is "lowerRoman" or "upperRoman" && n is > 0 and < 4000)
            {
                var sb = new StringBuilder();
                foreach (var (v, r) in new[] { (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i") })
                    while (n >= v) { sb.Append(r); n -= v; }
                return kind == "upperRoman" ? sb.ToString().ToUpperInvariant() : sb.ToString();
            }
            if (kind == "arabicAbjad" && n is > 0 and <= 28) return "أبجدهوزحطيكلمنسعفصقرشتثخذضظغ"[n - 1].ToString();
            if (kind == "arabicAlpha" && n is > 0 and <= 28) return "أبتثجحخدذرزسشصضطظعغفقكلمنهوي"[n - 1].ToString();
            return n.ToString(CultureInfo.InvariantCulture);
        }

        // ----- text, pictures and fields -----

        void Inline(XElement container, ParagraphState s)
        {
            foreach (var e in container.Elements())
            {
                switch (e.Name.LocalName)
                {
                    case "r": ReadRun(e, s); break;
                    case "hyperlink" or "ins" or "moveTo" or "smartTag" or "customXml" or "bdo" or "dir" or "sdtContent": Inline(e, s); break;
                    case "sdt": if (El(e, "sdtContent") is XElement c) Inline(c, s); break;
                    case "fldSimple":
                        var field = FieldValue(Attr(e, "instr") ?? "");
                        if (field != null) s.Current.Inlines.Add(Styled(field, s.Base, s.Para.Bidi));
                        else Inline(e, s);
                        break;
                    case "oMath" or "oMathPara":
                        s.Current.Inlines.Add(Styled(string.Concat(All(e, "t").Select(t => t.Value)), s.Base, false));
                        break;
                }
            }
        }

        string? FieldValue(string instruction) => instruction.Trim().Split(' ')[0].ToUpperInvariant() switch
        {
            "PAGE" => pageNumber.ToString(CultureInfo.InvariantCulture),
            "NUMPAGES" => pageTotal.ToString(CultureInfo.InvariantCulture),
            _ => null
        };

        void ReadRun(XElement run, ParagraphState s)
        {
            var own = El(run, "rPr");
            var f = s.Base.Copy();
            foreach (var style in Chain(Val(own, "rStyle"))) f.Apply(El(style, "rPr"));
            f.Apply(own);
            foreach (var e in run.Elements()) RunPart(e, f, s);
        }

        void RunPart(XElement e, RunFormat f, ParagraphState s)
        {
            switch (e.Name.LocalName)
            {
                case "fldChar":
                    var type = Attr(e, "fldCharType");
                    if (type == "begin") { s.FieldDepth++; s.InInstruction = true; s.Instruction = ""; }
                    else if (type == "separate")
                    {
                        s.InInstruction = false;
                        if (FieldValue(s.Instruction) is string v) { s.Current.Inlines.Add(Styled(v, f, s.Para.Bidi)); s.SkipResult = true; }
                    }
                    else if (type == "end")
                    {
                        if (s.InInstruction && FieldValue(s.Instruction) is string v) s.Current.Inlines.Add(Styled(v, f, s.Para.Bidi));
                        s.FieldDepth = Math.Max(0, s.FieldDepth - 1); s.InInstruction = false; s.SkipResult = false;
                    }
                    return;
                case "instrText": if (s.InInstruction) s.Instruction += e.Value; return;
            }
            if (s.SkipResult || f.Hidden) return;
            switch (e.Name.LocalName)
            {
                case "t": s.Current.Inlines.Add(Styled(e.Value, f, s.Para.Bidi)); break;
                case "tab" or "ptab": s.Current.Inlines.Add(Styled("     ", f, s.Para.Bidi)); break;
                case "noBreakHyphen": s.Current.Inlines.Add(Styled("‑", f, s.Para.Bidi)); break;
                case "cr": s.Current.Inlines.Add(new LineBreak()); break;
                case "br":
                    if (Attr(e, "type") != "page") { s.Current.Inlines.Add(new LineBreak()); break; }
                    if (s.Current.Inlines.Count == 0) { s.Current.BreakPageBefore = true; break; }
                    s.Done.Add(s.Current);
                    s.Current = NewParagraph(s.Para, s.Base);
                    s.Current.TextIndent = 0;
                    s.Current.BreakPageBefore = true;
                    break;
                case "sym":
                    if (int.TryParse(Attr(e, "char"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && code is > 31 and <= 0xFFFF)
                        s.Current.Inlines.Add(new Run(((char)code).ToString()) { FontFamily = new FontFamily(Attr(e, "font") ?? "Segoe UI Symbol"), FontSize = Math.Clamp(f.Size * 96 / 72, 2, 400) });
                    break;
                case "footnoteReference":
                    if (Attr(e, "id") is string id && footnotes.ContainsKey(id))
                    {
                        usedFootnotes.Add(id);
                        var up = f.Copy(); up.Vertical = "superscript";
                        s.Current.Inlines.Add(Styled(usedFootnotes.Count.ToString(CultureInfo.InvariantCulture), up, false));
                    }
                    break;
                case "drawing" or "pict" or "object": Drawing(e, s); break;
                case "AlternateContent":
                    // Both branches describe the same thing, so only one is read.
                    var branch = El(e, "Choice") ?? El(e, "Fallback");
                    if (branch != null) foreach (var child in branch.Elements()) RunPart(child, f, s);
                    break;
            }
        }

        static Paragraph Blank() => new(new Run(" "));

        static Run Styled(string text, RunFormat f, bool rtlParagraph)
        {
            bool complex = f.Rtl || HasRtl(text);
            double points = complex ? f.SizeCs : f.Size;
            var run = new Run(f.Caps ? text.ToUpperInvariant() : text) { FontSize = Math.Clamp(points * 96 / 72, 2, 400) };
            var font = complex ? f.FontCs ?? f.Font : f.Font;
            run.FontFamily = new FontFamily((font ?? "Calibri") + ", Calibri, Segoe UI");
            if (complex ? f.BoldCs || (!f.Rtl && f.Bold) : f.Bold) run.FontWeight = FontWeights.Bold;
            if (complex ? f.ItalicCs || (!f.Rtl && f.Italic) : f.Italic) run.FontStyle = FontStyles.Italic;
            if (Color(f.Color) is Brush colour) run.Foreground = colour;
            if (Highlight(f.Highlight) is Brush mark) run.Background = mark;
            else if (Color(f.Fill) is Brush fill) run.Background = fill;
            if (f.Underline || f.Strike)
            {
                var lines = new TextDecorationCollection();
                if (f.Underline) lines.Add(TextDecorations.Underline[0]);
                if (f.Strike) lines.Add(TextDecorations.Strikethrough[0]);
                run.TextDecorations = lines;
            }
            if (f.Vertical is "superscript" or "subscript")
            {
                run.BaselineAlignment = f.Vertical == "superscript" ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
                run.FontSize = Math.Max(2, run.FontSize * 0.65);
            }
            if (f.Rtl && !rtlParagraph) run.FlowDirection = FlowDirection.RightToLeft;
            return run;
        }

        void Drawing(XElement e, ParagraphState s)
        {
            var boxes = All(e, "txbxContent").ToList();
            if (boxes.Count > 0)
            {
                // Text boxes are placed after the paragraph they are attached to.
                foreach (var box in boxes.Where(b => !b.Ancestors().Any(a => a.Name.LocalName == "Fallback")))
                    if (s.Depth < 8) s.Boxes.AddRange(Blocks(box, s.Available, s.Depth + 1));
                return;
            }
            var blip = All(e, "blip").FirstOrDefault();
            var vml = All(e, "imagedata").FirstOrDefault();
            var id = Attr(blip, "embed") ?? Attr(vml, "id");
            if (id == null) return;
            double w = 0, h = 0;
            var extent = All(e, "extent").FirstOrDefault();
            if (Number(Attr(extent, "cx")) is double cx && Number(Attr(extent, "cy")) is double cy) { w = cx / 9525; h = cy / 9525; }
            else if (Attr(vml?.Parent, "style") is string style)
                foreach (var pair in style.Split(';').Select(x => x.Split(':')).Where(x => x.Length == 2))
                {
                    if (Number(pair[1].Trim().Replace("pt", "")) is not double points) continue;
                    if (pair[0].Trim() == "width") w = points * 96 / 72;
                    if (pair[0].Trim() == "height") h = points * 96 / 72;
                }
            var picture = Picture(id);
            if (picture == null) { s.Current.Inlines.Add(new Run("[picture]") { Foreground = Brushes.Gray }); return; }
            if (w <= 0 || h <= 0) { w = picture.PixelWidth; h = picture.PixelHeight; }
            double fit = Math.Min(1, Math.Min(Math.Max(20, s.Available - 4) / w, Math.Max(20, height - top - bottom - 30) / h));
            var image = new Image { Source = picture, Width = Math.Max(1, w * fit), Height = Math.Max(1, h * fit), Stretch = Stretch.Fill, FlowDirection = FlowDirection.LeftToRight };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            // A fixed line height would cut the picture off.
            s.Current.LineHeight = double.NaN;
            s.Current.Inlines.Add(new InlineUIContainer(image));
        }

        BitmapSource? Picture(string id)
        {
            if (!links.TryGetValue(id, out var name) || zip.GetEntry(name) is not ZipArchiveEntry entry || entry.Length > 80_000_000) return null;
            try
            {
                var data = new MemoryStream();
                using (var s = entry.Open()) s.CopyTo(data);
                data.Position = 0;
                var image = BitmapFrame.Create(data, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                image.Freeze();
                return image;
            }
            catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or COMException or OverflowException) { return null; }
        }

        // ----- tables -----

        static int Span(XElement cell) => (int)Math.Clamp(Number(Val(El(cell, "tcPr"), "gridSpan")) ?? 1, 1, 63);

        static XElement? CellAt(XElement row, int column)
        {
            int at = 0;
            foreach (var c in Els(row, "tc")) { if (at == column) return c; at += Span(c); }
            return null;
        }

        static bool Continues(XElement? cell) => El(El(cell, "tcPr"), "vMerge") is XElement m && Attr(m, "val") != "restart";

        Table? ReadTable(XElement element, double available, int depth)
        {
            var rows = Els(element, "tr").ToList();
            if (rows.Count == 0) return null;
            var properties = El(element, "tblPr");
            var widths = Els(El(element, "tblGrid"), "gridCol").Select(c => Math.Max(8, Twips(Attr(c, "w")) ?? 100)).ToList();
            int columns = Math.Clamp(rows.Max(r => Els(r, "tc").Sum(Span)), 1, 63);
            while (widths.Count < columns) widths.Add(available / columns);
            double total = widths.Take(columns).Sum(), fit = total > available ? available / total : 1;
            var borders = El(properties, "tblBorders") ?? Chain(Val(properties, "tblStyle")).Select(st => El(El(st, "tblPr"), "tblBorders")).LastOrDefault(b => b != null);
            bool lined = borders != null && borders.Elements().Any(b => Attr(b, "val") is not (null or "none" or "nil"));
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 6), FlowDirection = Flag(properties, "bidiVisual") == true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            if (lined) { table.BorderBrush = Brushes.Black; table.BorderThickness = new Thickness(0.7, 0.7, 0, 0); }
            for (int i = 0; i < columns; i++) table.Columns.Add(new TableColumn { Width = new GridLength(widths[i] * fit) });
            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            for (int r = 0; r < rows.Count; r++)
            {
                var row = new TableRow();
                group.Rows.Add(row);
                int column = 0;
                foreach (var cell in Els(rows[r], "tc"))
                {
                    int span = Math.Min(Span(cell), columns - column);
                    if (span <= 0) break;
                    if (!Continues(cell))
                    {
                        int down = 1;
                        if (El(El(cell, "tcPr"), "vMerge") != null)
                            while (r + down < rows.Count && Continues(CellAt(rows[r + down], column))) down++;
                        double inner = Math.Max(10, widths.Skip(column).Take(span).Sum() * fit - 12);
                        var box = new TableCell { ColumnSpan = span, RowSpan = down, Padding = new Thickness(6, 2, 6, 2) };
                        if (lined) { box.BorderBrush = Brushes.Black; box.BorderThickness = new Thickness(0, 0, 0.7, 0.7); }
                        if (Color(Attr(El(El(cell, "tcPr"), "shd"), "fill")) is Brush fill) box.Background = fill;
                        bool pending = breakNext; breakNext = false;
                        var content = Blocks(cell, inner, depth + 1);
                        breakNext = pending;
                        foreach (var block in content) { block.BreakPageBefore = false; box.Blocks.Add(block); }
                        row.Cells.Add(box);
                    }
                    column += span;
                }
            }
            return table;
        }

        // ----- pages -----

        FlowDocument NewDocument(Thickness padding, double pageHeight) => new()
        {
            PageWidth = width, PageHeight = pageHeight, PagePadding = padding, ColumnWidth = width, ColumnGap = 0,
            FontFamily = new FontFamily("Calibri, Segoe UI"), FontSize = 10.0 * 96 / 72, Foreground = Brushes.Black,
            IsOptimalParagraphEnabled = false, IsHyphenationEnabled = false
        };

        static DocumentPaginator Paginate(FlowDocument document)
        {
            var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.PageSize = new Size(document.PageWidth, document.PageHeight);
            paginator.ComputePageCount();
            return paginator;
        }

        static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

        void DrawEdge(RenderTargetBitmap bitmap, bool header)
        {
            var section = El(body, "sectPr");
            var references = Els(section, header ? "headerReference" : "footerReference").ToList();
            var wanted = pageNumber == 1 && Flag(section, "titlePg") == true ? "first" : "default";
            var id = Attr(references.FirstOrDefault(x => Attr(x, "type") == wanted), "id");
            var main = Relations("word/document.xml");
            if (id == null || !main.TryGetValue(id, out var name) || Part(name) is not XElement part) return;
            var saved = links; bool pending = breakNext;
            links = Relations(name); breakNext = false;
            try
            {
                double y = header ? headerAt : Math.Max(0, height - Math.Max(footerAt + 20, bottom * 0.75));
                var document = NewDocument(new Thickness(left, y, right, 0), height);
                foreach (var block in Blocks(part, ContentWidth)) { block.BreakPageBefore = false; document.Blocks.Add(block); }
                if (document.Blocks.Count == 0) return;
                var paginator = Paginate(document);
                using var page = paginator.GetPage(0);
                Settle();
                bitmap.Render(page.Visual);
            }
            finally { links = saved; breakNext = pending; }
        }

        public List<JpegPage> Render(int quality, CancellationToken token)
        {
            var document = NewDocument(new Thickness(left, top, right, bottom), height);
            foreach (var block in Blocks(body, ContentWidth)) document.Blocks.Add(block);
            if (usedFootnotes.Count > 0)
            {
                document.Blocks.Add(new Paragraph(new Run("________________")) { Margin = new Thickness(0, 14, 0, 4) });
                var ids = usedFootnotes.ToList();
                for (int i = 0; i < ids.Count; i++)
                {
                    var text = string.Concat(All(footnotes[ids[i]], "t").Select(t => t.Value)).Trim();
                    document.Blocks.Add(new Paragraph(new Run($"{i + 1}. {text}")) { FontSize = 11, Margin = new Thickness(0), FlowDirection = HasRtl(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight });
                }
            }
            if (document.Blocks.Count == 0) document.Blocks.Add(Blank());
            var paginator = Paginate(document);
            pageTotal = paginator.PageCount;
            if (pageTotal < 1) throw new InvalidOperationException("The document has no pages.");
            if (pageTotal > 400) throw new InvalidOperationException("Documents up to 400 pages are supported without Microsoft Word.");
            const double dpi = 200;
            var pages = new List<JpegPage>();
            for (int i = 0; i < pageTotal; i++)
            {
                token.ThrowIfCancellationRequested();
                pageNumber = i + 1;
                var bitmap = new RenderTargetBitmap((int)Math.Round(width * dpi / 96), (int)Math.Round(height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
                var white = new DrawingVisual();
                using (var dc = white.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                bitmap.Render(white);
                using (var page = paginator.GetPage(i))
                {
                    Settle();
                    bitmap.Render(page.Visual);
                }
                DrawEdge(bitmap, true);
                DrawEdge(bitmap, false);
                var encoder = new JpegBitmapEncoder { QualityLevel = Math.Min(quality, 100) };
                encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
                using var data = new MemoryStream();
                encoder.Save(data);
                pages.Add(new JpegPage(data.ToArray(), bitmap.PixelWidth, bitmap.PixelHeight, width * 0.75, height * 0.75));
            }
            return pages;
        }
    }
}
