using Kiritori.Services.Updates;
using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

#if UPDATED
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
#if BETA_NEXT
[assembly: AssemblyInformationalVersion("2.0.0-beta.2")]
#else
[assembly: AssemblyInformationalVersion("2.0.0")]
#endif
#if READY || HANG
[assembly: AssemblyMetadata("Kiritori.UpdateReady", "1")]
#endif
#else
#if CURRENT_BETA
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: AssemblyInformationalVersion("2.0.0-beta.1")]
#else
[assembly: AssemblyVersion("1.0.0.0")]
#endif
#endif

internal static class PortableInstallerProbe
{
    private static int Main(string[] args)
    {
#if !UPDATED || READY
        if (PortableInstaller.HandleStartup(args)) return 0;
#endif
        var root = AppDomain.CurrentDomain.BaseDirectory;
        if (args.Length == 1 && args[0] == "wait-gate")
        {
            Mutex gate;
            if (!PortableInstaller.TryAcquireStartupGate(out gate))
            {
                File.WriteAllText(Path.Combine(root, "gate-denied"), "1");
                return 0;
            }
            try { File.WriteAllText(Path.Combine(root, "gate-entered"), "1"); }
            finally { PortableInstaller.ReleaseStartupGate(gate); }
            return 0;
        }
#if UPDATED
#if CRASH
        Thread.Sleep(2000);
        return 42;
#else
#if HANG
        Thread.Sleep(60000);
        return 41;
#endif
#if READY
        PortableInstaller.ConfirmStartup();
#endif
        File.WriteAllText(Path.Combine(root, "restarted"), System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
        // The live app runs its message loop while the installer releases its old image.
        for (var i = 0; i < 100 && Directory.GetFiles(root, "*.previous").Length > 0; ++i)
            Thread.Sleep(100);
#endif
#else
        if (args.Length != 1)
        {
            File.WriteAllText(Path.Combine(root, "restored"), "1");
            for (var i = 0; i < 100 && Directory.GetFiles(root, "*.previous").Length > 0; ++i)
                Thread.Sleep(100);
            return 0;
        }
        var source = Path.Combine(root, "release", "Kiritori.exe");
        var stage = PortableInstaller.CreateStagingPath();
        File.Copy(source, stage);
        string hash;
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(stage))
            hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        PortableReleaseVersion expected;
        if (!PortableReleaseVersion.TryParse(args[0] == "install-beta-next" ? "2.0.0-beta.2" : "2.0.0", out expected)) return 5;
        if (args[0] == "reject-final")
        {
            try { PortableInstaller.Prepare(stage, expected, hash); PortableInstaller.Cancel(); return 4; }
            catch (InvalidDataException) { File.Delete(stage); return 0; }
        }
        try
        {
            PortableInstaller.Prepare(stage, expected, new string('0', 64));
            return 2;
        }
        catch (InvalidDataException) { }
        PortableInstaller.Prepare(stage, expected, hash);
        if (args.Length == 1 && args[0] == "cancel") PortableInstaller.Cancel();
        PortableInstaller.FinishShutdown();
        // The helper must wait for the hosting process to actually finish.
        Thread.Sleep(500);
        if (File.Exists(Path.Combine(root, "restarted"))) return 3;
#endif
        return 0;
    }
}

// Run failure paths unattended, including the helper process's normal user-facing error notification.
namespace System.Windows.Forms
{
    internal enum MessageBoxButtons { OK }
    internal enum MessageBoxIcon { Error }
    internal static class MessageBox
    {
        internal static void Show(string message, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installer-error"), message);
        }
    }
}
