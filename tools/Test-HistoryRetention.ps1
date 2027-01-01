param(
    [Parameter(Mandatory)]
    [string]$AssemblyPath
)

$ErrorActionPreference = 'Stop'
$assembly = (Resolve-Path -LiteralPath $AssemblyPath).Path
$tempRoot = (Resolve-Path -LiteralPath ([System.IO.Path]::GetTempPath())).Path
$temp = Join-Path $tempRoot ('Kiritori-HistoryProbe-' + [Guid]::NewGuid().ToString('N'))
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$manifest = Join-Path $workspace 'Kiritori\Properties\app.manifest'
$source = Join-Path $PSScriptRoot 'HistoryRetentionProbe.cs'
$savedTemp = $env:TEMP
$savedTmp = $env:TMP
New-Item -ItemType Directory -Path $temp | Out-Null

try {
    $executable = Join-Path $temp 'HistoryRetentionProbe.exe'
    & $compiler /nologo /target:exe /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Configuration.dll /r:System.Xml.dll "/win32manifest:$manifest" "/out:$executable" $source
    if ($LASTEXITCODE -ne 0) { throw "History retention probe compilation failed ($LASTEXITCODE)" }
    Copy-Item -LiteralPath (Join-Path $workspace 'Kiritori\App.config') -Destination "$executable.config"

    $env:TEMP = $temp
    $env:TMP = $temp
    & $executable $assembly $temp
    if ($LASTEXITCODE -ne 0) { throw "History retention probe failed ($LASTEXITCODE)" }
}
finally {
    $env:TEMP = $savedTemp
    $env:TMP = $savedTmp
    $resolved = (Resolve-Path -LiteralPath $temp).Path
    if ((Split-Path -Parent $resolved) -eq $tempRoot -and (Split-Path -Leaf $resolved) -like 'Kiritori-HistoryProbe-*') {
        Remove-Item -LiteralPath $resolved -Recurse
    }
}
