# Dedicated message-only windows; uses only Ctrl+Alt+Shift+F21..F24 briefly.
# Does not start Kiritori, send key input, touch settings, or display UI.
$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$csc = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe') | Select-Object -First 1
if (!$csc -or !(Test-Path -LiteralPath $csc)) { throw 'Roslyn csc is required' }
$root = Join-Path ([IO.Path]::GetTempPath()) ('Kiritori-global-hotkey-proof-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $exe = Join-Path $root 'GlobalHotkeyNativeProbe.exe'
    $sources = @(
        (Join-Path $PSScriptRoot 'GlobalHotkeyNativeProbe.cs'),
        (Join-Path $workspace 'Kiritori/Helpers/GlobalHotkeyTransaction.cs'),
        (Join-Path $workspace 'Kiritori/Helpers/HotkeyUtil.cs'),
        (Join-Path $workspace 'Kiritori/Helpers/Enums.cs')
    )
    & $csc /nologo /langversion:7.3 /platform:x64 /r:System.Windows.Forms.dll "/out:$exe" @sources
    if ($LASTEXITCODE) { throw 'Probe compilation failed' }
    & $exe
    if ($LASTEXITCODE -eq 2) { Write-Warning 'Probe skipped: rare test chord occupied.' }
    elseif ($LASTEXITCODE) { throw 'Global hotkey native probe failed' }
} finally {
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    $resolved = [IO.Path]::GetFullPath($root)
    if ($resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolved) -match '^Kiritori-global-hotkey-proof-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
