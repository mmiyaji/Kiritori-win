param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [string]$JapaneseResx
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($JapaneseResx)) {
    $JapaneseResx = Join-Path $PSScriptRoot '..\Kiritori\Properties\Strings.ja.resx'
}
# Inspect the embedded satellite from this exact local build. Never fall back
# to a sidecar Japanese DLL, global installed resource cache or stale binary.
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $AssemblyPath).Path))
$stream = $assembly.GetManifestResourceStream('Kiritori.i18n.ja.Kiritori.resources.dll')
if (!$stream) { throw 'Japanese satellite is not embedded in Kiritori.exe.' }
try {
    $buffer = [IO.MemoryStream]::new()
    try {
        $stream.CopyTo($buffer)
        $satellite = [Reflection.Assembly]::Load($buffer.ToArray())
    } finally { $buffer.Dispose() }
} finally { $stream.Dispose() }
if ($satellite.GetName().Name -ne 'Kiritori.resources' -or $satellite.GetName().CultureName -ne 'ja' -or
    $satellite.GetName().Version -ne $assembly.GetName().Version) {
    throw 'Embedded Japanese satellite identity does not match Kiritori.exe.'
}
$resources = $satellite.GetManifestResourceStream('Kiritori.Properties.Strings.ja.resources')
if (!$resources) { throw 'Embedded satellite has no Japanese strings resource.' }
$entries = [System.Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
try {
    $reader = [Resources.ResourceReader]::new($resources)
    try {
        $enumerator = $reader.GetEnumerator()
        while ($enumerator.MoveNext()) { $entries.Add([string]$enumerator.Key, $enumerator.Value) }
    } finally { $reader.Dispose() }
} finally { $resources.Dispose() }
[xml]$expected = Get-Content -LiteralPath $JapaneseResx -Raw -Encoding UTF8
$keys = @($expected.root.data)
foreach ($entry in $keys) {
    $name = [string]$entry.name
    if (!$entries.ContainsKey($name) -or [string]$entries[$name] -cne [string]$entry.value) {
        throw "The embedded Japanese translation differs from its source: $name"
    }
}
if ($entries.Count -ne $keys.Count) { throw 'The embedded Japanese resource contains unexpected keys.' }
Write-Output "Embedded Japanese satellite verified: all $($keys.Count) source keys match the standalone EXE."

# The neutral language must also be part of this exact standalone executable.
$english = $assembly.GetManifestResourceStream('Kiritori.Properties.Strings.resources')
if (!$english) { throw 'English strings are not embedded in Kiritori.exe.' }
$englishEntries = [System.Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
try {
    $reader = [Resources.ResourceReader]::new($english)
    try {
        $enumerator = $reader.GetEnumerator()
        while ($enumerator.MoveNext()) { $englishEntries.Add([string]$enumerator.Key, $enumerator.Value) }
    } finally { $reader.Dispose() }
} finally { $english.Dispose() }
[xml]$englishExpected = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Kiritori/Properties/Strings.resx') -Raw -Encoding UTF8
$englishKeys = @($englishExpected.root.data)
foreach ($entry in $englishKeys) {
    $name = [string]$entry.name
    if (!$englishEntries.ContainsKey($name) -or [string]$englishEntries[$name] -cne [string]$entry.value) {
        throw "The embedded English translation differs from its source: $name"
    }
}
if ($englishEntries.Count -ne $englishKeys.Count) { throw 'The embedded English resource contains unexpected keys.' }
Write-Output "Embedded English verified: all $($englishKeys.Count) source keys match the standalone EXE."
