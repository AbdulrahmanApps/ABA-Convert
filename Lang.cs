using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ABAConvert;

/// <summary>English and Arabic text. English strings are the keys; Arabic uses the bundled Tajawal font.</summary>
public static class Lang
{
    public static string Current { get; private set; } = "en";
    public static bool Arabic => Current == "ar";
    public static FontFamily Font => Arabic ? new FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#Tajawal, Segoe UI") : new FontFamily("Segoe UI");
    public static FlowDirection Direction => Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public static string DefaultFor(string? system) => system == "ar" ? "ar" : "en";

    public static string T(string english) => Arabic && Words.TryGetValue(english, out var ar) ? ar : english;
    public static string F(string english, params object[] args) => string.Format(T(english), args);

    public static void Use(string language)
    {
        Current = language == "ar" ? "ar" : "en";
        if (Application.Current != null)
        {
            Application.Current.Resources["s.on"] = T("ON");
            Application.Current.Resources["s.off"] = T("OFF");
        }
    }

    // The English text of each static label is remembered so that the language can be switched back and forth.
    static readonly ConditionalWeakTable<DependencyObject, Dictionary<string, string>> originals = new();

    /// <summary>Translates the labels written in XAML. Elements in <paramref name="skip"/> are rebuilt by code instead.</summary>
    public static void Apply(Window window, params DependencyObject[] skip)
    {
        window.FlowDirection = Direction;
        window.FontFamily = Font;
        window.Title = Remember(window, "Title", window.Title);
        Walk(window, skip);
    }

    static string Remember(DependencyObject o, string property, string current)
    {
        var map = originals.GetOrCreateValue(o);
        if (!map.TryGetValue(property, out var english))
        {
            if (!Words.ContainsKey(current)) return current;
            map[property] = english = current;
        }
        return T(english);
    }

    static void Walk(DependencyObject o, DependencyObject[] skip)
    {
        if (skip.Contains(o)) return;
        if (o is FrameworkElement fe && fe.ToolTip is string tip && tip.Length > 0) fe.ToolTip = Remember(o, "ToolTip", tip);
        if (o is TextBlock tb && tb.Inlines.Count <= 1 && tb.Text.Length > 0) tb.Text = Remember(o, "Text", tb.Text);
        else if (o is ContentControl cc && cc.Content is string text && text.Length > 0) cc.Content = Remember(o, "Content", text);
        foreach (var child in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) Walk(child, skip);
    }

    static readonly Dictionary<string, string> Words = new()
    {
        // Sidebar and pages
        ["Convert"] = "تحويل", ["History"] = "السجل", ["Settings"] = "الإعدادات", ["Version {0}"] = "الإصدار {0}",
        ["Add files"] = "إضافة ملفات", ["Paste image"] = "لصق صورة", ["Clear"] = "مسح", ["Drop files here"] = "اسحب الملفات إلى هنا",
        ["Images, PDF, Word (.docx) and TXT files. Add as many as you like."] = "صور وملفات PDF وWord (.docx) وTXT. أضف ما تشاء من الملفات.",
        ["Choose files"] = "اختيار ملفات", ["Convert to"] = "تحويل إلى", ["Resize"] = "تغيير الحجم", ["Quality"] = "الجودة",
        ["Original size"] = "الحجم الأصلي", ["Longest side 3840 px"] = "أطول ضلع 3840 بكسل", ["Longest side 1920 px"] = "أطول ضلع 1920 بكسل", ["Longest side 1080 px"] = "أطول ضلع 1080 بكسل",
        ["Combine images into one PDF"] = "دمج الصور في ملف PDF واحد", ["Cancel"] = "إلغاء", ["Convert {0} files"] = "تحويل {0} ملفات",
        ["Clear history"] = "مسح السجل", ["Search by file name or format"] = "ابحث باسم الملف أو الصيغة",
        // Settings
        ["Language"] = "اللغة", ["Default save location"] = "مكان الحفظ الافتراضي",
        ["When ON, converted files are saved to this folder without asking."] = "عند التشغيل تُحفظ الملفات المحوّلة في هذا المجلد دون سؤال.",
        ["Use default location"] = "استخدام المكان الافتراضي", ["Change folder"] = "تغيير المجلد", ["Open"] = "فتح",
        ["Open the folder after converting"] = "فتح المجلد بعد التحويل", ["Output formats"] = "صيغ الإخراج",
        ["Choose which formats appear on the Convert page."] = "اختر الصيغ التي تظهر في صفحة التحويل.",
        ["Updates"] = "التحديثات", ["Check for updates"] = "التحقق من التحديثات", ["Download and install"] = "تنزيل وتثبيت", ["Open GitHub page"] = "فتح صفحة GitHub",
        ["Your files are converted on this PC and are never uploaded. The internet is only used when you check for updates."] = "يتم تحويل ملفاتك على هذا الجهاز ولا يتم رفعها أبدًا. لا يُستخدم الإنترنت إلا عند التحقق من التحديثات.",
        ["ON"] = "تشغيل", ["OFF"] = "إيقاف",
        // Editor
        ["Edit image"] = "تحرير الصورة", ["Rotate left"] = "تدوير لليسار", ["Rotate right"] = "تدوير لليمين", ["Flip"] = "قلب", ["Crop to selection"] = "قص التحديد",
        ["Black and white"] = "أبيض وأسود", ["Apply"] = "تطبيق", ["Reset"] = "إعادة ضبط",
        ["{0} × {1} px. Drag on the image to select a crop area."] = "{0} × {1} بكسل. اسحب على الصورة لتحديد منطقة القص.",
        // Messages
        ["Version {0}."] = "الإصدار {0}.", ["You are using version {0}."] = "أنت تستخدم الإصدار {0}.",
        ["Cancelling. Close the window again in a moment."] = "جارٍ الإلغاء. أغلق النافذة مرة أخرى بعد لحظات.",
        ["Supported files"] = "الملفات المدعومة", ["All files"] = "كل الملفات",
        ["{0} item(s) skipped: unsupported or unreadable."] = "تم تخطي {0} من العناصر: غير مدعومة أو غير قابلة للقراءة.",
        ["There is no image on the clipboard."] = "لا توجد صورة في الحافظة.",
        ["Edit"] = "تحرير", ["Remove"] = "إزالة", ["Image"] = "صورة", ["Word document"] = "مستند Word", ["Text"] = "نص", ["Edited"] = "معدّلة",
        ["These files share no output format. Convert them separately, or enable more formats in Settings."] = "لا توجد صيغة إخراج مشتركة بين هذه الملفات. حوّلها بشكل منفصل، أو فعّل المزيد من الصيغ من الإعدادات.",
        ["Saving to {0}"] = "الحفظ في {0}", ["You'll choose where to save."] = "ستختار مكان الحفظ.",
        ["Save as (existing files are kept)"] = "حفظ باسم (لا يتم استبدال الملفات الموجودة)", ["{0} file"] = "ملف {0}",
        ["Choose where to save the converted files"] = "اختر مكان حفظ الملفات المحوّلة", ["Can't use the save folder: {0}"] = "تعذر استخدام مجلد الحفظ: {0}",
        ["{0} images"] = "{0} صور", ["Creating the PDF…"] = "جارٍ إنشاء ملف PDF…", ["Converting {0} ({1} of {2})…"] = "جارٍ تحويل {0} ({1} من {2})…",
        ["Done. {0} file(s) saved."] = "تم. حُفظ {0} من الملفات.", ["{0} of {1} converted. {2}"] = "تم تحويل {0} من {1}. {2}",
        ["Cancelled. {0} file(s) saved."] = "تم الإلغاء. حُفظ {0} من الملفات.", ["Conversion failed: {0}"] = "فشل التحويل: {0}",
        ["Couldn't save history: {0}"] = "تعذر حفظ السجل: {0}", ["Show in folder"] = "إظهار في المجلد", ["Convert again"] = "تحويل مرة أخرى", ["Delete file"] = "حذف الملف",
        ["Remove from history (keeps the file)"] = "إزالة من السجل (مع الإبقاء على الملف)", ["File moved or deleted"] = "تم نقل الملف أو حذفه", ["from {0}"] = "من {0}",
        ["Files you convert will appear here."] = "ستظهر هنا الملفات التي تحوّلها.", ["Nothing matches your search."] = "لا توجد نتائج مطابقة لبحثك.",
        ["Move \"{0}\" to the Recycle Bin?"] = "هل تريد نقل \"{0}\" إلى سلة المحذوفات؟",
        ["Clear the whole history? Your converted files are kept."] = "هل تريد مسح السجل بالكامل؟ ستبقى ملفاتك المحوّلة.",
        ["Couldn't save settings: {0}"] = "تعذر حفظ الإعدادات: {0}",
        ["Checking…"] = "جارٍ التحقق…", ["Installed: {0}"] = "المثبّت: {0}", ["Version {0} is available."] = "الإصدار {0} متاح.", ["You have the latest version."] = "لديك أحدث إصدار.",
        ["The latest release is still being prepared. Try again in a few minutes."] = "الإصدار الأحدث قيد التجهيز. حاول مرة أخرى بعد دقائق.",
        ["No published release was found on GitHub."] = "لم يتم العثور على إصدار منشور على GitHub.",
        ["Couldn't reach GitHub. Check your internet connection and try again."] = "تعذر الوصول إلى GitHub. تحقق من اتصالك بالإنترنت وحاول مرة أخرى.",
        ["Wait for the conversion to finish first."] = "انتظر حتى ينتهي التحويل أولًا.", ["Downloading version {0}…"] = "جارٍ تنزيل الإصدار {0}…",
        ["A conversion started. Try again when it finishes."] = "بدأ تحويل. حاول مرة أخرى عند انتهائه.", ["Restarting…"] = "جارٍ إعادة التشغيل…", ["Update failed: {0}"] = "فشل التحديث: {0}",
        // Screenshots
        ["Screenshots"] = "لقطات الشاشة", ["Take screenshot"] = "التقاط شاشة", ["Open folder"] = "فتح المجلد", ["Clear list"] = "مسح القائمة",
        ["Open image"] = "فتح الصورة", ["Open PDF"] = "فتح PDF", ["Screenshot saved"] = "تم حفظ لقطة الشاشة", ["Click to open the folder"] = "اضغط لفتح المجلد",
        ["Drag to select an area. Enter captures the whole screen. Esc cancels."] = "اسحب لتحديد منطقة. Enter لالتقاط الشاشة كاملة. Esc للإلغاء.",
        ["Press the key anywhere to capture an area. The picture is saved in the Screenshots folder inside your default save location. Make a PDF from the Screenshots tab."] = "اضغط المفتاح في أي مكان لالتقاط منطقة. تُحفظ الصورة في مجلد Screenshots داخل مكان الحفظ الافتراضي. أنشئ ملف PDF من تبويب لقطات الشاشة.",
        ["Screenshot key is on"] = "مفتاح لقطة الشاشة يعمل", ["Change key"] = "تغيير المفتاح", ["Press the new key…"] = "اضغط المفتاح الجديد…",
        ["That key is used by another program. Choose a different one."] = "هذا المفتاح مستخدم في برنامج آخر. اختر مفتاحًا آخر.",
        ["Use Ctrl, Alt or Shift with a key, for example Ctrl+Alt+S."] = "استخدم Ctrl أو Alt أو Shift مع مفتاح، مثل Ctrl+Alt+S.",
        ["Also copy the screenshot to the clipboard"] = "نسخ لقطة الشاشة إلى الحافظة أيضًا",
        ["The screenshot key works while ABA Convert is running, including in the tray."] = "يعمل مفتاح لقطة الشاشة طالما ABA Convert يعمل، حتى وهو في الخلفية.",
        ["Make PDF"] = "إنشاء PDF", ["PDF ready"] = "ملف PDF جاهز", ["Couldn't make the PDF"] = "تعذر إنشاء ملف PDF",
        ["Copied to the clipboard. Click to open the folder."] = "تم النسخ إلى الحافظة. اضغط لفتح المجلد.",
        ["Press the key anywhere to capture an area. Files are saved in the Screenshots folder inside your default save location."] = "اضغط المفتاح في أي مكان لالتقاط منطقة. تُحفظ الملفات في مجلد Screenshots داخل مكان الحفظ الافتراضي.",
        ["Copy after screenshot as"] = "نسخ بعد التقاط الشاشة كـ", ["Save after screenshot as"] = "حفظ بعد التقاط الشاشة كـ",
        ["Photo"] = "صورة", ["Both"] = "كلاهما", ["Don't copy"] = "بدون نسخ", ["Open all"] = "فتح الكل", ["Dock all"] = "طي الكل",
        ["Crop"] = "قص", ["Save"] = "حفظ", ["Options"] = "خيارات", ["Remove from list"] = "إزالة من القائمة",
        ["Edit screenshot"] = "تعديل لقطة الشاشة", ["Highlight"] = "تظليل", ["Small"] = "صغير", ["Medium"] = "متوسط", ["Large"] = "كبير",
        ["Undo"] = "تراجع", ["Save as copy"] = "حفظ كنسخة",
        ["Click on the picture and type. Press Enter to place the text."] = "اضغط على الصورة واكتب، ثم اضغط Enter لتثبيت النص.",
        ["Drag over the part to keep."] = "اسحب على الجزء الذي تريد الاحتفاظ به.",
        ["Drag over what you want to highlight."] = "اسحب على ما تريد تظليله.",
        ["Close without saving your changes?"] = "الإغلاق بدون حفظ التعديلات؟",
        ["New PDF files"] = "ملفات PDF الجديدة", ["Copy new PDF files to the clipboard"] = "نسخ ملفات PDF الجديدة",
        ["Each new PDF downloaded or saved in Downloads, Desktop, Documents or your save folder is copied, ready to paste. Works while ABA Convert is running, including in the tray."] = "كل ملف PDF جديد يتنزل أو ينحفظ في التنزيلات أو سطح المكتب أو المستندات أو مجلد الحفظ يُنسخ وتقدر تلصقه مباشرة. يعمل طالما ABA Convert شغال، حتى في الخلفية.",
        ["PDF copied"] = "تم نسخ ملف PDF", ["{0} PDFs copied"] = "تم نسخ {0} ملفات PDF",
        ["Open ABA Convert"] = "فتح ABA Convert", ["Quit ABA Convert"] = "إغلاق ABA Convert", ["Background"] = "الخلفية",
        ["Keep running in the tray when the window is closed"] = "إبقاء البرنامج يعمل في الخلفية عند إغلاق النافذة",
        ["Click the icon by the clock to open it again. Use Quit to close it completely."] = "اضغط الأيقونة بجانب الساعة لفتحه مرة أخرى. استخدم زر الإغلاق لإغلاقه تمامًا.",
        ["Still running in the tray. Click the icon to open it."] = "ما زال يعمل في الخلفية. اضغط الأيقونة لفتحه.",
        ["Couldn't save the screenshot"] = "تعذر حفظ لقطة الشاشة", ["Couldn't take the screenshot"] = "تعذر التقاط الشاشة",
        ["Screenshots you take will appear here."] = "ستظهر هنا لقطات الشاشة التي تلتقطها.",
        ["Move this screenshot and its PDF to the Recycle Bin?"] = "هل تريد نقل لقطة الشاشة وملف PDF الخاص بها إلى سلة المحذوفات؟",
        ["Clear the list? Your screenshots are kept."] = "هل تريد مسح القائمة؟ ستبقى لقطات الشاشة محفوظة.",
        ["Remove from the list (keeps the files)"] = "إزالة من القائمة (مع الإبقاء على الملفات)",
    };
}
