$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$testRoot = Join-Path $repo 'obj'
$run = Join-Path $testRoot ("Portable update " + [guid]::NewGuid().ToString('N'))
$release = Join-Path $run 'release'
New-Item -ItemType Directory -Path $release -Force | Out-Null
$compiler = Join-Path (Split-Path (Get-Command msbuild.exe -CommandType Application | Select-Object -First 1).Source) 'Roslyn\csc.exe'
$sources = @(
    (Join-Path $repo 'Kiritori\Services\Updates\PortableInstaller.cs'),
    (Join-Path $repo 'Kiritori\Services\Updates\PortableReleaseVersion.cs'),
    (Join-Path $repo 'Kiritori\Helpers\PackageHelper.cs'),
    (Join-Path $PSScriptRoot 'PortableInstallerProbe.cs')
)
$exe = Join-Path $run 'Kiritori.exe'
$newExe = Join-Path $release 'Kiritori.exe'
try {
    # The PEReader implementation is shared with the real application. Use
    # the exact restored test-project dependencies for the standalone probes.
    $dependencyRoot = Join-Path $repo 'Kiritori.Tests\bin\x64\Release\net48'
    $dependencyNames = @('System.Reflection.Metadata.dll', 'System.Collections.Immutable.dll',
        'System.Memory.dll', 'System.Buffers.dll', 'System.Runtime.CompilerServices.Unsafe.dll', 'System.Numerics.Vectors.dll')
    if (@($dependencyNames | Where-Object { !(Test-Path (Join-Path $dependencyRoot $_)) }).Count) {
        dotnet build (Join-Path $repo 'Kiritori.Tests\Kiritori.Tests.csproj') --configuration Release -p:Platform=x64
        if ($LASTEXITCODE) { throw 'Could not build metadata test dependencies.' }
    }
    $metadataRefs = @()
    $redirects = @()
    foreach ($name in $dependencyNames) {
        $path = Join-Path $dependencyRoot $name
        if (!(Test-Path -LiteralPath $path)) { throw "Missing probe dependency: $name" }
        Copy-Item -LiteralPath $path -Destination $run
        $metadataRefs += "/r:$path"
        $dependency = [Reflection.AssemblyName]::GetAssemblyName($path)
        $token = [BitConverter]::ToString($dependency.GetPublicKeyToken()).Replace("-", "").ToLowerInvariant()
        $redirects += "<dependentAssembly><assemblyIdentity name=`"$($dependency.Name)`" publicKeyToken=`"$token`" culture=`"neutral`"/><bindingRedirect oldVersion=`"0.0.0.0-$($dependency.Version)`" newVersion=`"$($dependency.Version)`"/></dependentAssembly>"
    }
    # Raw csc probes lack the production Costura assembly resolver. Redirect
    # strong-named transitive dependencies to the exact copied test versions.
    $config = "<configuration><runtime><assemblyBinding xmlns=`"urn:schemas-microsoft-com:asm.v1`">$($redirects -join '')</assemblyBinding></runtime></configuration>"
    [IO.File]::WriteAllText("$exe.config", $config, [Text.UTF8Encoding]::new($false))
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    try {
        $existing = [Threading.Mutex]::OpenExisting("Local\Kiritori.SingleInstance.$identity")
        $existing.Dispose()
        throw 'Close the running Kiritori instance before running this test.'
    } catch [Threading.WaitHandleCannotBeOpenedException] { }
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe "/out:$exe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile current probe.' }
    Copy-Item -LiteralPath $exe -Destination (Join-Path $run 'baseline.exe')
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $created = $false
    $gate = [Threading.Mutex]::new($true, "Local\Kiritori.UpdateGate.$identity", [ref]$created)
    if (!$created) { throw 'An update is already running.' }
    try {
        $waiting = Start-Process -FilePath $exe -ArgumentList wait-gate -PassThru -WindowStyle Hidden
        if (!$waiting.WaitForExit(10000) -or $waiting.ExitCode -ne 0 -or
            !(Test-Path (Join-Path $run 'gate-denied')) -or (Test-Path (Join-Path $run 'gate-entered'))) {
            throw 'A normal startup bypassed the update gate.'
        }
    } finally {
        $gate.ReleaseMutex()
        $gate.Dispose()
    }
    $waiting = Start-Process -FilePath $exe -ArgumentList wait-gate -PassThru -WindowStyle Hidden
    if (!$waiting.WaitForExit(10000) -or $waiting.ExitCode -ne 0 -or !(Test-Path (Join-Path $run 'gate-entered'))) {
        throw 'A normal startup did not resume after the update gate was released.'
    }
    # A managed DLL with the expected identity passes the assembly and digest checks but cannot be started.
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:library /define:UPDATED "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile rollback probe.' }
    $oldHash = (Get-FileHash $exe).Hash
    $p = Start-Process -FilePath $exe -ArgumentList install -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Rollback probe failed.' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ((!(Test-Path (Join-Path $run 'restored')) -or !(Test-Path (Join-Path $run 'installer-error'))) -and $timer.Elapsed.TotalSeconds -lt 10) {
        Start-Sleep -Milliseconds 100
    }
    if ((Get-FileHash $exe).Hash -ne $oldHash -or !(Test-Path (Join-Path $run 'restored')) -or !(Test-Path (Join-Path $run 'installer-error'))) {
        throw ("Rollback verification failed. Files: " + ((Get-ChildItem $run -Force).Name -join ", ") + ". Error: " + (Get-Content (Join-Path $run "installer-error") -ErrorAction SilentlyContinue))
    }
    if ((Get-Content (Join-Path $run 'installer-error') -Raw) -match 'already running') { throw 'Rollback did not reach executable replacement.' }
    Remove-Item -LiteralPath (Join-Path $run 'restored'), (Join-Path $run 'installer-error')
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,CRASH "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile startup failure probe.' }
    $crashHash = (Get-FileHash -LiteralPath $newExe).Hash
    $p = Start-Process -FilePath $exe -ArgumentList install -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Startup failure probe failed.' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $observedReplacement = $false
    while ($timer.Elapsed.TotalSeconds -lt 10) {
        try {
            # Observe a single read-only file object even when an image is
            # mapped/replaced. Sharing flags do not grant this handle write
            # access; the expected SHA still proves exact bytes.
            $sample = [IO.File]::Open($exe, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
            try {
                $sha = [Security.Cryptography.SHA256]::Create()
                try { $observedHash = [BitConverter]::ToString($sha.ComputeHash($sample)).Replace("-", "") }
                finally { $sha.Dispose() }
            } finally { $sample.Dispose() }
            if ($observedHash -eq $crashHash) { $observedReplacement = $true; break }
            if ($observedHash -ne $oldHash) { throw 'The crash probe replaced the executable with unexpected bytes.' }
        } catch [IO.IOException] {
            # Atomic replacement/rollback may briefly deny a read. This is
            # missing observation, not proof of replacement; all other errors
            # are fatal and the original deadline remains unchanged.
            if (($_.Exception.HResult -band 0xffff) -notin 32,33) { throw }
        }
        Start-Sleep -Milliseconds 50
    }
    if (!$observedReplacement) { throw 'The crash probe never exposed the exact replacement executable.' }
    Remove-Item -LiteralPath (Join-Path $run 'gate-entered')
    Remove-Item -LiteralPath (Join-Path $run 'gate-denied')
    $waiting = Start-Process -FilePath $exe -ArgumentList wait-gate -PassThru -WindowStyle Hidden
    if (!$waiting.WaitForExit(10000) -or !(Test-Path (Join-Path $run 'gate-denied')) -or (Test-Path (Join-Path $run 'gate-entered'))) {
        throw 'Startup was not blocked during the replacement.'
    }
    while ((!(Test-Path (Join-Path $run 'restored')) -or !(Test-Path (Join-Path $run 'installer-error'))) -and $timer.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if ((Get-FileHash $exe).Hash -ne $oldHash -or !(Test-Path (Join-Path $run 'restored')) -or !(Test-Path (Join-Path $run 'installer-error'))) {
        throw 'Startup failure did not restore the previous executable.'
    }
    if ((Get-Content (Join-Path $run 'installer-error') -Raw) -notmatch 'updated application exited during startup') {
        throw 'The startup failure test did not reach the updated executable.'
    }
    $waiting = Start-Process -FilePath $exe -ArgumentList wait-gate -PassThru -WindowStyle Hidden
    if (!$waiting.WaitForExit(10000) -or $waiting.ExitCode -ne 0 -or !(Test-Path (Join-Path $run 'gate-entered'))) {
        throw 'Startup did not resume after rollback.'
    }
    $timer.Restart()
    while ((Get-ChildItem $run -Filter '.kiritori-update-*') -and $timer.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if (Get-ChildItem $run -Filter '.kiritori-update-*') { throw 'Startup failure left update files.' }
    Remove-Item -LiteralPath (Join-Path $run 'restored'), (Join-Path $run 'installer-error')
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $created = $false
    $held = [Threading.Mutex]::new($true, "Local\Kiritori.SingleInstance.$identity", [ref]$created)
    if (!$created) { throw 'Another Kiritori instance is running.' }
    try {
        $p = Start-Process -FilePath $exe -ArgumentList install -PassThru -WindowStyle Hidden
        if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Concurrent instance probe failed.' }
        $timer.Restart()
        while (!(Test-Path (Join-Path $run 'installer-error')) -and $timer.Elapsed.TotalSeconds -lt 10) {
            Start-Sleep -Milliseconds 100
        }
        if (!(Test-Path (Join-Path $run 'installer-error')) -or (Get-FileHash $exe).Hash -ne $oldHash) {
            throw 'Update did not preserve the executable while another instance was running.'
        }
    } finally {
        $held.ReleaseMutex()
        $held.Dispose()
    }
    Remove-Item -LiteralPath (Join-Path $run 'installer-error')
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,HANG "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile startup timeout probe.' }
    $p = Start-Process -FilePath $exe -ArgumentList install -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Startup timeout probe failed.' }
    $timer.Restart()
    while (!(Test-Path (Join-Path $run 'installer-error')) -and $timer.Elapsed.TotalSeconds -lt 45) {
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path (Join-Path $run 'installer-error')) -or (Get-FileHash $exe).Hash -ne $oldHash) {
        throw 'A startup timeout did not restore the previous executable.'
    }
    if ((Get-Content (Join-Path $run 'installer-error') -Raw) -notmatch 'did not complete startup') {
        throw 'The timeout test did not reach the updated executable.'
    }
    $timer.Restart()
    while ((Get-ChildItem $run -Filter '.kiritori-update-*') -and $timer.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if (Get-ChildItem $run -Filter '.kiritori-update-*') { throw 'Startup timeout left update files.' }
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile update probe.' }
    foreach ($mode in 'cancel', 'install') {
        $p = Start-Process -FilePath $exe -ArgumentList $mode -PassThru -WindowStyle Hidden
        if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw "Probe failed in $mode mode." }
        if ($mode -eq 'cancel' -and ((Get-FileHash $exe).Hash -ne $oldHash -or (Get-ChildItem $run -Filter '.kiritori-update-*'))) {
            throw 'Canceled update modified the executable or left staged files.'
        }
    }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ((!(Test-Path (Join-Path $run 'restarted')) -or (Get-ChildItem $run -Filter '.kiritori-update-*')) -and $timer.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path (Join-Path $run 'restarted')) -or (Get-FileHash $newExe).Hash -ne (Get-FileHash $exe).Hash -or (Get-ChildItem $run -Filter '.kiritori-update-*')) {
        throw 'Replacement, restart, or backup cleanup failed.'
    }
    $restarted = Get-Process -Id ([int](Get-Content (Join-Path $run 'restarted'))) -ErrorAction SilentlyContinue
    if ($restarted -and !$restarted.WaitForExit(5000)) { throw 'Updated probe failed to exit.' }
    Copy-Item -LiteralPath (Join-Path $run 'baseline.exe') -Destination $exe -Force
    Remove-Item -LiteralPath (Join-Path $run 'restarted')
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,READY "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile readiness probe.' }
    $timer.Restart()
    $p = Start-Process -FilePath $exe -ArgumentList install -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Readiness probe failed.' }
    while ((!(Test-Path (Join-Path $run 'restarted')) -or (Get-ChildItem $run -Filter '.kiritori-update-*')) -and $timer.Elapsed.TotalSeconds -lt 7) {
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path (Join-Path $run 'restarted')) -or (Get-ChildItem $run -Filter '.kiritori-update-*')) {
        throw 'The readiness signal did not complete the update promptly.'
    }
    $restarted = Get-Process -Id ([int](Get-Content (Join-Path $run 'restarted'))) -ErrorAction SilentlyContinue
    if ($restarted -and !$restarted.WaitForExit(5000)) { throw 'Readiness probe failed to exit.' }
    # A Beta and its final release intentionally share AssemblyVersion.
    # Reject a beta artifact when the selected release is final, then prove
    # the real helper handoff accepts the exact same-base stable artifact.
    Remove-Item -LiteralPath (Join-Path $run 'restarted')
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:CURRENT_BETA "/out:$exe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile current Beta probe.' }
    $betaHash = (Get-FileHash $exe).Hash
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,READY,BETA_NEXT "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile next Beta probe.' }
    $p = Start-Process -FilePath $exe -ArgumentList reject-final -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(10000) -or $p.ExitCode -ne 0 -or (Get-FileHash $exe).Hash -ne $betaHash -or (Get-ChildItem $run -Filter '.kiritori-update-*')) {
        throw 'Wrong Beta identity was not rejected before replacement.'
    }
    # A Beta target requiring readiness must not use the legacy timer fallback.
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,BETA_FINAL "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile markerless final probe.' }
    $p = Start-Process -FilePath $exe -ArgumentList reject-final -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(10000) -or $p.ExitCode -ne 0 -or (Get-FileHash $exe).Hash -ne $betaHash -or (Get-ChildItem $run -Filter '.kiritori-update-*')) {
        throw 'Same-base final without readiness marker was not rejected.'
    }
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,READY,BETA_NEXT "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile exact next Beta probe.' }
    $p = Start-Process -FilePath $exe -ArgumentList install-beta-next -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Beta to next Beta handoff failed.' }
    $timer.Restart()
    while ((!(Test-Path (Join-Path $run 'restarted')) -or (Get-ChildItem $run -Filter '.kiritori-update-*')) -and $timer.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path (Join-Path $run 'restarted')) -or (Get-FileHash $newExe).Hash -ne (Get-FileHash $exe).Hash -or (Get-ChildItem $run -Filter '.kiritori-update-*')) {
        throw 'Next Beta did not replace and restart.'
    }
    $restarted = Get-Process -Id ([int](Get-Content (Join-Path $run 'restarted'))) -ErrorAction SilentlyContinue
    if ($restarted -and !$restarted.WaitForExit(5000)) { throw 'Next Beta probe failed to exit.' }
    Remove-Item -LiteralPath (Join-Path $run 'restarted')
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:CURRENT_BETA "/out:$exe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not recompile current Beta probe.' }
    & $compiler /nologo /noconfig /r:System.dll /r:System.Core.dll /r:System.Deployment.dll /target:winexe /define:UPDATED,READY,BETA_FINAL "/out:$newExe" @metadataRefs @sources
    if ($LASTEXITCODE) { throw 'Could not compile same-base final probe.' }
    if ([Reflection.AssemblyName]::GetAssemblyName($exe).Version -ne [Reflection.AssemblyName]::GetAssemblyName($newExe).Version) {
        throw 'The Beta/final test must share the same numeric assembly version.'
    }
    $p = Start-Process -FilePath $exe -ArgumentList install -PassThru -WindowStyle Hidden
    if (!$p.WaitForExit(20000) -or $p.ExitCode -ne 0) { throw 'Beta to final promotion failed.' }
    $timer.Restart()
    while ((!(Test-Path (Join-Path $run 'restarted')) -or (Get-ChildItem $run -Filter '.kiritori-update-*')) -and $timer.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path (Join-Path $run 'restarted')) -or (Get-FileHash $newExe).Hash -ne (Get-FileHash $exe).Hash -or (Get-ChildItem $run -Filter '.kiritori-update-*')) {
        throw 'Same-base final promotion did not replace and restart.'
    }
    $restarted = Get-Process -Id ([int](Get-Content (Join-Path $run 'restarted'))) -ErrorAction SilentlyContinue
    if ($restarted -and !$restarted.WaitForExit(5000)) { throw 'Final-release probe failed to exit.' }
    Write-Output 'Portable update cancellation, checksum, parent exit, launch rollback, replacement, restart, cleanup and Beta to final promotion passed.'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $run).Path
    if ((Split-Path -Parent $resolved) -eq $testRoot -and (Split-Path -Leaf $resolved) -like 'Portable update *') {
        for ($attempt = 0; $attempt -lt 50; $attempt++) {
            try {
                Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop
                break
            }
            catch [System.IO.IOException] {
                Start-Sleep -Milliseconds 100
            }
            catch [System.UnauthorizedAccessException] {
                Start-Sleep -Milliseconds 100
            }
        }
        if (Test-Path -LiteralPath $resolved) { throw "Could not remove test directory: $resolved" }
    }
}
