# ABA Convert

Offline file converter and simple image editor for Windows 10/11. Prototype.

## Download

Get `ABA-Convert.exe` from the [latest release](../../releases/latest). It is self-contained, so no .NET install is needed. The exe is unsigned, so Windows SmartScreen may warn you.

## Features

- Images to JPG, PNG, BMP, TIFF, GIF or PDF
- PDF pages to JPG, PNG, BMP or TIFF (multi-page PDFs produce numbered images)
- Rotate, flip, crop by pixel values, reset, save as PNG
- Output format choices and JPEG quality are saved locally

Animated images use the first frame only. No video, audio, Office or archive conversion. TXT files are recognized but not converted.

## Build

Requires the .NET 8 SDK on Windows:

    dotnet publish ABAConvert.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish

GitHub Actions runs the same build on every push to `main` and publishes the exe as a release.
