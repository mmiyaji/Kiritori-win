param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [switch]$InteractiveTestDesktop
)
$ErrorActionPreference='Stop'
if (!$InteractiveTestDesktop) { throw 'Run on an available interactive test desktop with -InteractiveTestDesktop.' }
$assembly=(Resolve-Path -LiteralPath $AssemblyPath).Path
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$csc=@(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe') | Select-Object -First 1
if (!$csc) { throw 'Roslyn csc is required' }
$root=Join-Path ([IO.Path]::GetTempPath()) ('Kiritori-pref-proof-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $exe=Join-Path $root 'PrefTabPerfProbe.exe'
    & $csc /nologo /langversion:7.3 /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Configuration.dll /r:System.Xml.dll "/out:$exe" (Join-Path $PSScriptRoot 'PrefTabPerfProbe.cs')
    if ($LASTEXITCODE) { throw 'Probe compilation failed' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Kiritori/App.config') -Destination "$exe.config"
    & $exe $assembly (Join-Path $root 'fixtures')
    if ($LASTEXITCODE) { throw 'Settings tab performance probe failed' }
} finally {
    $temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    $resolved=[IO.Path]::GetFullPath($root)
    if ($resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolved) -match '^Kiritori-pref-proof-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
