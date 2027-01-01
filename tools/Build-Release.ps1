#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory,Position=0)][string]$Version,
    [ValidateSet('Auto','Portable','Store','All')][string]$Target = 'Auto',
    [ValidateSet('Padded','Compact')][string]$CalVerFormat = 'Compact',
    [switch]$AllowLegacyVersion,
    [ValidateSet('Standard','Full')][string]$Verification = 'Standard',
    [string]$OutputDirectory,
    [switch]$KeepWork
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# A WinPS host reached through CMD may inherit a PowerShell 7 module path.
# Use its own built-in modules rather than an incompatible autoload candidate.
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    foreach ($module in 'Microsoft.PowerShell.Management','Microsoft.PowerShell.Utility') {
        Import-Module ([IO.Path]::Combine($PSHOME,'Modules',$module,"$module.psd1")) -ErrorAction Stop
    }
}
. (Join-Path $PSScriptRoot 'ReleaseVersion.ps1')
$v = Resolve-KiritoriReleaseVersion -Version $Version -CalVerFormat $CalVerFormat -AllowLegacyVersion:$AllowLegacyVersion
if ($Target -eq 'Auto') { $Target = if ($v.IsBeta) { 'Portable' } else { 'All' } }
if ($v.IsBeta -and $Target -ne 'Portable') { throw 'Beta builds are portable-only.' }
$portable = $Target -in 'Portable','All'
$store = $Target -in 'Store','All'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$runId = [Guid]::NewGuid().ToString('N')
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo ("dist/{0}/{1}-{2}" -f $v.Version,$Target.ToLowerInvariant(),$runId.Substring(0,12)) }
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Output already exists; use a new directory: $output" }

function Invoke-Checked([string]$File, [string[]]$Arguments) {
    $isWinPS = [IO.Path]::GetFileName($File) -ieq 'powershell.exe'
    $oldModules = $env:PSModulePath
    try {
        if ($isWinPS) {
            # .NET Framework probes run in Windows PowerShell with Windows
            # PowerShell modules, regardless of the orchestrating shell.
            $env:PSModulePath = (Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/Modules') + ';' +
                (Join-Path $env:ProgramFiles 'WindowsPowerShell/Modules')
        }
        & $File @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$File failed (exit $LASTEXITCODE)." }
    } finally {
        if ($isWinPS) { $env:PSModulePath = $oldModules }
    }
}
function Find-MSBuild {
    $command = Get-Command msbuild.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio 2022 with MSBuild and .NET desktop development.' }
    $found = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe')
    if ($LASTEXITCODE -ne 0) { throw 'vswhere failed.' }
    $path = $found | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (!$path) { throw 'MSBuild not found in Visual Studio.' }
    return $path
}
function Get-SourceFiles {
    $git = (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $git
    $psi.WorkingDirectory = $repo
    $psi.Arguments = 'ls-files --cached --others --exclude-standard -z'
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $process = [Diagnostics.Process]::Start($psi)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Source inventory failed: $($stderr.Result)" }
        $paths = $stdout.Result.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
        if (!$paths.Count) { throw 'Build from the Kiritori Git checkout.' }
        # .NET Framework and modern .NET use different culture collation
        # rules. Sort ordinally so identical source bytes yield the same digest.
        $unique = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($path in $paths) {
            if (![string]::IsNullOrEmpty($path)) { [void]$unique.Add($path) }
        }
        [string[]]$ordered = @($unique)
        [Array]::Sort($ordered, [StringComparer]::Ordinal)
        return $ordered
    } finally { $process.Dispose() }
}
function Assert-NoReparseChain([string]$Path) {
    $cursor = [IO.Path]::GetFullPath($Path)
    while ($cursor) {
        $item = Get-Item -LiteralPath $cursor -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse point not supported for build paths: $cursor"
        }
        $parent = Split-Path -Parent $cursor
        if (!$parent -or $parent -eq $cursor) { break }
        $cursor = $parent
    }
}
function Assert-OrdinaryPath([string]$Path, [string]$Root) {
    $full = [IO.Path]::GetFullPath($Path)
    $prefix = $Root.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    if (!$full.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw "Source path escaped the checkout: $Path" }
    $cursor = $full
    while ($cursor.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {
        $item = Get-Item -LiteralPath $cursor -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse point not supported in source snapshot: $cursor" }
        $cursor = Split-Path -Parent $cursor
    }
}
function Copy-SourceSnapshot([string]$Destination) {
    $lines = New-Object 'System.Collections.Generic.List[string]'
    foreach ($relative in Get-SourceFiles) {
        # Ignore the obsolete generated source even during migration from old checkouts.
        if ($relative -ieq 'Kiritori/Properties/VersionInfo.g.cs') { continue }
        if ($relative -match '(?i)(?:^|/)(?:bin|obj|dist|artifacts|\.vs)(?:/|$)|\.pfx$') { throw "Unexpected build output or signing key in source inventory: $relative" }
        if ($relative -match '(?i)^Kiritori/ThirdParty/[^/]+/.+\.exe$') { throw "Optional module binary must not be included in source: $relative" }
        $source = [IO.Path]::GetFullPath((Join-Path $repo $relative))
        if (!(Test-Path -LiteralPath $source)) { continue } # tracked deletion in the working tree
        Assert-OrdinaryPath $source $repo
        if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Not an ordinary source file: $source" }
        $targetFile = Join-Path $Destination $relative
        [IO.Directory]::CreateDirectory((Split-Path -Parent $targetFile)) | Out-Null
        Copy-Item -LiteralPath $source -Destination $targetFile
        $lines.Add(("{0}  {1}" -f (Get-FileHash -LiteralPath $targetFile -Algorithm SHA256).Hash,$relative))
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))))).Replace('-','') }
    finally { $sha.Dispose() }
}

Assert-NoReparseChain $repo
Assert-NoReparseChain $output
$msbuild = Find-MSBuild
$ps = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
$work = Join-Path ([IO.Path]::GetTempPath()) "KiritoriBuild-$runId"
$sourceRoot = Join-Path $work 'source'
Assert-NoReparseChain $work
if (Test-Path -LiteralPath $work) { throw 'Unexpected scratch directory collision.' }
[IO.Directory]::CreateDirectory($sourceRoot) | Out-Null
Assert-NoReparseChain $sourceRoot
$oldPath = $env:PATH
$stage = $null
$succeeded = $false
try {
    Write-Host "Build $($v.Version) ($($v.NumericVersion)) / $Target / $Verification"
    Write-Host "Isolated source: $sourceRoot"
    # HEAD and dirty describe the checkout at snapshot start; the digest
    # records the exact copied bytes and remains the authoritative evidence.
    $git = (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source
    $head = (& $git -C $repo rev-parse --verify HEAD)
    if ($LASTEXITCODE -ne 0 -or $head -cnotmatch '\A[0-9a-f]{40}(?:[0-9a-f]{24})?\z') {
        throw 'Build from a Git checkout with a commit (dirty changes are allowed).'
    }
    $status = @(& $git --no-optional-locks -C $repo status --porcelain=v1 --untracked-files=normal)
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine checkout status.' }
    $dirty = $status.Count -gt 0
    $sourceHash = Copy-SourceSnapshot $sourceRoot
    $env:PATH = (Split-Path -Parent $msbuild) + ';' + $env:PATH
    $properties = @('/p:Configuration=Release','/p:Platform=x64','/p:SignManifests=false','/p:SignAssembly=false',
        "/p:Version=$($v.BaseVersion)","/p:AssemblyVersion=$($v.NumericVersion)",
        "/p:FileVersion=$($v.NumericVersion)","/p:InformationalVersion=$($v.Version)")
    $app = Join-Path $sourceRoot 'Kiritori/Kiritori.csproj'
    $exe = Join-Path $sourceRoot 'Kiritori/bin/x64/Release/Kiritori.exe'
    $testProject = Join-Path $sourceRoot 'Kiritori.Tests/Kiritori.Tests.csproj'
    $tools = Join-Path $sourceRoot 'tools'

    Invoke-Checked $ps @('-NoProfile','-File',(Join-Path $tools 'Test-ReleaseVersion.ps1'))
    Invoke-Checked $msbuild (@($app,'/t:Restore','/m:2','/v:minimal') + $properties)
    Invoke-Checked $msbuild (@($app,'/t:Build','/m:2','/v:minimal') + $properties)
    $storeFiles = @()
    if ($store) {
        $manifestPath = Join-Path $sourceRoot 'KiritoriPackage/Package.appxmanifest'
        [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
        $identity = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Identity']")
        if (!$identity) { throw 'Missing Store package identity.' }
        $identity.SetAttribute('Version',$v.NumericVersion)
        $manifest.Save($manifestPath) # isolated snapshot only
        $packageProject = Join-Path $sourceRoot 'KiritoriPackage/KiritoriPackage.wapproj'
        $packageRoot = Join-Path $work 'store-output'
        [IO.Directory]::CreateDirectory($packageRoot) | Out-Null
        $packageProperties = $properties + @('/p:AppxBundle=Always','/p:AppxBundlePlatforms=x64',
            '/p:UapAppxPackageBuildMode=StoreUpload','/p:AppxPackageSigningEnabled=false',
            '/p:GenerateTemporaryStoreCertificate=false','/p:AppxAutoIncrementPackageRevision=false',
            '/p:BuildProjectReferences=false',("/p:AppxPackageDir={0}/" -f $packageRoot.Replace('\','/')))
        Invoke-Checked $msbuild (@($packageProject,'/t:Restore','/m:2','/v:minimal') + $packageProperties)
        Invoke-Checked $msbuild (@($packageProject,'/t:Publish','/m:2','/v:minimal') + $packageProperties)
        # Only the fresh, private AppxPackageDir may supply Store artifacts.
        # StoreUpload produces .msixupload/.appxupload; do not silently use a loose MSIX.
        $storeFiles = @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse |
            Where-Object Extension -in '.msixupload','.appxupload')
        if ($storeFiles.Count -ne 1) { throw "Expected one Store upload archive, found $($storeFiles.Count)." }
    }

    # DesktopBridge can rebuild its referenced app even when BuildProjectReferences=false.
    # Define the candidate only after all packaging steps, and verify this exact
    # binary (also inside the Store archive), not an earlier compile.
    $exeHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    Invoke-Checked $ps @('-NoProfile','-File',(Join-Path $tools 'Test-ReleasePayload.ps1'),'-AssemblyPath',$exe,'-Version',$v.Version,'-NumericVersion',$v.NumericVersion)
    Invoke-Checked $dotnet @('test',$testProject,'--configuration','Release','-p:Platform=x64')
    if ($Verification -eq 'Full') {
        Invoke-Checked $ps @('-NoProfile','-STA','-File',(Join-Path $tools 'Test-PortableInstaller.ps1'))
        Invoke-Checked $ps @('-NoProfile','-STA','-File',(Join-Path $tools 'Test-LanguageModule.ps1'),'-AssemblyPath',$exe)
        Invoke-Checked $ps @('-NoProfile','-STA','-File',(Join-Path $tools 'Test-FfmpegModule.ps1'),'-AssemblyPath',$exe)
    }
    if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -cne $exeHash) { throw 'Verification changed the candidate binary.' }
    if ($store) {
        # The build guarantees one selected archive. Keep all managed-resource
        # inspection in the same .NET Framework host as the bare EXE check.
        Invoke-Checked $ps @('-NoProfile','-File',(Join-Path $tools 'Test-MsixModules.ps1'),
            '-AssemblyPath',$exe,'-Packages',$storeFiles[0].FullName,
            '-ExpectedName',$identity.GetAttribute('Name'),'-ExpectedPublisher',$identity.GetAttribute('Publisher'),'-RequireUnsigned')
    }

    # Inspect actual distributed bytes (Costura embedded + Store loose assets),
    # not all restored dependencies or compiler output. Full FFmpeg verification
    # remains a separate network/source archive gate above.
    $assetsPath = Join-Path $sourceRoot 'Kiritori/obj/project.assets.json'
    $licenseArgs = @('-NoProfile','-File',(Join-Path $tools 'Test-LicenseInventory.ps1'),
        '-AssemblyPath',$exe,'-AssetsPath',$assetsPath)
    if ($store) { $licenseArgs += @('-StorePackage',$storeFiles[0].FullName) }
    Invoke-Checked $ps $licenseArgs
    if ($Verification -eq 'Full') {
        Invoke-Checked $ps @('-NoProfile','-File',(Join-Path $tools 'Test-LicenseInventoryFixtures.ps1'),'-AssetsPath',$assetsPath)
    }

    $parent = Split-Path -Parent $output
    Assert-NoReparseChain $parent
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    Assert-NoReparseChain $parent
    if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }
    $stage = Join-Path $parent ".kiritori-stage-$runId"
    if (Test-Path -LiteralPath $stage) { throw 'Unexpected staging directory collision.' }
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    if ($portable) {
        [IO.Directory]::CreateDirectory((Join-Path $stage 'portable')) | Out-Null
        Copy-Item -LiteralPath $exe -Destination (Join-Path $stage 'portable/Kiritori.exe')
        if ((Get-FileHash -LiteralPath (Join-Path $stage 'portable/Kiritori.exe')).Hash -cne $exeHash) { throw 'Portable staging hash mismatch.' }
    }
    if ($store) {
        [IO.Directory]::CreateDirectory((Join-Path $stage 'store')) | Out-Null
        Copy-Item -LiteralPath $storeFiles[0].FullName -Destination (Join-Path $stage ('store/' + $storeFiles[0].Name))
        if ((Get-FileHash -LiteralPath (Join-Path $stage ('store/' + $storeFiles[0].Name))).Hash -cne
            (Get-FileHash -LiteralPath $storeFiles[0].FullName).Hash) { throw 'Store staging hash mismatch.' }
    }
    $payloads = @(Get-ChildItem -LiteralPath $stage -File -Recurse | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($stage.Length + 1).Replace('\','/'); bytes = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
    })
    $metadata = [ordered]@{
        schema = 1; version = $v.Version; numericVersion = $v.NumericVersion
        format = $v.Format; prerelease = $v.IsBeta; target = $Target; platform = 'x64'; configuration = 'Release'
        signing = 'unsigned'; verification = $Verification
        fullReleaseChecks = ($Verification -eq 'Full')
        gitHead = [string]$head; dirty = $dirty
        sourceSnapshotSha256 = $sourceHash; testedExeSha256 = $exeHash; files = $payloads
    }
    $metadata | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $stage 'build-manifest.json') -Encoding UTF8
    @(Get-ChildItem -LiteralPath $stage -File -Recurse | Sort-Object FullName | ForEach-Object {
        "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName).Hash,$_.FullName.Substring($stage.Length + 1).Replace('\','/')
    }) | Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Encoding ASCII
    Assert-NoReparseChain $stage
    Assert-NoReparseChain $output
    [IO.Directory]::Move($stage,$output) # same-parent, fresh destination, no overwrite
    $succeeded = $true
    Write-Host "Verified unsigned build artifacts: $output"
} finally {
    $env:PATH = $oldPath
    if ($succeeded -and !$KeepWork) {
        # Delete only this invocation's generated scratch, never checkout/bin/dist.
        $resolved = (Resolve-Path -LiteralPath $work).Path
        $temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\','/')
        if ((Split-Path -Parent $resolved) -eq $temp -and (Split-Path -Leaf $resolved) -ceq "KiritoriBuild-$runId") {
            # Never recurse through a junction/symlink created by a build tool.
            # Inspect each ordinary directory before descending.
            try {
                Assert-NoReparseChain $resolved
                $pending = [Collections.Generic.Stack[string]]::new()
                $pending.Push($resolved)
                while ($pending.Count) {
                    foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
                        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse point in build scratch: $($item.FullName)" }
                        if ($item.PSIsContainer) { $pending.Push($item.FullName) }
                    }
                }
                Remove-Item -LiteralPath $resolved -Recurse -Force
            } catch { Write-Warning "Verified artifacts are ready; scratch retained: $_" }
        } else { Write-Warning "Verified artifacts are ready; scratch retained: $work" }
    } else {
        Write-Host "Build workspace retained for inspection: $work"
        if ($stage -and (Test-Path -LiteralPath $stage)) { Write-Host "Incomplete staging retained: $stage" }
    }
}
