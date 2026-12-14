# W10Wheel.NET
W10Wheel.NET is the Mouse Wheel Simulator for Windows 10 / 11.  
[W10Wheel (Java Edition)](https://github.com/ykon/w10wheel) ported to .NET (F#).  
It has also been ported to Rust: [W10Wheel.rs](https://github.com/ykon/w10wheel.rs).
## Supported
Windows 10 / Windows 11 (x64), within the Windows versions supported by .NET 11.  
<https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md>  
The release build is self-contained, so no .NET installation is required (a build without the runtime is also available, see [Download](#download)).
### Scroll inactive windows
Enable the Windows option to scroll inactive windows when hovering over them.
- Windows 11: Settings > Bluetooth & devices > Mouse > "Scroll inactive windows when hovering over them"
- Windows 10: Settings > Devices > Mouse > "Scroll inactive windows when I hover over them"
## Download
Download one of these from [Releases](https://github.com/ykon/w10wheel.net/releases):
- `W10Wheel.NET-<version>-setup.exe`: the installer
- `W10Wheel.NET-<version>.zip`: the zip

### Installer
Run `setup.exe`: W10Wheel.NET is installed in Program Files and added to the Start menu (administrator rights required).
To update, run the new `setup.exe` (a running W10Wheel, the zip too, is closed).
If you registered the auto start from the zip, run the installed W10Wheel as administrator and turn the auto start on in the General page of the settings (the old registration is replaced).
Uninstall it from Settings > Apps; the auto start registered by W10Wheel is removed too.
Your settings files (`.W10Wheel.properties` etc.) stay in your user folder. To remove them, open `%USERPROFILE%` in File Explorer after uninstalling and delete the `.W10Wheel.*` files.
### Zip
Extract it to any folder and run `W10Wheel.exe`.
### Without the runtime
Since 2.9.1, the release also has `W10Wheel.NET-<version>-no-runtime.zip`, a build without the .NET runtime. It requires the [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0) (x64) to be installed, which you can then keep up to date yourself (e.g. with Microsoft Update), without waiting for a new W10Wheel when .NET has a security fix. If the runtime is not installed, `W10Wheel.exe` shows a message to download it.
### SmartScreen
`W10Wheel.exe` and `setup.exe` are not code-signed, so Windows SmartScreen may show "Windows protected your PC" when you run it for the first time.
If you downloaded it from the Releases page above, click "More info" and then "Run anyway".
In Microsoft Edge, the download of `setup.exe` may be blocked as "not commonly downloaded": click it in the downloads list, then the arrow next to "Delete", and choose "Keep anyway" (the zip is not blocked this way).
## Upgrading from 2.7.x
- Exit the running W10Wheel first (tray menu > Exit).
- Extract the new zip to a new folder instead of overwriting the old one (`FSharp.Core.dll` from the old version is no longer needed).
- Your settings files (`.W10Wheel*.properties` in your user folder) are kept and used as they are.
- If you start W10Wheel from a shortcut (e.g. in the Startup folder), change its target to the new `W10Wheel.exe`.
## Usage
Please refer to this link: https://github.com/ykon/w10wheel.net/wiki
## Build
Requires the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0).
```
dotnet publish W10Wheel/W10Wheel.fsproj -p:PublishProfile=win-x64
```
The self-contained single-file `W10Wheel.exe` is written to `W10Wheel/bin/publish/win-x64/`.
For the build without the runtime, use `-p:PublishProfile=win-x64-no-runtime` (written to `W10Wheel/bin/publish/win-x64-no-runtime/`).

To build the distribution zips (`artifacts/W10Wheel.NET-<version>.zip` and `artifacts/W10Wheel.NET-<version>-no-runtime.zip`) and the installer (`artifacts/W10Wheel.NET-<version>-setup.exe`):
```
pwsh build/package.ps1
```
The installer needs [Inno Setup 6](https://jrsoftware.org/isinfo.php) (e.g. `winget install JRSoftware.InnoSetup`); without it, only the zips are built.
## Release
1. Update the version in `W10Wheel/src/AppDef.fs`, `W10Wheel/src/AssemblyInfo.fs` and `dist/Readme.ja.txt` (including the history line), and write the release notes in `dist/release-notes/vX.Y.Z.md`.
2. Commit, then push a tag that matches the version (`X.Y.Z` is `PROGRAM_VERSION`): `git tag vX.Y.Z` and `git push origin vX.Y.Z`.
3. GitHub Actions builds the two zips and the installer and creates a draft release with them. Review the draft on GitHub and publish it.

## License
The MIT License
