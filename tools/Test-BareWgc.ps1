# Interactive QA test ONLY: run on a disposable, logged-in test PC, never a user's desktop.
# The probe paints an artificial, solid-color window, captures a central 128x96
# crop via the product WGC backend, compares five pixels of two colors, and
# discards every bitmap. It does not save screenshots, read the clipboard,
# install/launch Kiritori itself, or fall back to GDI. Do not invoke from CI.
param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [switch]$ConfirmSyntheticTestDesktop
)
$ErrorActionPreference = 'Stop'
if (!$ConfirmSyntheticTestDesktop -or ![Environment]::UserInteractive) {
    throw 'Run only on an isolated, interactive test PC and specify -ConfirmSyntheticTestDesktop.'
}
if (Get-Process Kiritori,BareWgcProbe -ErrorAction SilentlyContinue) {
    throw 'A Kiritori or WGC probe process is running; close it on the test PC first.'
}
$source = (Resolve-Path -LiteralPath $AssemblyPath).Path
if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $ExpectedSha256) {
    throw 'Source artifact SHA256 mismatch.'
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('KiritoriBareWgc-' + [Guid]::NewGuid().ToString('N'))
$cache = Join-Path $root 'scratch'
New-Item -ItemType Directory -Path $root,$cache | Out-Null
$bare = Join-Path $root 'Kiritori.exe'
$probe = Join-Path $root 'BareWgcProbe.exe'
$log = Join-Path $root 'result.log'
Copy-Item -LiteralPath $source -Destination $bare
if ((Get-FileHash -LiteralPath $bare -Algorithm SHA256).Hash -ne $ExpectedSha256) {
    throw 'Copied bare artifact SHA256 mismatch.'
}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path $PSScriptRoot '..\Kiritori\Properties\app.manifest'
$probeSource = Join-Path $PSScriptRoot 'BareWgcProbe.cs'
& $csc /nologo /target:exe /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll "/win32manifest:$manifest" "/out:$probe" $probeSource
if ($LASTEXITCODE -ne 0) { throw 'WGC probe compilation failed.' }
$oldTemp=$env:TEMP
$oldTmp=$env:TMP
$oldPortable=$env:KIRITORI_PORTABLE
try {
    $env:TEMP=$cache
    $env:TMP=$cache
    $env:KIRITORI_PORTABLE='1'
    Write-Output "Bare artifact SHA256: $ExpectedSha256"
    & $probe $bare $cache | Tee-Object -FilePath $log
    $code=$LASTEXITCODE
    if ($code -ne 0) { throw "WGC probe failed (exit $code). Logs: $log" }
    Write-Output "WGC proof: $log"
}
finally {
    $env:TEMP=$oldTemp
    $env:TMP=$oldTmp
    $env:KIRITORI_PORTABLE=$oldPortable
}
