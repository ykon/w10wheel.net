<#
.SYNOPSIS
    Runs the E2E tests of W10Wheel.NET, W10Wheel (Java) and W10Wheel.rs in Windows Sandbox.

.DESCRIPTION
    Builds the E2E test build of each version (the inputs of the test agent are taken as physical;
    never a release) and the test agent (E2E/Agent), then runs the agent in Windows Sandbox: it moves
    the cursor and clicks there, not on this desktop. The same scenarios run for each version.

    The E2E test builds:
      net   this repository, dotnet publish -p:W10WheelE2E=true (artifacts/e2e/build)
      java  -JavaRepo, its dist/build-e2e.ps1 (sbt -DW10WheelE2E=true; needs sbt and JDK 25)
      rust  -RustRepo, cargo build --release --features e2e (its target/e2e)

    The window of the sandbox is opened, as the agent needs a logon (wsb start alone gives none),
    and minimized at once: it may take the focus while it opens. The sandbox is stopped at the end.

    Windows Sandbox must be enabled, with wsb.exe (Windows 11 24H2 and later). It runs one at a
    time: none may be running already.

    The files are in artifacts/e2e (the builds, and share: the folder mapped into the sandbox). The
    results: artifacts/e2e/share/results (results.txt, log.txt: what the hook and the window got).
    Exit code: 0 if all the scenarios passed.

.EXAMPLE
    pwsh E2E/Run-E2E.ps1

.EXAMPLE
    pwsh E2E/Run-E2E.ps1 -Versions net
#>
param(
    # The versions to test
    [ValidateSet('net', 'java', 'rust')]
    [string[]]$Versions = @('net', 'java', 'rust'),
    # The repositories of the other versions: by default next to this one
    [string]$JavaRepo = (Join-Path $PSScriptRoot '..\..\w10wheel'),
    [string]$RustRepo = (Join-Path $PSScriptRoot '..\..\w10wheel.rs'),
    # Run with the files built before
    [switch]$NoBuild,
    # The longest wait for the agent, in seconds
    [int]$TimeoutSec = 600
)

$ErrorActionPreference = 'Stop'

# Full paths: cargo runs in the Rust repository, where a relative path would be another folder
$JavaRepo = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($JavaRepo)
$RustRepo = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RustRepo)

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$work = Join-Path $root 'artifacts\e2e'
$share = Join-Path $work 'share'
$results = Join-Path $share 'results'

if (-not (Get-Command wsb -ErrorAction SilentlyContinue)) {
    throw 'wsb.exe (Windows Sandbox) not found'
}
if ((wsb list --raw | ConvertFrom-Json).WindowsSandboxEnvironments.Count -gt 0) {
    throw 'Windows Sandbox is running already (it runs one at a time)'
}

# The messages of dotnet in English (as build/package.ps1)
function Invoke-Dotnet([string[]]$arguments) {
    $uiLanguage = $env:DOTNET_CLI_UI_LANGUAGE
    $env:DOTNET_CLI_UI_LANGUAGE = 'en'
    try {
        dotnet @arguments | Out-Host
    } finally {
        $env:DOTNET_CLI_UI_LANGUAGE = $uiLanguage
    }
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($arguments[0]) failed (exit code $LASTEXITCODE)" }
}

if (-not $NoBuild) {
    # Their bin and obj in artifacts/e2e/build: not those of the builds of a release
    $build = Join-Path $work 'build'
    if (Test-Path $share) { Remove-Item $share -Recurse -Force }
    Invoke-Dotnet @('build', (Join-Path $root 'E2E\Agent\W10Wheel.E2E.Agent.fsproj'), '-c', 'Release',
        '--artifacts-path', $build, '-o', (Join-Path $share 'agent'))
    if ($Versions -contains 'net') {
        Invoke-Dotnet @('publish', (Join-Path $root 'W10Wheel\W10Wheel.fsproj'), '-c', 'Release', '-r', 'win-x64',
            '--self-contained', '-p:PublishSingleFile=true', '-p:W10WheelE2E=true', '--artifacts-path', $build,
            '-o', (Join-Path $share 'net'))
    }
    if ($Versions -contains 'java') {
        $script = Join-Path $JavaRepo 'dist\build-e2e.ps1'
        if (-not (Test-Path $script)) { throw "$script not found (-JavaRepo: the repository of W10Wheel, with its E2E build)" }
        & $script -OutDir (Join-Path $share 'java')
    }
    if ($Versions -contains 'rust') {
        if (-not (Test-Path (Join-Path $RustRepo 'Cargo.toml'))) { throw "$RustRepo is not the repository of W10Wheel.rs (-RustRepo)" }
        # Its own target folder: not target/release, which build/package.ps1 packages. Run in the
        # repository: cargo reads .cargo/config.toml (crt-static: no vcruntime140.dll, which the
        # sandbox has not) from the current folder, not from the manifest's.
        $target = Join-Path $RustRepo 'target\e2e'
        Push-Location $RustRepo
        try {
            cargo build --release --locked --features e2e --target-dir $target
        } finally {
            Pop-Location
        }
        if ($LASTEXITCODE -ne 0) { throw "cargo build failed (exit code $LASTEXITCODE)" }
        New-Item (Join-Path $share 'rust') -ItemType Directory -Force | Out-Null
        Copy-Item (Join-Path $target 'release\W10Wheel.exe') (Join-Path $share 'rust')
    }
}
if (-not (Test-Path (Join-Path $share 'agent\W10Wheel.E2E.Agent.exe'))) { throw "The agent is not in $share (run without -NoBuild)" }
foreach ($v in $Versions) {
    if (-not (Test-Path (Join-Path $share "$v\W10Wheel.exe"))) { throw "The E2E build of $v is not in $share (run without -NoBuild)" }
}
if (Test-Path $results) { Remove-Item $results -Recurse -Force }
New-Item $results -ItemType Directory | Out-Null

# No network, no clipboard: the agent needs neither. The agent runs at the logon.
$config = @"
<Configuration>
  <Networking>Disable</Networking>
  <VGpu>Disable</VGpu>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$([Security.SecurityElement]::Escape($share))</HostFolder>
      <SandboxFolder>C:\e2e</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>C:\e2e\agent\W10Wheel.E2E.Agent.exe C:\e2e\results $(($Versions | ForEach-Object { "$_=C:\e2e\$_\W10Wheel.exe" }) -join ' ')</Command>
  </LogonCommand>
</Configuration>
"@

Add-Type -Namespace E2E -Name User32 -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
'@
$SW_SHOWMINNOACTIVE = 7

# Written last by the agent, whole (renamed from done.tmp)
$done = Join-Path $results 'done.txt'
$before = (Get-Process).Id
$id = (wsb start --raw -c $config | ConvertFrom-Json).Id
if (-not $id) { throw 'Windows Sandbox did not start' }
Write-Host "Windows Sandbox started: $id"
try {
    Start-Process wsb -ArgumentList "connect --id $id" -WindowStyle Hidden
    # Its window minimized once it is there
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $window = $null
    while (-not $window -and $sw.Elapsed.TotalSeconds -lt 60) {
        $window = Get-Process | Where-Object {
            $_.Id -notin $before -and $_.ProcessName -match 'Sandbox' -and $_.MainWindowHandle -ne 0
        } | Select-Object -First 1
        if (-not $window) { Start-Sleep -Milliseconds 200 }
    }
    if ($window) {
        [E2E.User32]::ShowWindowAsync($window.MainWindowHandle, $SW_SHOWMINNOACTIVE) | Out-Null
    } else {
        Write-Warning 'The window of the sandbox was not found: not minimized'
    }
    while (-not (Test-Path $done) -and $sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        Start-Sleep -Milliseconds 500
    }
    if (-not (Test-Path $done)) { throw "The agent did not finish in $TimeoutSec s (see $results)" }
} finally {
    wsb stop --id $id
    Write-Host 'Windows Sandbox stopped'
}

$resultsFile = Join-Path $results 'results.txt'
if (Test-Path $resultsFile) { Get-Content $resultsFile | Out-Host }
$summary = (Get-Content $done -Raw).Trim()
Write-Host $summary
Write-Host "Log: $(Join-Path $results 'log.txt')"
if ($summary -match '^scenarios=\d+ failed=0 ') { exit 0 } else { exit 1 }
