param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [Parameter(Mandatory=$true)][string[]]$Packages,
    [string]$ExpectedName,
    [string]$ExpectedPublisher,
    [switch]$RequireUnsigned
)
# Verify the app and resource payload inside the unsigned MSIX/StoreUpload artifact,
# including nested bundles, without installing or registering it.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$exePath = (Resolve-Path -LiteralPath $AssemblyPath).Path
$exeHash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exePath))
$resource = $assembly.GetManifestResourceStream('Kiritori.i18n.ja.Kiritori.resources.dll')
if (!$resource) { throw 'Portable build lacks embedded Japanese satellite.' }
$sha = [Security.Cryptography.SHA256]::Create()
function Get-StreamHash($stream) { ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','') }
function Get-ResourceProof($stream) {
    $buffer = [IO.MemoryStream]::new()
    try {
        $stream.CopyTo($buffer)
        $satellite = [Reflection.Assembly]::Load($buffer.ToArray())
        $identity = $satellite.GetName()
        if ($identity.Name -cne 'Kiritori.resources' -or $identity.CultureName -cne 'ja' -or $identity.Version -ne $assembly.GetName().Version) {
            throw "Japanese satellite identity mismatch: $identity"
        }
        $strings = $satellite.GetManifestResourceStream('Kiritori.Properties.Strings.ja.resources')
        if (!$strings) { throw 'Missing Japanese strings resource.' }
        try { Get-StreamHash $strings } finally { $strings.Dispose() }
    } finally { $buffer.Dispose() }
}
try { $satelliteHash = Get-ResourceProof $resource } finally { $resource.Dispose() }
function Read-PackageManifest($archive,[string]$name) {
    $entries = @($archive.Entries | Where-Object FullName -ieq $name)
    if ($entries.Count -eq 0) { return $null }
    if ($entries.Count -ne 1 -or $entries[0].Length -gt 1048576) { throw "Unexpected package manifest: $name" }
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $stream = $entries[0].Open()
    try {
        $reader = [Xml.XmlReader]::Create($stream,$settings)
        try {
            $doc = [Xml.XmlDocument]::new()
            $doc.XmlResolver = $null
            $doc.Load($reader)
            return ,$doc
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}
$script:verified = 0
function Test-Archive($archive,[string]$identity,[int]$depth) {
    if ($depth -gt 4) { throw "Package nesting too deep: $identity" }
    $before = $script:verified
    $bundlePackages = @{}
    if ($RequireUnsigned) {
        # The release gate requires genuine StoreUpload -> bundle -> package
        # structure, not merely a ZIP containing the correct executable bytes.
        $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
        if (@($names | Group-Object | Where-Object Count -gt 1).Count) { throw "Duplicate archive entry: $identity" }
        if ($identity -match '(?i)\.(?:msixupload|appxupload)$') {
            $bundles = @($names | Where-Object { $_ -match '(?i)\.(?:msixbundle|appxbundle)$' })
            $otherPayload = @($names | Where-Object { $_ -match '(?i)\.(?:msix|appx|exe|msixupload|appxupload)$' })
            if ($depth -ne 0 -or $bundles.Count -ne 1 -or $otherPayload.Count -ne 0) {
                throw "Store upload must contain exactly one bundle and no loose application payload: $identity"
            }
        } elseif ($identity -match '(?i)\.(?:msixbundle|appxbundle)$') {
            $bundle = Read-PackageManifest $archive 'AppxMetadata/AppxBundleManifest.xml'
            if (!$bundle -or $bundle.DocumentElement.LocalName -cne 'Bundle' -or
                $names -notcontains 'AppxBlockMap.xml' -or $names -notcontains '[Content_Types].xml') {
                throw "Invalid application bundle structure: $identity"
            }
            $declared = @($bundle.SelectNodes("/*[local-name()='Bundle']/*[local-name()='Packages']/*[local-name()='Package']"))
            $actual = @($names | Where-Object { $_ -match '(?i)\.(?:msix|appx)$' })
            if (!$declared.Count -or $actual.Count -ne $declared.Count) { throw "Bundle package inventory mismatch: $identity" }
            foreach ($package in $declared) {
                $name = $package.GetAttribute('FileName')
                $type = $package.GetAttribute('Type')
                if (!$name -or ($name.Contains('/') -or $name.Contains('\')) -or $type -cnotin 'application','resource' -or $bundlePackages.ContainsKey($name)) {
                    throw "Invalid or duplicated bundle package mapping: $identity/$name"
                }
                $entry = @($archive.Entries | Where-Object FullName -ceq $name)
                if ($entry.Count -ne 1 -or $actual -cnotcontains $name -or
                    $entry[0].Length -ne [long]$package.GetAttribute('Size') -or
                    [version]$package.GetAttribute('Version') -ne $assembly.GetName().Version) {
                    throw "Bundle package entry differs from manifest: $identity/$name"
                }
                $bundlePackages[$name] = $type
            }
            if (@($bundlePackages.Values | Where-Object { $_ -ceq 'application' }).Count -ne 1) {
                throw "Bundle must declare exactly one application: $identity"
            }
            if (@($names | Where-Object { $_ -match '(?i)\.(?:exe|msixbundle|appxbundle|msixupload|appxupload)$' }).Count) {
                throw "Unexpected loose or nested application payload in bundle: $identity"
            }
        } elseif ($identity -match '(?i)\.(?:msix|appx)$') {
            if ($names -notcontains 'AppxManifest.xml' -or $names -notcontains 'AppxBlockMap.xml' -or
                $names -notcontains '[Content_Types].xml' -or @($names | Where-Object { $_ -match '(?i)\.(?:msix|appx|msixbundle|appxbundle|msixupload|appxupload)$' }).Count) {
                throw "Invalid application package structure: $identity"
            }
        } else { throw "Unknown Store package container: $identity" }
    }
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName.Replace('\','/')
        if ($name -match '(?i)(?:^|/)lang_ja\.json$') { throw "Legacy optional Japanese manifest in $identity/$name" }
        if ($RequireUnsigned -and $name -match '(?i)(?:^|/)ThirdPartyManifests/.+\.json$') { throw "Unexpected loose module manifest in $identity/$name" }
        if ($name -match '(?i)(?:^|/)ffmpeg\.exe$') { throw "Optional FFmpeg unexpectedly bundled in $identity/$name" }
        if ($name -match '(?i)(?:^|/)Kiritori\.exe$') {
            $stream = $entry.Open()
            try { if ((Get-StreamHash $stream) -cne $exeHash) { throw "MSIX payload differs from tested app: $identity/$name" } }
            finally { $stream.Dispose() }
            $script:verified++
            Write-Output "Verified exact Kiritori.exe in $identity/$name"
        } elseif ($name -match '(?i)(?:^|/)Kiritori\.resources\.dll$') {
            $stream = $entry.Open()
            try { if ((Get-ResourceProof $stream) -cne $satelliteHash) { throw "Stale or incompatible satellite in $identity/$name" } }
            finally { $stream.Dispose() }
        } elseif ($name -match '(?i)\.(?:msix|appx|msixbundle|appxbundle|msixupload|appxupload)$') {
            if ($entry.Length -gt 268435456) { throw "Nested package exceeds 256 MiB: $identity/$name" }
            $memory = [IO.MemoryStream]::new()
            try {
                $stream = $entry.Open()
                try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
                $memory.Position = 0
                $nested = [IO.Compression.ZipArchive]::new($memory,[IO.Compression.ZipArchiveMode]::Read,$true)
                $nestedBefore = $script:verified
                try { Test-Archive $nested "$identity/$name" ($depth+1) } finally { $nested.Dispose() }
                if ($RequireUnsigned -and $bundlePackages.ContainsKey($name)) {
                    $expectedPayloads = if ($bundlePackages[$name] -ceq 'application') { 1 } else { 0 }
                    if ($script:verified - $nestedBefore -ne $expectedPayloads) {
                        throw "Bundle manifest application/resource mapping differs from payload: $identity/$name"
                    }
                }
            } finally { $memory.Dispose() }
        }
    }
    $doc = Read-PackageManifest $archive 'AppxManifest.xml'
    if ($script:verified -eq $before) {
        # Only resource/framework dependencies may legitimately contain no app EXE.
        $exempt = $false
        if ($doc) {
            $props = @($doc.SelectNodes("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='ResourcePackage' or local-name()='Framework']"))
            $exempt = @($props | Where-Object InnerText -eq 'true').Count -gt 0
        }
        if (!$exempt) { throw "Application or bundle lacks verified Kiritori.exe: $identity" }
    } else {
        if ($RequireUnsigned -and @($archive.Entries | Where-Object FullName -ieq 'AppxSignature.p7x').Count) {
            throw "Application package or bundle unexpectedly signed: $identity"
        }
        if (!$doc) { $doc = Read-PackageManifest $archive 'AppxMetadata/AppxBundleManifest.xml' }
        if ($doc) {
            if ($doc.DocumentElement.LocalName -eq 'Package') {
                $applications = @($doc.SelectNodes("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']"))
                $entrypoints = @($applications | ForEach-Object { $_.GetAttribute('Executable').Replace('\','/') } | Where-Object { $_ -match '(?i)(?:^|/)Kiritori\.exe$' })
                if ($entrypoints.Count -ne 1 -or $script:verified - $before -ne 1) {
                    throw "Application package requires one Kiritori entrypoint and exact payload: $identity"
                }
                foreach ($entrypoint in $entrypoints) {
                    if (@($archive.Entries | Where-Object { $_.FullName.Replace('\','/') -ieq $entrypoint }).Count -ne 1) {
                        throw "Package launch executable absent or duplicated: $identity/$entrypoint"
                    }
                }
            }
            $packageIdentity = $doc.SelectSingleNode("/*/*[local-name()='Identity']")
            if (!$packageIdentity -or [version]$packageIdentity.GetAttribute('Version') -ne $assembly.GetName().Version) {
                throw "Package identity version differs from executable: $identity"
            }
            if (($ExpectedName -and $packageIdentity.GetAttribute('Name') -cne $ExpectedName) -or
                ($ExpectedPublisher -and $packageIdentity.GetAttribute('Publisher') -cne $ExpectedPublisher)) {
                throw "Unexpected package name or publisher: $identity"
            }
            if ($doc.DocumentElement.LocalName -eq 'Package' -and
                $packageIdentity.GetAttribute('ProcessorArchitecture') -cne 'x64') {
                throw "Application package must be x64: $identity"
            }
            if ($doc.DocumentElement.LocalName -eq 'Bundle') {
                $apps = @($doc.SelectNodes("/*[local-name()='Bundle']/*[local-name()='Packages']/*[local-name()='Package'][@Type='application']"))
                if ($apps.Count -ne 1 -or $apps[0].GetAttribute('Architecture') -cne 'x64') {
                    throw "Bundle must contain exactly one x64 application package: $identity"
                }
            }
        } elseif ($identity -notmatch '(?i)\.(?:appxupload|msixupload)$') {
            throw "Package identity manifest missing: $identity"
        }
    }
}
try {
    foreach ($file in $Packages) {
        $path = (Resolve-Path -LiteralPath $file).Path
        $zip = [IO.Compression.ZipFile]::OpenRead($path)
        $beforeArchive = $script:verified
        try { Test-Archive $zip ([IO.Path]::GetFileName($path)) 0 } finally { $zip.Dispose() }
        if ($RequireUnsigned -and $script:verified - $beforeArchive -ne 1) {
            throw "Expected exactly one verified application payload in $path"
        }
    }
    if ($verified -lt 1) { throw 'No app payload was verified in the MSIX artifacts.' }
    Write-Output "MSIX module proof: $verified exact application payload(s), no stale Japanese satellites or downloadable Japanese manifest."
} finally { $sha.Dispose() }
