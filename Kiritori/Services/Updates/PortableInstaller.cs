using Kiritori.Helpers;
using System;
using System.Diagnostics;
using System.Deployment.Application;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Kiritori.Services.Updates
{
    internal static class PortableInstaller
    {
        private const string InstallSwitch = "--kiritori-install-update";
        private const string CleanupSwitch = "--kiritori-update-complete";
        private static string stagingPath;
        private static PortableReleaseVersion releaseVersion;
        private static string releaseHash;
        private static Guid? startupUpdate;

        private static string UserId => WindowsIdentity.GetCurrent()?.User?.Value ?? Environment.UserName;
        private static string UpdateGateName => @"Local\Kiritori.UpdateGate." + UserId;
        private static string InstanceMutexName => @"Local\Kiritori.SingleInstance." + UserId;

        internal static bool TryAcquireStartupGate(out Mutex gate)
        {
            gate = null;
            if (startupUpdate.HasValue || PackagedHelper.IsPackaged()) return true;
            gate = new Mutex(false, UpdateGateName);
            try
            {
                try
                {
                    if (!gate.WaitOne(0))
                    {
                        gate.Dispose();
                        gate = null;
                        return false;
                    }
                }
                catch (AbandonedMutexException) { }
                return true;
            }
            catch { gate.Dispose(); throw; }
        }

        internal static void ReleaseStartupGate(Mutex gate)
        {
            if (gate == null) return;
            gate.ReleaseMutex();
            gate.Dispose();
        }

        private static string Executable => Assembly.GetEntryAssembly().Location;
        private static string Sibling(Guid id, string suffix) =>
            Path.Combine(Path.GetDirectoryName(Executable), ".kiritori-update-" + id.ToString("N") + suffix);

        internal static string CreateStagingPath()
        {
            EnsureStandalone();
            return Sibling(Guid.NewGuid(), ".download");
        }

        internal static bool IsSupported()
        {
            return PackagedHelper.IsUnpackaged() && !ApplicationDeployment.IsNetworkDeployed &&
                string.Equals(Path.GetFileName(Executable), "Kiritori.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static void EnsureStandalone()
        {
            if (!IsSupported())
                throw new InvalidOperationException("This update requires the standalone Kiritori.exe.");
        }

        private static Guid GetStagingId(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            const string prefix = ".kiritori-update-";
            Guid id;
            if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(prefix.Length), "N", out id) ||
                !string.Equals(Path.GetFullPath(path), Sibling(id, ".download"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected update file location.");
            return id;
        }

        private static PortableReleaseVersion RequireNewerRelease(PortableReleaseVersion version)
        {
            var current = PortableReleaseVersion.FromAssembly(Assembly.GetEntryAssembly());
            if (version == null || version.CompareTo(current) <= 0)
                throw new InvalidDataException("The downloaded Kiritori release is not newer.");
            return current;
        }

        private static void VerifyHash(Stream locked, string hash)
        {
            locked.Position = 0;
            using (var sha = SHA256.Create())
            {
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(locked)).Replace("-", ""),
                    hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The update checksum does not match the release.");
            }
        }

        private static bool Validate(string path, PortableReleaseVersion version, string hash)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unexpected update file type.");
            var current = RequireNewerRelease(version);
            using (var locked = File.OpenRead(path))
            {
                var supportsConfirmation = version.VerifyLockedFile(path, locked, version.RequiresExactProductVersion(current));
                if (version.RequiresStartupConfirmation(current) && !supportsConfirmation)
                    throw new InvalidDataException("The release does not support startup confirmation.");
                // Native resource, managed identity and hash were checked
                // while the same staged filesystem object denied writes.
                VerifyHash(locked, hash);
                return supportsConfirmation;
            }
        }

        private static void ValidateReplaced(FileStream locked, PortableReleaseVersion version, string hash,
            bool stagedSupportsConfirmation)
        {
            if ((File.GetAttributes(locked.Name) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unexpected update file type.");
            var current = RequireNewerRelease(version);
            // Windows can return the old running image's native version
            // resource when asked about the replaced path. Re-read managed
            // identity from the held new-file stream and require exact SHA
            // equality with the stage verified immediately before replacement.
            // Native resources are part of that same SHA. This read handle
            // denies writing/deletion through launch; no path-based native
            // metadata query or file reopen can accidentally read the old image.
            var metadata = version.VerifyManagedIdentity(locked, version.RequiresExactProductVersion(current));
            if (metadata.SupportsStartupConfirmation != stagedSupportsConfirmation ||
                (version.RequiresStartupConfirmation(current) && !metadata.SupportsStartupConfirmation))
                throw new InvalidDataException("The update readiness marker changed during replacement.");
            VerifyHash(locked, hash);
        }

        internal static void Prepare(string stagedPath, Version expectedVersion, string expectedSha256)
        {
            Prepare(stagedPath, PortableReleaseVersion.LegacyStable(expectedVersion), expectedSha256);
        }

        internal static void Prepare(string stagedPath, PortableReleaseVersion expectedVersion, string expectedSha256)
        {
            EnsureStandalone();
            GetStagingId(stagedPath);
            Validate(stagedPath, expectedVersion, expectedSha256);
            stagingPath = stagedPath;
            releaseVersion = expectedVersion;
            releaseHash = expectedSha256;
        }

        internal static void Cancel()
        {
            TryDelete(stagingPath);
            stagingPath = null;
        }

        // Called only after the message loop has returned and the single-instance mutex is disposed.
        internal static void FinishShutdown()
        {
            if (stagingPath == null) return;
            try
            {
                var info = new ProcessStartInfo(Executable, InstallSwitch)
                {
                    UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using (var helper = Process.Start(info))
                {
                    helper.StandardInput.WriteLine(GetStagingId(stagingPath).ToString("N"));
                    helper.StandardInput.WriteLine(releaseVersion);
                    helper.StandardInput.WriteLine(releaseHash);
                    helper.StandardInput.Close();
                    var ready = helper.StandardOutput.ReadLineAsync();
                    if (!ready.Wait(30000) || ready.Result != "ready")
                    {
                        try { if (!helper.HasExited) { helper.Kill(); helper.WaitForExit(); } }
                        catch (InvalidOperationException) { }
                        throw new IOException("The update installer could not start.");
                    }
                }
            }
            catch (Exception ex)
            {
                Cancel();
                ShowFailure(ex);
                try { Launch(""); }
                catch (Exception restartError) { ShowFailure(restartError); }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetStdHandle(int handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int processId);

        internal static bool HandleStartup(string[] args)
        {
            if (args.Length == 2 && args[0] == CleanupSwitch)
            {
                Guid completed;
                if (!PackagedHelper.IsPackaged() && Guid.TryParseExact(args[1], "N", out completed))
                    startupUpdate = completed;
            }
            if (args.Length != 1 || args[0] != InstallSwitch) return false;

            try
            {
                EnsureStandalone();
                int pid;
                // Accept installation instructions only over an inherited pipe from the current Kiritori.exe.
                if (!GetNamedPipeServerProcessId(GetStdHandle(-10), out pid)) return true;
                using (var parent = Process.GetProcessById(pid))
                {
                    // Keep the kernel process object alive so ExitCode is available after process termination.
                    var parentHandle = parent.Handle;
                    if (!string.Equals(parent.MainModule.FileName, Executable, StringComparison.OrdinalIgnoreCase))
                        return true;
                    var id = Guid.ParseExact(Console.ReadLine(), "N");
                    if (!PortableReleaseVersion.TryParse(Console.ReadLine(), out var version))
                        throw new InvalidDataException("Unsupported update release version.");
                    var hash = Console.ReadLine();
                    Console.WriteLine("ready");
                    Console.Out.Flush();
                    if (!parent.WaitForExit(30000) || parent.ExitCode != 0)
                    {
                        TryDelete(Sibling(id, ".download"));
                        throw new IOException("Kiritori did not shut down cleanly.");
                    }
                    Install(id, version, hash);
                }
            }
            catch (Exception ex) { ShowFailure(ex); }
            return true;
        }

        internal static void ConfirmStartup()
        {
            if (!startupUpdate.HasValue) return;
            var id = startupUpdate.Value;
            startupUpdate = null;
            ThreadPool.QueueUserWorkItem(_ => CleanupBackup(id));
            try
            {
                using (var ready = EventWaitHandle.OpenExisting(ReadyEventName(id)))
                    ready.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
        }

        private static string ReadyEventName(Guid id) => @"Local\KiritoriUpdateReady-" + id.ToString("N");

        private static void Install(Guid id, PortableReleaseVersion version, string hash)
        {
            var stage = Sibling(id, ".download");
            var backup = Sibling(id, ".previous");
            var replaced = false;
            var launched = false;
            Mutex gate = null;
            var gateHeld = false;
            Exception failure = null;
            Exception restorationFailure = null;
            try
            {
                gate = new Mutex(false, UpdateGateName);
                try { gate.WaitOne(); }
                catch (AbandonedMutexException) { }
                gateHeld = true;
                try
                {
                    using (var other = Mutex.OpenExisting(InstanceMutexName))
                        throw new IOException("Kiritori is already running; the update was canceled.");
                }
                catch (WaitHandleCannotBeOpenedException) { }
                var requiresConfirmation = Validate(stage, version, hash);
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName(id)))
                {
                    File.Replace(stage, Executable, backup);
                    replaced = true;
                    // Lock and verify the final path before launching it.
                    using (var locked = File.OpenRead(Executable))
                    {
                        ValidateReplaced(locked, version, hash, requiresConfirmation);
                        using (var process = StartApplication(CleanupSwitch + " " + id.ToString("N")))
                        {
                            // Older releases do not signal readiness. Allow time for startup.
                            var confirmed = false;
                            var timer = Stopwatch.StartNew();
                            var timeout = TimeSpan.FromSeconds(requiresConfirmation ? 30 : 8);
                            while (timer.Elapsed < timeout)
                            {
                                if (ready.WaitOne(100)) { confirmed = true; break; }
                                if (!process.HasExited) continue;
                                if (requiresConfirmation || process.ExitCode != 0)
                                    throw new IOException("The updated application exited during startup.");
                                break;
                            }
                            if (requiresConfirmation && !confirmed)
                            {
                                confirmed = ready.WaitOne(0);
                            }
                            if (requiresConfirmation && !confirmed)
                            {
                                if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
                                throw new IOException("The updated application did not complete startup.");
                            }
                            if (process.HasExited && process.ExitCode != 0 && !confirmed)
                                throw new IOException("The updated application exited during startup.");
                        }
                        launched = true;
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
                // The helper still maps the previous executable, so copy it before restoring it atomically.
                try
                {
                    if (replaced)
                    {
                        File.Copy(backup, stage);
                        for (var attempt = 0; ; attempt++)
                        {
                            try
                            {
                                File.Replace(stage, Executable, null);
                                break;
                            }
                            catch (Exception retryError) when
                                ((retryError is IOException || retryError is UnauthorizedAccessException) && attempt < 99)
                            {
                                Thread.Sleep(100);
                            }
                        }
                    }
                    // ReplaceFile can move the original to the backup before reporting a failure.
                    else if (!File.Exists(Executable) && File.Exists(backup)) File.Move(backup, Executable);
                }
                catch (Exception restoreError)
                {
                    restorationFailure = restoreError;
                }
            }
            finally
            {
                TryDelete(stage);
                if (gateHeld) gate.ReleaseMutex();
                gate?.Dispose();
            }
            if (restorationFailure != null)
            {
                ShowFailure(new IOException("Update failed: " + failure.Message +
                    Environment.NewLine + "Restoration failed: " + restorationFailure.Message +
                    Environment.NewLine + "The previous executable is retained at: " + backup, restorationFailure));
                return;
            }
            if (failure != null)
            {
                ShowFailure(failure);
                try { Launch(""); }
                catch (Exception restartError) { ShowFailure(restartError); }
                if (replaced)
                {
                    try { StartBackupCleanup(backup); }
                    catch (Exception cleanupError) { ShowFailure(cleanupError); }
                }
            }
            if (launched)
            {
                try { StartBackupCleanup(backup); }
                catch (Exception ex) { ShowFailure(ex); }
            }
        }

        private static void Launch(string arguments)
        {
            using (StartApplication(arguments)) { }
        }

        private static Process StartApplication(string arguments)
        {
            return Process.Start(new ProcessStartInfo(Executable, arguments)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Executable)
            });
        }

        private static void StartBackupCleanup(string backup)
        {
            // A release predating the cleanup switch cannot remove the old image. Wait for
            // this installer process to exit before deleting the backup from a separate process.
            var encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(backup));
            var script = "$p=Get-Process -Id " + Process.GetCurrentProcess().Id + " -ErrorAction SilentlyContinue;" +
                "if($p){$null=$p.WaitForExit(30000)};" +
                "$f=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + encodedPath + "'));" +
                "for($i=0;$i -lt 100 -and (Test-Path -LiteralPath $f);$i++){" +
                "Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue;" +
                "if(Test-Path -LiteralPath $f){Start-Sleep -Milliseconds 100}}";
            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
            using (Process.Start(new ProcessStartInfo(powershell,
                "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encodedScript)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })) { }
        }

        private static void TryDelete(string path)
        {
            if (path == null) return;
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void CleanupBackup(Guid id)
        {
            var backup = Sibling(id, ".previous");
            for (int i = 0; i < 100 && File.Exists(backup); ++i)
            {
                TryDelete(backup);
                if (File.Exists(backup)) Thread.Sleep(100);
            }
        }

        private static void ShowFailure(Exception ex)
        {
            MessageBox.Show(ex.Message, "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
