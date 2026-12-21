<#
.SYNOPSIS
    Builds the single-file W10Wheel.exe, with and without the .NET runtime, and packages each
    into a zip.

.DESCRIPTION
    The version is read from PROGRAM_VERSION in W10Wheel/src/AppDef.fs.
    The zips are written to artifacts/:
      W10Wheel.NET-<version>.zip             self-contained (no .NET installation required)
      W10Wheel.NET-<version>-no-runtime.zip  framework-dependent (the .NET 11 Desktop Runtime
                                             (x64) must be installed)
    And, with Inno Setup 6 (build/W10Wheel.iss), the installer of the self-contained files:
      W10Wheel.NET-<version>-setup.exe       installs in Program Files, with an uninstaller
    Used both locally and by .github/workflows/build.yml.

.EXAMPLE
    pwsh build/package.ps1
#>
param(
    [string]$OutDir
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $OutDir) { $OutDir = Join-Path $root 'artifacts' }
# Absolute (a relative one from the current folder): ISCC would read a relative one from build/
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
# Without a trailing separator, but for the root of a drive (no space: not quoted): in a quoted
# argument of ISCC ("/DOutputDir=C:\my out\"), \" would not end it with every PowerShell
$OutDir = $OutDir.TrimEnd('\', '/')
if ($OutDir -match '^[A-Za-z]:$') { $OutDir += '\' }

$appDef = Get-Content (Join-Path $root 'W10Wheel/src/AppDef.fs') -Raw
if ($appDef -notmatch 'PROGRAM_VERSION = "([^"]+)"') {
    throw 'PROGRAM_VERSION not found in W10Wheel/src/AppDef.fs'
}
$version = $Matches[1]
Write-Host "Version: $version"

# The installer of before deleted first, made again or not below (without Inno Setup): it would not
# hold the files of the new zips
$setupPath = Join-Path $OutDir "W10Wheel.NET-$version-setup.exe"
if (Test-Path $setupPath) { Remove-Item $setupPath -Force }

# Publishes with the profile and packages its W10Wheel.exe with the documents into $name.zip,
# returned (the output of dotnet goes to the host, not to the result)
function New-Package([string]$publishProfile, [string]$name) {
    # The messages of dotnet in English: in another language they are written in UTF-8, which
    # PowerShell reads through the pipe with the code page of the console (e.g. 932: garbled). As
    # in CI too. Only for dotnet: the previous value (maybe the user's) set again after.
    $uiLanguage = $env:DOTNET_CLI_UI_LANGUAGE
    $env:DOTNET_CLI_UI_LANGUAGE = 'en'
    try {
        # Never the E2E test build (W10Wheel.fsproj), even with a variable W10WheelE2E set: a
        # property given here overrides an environment variable
        dotnet publish (Join-Path $root 'W10Wheel/W10Wheel.fsproj') "-p:PublishProfile=$publishProfile" `
            '-p:W10WheelE2E=false' | Out-Host
    } finally {
        $env:DOTNET_CLI_UI_LANGUAGE = $uiLanguage
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish ($publishProfile) failed (exit code $LASTEXITCODE)" }

    $staging = Join-Path $OutDir $name
    $zip = Join-Path $OutDir "$name.zip"

    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
    if (Test-Path $zip) { Remove-Item $zip -Force }
    New-Item $staging -ItemType Directory -Force | Out-Null

    Copy-Item (Join-Path $root "W10Wheel/bin/publish/$publishProfile/W10Wheel.exe") $staging
    # By name, as the Java version: dist also holds what is not distributed (release-notes, which
    # dist/* copied as an empty folder)
    Copy-Item (Join-Path $root 'dist/Readme.ja.txt') $staging
    Copy-Item (Join-Path $root 'License.txt') $staging
    Copy-Item (Join-Path $root 'Library.txt') $staging
    Copy-Item (Join-Path $root 'AccelTable.txt') $staging

    Compress-Archive -Path $staging -DestinationPath $zip
    Write-Host "Created: $zip"
    $zip
}

$zip = New-Package 'win-x64' "W10Wheel.NET-$version"
$zipNoRuntime = New-Package 'win-x64-no-runtime' "W10Wheel.NET-$version-no-runtime"

# ISCC.exe of Inno Setup 6: on the PATH, or where its installer puts it (for all users, or for the
# user only, as winget may install it)
function Find-Iscc {
    $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $dirs = @(${env:ProgramFiles(x86)}, $env:ProgramFiles,
        $(if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'Programs' })) |
        Where-Object { $_ }
    foreach ($dir in $dirs) {
        $iscc = Join-Path $dir 'Inno Setup 6\ISCC.exe'
        if (Test-Path $iscc) { return $iscc }
    }
    $null
}

# The installer, from the folder of the self-contained zip (the same files): required in CI,
# skipped locally without Inno Setup (the zips are still made)
$setup = $null
$iscc = Find-Iscc
if ($iscc) {
    $setup = $setupPath
    & $iscc /Q "/DAppVersion=$version" "/DSourceDir=$(Join-Path $OutDir "W10Wheel.NET-$version")" "/DOutputDir=$OutDir" (Join-Path $PSScriptRoot 'W10Wheel.iss') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed (exit code $LASTEXITCODE)" }
    Write-Host "Created: $setup"
} elseif ($env:GITHUB_ACTIONS) {
    throw 'ISCC.exe (Inno Setup 6) not found'
} else {
    Write-Warning 'ISCC.exe (Inno Setup 6) not found: the installer is not made'
}

if ($env:GITHUB_OUTPUT) {
    "version=$version" | Out-File $env:GITHUB_OUTPUT -Append -Encoding utf8
    "zip=$zip" | Out-File $env:GITHUB_OUTPUT -Append -Encoding utf8
    "zip_no_runtime=$zipNoRuntime" | Out-File $env:GITHUB_OUTPUT -Append -Encoding utf8
    "setup=$setup" | Out-File $env:GITHUB_OUTPUT -Append -Encoding utf8
}
