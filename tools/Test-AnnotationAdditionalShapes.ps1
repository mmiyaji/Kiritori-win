param([Parameter(Mandatory=$true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
$assembly = (Resolve-Path -LiteralPath $AssemblyPath).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ('Kiritori-annotation-scale-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $exe = Join-Path $root 'AnnotationAdditionalShapesProbe.exe'
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" (Join-Path $PSScriptRoot 'AnnotationAdditionalShapesProbe.cs')
    if ($LASTEXITCODE) { throw 'Probe compilation failed' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Kiritori/App.config') -Destination "$exe.config"
    & $exe $assembly
    if ($LASTEXITCODE) { throw 'Annotation scale probe failed' }
} finally {
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    $resolved = [IO.Path]::GetFullPath($root)
    if ($resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolved) -match '^Kiritori-annotation-scale-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
