#requires -Version 5.1
param(
    [Parameter(Mandatory=$true)][string]$AssetsPath,
    [string]$SourceRoot
)
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 can evaluate parameter defaults before $PSScriptRoot is available.
if ([string]::IsNullOrWhiteSpace($SourceRoot)) { $SourceRoot = Join-Path $PSScriptRoot '..' }
$SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$assets = Get-Content -LiteralPath $AssetsPath -Raw -Encoding UTF8 | ConvertFrom-Json
$target = $assets.targets.'.NETFramework,Version=v4.8'
$package = @($target.PSObject.Properties | Where-Object Name -like 'System.Buffers/*')
if ($package.Count -ne 1) { throw 'Fixture requires the restored System.Buffers package.' }
$key = $package[0].Name
$lib = $assets.libraries.PSObject.Properties[$key].Value
$packageRoot = @($assets.packageFolders.PSObject.Properties | ForEach-Object {
    Join-Path $_.Name $lib.path
} | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1)[0]
$relative = @($package[0].Value.runtime.PSObject.Properties.Name | Where-Object { $_ -like '*/System.Buffers.dll' })[0]
$dependency = Join-Path $packageRoot $relative
$license = Join-Path $packageRoot 'LICENSE.TXT'
$notice = Join-Path $packageRoot 'THIRD-PARTY-NOTICES.TXT'
$ffmpegManifest = Join-Path $SourceRoot 'Kiritori/ThirdPartyManifests/ffmpeg.json'
$ffmpegLicense = Join-Path $SourceRoot 'Kiritori/ThirdParty/ffmpeg/LICENSE.txt'
$pin = Get-Content -LiteralPath $ffmpegManifest -Raw -Encoding UTF8 | ConvertFrom-Json
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$gate = Join-Path $PSScriptRoot 'Test-LicenseInventory.ps1'
$root = Join-Path ([IO.Path]::GetTempPath()) ('Kiritori-license-fixture-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
function Build-Fixture([string]$name,[switch]$Unregistered,[switch]$MissingNotice,[switch]$WrongLicense,[switch]$Compressed,[switch]$WrongSource,[switch]$WrongPrimary,[switch]$WrongPrimaryNotice) {
    $dir = Join-Path $root $name
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    $source = Join-Path $dir 'Program.cs'
    [IO.File]::WriteAllText($source,'internal static class Program { static void Main() {} }')
    $ff = [ordered]@{ id='ffmpeg'; name='FFmpeg'; license=$pin.license; licenseRes='ThirdParty/ffmpeg/LICENSE.txt'; distribution='optional-managed';
        sourceUrl=$pin.source.url; sourceSha256=$pin.source.sha256; sourceSize=$pin.source.size }
    if ($WrongSource) { $ff.sourceSha256 = '0' * 64 }
    $buffer = [ordered]@{id='system-buffers'; name='System.Buffers'; license='MIT'; licenseRes='ThirdParty/SystemBuffers/LICENSE.txt';
        noticeRes='ThirdParty/SystemBuffers/THIRD-PARTY-NOTICES.TXT';
        packages=@(@{id='System.Buffers';version=$key.Substring($key.IndexOf('/')+1)})}
    if ($WrongPrimary) {
        $buffer.packages[0].licenseRes = $buffer.licenseRes
        $buffer.licenseRes = 'ThirdParty/SystemBuffers/WrongLicense.txt'
    }
    if ($WrongPrimaryNotice) {
        $buffer.packages[0].noticeRes = $buffer.noticeRes
        $buffer.noticeRes = 'ThirdParty/SystemBuffers/WrongNotice.txt'
    }
    $components = if ($Unregistered) { @($ff) } else { @($ff,$buffer) }
    $catalog = Join-Path $dir 'thirdparty.json'
    [IO.File]::WriteAllText($catalog,(@{components=@($components)} | ConvertTo-Json -Depth 8))
    $exe = Join-Path $dir 'Kiritori.exe'
    $payload = $dependency
    $resource = 'costura.system.buffers.dll'
    if ($Compressed) {
        $payload = Join-Path $dir 'compressed.bin'
        $output = [IO.File]::Create($payload)
        try {
            $deflate = [IO.Compression.DeflateStream]::new($output,[IO.Compression.CompressionMode]::Compress,$true)
            $input = [IO.File]::OpenRead($dependency)
            try { $input.CopyTo($deflate) } finally { $input.Dispose(); $deflate.Dispose() }
        } finally { $output.Dispose() }
        $resource += '.compressed'
    }
    $args = @('/nologo','/target:exe',"/out:$exe",$source,
        "/resource:$catalog,Kiritori.ThirdParty.thirdparty.json",
        "/resource:$ffmpegManifest,Kiritori.ThirdPartyManifests.ffmpeg.json",
        "/resource:$ffmpegLicense,Kiritori.ThirdParty.ffmpeg.LICENSE.txt",
        "/resource:$payload,$resource")
    if (!$Unregistered) {
        $licenseFile = if ($WrongLicense) { $source } else { $license }
        $args += "/resource:$licenseFile,Kiritori.ThirdParty.SystemBuffers.LICENSE.txt"
        if (!$MissingNotice) { $args += "/resource:$notice,Kiritori.ThirdParty.SystemBuffers.THIRD-PARTY-NOTICES.TXT" }
        if ($WrongPrimary) { $args += "/resource:$source,Kiritori.ThirdParty.SystemBuffers.WrongLicense.txt" }
        if ($WrongPrimaryNotice) { $args += "/resource:$source,Kiritori.ThirdParty.SystemBuffers.WrongNotice.txt" }
    }
    & $compiler @args
    if ($LASTEXITCODE -ne 0) { throw "Could not compile license fixture: $name" }
    return $exe
}
function Expect([string]$exe,[string]$failure,[string]$packagePath='') {
    $args = @('-AssemblyPath',$exe,'-AssetsPath',$AssetsPath)
    if ($packagePath) { $args += @('-StorePackage',$packagePath) }
    # Native child exit and error text; no reliance on a caught script exception.
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $lines = @(& (Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe') -NoProfile -File $gate @args 2>&1)
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previous }
    $text = ($lines | Out-String)
    if (!$failure) {
        if ($code -ne 0 -or $text -notmatch 'License inventory: 1 shipped') { throw "Positive fixture failed: $text" }
    } elseif ($code -eq 0 -or $text -notmatch $failure) { throw "Wrong negative fixture outcome: $text" }
    Write-Output "PASS $(Split-Path -Leaf (Split-Path -Parent $exe))"
}
function Add-ZipEntry([string]$zipPath,[string]$name,[string]$source) {
    $zip = [IO.Compression.ZipFile]::Open($zipPath,[IO.Compression.ZipArchiveMode]::Create)
    try { $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$source,$name) } finally { $zip.Dispose() }
}
try {
    Expect (Build-Fixture 'good') ''
    Expect (Build-Fixture 'compressed' -Compressed) ''
    Expect (Build-Fixture 'unregistered' -Unregistered) 'Shipped dependency not registered'
    Expect (Build-Fixture 'missing-notice' -MissingNotice) 'resource absent'
    Expect (Build-Fixture 'wrong-license' -WrongLicense) 'Embedded license differs'
    Expect (Build-Fixture 'wrong-source' -WrongSource) 'Optional managed FFmpeg attribution/source pin'
    Expect (Build-Fixture 'wrong-primary' -WrongPrimary) 'Primary license resource does not belong'
    Expect (Build-Fixture 'wrong-primary-notice' -WrongPrimaryNotice) 'Primary notice resource does not belong'
    $inner = Join-Path $root 'inner.msix'
    $outer = Join-Path $root 'outer.msixupload'
    Add-ZipEntry $inner 'Kiritori/UnknownDependency.dll' $dependency
    Add-ZipEntry $outer 'inner.msix' $inner
    Expect (Build-Fixture 'nested-unregistered') 'Unmapped shipped executable asset' $outer
    Write-Output 'License inventory fixture tests: 9 passed.'
} finally {
    $resolved = (Resolve-Path -LiteralPath $root).Path
    $temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\','/')
    if ((Split-Path -Parent $resolved) -eq $temp -and (Split-Path -Leaf $resolved) -ceq (Split-Path -Leaf $root)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}


