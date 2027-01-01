param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath
)
$ErrorActionPreference = 'Stop'
$assembly = (Resolve-Path -LiteralPath $AssemblyPath).Path
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$run = Join-Path $tempRoot ('Kiritori-LanguageProbe-' + [Guid]::NewGuid().ToString('N'))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path $workspace 'Kiritori\Properties\app.manifest'
$source = Join-Path $PSScriptRoot 'LanguageModuleProbe.cs'
New-Item -ItemType Directory -Path $run | Out-Null
try {
    $probe = Join-Path $run 'LanguageModuleProbe.exe'
    & $compiler /nologo /target:exe /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/win32manifest:$manifest" "/out:$probe" $source
    if ($LASTEXITCODE -ne 0) { throw "Language probe compilation failed ($LASTEXITCODE)" }
    Copy-Item -LiteralPath (Join-Path $workspace 'Kiritori\App.config') -Destination "$probe.config"
    foreach ($mode in 'bare', 'stale') {
        $appDir = (New-Item -ItemType Directory -Path (Join-Path $run $mode)).FullName
        $exe = Join-Path $appDir 'Kiritori.exe'
        Copy-Item -LiteralPath $assembly -Destination $exe
        & $probe $exe $mode
        if ($LASTEXITCODE -ne 0) { throw "Language probe failed ($mode, $LASTEXITCODE)" }
    }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $run).Path
    if ((Split-Path -Parent $resolved) -eq $tempRoot -and (Split-Path -Leaf $resolved) -like 'Kiritori-LanguageProbe-*') {
        Remove-Item -LiteralPath $resolved -Recurse
    }
}
