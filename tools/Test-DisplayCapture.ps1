param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    # Run this only on an available interactive test desktop; it shows and
    # cancels selection overlays, without saving any captured image.
    [switch]$VisibleOverlay,
    [switch]$RequireMixedDpi
)
$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$assembly = (Resolve-Path -LiteralPath $AssemblyPath).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$csc = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe') | Select-Object -First 1
if (!$csc -or !(Test-Path -LiteralPath $csc)) { throw 'Roslyn csc is required' }
$root = Join-Path ([IO.Path]::GetTempPath()) ('Kiritori-display-proof-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $probes = @('DisplayCaptureProbe','MixedDpiPhysicalProbe')
    if ($VisibleOverlay) { $probes += 'DisplayOverlayEntryProbe' }
    foreach ($name in $probes) {
        $exe = Join-Path $root "$name.exe"
        & $csc /nologo /langversion:7.3 /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" (Join-Path $PSScriptRoot "$name.cs")
        if ($LASTEXITCODE) { throw "Probe compilation failed: $name" }
        Copy-Item -LiteralPath (Join-Path $workspace 'Kiritori/App.config') -Destination "$exe.config"
        $probeArgs = @($assembly)
        if ($name -eq 'MixedDpiPhysicalProbe') {
            if ($RequireMixedDpi) { $probeArgs += '--require-mixed' }
            if ($VisibleOverlay) { $probeArgs += '--visible-snap' }
        }
        & $exe @probeArgs
        if ($LASTEXITCODE) { throw "Display capture probe failed: $name" }
    }
} finally {
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    $resolved = [IO.Path]::GetFullPath($root)
    if ($resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolved) -match '^Kiritori-display-proof-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
