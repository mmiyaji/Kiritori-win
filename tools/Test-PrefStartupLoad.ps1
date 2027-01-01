param([Parameter(Mandatory=$true)][string]$AssemblyPath)
$ErrorActionPreference='Stop'
$assembly=(Resolve-Path -LiteralPath $AssemblyPath).Path
$root=(Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$run=Join-Path $root ('Kiritori-startup-proof-'+[guid]::NewGuid().ToString('N'))
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$csc=@(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe') | Select-Object -First 1
if (!$csc) { throw 'Roslyn csc is required' }
[IO.Directory]::CreateDirectory($run) | Out-Null
try {
    $probe=Join-Path $run 'PrefStartupLoadProbe.exe'
    & $csc /nologo /debug /langversion:7.3 /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Configuration.dll "/out:$probe" (Join-Path $PSScriptRoot 'PrefStartupLoadProbe.cs')
    if ($LASTEXITCODE) { throw 'Startup load probe compilation failed' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Kiritori/App.config') -Destination "$probe.config"
    $app=Join-Path $run 'Kiritori.exe'
    Copy-Item -LiteralPath $assembly -Destination $app
    & $probe $app
    if ($LASTEXITCODE) { throw 'Startup load probe failed' }
} finally {
    $resolved=(Resolve-Path -LiteralPath $run).Path
    if ((Split-Path -Parent $resolved) -eq $root -and (Split-Path -Leaf $resolved) -match '^Kiritori-startup-proof-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

