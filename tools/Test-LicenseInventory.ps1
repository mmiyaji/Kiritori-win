#requires -Version 5.1
param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [Parameter(Mandatory=$true)][string]$AssetsPath,
    [string]$StorePackage,
    # Optional actual portable distribution directory, not the compiler output.
    [string]$LooseDirectory
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$exe = (Resolve-Path -LiteralPath $AssemblyPath).Path
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
if ($assembly.GetName().Name -cne 'Kiritori') { throw 'Expected Kiritori application.' }
$exeHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$sha = [Security.Cryptography.SHA256]::Create()
$resources = @($assembly.GetManifestResourceNames())
$errors = New-Object 'System.Collections.Generic.List[string]'
$registry = @{}
$svgAssets = @{}
$assetIndex = @{}
$packageInfo = @{}
$assetHashes = @{}
$originalHashes = @{}
$verified = @{}
$payloads = New-Object 'System.Collections.Generic.List[string]'

function Hash-Stream($stream) {
    ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','')
}
function Get-ResourceName([string]$path) {
    if ($path -notmatch '\AThirdParty[/\\][^:]+\z' -or $path -match '(?:^|[/\\])\.\.(?:[/\\]|$)') {
        throw "Invalid license resource path: $path"
    }
    $name = 'Kiritori.' + $path.Replace('\','.').Replace('/','.')
    $matches = @($resources | Where-Object { $_ -ieq $name })
    if ($matches.Count -ne 1) { throw "License/notice resource absent or ambiguous: $path" }
    $matches[0]
}
function Get-ResourceHash([string]$path) {
    $stream = $assembly.GetManifestResourceStream((Get-ResourceName $path))
    if (!$stream) { throw "License/notice resource absent: $path" }
    try {
        if ($stream.Length -lt 1 -or $stream.Length -gt 4194304) { throw "Invalid license/notice size: $path" }
        Hash-Stream $stream
    } finally { $stream.Dispose() }
}
function Get-EmbeddedJson([string]$name) {
    $matches = @($resources | Where-Object { $_ -ceq $name })
    if ($matches.Count -ne 1) { throw "Missing embedded manifest: $name" }
    $stream = $assembly.GetManifestResourceStream($name)
    if (!$stream) { throw "Missing embedded manifest: $name" }
    try {
        if ($stream.Length -lt 1 -or $stream.Length -gt 4194304) { throw "Invalid manifest size: $name" }
        $reader = [IO.StreamReader]::new($stream)
        try { $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}
function Get-ResourcePath($component,$package,[string]$role) {
    $name = $role + 'Res'
    if ($package.$name) { return [string]$package.$name }
    return [string]$component.$name
}
function Test-PinnedText([string]$label,[string]$hash,[string]$expected,[string]$origin) {
    $uri = $null
    if ($expected -notmatch '\A[0-9a-fA-F]{64}\z' -or $hash -ine $expected -or
        ![Uri]::TryCreate($origin,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -ne 'https') {
        throw "No exact pinned upstream $label source and SHA-256."
    }
}
function Get-FileHashCached([string]$path) {
    if (!$assetHashes.ContainsKey($path)) { $assetHashes[$path] = (Get-FileHash -LiteralPath $path).Hash }
    $assetHashes[$path]
}
function Get-PackageOriginalHash([string]$root,[string]$path) {
    $prefix = [IO.Path]::GetFullPath($root).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $full = [IO.Path]::GetFullPath($path)
    if (!$full.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw "Package original path escaped: $path" }
    $relative = $full.Substring($prefix.Length).Replace('\','/')
    if (!$originalHashes.ContainsKey($full)) {
        $archives = @(Get-ChildItem -LiteralPath $root -File -Filter '*.nupkg')
        if ($archives.Count -ne 1) { throw "Missing or ambiguous cached original NuGet archive: $root" }
        $zip = [IO.Compression.ZipFile]::OpenRead($archives[0].FullName)
        try {
            $entries = @($zip.Entries | Where-Object { $_.FullName.Replace('\','/') -ieq $relative })
            if ($entries.Count -ne 1) { throw "Missing or ambiguous original package entry: $relative" }
            $stream = $entries[0].Open()
            try { $originalHashes[$full] = Hash-Stream $stream } finally { $stream.Dispose() }
        } finally { $zip.Dispose() }
        if ($originalHashes[$full] -cne (Get-FileHashCached $full)) {
            throw "Restored NuGet file differs from cached original archive: $relative"
        }
    }
    $originalHashes[$full]
}
function Get-Nuspec([string]$root) {
    $specs = @(Get-ChildItem -LiteralPath $root -File -Filter '*.nuspec')
    if ($specs.Count -ne 1) { throw "Missing or ambiguous NuGet metadata in $root" }
    $null = Get-PackageOriginalHash $root $specs[0].FullName
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($specs[0].FullName,$settings)
    try {
        $doc = [Xml.XmlDocument]::new()
        $doc.XmlResolver = $null
        $doc.Load($reader)
        return ,$doc
    } finally { $reader.Dispose() }
}
function Test-PackageLicense([string]$key) {
    if ($verified.ContainsKey($key)) { return }
    if (!$registry.ContainsKey($key)) { throw "Shipped dependency not registered: $key" }
    $entry = $registry[$key]
    $component = $entry.Component
    $package = $entry.Package
    $root = $packageInfo[$key]
    $doc = Get-Nuspec $root
    $meta = $doc.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']")
    if (!$meta) { throw "Missing NuGet metadata: $key" }
    $id = $meta.SelectSingleNode("*[local-name()='id']").InnerText
    $version = $meta.SelectSingleNode("*[local-name()='version']").InnerText
    if ("$id/$version" -ine $key) { throw "Restored package identity mismatch: $key" }
    $license = $meta.SelectSingleNode("*[local-name()='license']")
    if ($license -and $license.GetAttribute('type') -eq 'expression' -and $license.InnerText -cne [string]$component.license) {
        throw "License expression differs from NuGet: $key"
    }
    $licenseHash = Get-ResourceHash (Get-ResourcePath $component $package 'license')
    $licenses = @(Get-ChildItem -LiteralPath $root -File | Where-Object Name -match '(?i)\Alicen[sc]e(?:\.(?:txt|md|html|rst))?\z')
    if ($license -and $license.GetAttribute('type') -eq 'file') {
        $licensePath = [IO.Path]::GetFullPath((Join-Path $root $license.InnerText))
        $prefix = $root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
        if (!$licensePath.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw "NuGet license path escapes package: $key" }
        if (!(Test-Path -LiteralPath $licensePath -PathType Leaf)) { throw "Declared NuGet license file missing: $key" }
        $licenses += Get-Item -LiteralPath $licensePath
    }
    if ($licenses.Count) {
        foreach ($original in $licenses) {
            if ((Get-PackageOriginalHash $root $original.FullName) -cne $licenseHash) {
                throw "Embedded license differs from original NuGet file: $key/$($original.Name)"
            }
        }
    } else {
        Test-PinnedText "$key license" $licenseHash $package.licenseSha256 $package.licenseOrigin
    }
    $noticePath = Get-ResourcePath $component $package 'notice'
    $notices = @(Get-ChildItem -LiteralPath $root -File | Where-Object Name -match '(?i)\A(?:third[-_ ]?party[-_ ]?notices?|notices?)(?:\.(?:txt|md|html|rst))?\z')
    if ($notices.Count) {
        if (!$noticePath) { throw "Required NuGet notice is not registered: $key" }
        $noticeHash = Get-ResourceHash $noticePath
        foreach ($original in $notices) {
            if ((Get-PackageOriginalHash $root $original.FullName) -cne $noticeHash) {
                throw "Embedded notice differs from original NuGet file: $key/$($original.Name)"
            }
        }
    } elseif ($noticePath) {
        Test-PinnedText "$key notice" (Get-ResourceHash $noticePath) $package.noticeSha256 $package.noticeOrigin
    }
    $verified[$key] = $true
}
function Test-Dependency([string]$name,[string]$hash,[string]$location) {
    if (!$assetIndex.ContainsKey($name)) { throw "Unmapped shipped executable asset: $location ($name)" }
    $candidates = @($assetIndex[$name] | Where-Object { (Get-FileHashCached $_.Path) -ceq $hash })
    $keys = @($candidates | ForEach-Object { $_.Key } | Sort-Object -Unique)
    if ($keys.Count -ne 1) { throw "Shipped bytes do not identify one restored NuGet package: $location ($name)" }
    foreach ($candidate in $candidates) {
        if ((Get-PackageOriginalHash $packageInfo[$candidate.Key] $candidate.Path) -cne $hash) {
            throw "Distributed dependency differs from original NuGet archive: $location"
        }
    }
    Test-PackageLicense $keys[0]
    $payloads.Add("$location => $($keys[0])")
}
function Check-Dependency([string]$name,[string]$hash,[string]$location) {
    try { Test-Dependency $name $hash $location } catch { $errors.Add($_.Exception.Message) }
}
function Test-Archive($archive,[string]$location,[int]$depth) {
    if ($depth -gt 4) { throw "License inventory package nesting too deep: $location" }
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName.Replace('\','/')
        if ($name -match '(?i)\.(?:msix|appx|msixbundle|appxbundle|msixupload|appxupload)$') {
            if ($entry.Length -gt 268435456) { throw "Oversized nested package: $location/$name" }
            $memory = [IO.MemoryStream]::new()
            try {
                $input = $entry.Open()
                try { $input.CopyTo($memory) } finally { $input.Dispose() }
                $memory.Position = 0
                $nested = [IO.Compression.ZipArchive]::new($memory,[IO.Compression.ZipArchiveMode]::Read,$true)
                try { Test-Archive $nested "$location/$name" ($depth+1) } finally { $nested.Dispose() }
            } finally { $memory.Dispose() }
        } elseif ($name -match '(?i)\.(?:dll|winmd|exe)$') {
            $base = [IO.Path]::GetFileName($name)
            $stream = $entry.Open()
            try { $hash = Hash-Stream $stream } finally { $stream.Dispose() }
            if ($base -ieq 'Kiritori.exe') {
                if ($hash -cne $exeHash) { throw "Package app differs from verified EXE: $location/$name" }
            } elseif ($name -ieq 'Kiritori/ja/Kiritori.resources.dll') {
                # Own generated satellite, already verified by Test-MsixModules.
            } elseif ($base -ieq 'ffmpeg.exe') {
                $errors.Add("Optional ffmpeg.exe must not ship in application: $location/$name")
            } else { Check-Dependency $base $hash "$location/$name" }
        }
    }
}

try {
    $catalog = Get-EmbeddedJson 'Kiritori.ThirdParty.thirdparty.json'
    $ids = @{}
    foreach ($c in $catalog.components) {
        if (!$c.id -or $ids.ContainsKey([string]$c.id)) { throw 'Missing or duplicate license catalog component id.' }
        $ids[[string]$c.id] = $c
        # Every offered document must have its referenced original text.
        try {
            if ($c.licenseRes) { $null = Get-ResourceHash $c.licenseRes }
            elseif (!@($c.packages | Where-Object licenseRes).Count) { throw "Missing license resource: $($c.id)" }
            if ($c.noticeRes) { $null = Get-ResourceHash $c.noticeRes }
        } catch { $errors.Add($_.Exception.Message) }
        $packages = @($c.packages | Where-Object { $_ })
        if ($packages.Count) {
            # The component's primary visible/exported document must actually
            # belong to one of its package mappings. Per-package overrides are
            # allowed, but must never make the primary UI text unrelated.
            if (!$c.licenseRes -or !@($packages | Where-Object { (Get-ResourcePath $c $_ 'license') -ieq $c.licenseRes }).Count) {
                $errors.Add("Primary license resource does not belong to a registered package: $($c.id)")
            }
            if ($c.noticeRes -and !@($packages | Where-Object { (Get-ResourcePath $c $_ 'notice') -ieq $c.noticeRes }).Count) {
                $errors.Add("Primary notice resource does not belong to a registered package: $($c.id)")
            }
        } elseif ($c.id -cne 'ffmpeg') {
            # Non-NuGet assets have their own version-specific source and digest.
            try {
                Test-PinnedText "$($c.id) license" (Get-ResourceHash $c.licenseRes) $c.licenseSha256 $c.licenseOrigin
                if ($c.noticeRes) {
                    Test-PinnedText "$($c.id) notice" (Get-ResourceHash $c.noticeRes) $c.noticeSha256 $c.noticeOrigin
                }
            } catch { $errors.Add($_.Exception.Message) }
        }
        foreach ($asset in $c.assets) {
            if ($asset.path -cnotmatch '\Aresources/([a-zA-Z0-9_-]+)\.svg\z') {
                throw "Unsupported licensed non-NuGet asset path: $($asset.path)"
            }
            $key = $Matches[1].Replace('-','_') + '_svg'
            if ($svgAssets.ContainsKey($key)) { throw "Duplicate licensed SVG mapping: $key" }
            $svgAssets[$key] = $asset
        }
        foreach ($package in $packages) {
            if (!$package.id -or !$package.version) { throw "Missing package identity: $($c.id)" }
            $key = "$($package.id)/$($package.version)"
            if ($registry.ContainsKey($key)) { throw "Duplicate catalog package mapping: $key" }
            $registry[$key] = @{ Component=$c; Package=$package }
        }
    }
    # Lucide ResXFileRef SVGs are compiled as strings. Inspect their exact UTF-8
    # contents without deserializing unrelated images or objects.
    $appResource = $assembly.GetManifestResourceStream('Kiritori.Properties.Resources.resources')
    if ($appResource) {
        $reader = [Resources.ResourceReader]::new($appResource)
        try {
            $enumerator = $reader.GetEnumerator()
            $seen = @{}
            while ($enumerator.MoveNext()) {
                $key = [string]$enumerator.Key
                if (!$key.EndsWith('_svg',[StringComparison]::Ordinal)) { continue }
                if (!$svgAssets.ContainsKey($key) -or $seen.ContainsKey($key)) {
                    $errors.Add("Unregistered or duplicate embedded SVG: $key")
                    continue
                }
                $seen[$key] = $true
                $type = ''
                [byte[]]$bytes = $null
                $reader.GetResourceData($key,[ref]$type,[ref]$bytes)
                if ($type -cne 'ResourceTypeCode.String') { throw "Expected embedded SVG string: $key" }
                $memory = [IO.MemoryStream]::new($bytes)
                $binary = [IO.BinaryReader]::new($memory,[Text.UTF8Encoding]::new($false,$true))
                try { $text = $binary.ReadString() } finally { $binary.Dispose() }
                $stream = [IO.MemoryStream]::new([Text.UTF8Encoding]::new($false,$true).GetBytes($text))
                try { $hash = Hash-Stream $stream } finally { $stream.Dispose() }
                try { Test-PinnedText "$key SVG" $hash $svgAssets[$key].sha256 $svgAssets[$key].origin }
                catch { $errors.Add($_.Exception.Message) }
            }
            foreach ($key in $svgAssets.Keys) {
                if (!$seen.ContainsKey($key)) { $errors.Add("Registered SVG was not embedded: $key") }
            }
        } finally { $reader.Dispose() }
    } elseif ($svgAssets.Count) { $errors.Add('Licensed SVG resources are missing.') }
    $ffmpeg = $ids['ffmpeg']
    $manifest = Get-EmbeddedJson 'Kiritori.ThirdPartyManifests.ffmpeg.json'
    if (!$ffmpeg -or $manifest.id -cne 'ffmpeg' -or $manifest.retired -or
        $ffmpeg.distribution -cne 'optional-managed' -or $ffmpeg.license -cne $manifest.license -or
        $ffmpeg.sourceUrl -cne $manifest.source.url -or
        $ffmpeg.sourceSha256 -ine $manifest.source.sha256 -or [long]$ffmpeg.sourceSize -ne [long]$manifest.source.size -or
        $manifest.source.sha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or [long]$manifest.source.size -le 0 -or
        $manifest.source.url -cnotmatch '\Ahttps://github\.com/mmiyaji/Kiritori-win/releases/download/[^/]+/[^/?#]+\z' -or
        $manifest.download.url -cnotmatch '\Ahttps://github\.com/mmiyaji/Kiritori-win/releases/download/[^/]+/[^/?#]+\z' -or
        $manifest.download.sha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or [long]$manifest.download.size -le 0 -or
        $manifest.source.url.Substring(0,$manifest.source.url.LastIndexOf('/')) -cne $manifest.download.url.Substring(0,$manifest.download.url.LastIndexOf('/'))) {
        $errors.Add('Optional managed FFmpeg attribution/source pin does not match authoritative current manifest.')
    } else {
        try {
            if ((Get-ResourceHash $ffmpeg.licenseRes) -ine $manifest.install.fileSha256.'LICENSE.txt') {
                throw 'FFmpeg embedded license differs from current pinned package.'
            }
        } catch { $errors.Add($_.Exception.Message) }
    }

    $assets = Get-Content -LiteralPath $AssetsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    # The exact restored Release x64 runtime assets, never compile-only reference
    # assemblies. The project has generic win and win-x64 RID targets as well.
    $targets = @($assets.targets.PSObject.Properties | Where-Object Name -match '\A\.NETFramework,Version=v4\.8(?:/win(?:-x64)?)?\z')
    if (!$targets.Count) { throw 'Missing net48 runtime target in restored project assets.' }
    foreach ($target in $targets) {
        foreach ($item in $target.Value.PSObject.Properties) {
            if ($item.Value.type -ne 'package') { continue }
            $key = $item.Name
            $library = $assets.libraries.PSObject.Properties[$key].Value
            if (!$library.path) { throw "Missing package location: $key" }
            $root = @($assets.packageFolders.PSObject.Properties | ForEach-Object {
                Join-Path $_.Name $library.path
            } | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1)
            if (!$root.Count) { throw "Restored package missing: $key" }
            $packageInfo[$key] = [IO.Path]::GetFullPath($root[0])
            foreach ($kind in 'runtime','native','runtimeTargets') {
                $group = $item.Value.$kind
                if (!$group) { continue }
                foreach ($relative in $group.PSObject.Properties.Name) {
                    if ($relative -notmatch '(?i)\.(?:dll|winmd|exe)$') { continue }
                    $name = [IO.Path]::GetFileName($relative)
                    $path = [IO.Path]::GetFullPath((Join-Path $root[0] $relative))
                    if (!$path.StartsWith($packageInfo[$key].TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
                        throw "Restored asset escaped package: $key/$relative"
                    }
                    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Restored asset missing: $key/$relative" }
                    if (!$assetIndex.ContainsKey($name)) { $assetIndex[$name] = New-Object 'System.Collections.Generic.List[object]' }
                    $assetIndex[$name].Add(@{ Key=$key; Path=$path })
                }
            }
        }
    }

    $costuraResources = @($resources | Where-Object { $_ -match '(?i)\Acostura\..+?\.(?:dll|winmd|exe)(?:\.compressed)?\z' })
    if ($resources -ccontains 'costura.metadata') {
        $metadataStream = $assembly.GetManifestResourceStream('costura.metadata')
        if ($metadataStream.Length -le 0 -or $metadataStream.Length -gt 4194304) { throw 'Unexpected Costura metadata size.' }
        $reader = [IO.StreamReader]::new($metadataStream)
        try { $lines = $reader.ReadToEnd().Split([char]10) } finally { $reader.Dispose() }
        $declared = @{}
        foreach ($line in $lines) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $resource = $line.Split('|')[0].TrimEnd([char]13)
            if ($costuraResources -cnotcontains $resource -or $declared.ContainsKey($resource)) {
                throw "Unknown or duplicated Costura metadata payload: $resource"
            }
            $declared[$resource] = $true
        }
        if ($declared.Count -ne $costuraResources.Count) { throw 'Costura metadata/resource inventory mismatch.' }
    }
    foreach ($resource in $costuraResources) {
        if ($resource -notmatch '(?i)\Acostura\.(.+?\.(?:dll|winmd|exe))(\.compressed)?\z') { continue }
        $name = $Matches[1]
        $compressed = [bool]$Matches[2]
        $stream = $assembly.GetManifestResourceStream($resource)
        if (!$stream) { throw "Missing embedded dependency: $resource" }
        try {
            if ($compressed) {
                $inflated = [IO.Compression.DeflateStream]::new($stream,[IO.Compression.CompressionMode]::Decompress,$true)
                try { $hash = Hash-Stream $inflated } finally { $inflated.Dispose() }
            } else { $hash = Hash-Stream $stream }
        } finally { $stream.Dispose() }
        Check-Dependency $name $hash $resource
    }
    if ($LooseDirectory) {
        $root = (Resolve-Path -LiteralPath $LooseDirectory).Path
        foreach ($file in Get-ChildItem -LiteralPath $root -File -Recurse | Where-Object Extension -match '(?i)\A\.(?:dll|exe|winmd)\z') {
            if ($file.FullName -ieq $exe) { continue }
            if ($file.Name -ieq 'ffmpeg.exe') { $errors.Add("Optional ffmpeg.exe must not ship: $($file.FullName)"); continue }
            Check-Dependency $file.Name (Get-FileHash -LiteralPath $file.FullName).Hash $file.FullName
        }
    }
    if ($StorePackage) {
        $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $StorePackage).Path)
        try { Test-Archive $zip ([IO.Path]::GetFileName($StorePackage)) 0 } finally { $zip.Dispose() }
    }
    if ($errors.Count) { throw ("License inventory failed ("+$errors.Count+"):`n" + ($errors -join "`n")) }
    if (!$payloads.Count) { throw 'No shipped third-party executable assets found.' }
    $payloads | Sort-Object
    Write-Output "License inventory: $($payloads.Count) shipped executable assets / $($verified.Count) registered exact NuGet versions; optional managed FFmpeg descriptor matches current pin (Full release verification separately checks published archives)."
} finally { $sha.Dispose() }





