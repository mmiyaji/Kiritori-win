param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [string]$ManifestPath,
    [string]$CatalogPath,
    [string]$ArchivePath,
    [string]$SourceArchivePath,
    [string]$VerifierArchivePath,
    [string]$LegacyArchivePath,
    # Local test of an unpublished candidate only. CI must use actual release URLs.
    [switch]$OfflineCandidate,
    [switch]$AllowLegacyValidation
)
$ErrorActionPreference = 'Stop'
if (!$ManifestPath) { $ManifestPath = Join-Path $PSScriptRoot '../Kiritori/ThirdPartyManifests/ffmpeg.json' }
if (!$CatalogPath) { $CatalogPath = Join-Path $PSScriptRoot '../Kiritori/ThirdParty/thirdparty.json' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Assert-True([bool]$Condition,[string]$Message) { if (!$Condition) { throw $Message } }
function Run-VerifiedProcess([string]$Executable,[string]$Arguments) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $Executable
    $start.Arguments = $Arguments
    $start.WorkingDirectory = Split-Path -Parent $Executable
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $out = $proc.StandardOutput.ReadToEndAsync()
        $err = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(30000)) { try { $proc.Kill() } catch {}; throw "FFmpeg timed out: $Arguments" }
        if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($out,$err),5000)) { throw 'FFmpeg output did not drain.' }
        $result = $out.Result + [Environment]::NewLine + $err.Result
        if ($proc.ExitCode -ne 0) { throw "FFmpeg exit $($proc.ExitCode): $Arguments $result" }
        return $result
    } finally { $proc.Dispose() }
}
function Get-PinnedArchive($pin,[string]$provided,[string]$destination) {
    Assert-True ($null -ne $pin -and [long]$pin.size -gt 0 -and [long]$pin.size -le 268435456 -and $pin.sha256 -match '^[0-9a-fA-F]{64}$') 'Missing bounded archive identity.'
    $uri = [uri]$pin.url
    Assert-True ($uri.Scheme -eq 'https' -and $uri.Host -eq 'github.com' -and $uri.AbsolutePath -cmatch '^/mmiyaji/Kiritori-win/releases/download/[^/]+/[^/]+$' -and !$uri.Query -and !$uri.Fragment) 'Unexpected release origin.'
    if ([string]::IsNullOrWhiteSpace($provided)) {
        if ($OfflineCandidate) { throw 'Offline candidate requires every local pinned artifact.' }
        $provided = $destination
        & curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --max-time 180 --max-filesize ([string]$pin.size) --output $provided $pin.url
        if ($LASTEXITCODE -ne 0) { throw 'Pinned release archive download failed.' }
    }
    $provided = (Resolve-Path -LiteralPath $provided).Path
    Assert-True ((Get-Item -LiteralPath $provided).Length -eq [long]$pin.size) 'Pinned archive size mismatch.'
    Assert-True ((Get-FileHash -LiteralPath $provided -Algorithm SHA256).Hash -ieq $pin.sha256) 'Pinned archive SHA-256 mismatch.'
    return $provided
}
function Extract-PinnedZip([string]$archive,$files,$sizes,[string]$directory) {
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        Assert-True ($zip.Entries.Count -eq 2) 'Unexpected package entry count.'
        foreach ($name in @('ffmpeg.exe','LICENSE.txt')) {
            $entries = @($zip.Entries | Where-Object FullName -ceq $name)
            Assert-True ($entries.Count -eq 1) "Missing or duplicated payload: $name"
            $item = $entries[0]
            $size = $sizes.PSObject.Properties[$name].Value
            $sha = $files.PSObject.Properties[$name].Value
            Assert-True ([long]$size -gt 0 -and $item.Length -eq [long]$size -and $sha -match '^[0-9a-fA-F]{64}$') "Invalid payload metadata: $name"
            $dest = Join-Path $directory $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($item,$dest,$false)
            Assert-True ((Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash -ieq $sha) "Payload SHA mismatch: $name"
        }
    } finally { $zip.Dispose() }
    return (Join-Path $directory 'ffmpeg.exe')
}
function Assert-X64Pe([string]$exe,[bool]$requireHardening) {
    $stream = [IO.File]::OpenRead($exe)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        Assert-True ($reader.ReadUInt16() -eq 0x5a4d) 'Missing DOS executable header.'
        $stream.Position = 0x3c
        $offset = $reader.ReadInt32()
        Assert-True ($offset -ge 64 -and $offset -le $stream.Length - 96) 'Bad PE offset.'
        $stream.Position = $offset
        Assert-True ($reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664) 'FFmpeg architecture mismatch.'
        $stream.Position = $offset + 24
        Assert-True ($reader.ReadUInt16() -eq 0x20b) 'FFmpeg is not PE32+.'
        if ($requireHardening) {
            $stream.Position = $offset + 24 + 70
            $flags = $reader.ReadUInt16()
            Assert-True (($flags -band 0x160) -eq 0x160) 'ASLR, high-entropy VA or DEP flag missing.'
        }
    } finally { $stream.Dispose() }
}
function Assert-ExactNames([string]$output,[string]$pattern,[string[]]$expected) {
    $names = @([regex]::Matches($output,$pattern) | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    Assert-True ((@($names) -join ',') -ceq ((@($expected) | Sort-Object -Unique) -join ',')) "Unexpected component set: $($names -join ',')"
}
function Assert-Protocols([string]$output,[string[]]$expected) {
    $sections = @{ Input = @(); Output = @() }; $section = $null
    foreach ($line in ($output -split '[\r\n]+')) {
        $value = $line.Trim()
        if ($value -eq 'Input:') { $section = 'Input'; continue }
        if ($value -eq 'Output:') { $section = 'Output'; continue }
        if ($section -and $value -cmatch '^[\w.-]+$') { $sections[$section] += $value }
    }
    foreach ($section in @('Input','Output')) {
        Assert-True ((($sections[$section] | Sort-Object -Unique) -join ',') -ceq (($expected | Sort-Object -Unique) -join ',')) "Unexpected $section protocols: $($sections[$section] -join ',')"
    }
}
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $AssemblyPath).Path))
$resource = $assembly.GetManifestResourceStream('Kiritori.ThirdPartyManifests.ffmpeg.json')
Assert-True ($null -ne $resource) 'Built executable does not contain its authoritative FFmpeg manifest.'
try {
    $reader = [IO.StreamReader]::new($resource)
    try { $embedded = $reader.ReadToEnd() } finally { $reader.Dispose() }
} finally { $resource.Dispose() }
$source = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $ManifestPath).Path)
Assert-True ($embedded -ceq $source) 'The embedded FFmpeg manifest does not match this source build.'
$manifest = $embedded | ConvertFrom-Json
Assert-True ($manifest.id -ceq 'ffmpeg' -and $manifest.kind -ceq 'tool' -and !$manifest.retired) 'Invalid active FFmpeg manifest.'
Assert-True ($manifest.version -match '^\d+\.\d+\.\d+$' -and [int]$manifest.packageRevision -gt 0 -and ![string]::IsNullOrWhiteSpace($manifest.upstreamBuild)) 'Missing distinct module/build/package versions.'
$secure = $manifest.requires.networkDisabled -eq $true
Assert-True ($secure -or $AllowLegacyValidation) 'Release is blocked: activate the recorder-only FFmpeg with a published corresponding-source archive first.'
$catalog = Get-Content -LiteralPath $CatalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
$component = @($catalog.components | Where-Object id -ceq 'ffmpeg')
Assert-True ($component.Count -eq 1 -and $component[0].license -ceq $manifest.license) 'FFmpeg license catalog differs from manifest.'
$root = Join-Path ([IO.Path]::GetTempPath()) ("Kiritori-module-proof-"+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $ArchivePath = Get-PinnedArchive $manifest.download $ArchivePath (Join-Path $root 'ffmpeg.zip')
    $exe = Extract-PinnedZip $ArchivePath $manifest.install.fileSha256 $manifest.install.fileSizes (Join-Path $root 'production')
    $verifier = $exe
    if ($secure) {
        Assert-True ($manifest.source -and $manifest.verification) 'Secure module lacks corresponding source or verifier.'
        $SourceArchivePath = Get-PinnedArchive $manifest.source $SourceArchivePath (Join-Path $root 'source.tar.xz')
        $sourceEntries = @(& tar.exe -tf $SourceArchivePath)
        if ($LASTEXITCODE) { throw 'Corresponding source archive is unreadable.' }
        $sourceLock = (& tar.exe -xOf $SourceArchivePath './sources.lock.json' | Out-String) | ConvertFrom-Json
        Assert-True ($LASTEXITCODE -eq 0 -and $sourceLock.moduleVersion -ceq $manifest.version -and $sourceLock.upstreamBuild -ceq $manifest.upstreamBuild -and [int]$sourceLock.packageRevision -eq [int]$manifest.packageRevision -and $sourceLock.ffmpeg.release -match '^\d+(\.\d+)+$' -and $sourceLock.x264.archive -match '^x264-[0-9a-f]{40}\.tar\.xz$') 'Source lock does not match module identity.'
        foreach ($entry in @("sources/ffmpeg-$($sourceLock.ffmpeg.release).tar.xz","sources/ffmpeg-$($sourceLock.ffmpeg.release).tar.xz.asc",'sources/ffmpeg-devel.asc',("sources/"+$sourceLock.x264.archive),'build-minimal.sh','verify-sources.sh','prepare-toolchain.sh','sources.lock.json','toolchain-debs.sha256','binary-build-receipt.json')) {
            Assert-True (@($sourceEntries | Where-Object { ($_ -replace '^\./','') -ceq $entry }).Count -eq 1) "Corresponding source is missing $entry"
        }
        $VerifierArchivePath = Get-PinnedArchive $manifest.verification.download $VerifierArchivePath (Join-Path $root 'verifier.zip')
        $verifier = Extract-PinnedZip $VerifierArchivePath $manifest.verification.fileSha256 $manifest.verification.fileSizes (Join-Path $root 'verifier')
        Assert-X64Pe $verifier $true
        $verification = Run-VerifiedProcess $verifier '-hide_banner -version'
        Assert-True ($verification -match ('(?m)^ffmpeg version '+[regex]::Escape($manifest.upstreamBuild)+'(?:\s|$)') -and $verification -match '--disable-network\b') 'Diagnostic verifier build mismatch.'
    }
    Assert-X64Pe $exe $secure
    $version = Run-VerifiedProcess $exe '-hide_banner -version'
    Assert-True ($version -match ('(?m)^ffmpeg version '+[regex]::Escape($manifest.upstreamBuild)+'(?:\s|$)')) 'Actual FFmpeg build token differs from manifest.'
    $conf = Run-VerifiedProcess $exe '-hide_banner -buildconf'
    $license = Run-VerifiedProcess $exe '-hide_banner -L'
    Assert-True ($manifest.license -ceq 'GPL-3.0-or-later' -and $conf -match '--enable-gpl\b' -and $conf -match '--enable-version3\b' -and $conf -notmatch '--enable-nonfree\b' -and $license -match 'General Public License' -and $license -match 'version 3' -and $license -match 'any later version') 'Observed build license is inconsistent.'
    $encoders = Run-VerifiedProcess $exe '-hide_banner -encoders'
    foreach ($encoder in $manifest.requires.encoders) {
        Assert-True ($encoders -match ('(?m)^\s*V\S{5}\s+'+[regex]::Escape($encoder)+'\s')) "Required encoder missing: $encoder"
    }
    if ($secure) {
        Assert-True ($conf -match '--disable-network\b' -and $conf -match '--disable-avdevice\b' -and $conf -match '--disable-autodetect\b') 'Production binary is not recorder-only.'
        $protocols = Run-VerifiedProcess $exe '-hide_banner -protocols'
        $decoders = Run-VerifiedProcess $exe '-hide_banner -decoders'
        $demuxers = Run-VerifiedProcess $exe '-hide_banner -demuxers'
        Assert-Protocols $protocols @('file','pipe')
        Assert-ExactNames $encoders '(?m)^\s*V\S{5}\s+([A-Za-z0-9_]+)\s' @('libx264','gif')
        Assert-ExactNames $decoders '(?m)^\s*V\S{5}\s+([A-Za-z0-9_]+)\s' @('rawvideo')
        Assert-ExactNames $demuxers '(?m)^\s*D\s+([A-Za-z0-9_]+)\s' @('rawvideo')
        Write-Output "Verified production-only protocols: file and pipe; rawvideo is the sole decoder/demuxer."
        Write-Output $version
        Write-Output $conf
        Write-Output $protocols
    }
    $raw = Join-Path $root 'synthetic.bgra'
    $pixels = New-Object byte[] (32*32*4*5)
    for ($i=0; $i -lt $pixels.Length; $i+=4) { $pixels[$i+2]=255; $pixels[$i+3]=255 }
    [IO.File]::WriteAllBytes($raw,$pixels)
    $video = Join-Path $root 'module-proof.mp4'
    Run-VerifiedProcess $exe ('-hide_banner -loglevel error -nostdin -xerror -protocol_whitelist file,pipe -f rawvideo -pix_fmt bgra -s 32x32 -r 10 -i "'+$raw+'" -an -fps_mode cfr -c:v libx264 -pix_fmt yuv420p -movflags +faststart -y "'+$video+'"') | Out-Null
    Assert-True ((Get-Item -LiteralPath $video).Length -gt 0) 'No MPEG-4 output.'
    $decoded = Run-VerifiedProcess $verifier ('-hide_banner -xerror -i "'+$video+'" -f null -')
    Assert-True ($decoded -match 'Video: h264') 'Encoded result was not H.264.'
    $legacyDir = $null
    if ($LegacyArchivePath) {
        $legacy = @(Get-ChildItem -Path (Split-Path -Parent $ManifestPath) -Filter '*.json' | ForEach-Object { Get-Content $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json } | Where-Object retired -eq $true)
        Assert-True ($legacy.Count -eq 1) 'Retired manifest fixture missing.'
        $legacyZip = Get-PinnedArchive $legacy[0].download $LegacyArchivePath (Join-Path $root 'legacy.zip')
        $legacyDir = Split-Path -Parent (Extract-PinnedZip $legacyZip $legacy[0].install.fileSha256 $legacy[0].install.fileSizes (Join-Path $root 'legacy'))
    }
    $probeRoot = Join-Path $root ("module-probe-"+[guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($probeRoot) | Out-Null
    $app = Join-Path $probeRoot 'Kiritori.exe'
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $AssemblyPath).Path -Destination $app
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $csc = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe') | Select-Object -First 1
    if (!$csc -or !(Test-Path -LiteralPath $csc -PathType Leaf)) { throw 'Roslyn csc not found.' }
    $probe = Join-Path $probeRoot 'FfmpegModuleProbe.exe'
    & $csc /nologo /langversion:7.3 /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$probe" (Join-Path $PSScriptRoot 'FfmpegModuleProbe.cs')
    if ($LASTEXITCODE -ne 0) { throw 'FFmpeg transaction probe compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../Kiritori/App.config') -Destination "$probe.config"
    $mode = if ($OfflineCandidate) {'offline'} else {'https'}
    $probeArgs = @($app,$ArchivePath,$exe,$verifier,$mode)
    if ($legacyDir) { $probeArgs += $legacyDir }
    & $probe @probeArgs
    if ($LASTEXITCODE -ne 0) { throw 'FFmpeg transaction probe failed.' }
    & powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Test-FfmpegRecording.ps1') -AssemblyPath (Resolve-Path -LiteralPath $AssemblyPath).Path -FfmpegPath $exe -VerifierPath $verifier -OutputDirectory (Join-Path $root 'recording')
    if ($LASTEXITCODE -ne 0) { throw 'Actual recorder verification failed.' }
    Write-Output "Verified FFmpeg $($manifest.upstreamBuild), package revision $($manifest.packageRevision), $($manifest.license), actual managed recording and hashes, mode=$mode."
} finally {
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    $resolved = [IO.Path]::GetFullPath($root)
    if ($resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolved) -match '^Kiritori-module-proof-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

