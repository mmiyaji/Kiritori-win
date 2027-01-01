param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [switch]$InteractiveTestDesktop
)
$ErrorActionPreference='Stop'
if (!$InteractiveTestDesktop) { throw 'Run on an isolated interactive test desktop with -InteractiveTestDesktop.' }
$assembly=(Resolve-Path -LiteralPath $AssemblyPath).Path
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$csc=@(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe')|Select-Object -First 1
if (!$csc) { throw 'Roslyn csc is required.' }
$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$work=Join-Path $temp ('Kiritori-language-ui-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work)|Out-Null
try {
    $exe=Join-Path $work 'LanguageUiProbe.exe'
    & $csc /nologo /langversion:7.3 /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Configuration.dll "/out:$exe" (Join-Path $PSScriptRoot 'LanguageUiProbe.cs')
    if($LASTEXITCODE){throw 'Probe compilation failed.'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Kiritori/App.config') -Destination "$exe.config"
    & $exe $assembly $OutputDirectory --dedicated-test-desktop
    if($LASTEXITCODE){throw 'Language UI probe failed.'}
} finally {
    $resolved=(Resolve-Path -LiteralPath $work).Path
    if((Split-Path -Parent $resolved) -eq $temp -and (Split-Path -Leaf $resolved) -match '^Kiritori-language-ui-[0-9a-f]{32}$'){
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
