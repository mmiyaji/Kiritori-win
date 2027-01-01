#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$AssemblyPath,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$NumericVersion
)
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $AssemblyPath).Path
$expected = [version]$NumericVersion
$identity = [Reflection.AssemblyName]::GetAssemblyName($path)
if ($identity.Name -cne 'Kiritori' -or $identity.Version -ne $expected) { throw "Unexpected assembly identity: $identity" }
$file = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
$actual = [version]::new($file.FileMajorPart,$file.FileMinorPart,$file.FileBuildPart,$file.FilePrivatePart)
if ($actual -ne $expected -or $file.ProductVersion -cne $Version) { throw "Unexpected file/product version: $actual / $($file.ProductVersion)" }
$peStream = [IO.File]::OpenRead($path)
try {
    $reader = [IO.BinaryReader]::new($peStream)
    if ($reader.ReadUInt16() -ne 0x5a4d) { throw 'Not a PE executable.' }
    $peStream.Position = 0x3c
    $offset = $reader.ReadInt32()
    if ($offset -lt 64 -or $offset -gt $peStream.Length-26) { throw 'Invalid PE header.' }
    $peStream.Position = $offset
    if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'EXE must be AMD64.' }
    $peStream.Position = $offset+24
    if ($reader.ReadUInt16() -ne 0x20b) { throw 'EXE must be PE32+.' }
} finally { $peStream.Dispose() }
if ((Get-AuthenticodeSignature -LiteralPath $path).Status -ne 'NotSigned') { throw 'Build must be unsigned.' }
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))
$attributes = [Reflection.CustomAttributeData]::GetCustomAttributes($assembly)
$info = @($attributes | Where-Object { $_.AttributeType.FullName -eq 'System.Reflection.AssemblyInformationalVersionAttribute' })
if ($info.Count -ne 1 -or $info[0].ConstructorArguments[0].Value -cne $Version) { throw 'Wrong assembly informational version.' }
$marker = @($attributes | Where-Object {
    $_.AttributeType.FullName -eq 'System.Reflection.AssemblyMetadataAttribute' -and
    $_.ConstructorArguments.Count -eq 2 -and
    $_.ConstructorArguments[0].Value -ceq 'Kiritori.UpdateReady'
})
if ($marker.Count -ne 1 -or $marker[0].ConstructorArguments[1].Value -cne '1') { throw 'Missing or ambiguous updater readiness marker.' }
$resources = @($assembly.GetManifestResourceNames())
if (@($resources | Where-Object { $_ -match '(?i)lang_ja\.json$|ffmpeg\.exe$' }).Count) { throw 'Legacy language or optional module binary embedded in EXE.' }
$manifestDir = Join-Path $PSScriptRoot '../Kiritori/ThirdPartyManifests'
$sourceManifests = @(Get-ChildItem -LiteralPath $manifestDir -File -Filter '*.json')
$embeddedManifests = @($resources | Where-Object { $_ -clike 'Kiritori.ThirdPartyManifests.*.json' })
if ($embeddedManifests.Count -ne $sourceManifests.Count) { throw 'Embedded module manifest inventory differs from source.' }
foreach ($source in $sourceManifests) {
    $stream = $assembly.GetManifestResourceStream('Kiritori.ThirdPartyManifests.' + $source.Name)
    if (!$stream) { throw "Missing embedded manifest: $($source.Name)" }
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $hash = ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','') }
        finally { $sha.Dispose() }
    } finally { $stream.Dispose() }
    if ($hash -cne (Get-FileHash -LiteralPath $source.FullName).Hash) { throw "Stale module manifest: $($source.Name)" }
}
& (Join-Path $PSScriptRoot 'Test-EmbeddedJapanese.ps1') -AssemblyPath $path
Write-Output "Verified unsigned x64 bare EXE $Version ($expected), updater marker, embedded EN/JA and exact optional-module manifests."
