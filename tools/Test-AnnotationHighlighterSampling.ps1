param([Parameter(Mandatory=$true)][string]$AssemblyPath,[string]$BaselineAssemblyPath)
$ErrorActionPreference = 'Stop'
$resolvedAssembly=(Resolve-Path -LiteralPath $AssemblyPath).Path
$workspace=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$directory=Join-Path $workspace ("Kiritori.Tests/TestResults/AnnotationHighlighterSampling/"+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($directory) | Out-Null
$exe=Join-Path $directory 'AnnotationHighlighterSamplingProbe.exe'
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$compiler=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
if (!$compiler) { throw 'Roslyn compiler not found' }
& $compiler /nologo /langversion:7.3 /platform:x64 /target:exe /r:System.Drawing.dll "/out:$exe" (Join-Path $PSScriptRoot 'AnnotationHighlighterSamplingProbe.cs')
if($LASTEXITCODE -ne 0){throw 'Highlighter sampling probe compilation failed'}
if($BaselineAssemblyPath) {
 $baseline=(Resolve-Path -LiteralPath $BaselineAssemblyPath).Path
 Write-Output "Baseline SHA256: $((Get-FileHash -LiteralPath $baseline).Hash)"
 & $exe $baseline | Tee-Object (Join-Path $directory 'baseline.txt')
 if($LASTEXITCODE -ne 0){throw 'Baseline diagnostic failed'}
}
& $exe $resolvedAssembly after | Tee-Object (Join-Path $directory 'results.txt')
if($LASTEXITCODE -ne 0){throw 'Highlighter sampling probe failed'}
Write-Output "PASS exact assembly SHA256: $((Get-FileHash -LiteralPath $resolvedAssembly).Hash)"
