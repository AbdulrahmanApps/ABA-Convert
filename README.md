# ABA Convert

Offline file converter for Windows 10/11.

![Convert page](screenshots/2-convert.png)

## Download

Get `ABA-Convert.exe` from the [latest release](../../releases/latest). No .NET install is needed. The exe is unsigned, so Windows SmartScreen may warn you.

## Features

- Convert many files at once
- Images to JPG, PNG, PDF, BMP, TIFF, GIF or ICO
- PDF pages to JPG, PNG, BMP or TIFF
- TXT to PDF (pages are saved as images)
- Combine several images into one PDF
- Edit before converting: crop, rotate, flip, black and white
- Resize and JPEG quality options
- History: open, show in folder, convert again, delete to Recycle Bin
- Optional default save location
- Check for updates from Settings
- Existing files are never overwritten

Animated images use the first frame only.

## Build

Requires the .NET 10 SDK on Windows:

    dotnet publish ABAConvert.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish

GitHub Actions builds, tests and releases the exe on every push to `main`.
