# Development

How to build, test and release W10Wheel.NET. For using it, see the [README](README.md).

## Requirements

- Windows 10 / 11 (x64)
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- PowerShell 7 (`pwsh`), for the scripts
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`), for the installer only
- Windows Sandbox with `wsb.exe` (Windows 11 24H2 or later), for the E2E tests only

## Source

W10Wheel.NET is written in F# with Windows Forms, for .NET 11.

| Folder | |
|---|---|
| `W10Wheel/` | The program |
| `W10Wheel.Tests/` | The tests (xUnit) |
| `E2E/` | The E2E tests, run in Windows Sandbox |
| `build/` | The packaging script, the installer (Inno Setup) and the icon generator |
| `dist/release-notes/` | The release notes of each version |
| `artifacts/` | The output of the scripts (not in Git) |

W10Wheel also has a [Java version](https://github.com/ykon/w10wheel) and a [Rust version](https://github.com/ykon/w10wheel.rs). They share the settings file (`.W10Wheel.json`), the commands (`--sendPause` and so on), the lock file that prevents a second instance, and the name of the auto start task, so changes to any of these must be made in all three.

How the code is organized:

- The files are listed in the order of compilation in `W10Wheel/W10Wheel.fsproj`: a file uses only those before it.
- The UI thread manages the tray icon and the dialogs. The input thread (`InputThread.fs`) owns the hooks and updates the state of the triggers. The sender thread (`Windows.fs`) sends the simulated input.
- The triggers call Windows through `Host.fs`, which the tests replace.

## Build

```powershell
dotnet publish W10Wheel/W10Wheel.fsproj -p:PublishProfile=win-x64
```

The self-contained single-file `W10Wheel.exe` is written to `W10Wheel/bin/publish/win-x64/`. To build without the runtime, use `-p:PublishProfile=win-x64-no-runtime` (written to `W10Wheel/bin/publish/win-x64-no-runtime/`).

## Test

```powershell
dotnet test W10Wheel.Tests/W10Wheel.Tests.fsproj
```

The tests replace the calls to Windows, so they send no input and do not move the cursor. Any files they write go into a folder of their own in the temp folder.

### E2E tests

```powershell
pwsh E2E/Run-E2E.ps1 -Versions net
```

This builds a test version of W10Wheel and runs it in Windows Sandbox, where a test agent moves the mouse and clicks. Windows Sandbox must be enabled.

Without `-Versions`, the same scenarios also run on the Java and the Rust versions, which must be next to this repository (`../w10wheel` and `../w10wheel.rs`) with their build tools installed. See the comments of the script for the other options and the results. CI does not run these tests: run them before a release.

## Package

```powershell
pwsh build/package.ps1
```

This writes the distribution files to `artifacts/`:

- `W10Wheel.NET-<version>.zip`
- `W10Wheel.NET-<version>-no-runtime.zip`
- `W10Wheel.NET-<version>-setup.exe`

Without Inno Setup 6, only the zips are made.

## Icons

`build/IconGen` draws the icons. The instructions are at the top of its [Program.fs](build/IconGen/Program.fs).

## Documents

- `README.md` is the documentation for users. It describes the latest release, without notes such as "since v2.x". What changed in each version is in the release notes.
- `README.ja.md` is its translation, with the same sections in the same order. Update both together.
- W10Wheel opens these two files on GitHub from its dialogs (`Locale.readmeUrl`), so do not rename them.
- The master branch is what users read, so push documentation of new features together with their release.

## Release

1. Update the version in `W10Wheel/src/AppDef.fs` (`X.Y.Z`) and `W10Wheel/src/AssemblyInfo.fs` (`X.Y.Z.0`, in two places). Only the first is checked against the tag.
2. Write the release notes in `dist/release-notes/vX.Y.Z.md` (the build of a tag fails without them), and update `README.md` and `README.ja.md` if needed.
3. Run the [E2E tests](#e2e-tests): `pwsh E2E/Run-E2E.ps1 -Versions net`.
4. Commit to `master` and push it: `git push origin master`.
5. Push a tag that matches the version (`X.Y.Z` is `PROGRAM_VERSION`): `git tag vX.Y.Z` and `git push origin vX.Y.Z`.
6. GitHub Actions runs the tests, builds the two zips and the installer, and creates a draft release with them and the release notes. Review the draft on GitHub and publish it.
