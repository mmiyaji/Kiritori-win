using Kiritori.Helpers;
using Kiritori.Startup;
using Kiritori.Services.Logging;
using Kiritori.Services.Extensions;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;
using System.Configuration;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Kiritori
{
    internal enum AppStartupMode
    {
        Normal,
        Viewer
    }

    internal sealed class AppStartupOptions
    {
        internal AppStartupMode Mode { get; set; } = AppStartupMode.Normal;
        internal string[] ImagePaths { get; set; } = Array.Empty<string>();
    }

    static class Program
    {
        /// <summary>
        /// アプリケーションのメイン エントリ ポイントです。
        /// </summary>
        /// 
        // Win10+: 最も強力（Per-Monitor v2）
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);
        static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4); // 定数

        // Win8.1+: Per-Monitor（v1）
        enum PROCESS_DPI_AWARENESS
        {
            PROCESS_DPI_UNAWARE = 0,
            PROCESS_SYSTEM_DPI_AWARE = 1,
            PROCESS_PER_MONITOR_DPI_AWARE = 2
        }
        [DllImport("Shcore.dll")] static extern int SetProcessDpiAwareness(PROCESS_DPI_AWARENESS value);

        // Vista/Win7: System-DPI aware
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [DllImport("Shcore.dll")] static extern int GetProcessDpiAwareness(IntPtr hprocess, out int value);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();



        [STAThread]
        static void Main(string[] args)
        {
            if (Services.Updates.PortableInstaller.HandleStartup(args)) return;
            Mutex startupGate;
            if (!Services.Updates.PortableInstaller.TryAcquireStartupGate(out startupGate)) return;
            string recoveredConfigBackup;
            try { recoveredConfigBackup = HealUserConfig(); }
            catch (Exception ex)
            {
                // Do not start the UI, history pruning or an update-success
                // acknowledgement with an unknown/partially recovered configuration.
                Services.Updates.PortableInstaller.ReleaseStartupGate(startupGate);
                Environment.ExitCode = 1;
                var incomplete = ex as Services.Settings.UserConfigRecovery.RecoveryIncompleteException;
                string message = incomplete != null
                    ? SR.T("Startup.ConfigRecoveryRestart", "The damaged settings file was backed up. Please restart Kiritori. Original settings:") +
                        Environment.NewLine + incomplete.BackupPath
                    : SR.T("Startup.ConfigRecoveryFailed", "Kiritori could not safely load its settings. Startup was stopped.") +
                        Environment.NewLine + ex.Message;
                MessageBox.Show(message, "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            SettingsRecoveredThisLaunch = recoveredConfigBackup != null;
            var logopt = LoggerSettingsLoader.LoadFromSettings();
#if DEBUG
            if (!logopt.WriteToDebug) logopt.WriteToDebug = true;
            if (logopt.MinLevel > LogLevel.Debug) logopt.MinLevel = LogLevel.Debug;
            if (!logopt.WriteToFile) logopt.WriteToFile = true;
#endif
            Log.Configure(logopt);
            if (recoveredConfigBackup != null)
                Log.Warn("Recovered user configuration; original retained at: " + recoveredConfigBackup, "Startup");
            Kiritori.Services.Logging.LogViewSharedSink.EnsureRegistered();
            Log.Info($"Kiritori starting (v{Application.ProductVersion})", "Startup");

            try
            {
                var culture = Properties.Settings.Default.UICulture;
                Thread.CurrentThread.CurrentUICulture = SatelliteBootstrapper.EffectiveCulture(culture);
                Log.Debug("Set UI Culture: " + culture, "Startup");
            }
            catch (Exception ex) { Log.Warn("Failed to set UI culture, falling back to default: " + ex.Message, "Startup"); }

            SatelliteBootstrapper.Init();
            EarlyExtensionsInit();

            // ===== DPI Awareness を可能な限り高く設定 =====
            bool dpiSet = false;
            try
            {
                // Win10 以降なら PMv2 を要求
                dpiSet = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch { /* OS が古い等 */ }

            if (!dpiSet)
            {
                try
                {
                    // Win8.1 以降なら Per-Monitor（v1）
                    int hr = SetProcessDpiAwareness(PROCESS_DPI_AWARENESS.PROCESS_PER_MONITOR_DPI_AWARE);
                    dpiSet = (hr == 0 /*S_OK*/ || hr == 0x5 /*E_ACCESSDENIED: 既に設定済み*/);
                }
                catch { }
            }

            if (!dpiSet)
            {
                try
                {
                    // さらに古い OS では System-DPI Aware
                    dpiSet = SetProcessDPIAware();
                }
                catch { }
            }

            // （任意）今の DPI Awareness をデバッグ出力
            try
            {
                int v; GetProcessDpiAwareness(GetCurrentProcess(), out v);
                // 0:Unaware 1:System 2:PerMonitor
                Log.Debug($"[DPI] Awareness={v}", "Startup");
            }
            catch { }

            // 例: Program.cs / Main の最初で
            // Kiritori.Services.Notifications.ToastBootstrapper.Initialize();
            try
            {
                // Toast support is bundled with the executable; legacy extension state is not authoritative.
                Kiritori.Services.Notifications.ToastBootstrapper.Initialize();
            }
            catch (Exception ex)
            {
                Log.Debug("" + ex, "Extensions");
            }

            Debug.Listeners.Add(new TextWriterTraceListener(Console.Out));
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                if (IsKnownUiaDgvBug(e.Exception))
                {
                    Kiritori.Services.Logging.Log.Warn(
                        "Ignored known WinForms UIA/DataGridView bug:\n" + e.Exception, "UIA");
                    return; // 握り潰す
                }
                Kiritori.Services.Logging.Log.Error(e.Exception.ToString(), "Unhandled");
                MessageBox.Show("Unexpected error:\n" + e.Exception.Message, "Kiritori");
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
#if DEBUG
            AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                if (e.Exception is System.Configuration.SettingsPropertyNotFoundException)
                {
                    Kiritori.Services.Logging.Log.Warn(
                        $"SettingsPropertyNotFound: {e.Exception.Message}", "Settings");
                }
            };
#endif
            if (Helpers.PackagedHelper.IsPackaged())
            {
                Log.Info("Running in packaged mode", "Startup");
            }
            var opt = ParseArgs(args);
            Log.Info($"Startup mode: {opt.Mode}, image count: {opt.ImagePaths.Length}", "Startup");
            Mutex mutex;
            bool isNew;
            try { mutex = new Mutex(true, SingleInstance.MutexName, out isNew); }
            finally { Services.Updates.PortableInstaller.ReleaseStartupGate(startupGate); }
            using (mutex)
            {
                if (isNew)
                {
                    // 1) まず待受け開始（Mainより前）
                    SingleInstance.StartServer(null);

                    // 2) Main を作成
                    var main = new MainApplication(opt);

                    EventHandler updateReady = null;
                    updateReady = (sender, eventArgs) =>
                    {
                        Application.Idle -= updateReady;
                        Services.Updates.PortableInstaller.ConfirmStartup();
                        // Announce a recovery only after the update readiness
                        // signal, so an informational dialog cannot time it out.
                        if (recoveredConfigBackup != null)
                            MessageBox.Show(SR.T("Startup.ConfigRecovered", "Kiritori recovered its settings. The original file is kept at:") +
                                Environment.NewLine + recoveredConfigBackup, "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    };
                    Application.Idle += updateReady;

                    // 3) Main ができたらハンドラを登録（キュー分も即消化）
                    SingleInstance.SetHandler(paths =>
                    {
                        if (main != null && main.IsHandleCreated)
                            main.BeginInvoke(new Action(() => main.OpenImagesFromIpc(paths)));
                    });

                    Application.ApplicationExit += (s, e) => SingleInstance.StopServer();
                    try { Application.Run(main); }
                    finally
                    {
                        // A closed preview may still be finalizing a file. Wait before releasing the process
                        // and before a portable update can replace the executable.
                        bool abandoned = false;
                        while (!Views.LiveCapture.LivePreviewWindow.WaitForAllRecorderStopsOnExit(25000))
                        {
                            if (Views.LiveCapture.LivePreviewWindow.WaitForAllRecorderStopsOnExit(0)) break;
                            // The message loop has ended, so each bounded wait
                            // is followed by a decision on the main thread,
                            // never a modal prompt from a recording worker.
                            var choice = MessageBox.Show(
                                SR.T("Shutdown.RecordingStillSaving", "Recordings are still being saved. Keep waiting? Choosing No exits without completing pending recordings."),
                                "Kiritori", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                                MessageBoxDefaultButton.Button1);
                            if (choice == DialogResult.Yes) continue;
                            abandoned = true;
                            Views.LiveCapture.LivePreviewWindow.CancelPendingGifFinalizations();
                            Views.LiveCapture.LivePreviewWindow.WaitForAllRecorderStopsOnExit(2000);
                            break;
                        }
                        if (Views.LiveCapture.LivePreviewWindow.ConsumeUnreportedRecordingFailures() && !abandoned)
                            MessageBox.Show(SR.T("Shutdown.RecordingIncomplete",
                                "A recording could not be saved. Check the recording folder and logs."),
                                "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        var recoveredPaths = Views.LiveCapture.LivePreviewWindow.ConsumeUnreportedRecoveredMp4Paths();
                        if (recoveredPaths.Length > 0)
                            MessageBox.Show(SR.T("Shutdown.RecordingRecoveredPaths",
                                "Completed recordings were saved to these recovery files:") + Environment.NewLine +
                                string.Join(Environment.NewLine, recoveredPaths), "Kiritori",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        Log.Shutdown();
                    }
                }
                else
                {
                    // 既存へ渡して終了（リトライ込み）
                    if (opt.Mode == AppStartupMode.Viewer && opt.ImagePaths.Length > 0)
                        if (SingleInstance.TrySendToExisting(opt.ImagePaths)) return;

                    // 渡すものがない場合は単に終了でもOK
                    return;
                }
            }
            Services.Updates.PortableInstaller.FinishShutdown();
        }
        private static void EarlyExtensionsInit()
        {
            try
            {
                Kiritori.Services.Extensions.ExtensionsPaths.EnsureDirs();
                Kiritori.Services.Extensions.ExtensionsManager.RepairStateIfMissing();

                Kiritori.Services.Logging.Log.Info(
                    "Root=" + Kiritori.Services.Extensions.ExtensionsPaths.Root +
                    "  State=" + Kiritori.Services.Extensions.ExtensionsPaths.StateJson,
                    "Extensions");
            }
            catch (Exception ex) { Log.Warn("Extensions early init failed: " + ex.Message, "Extensions"); }
        }

        private static AppStartupOptions ParseArgs(string[] args)
        {
            var files = (args ?? Array.Empty<string>())
                .Select(a => a?.Trim('"'))
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Where(File.Exists)
                .Where(ImageFileSupport.IsSupportedImagePath)
                .Distinct()
                .ToArray();

            return files.Length > 0
                ? new AppStartupOptions { Mode = AppStartupMode.Viewer, ImagePaths = files }
                : new AppStartupOptions { Mode = AppStartupMode.Normal };
        }
        internal static bool SettingsRecoveredThisLaunch { get; private set; }

        static string HealUserConfig()
        {
            var settings = Kiritori.Properties.Settings.Default;
            try
            {
                if (settings.UpgradeRequired)
                {
                    settings.Upgrade();
                    settings.UpgradeRequired = false;
                    settings.Save();
                }
                return null;
            }
            catch (ConfigurationErrorsException ex)
            {
                var locations = Services.Settings.UserConfigRecovery.GetProviderLocations(settings);
                return Services.Settings.UserConfigRecovery.Recover(ex, locations, () =>
                {
                    settings.Reload();
                    settings.UpgradeRequired = false;
                    settings.Save();
                });
            }
        }
        private static bool IsKnownUiaDgvBug(Exception ex)
        {
            var st = ex?.StackTrace ?? "";
            return ex is NullReferenceException &&
                (st.Contains("DataGridViewCellAccessibleObject.get_FragmentRoot")
                || st.Contains("System.Windows.Forms.DataGridViewCell.DataGridViewCellAccessibleObject"));
        }

    }
    public static class LoggerSettingsLoader
    {
        public static Kiritori.Services.Logging.LoggerOptions LoadFromSettings()
        {
            var o = new Kiritori.Services.Logging.LoggerOptions();
            try
            {
                // ※ Properties.Settings.Default に追加した設定項目を読み取る
                var s = Properties.Settings.Default;
                o.Enabled = s.LogEnabled;
                o.MinLevel = (LogLevel)s.LogMinLevel;
                o.WriteToDebug = s.LogWriteToDebug;
                o.WriteToFile = s.LogWriteToFile;
                o.FilePath = string.IsNullOrEmpty(s.LogFilePath)
                                    ? o.FilePath : s.LogFilePath;
                o.MaxFileSizeBytes = s.LogMaxFileSizeBytes;
                o.MaxRollFiles = s.LogMaxRollFiles;
                o.IncludeTimestamp = s.LogIncludeTimestamp;
                o.IncludeThreadId = s.LogIncludeThreadId;
                o.IncludeProcessId = s.LogIncludeProcessId;
                o.IncludeCategoryTag = s.LogIncludeCategoryTag;
                o.TimestampFormat = string.IsNullOrEmpty(s.LogTimestampFormat)
                                    ? o.TimestampFormat : s.LogTimestampFormat;
            }
            catch { /* 既定値で継続 */ }
            return o;
        }
    }

    #pragma warning disable CS0618
    [ComVisible(true)]
    [Guid("013AE16E-2760-4474-845B-7F47DF556826")]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class MyToastActivator : CommunityToolkit.WinUI.Notifications.NotificationActivator
    {
        public override void OnActivated(string arguments,
                                        CommunityToolkit.WinUI.Notifications.NotificationUserInput userInput,
                                        string appUserModelId) { }
    }
    #pragma warning restore CS0618
}
