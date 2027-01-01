using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class AnnotationIconLifetimeProbe
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static object Field(object obj, string name) => obj.GetType().GetField(name, All).GetValue(obj);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, All).Invoke(obj, args);
    private static void Need(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Pump(int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(1); }
    }
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
    private static uint Gdi()
    {
        using (var process = Process.GetCurrentProcess()) return GetGuiResources(process.Handle, 0);
    }
    private static bool Dead(Image image)
    {
        try { int unused = image.Width; return false; }
        catch (ArgumentException) { return true; }
        catch (ObjectDisposedException) { return true; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static void VerifyUserConfig(string config, Environment.SpecialFolder appDataFolder, string prefix)
    {
        var full = Path.GetFullPath(config);
        var root = Path.GetFullPath(Environment.GetFolderPath(appDataFolder)).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        Need(full.StartsWith(root, StringComparison.OrdinalIgnoreCase), "Config is outside its expected app data directory");
        Need(Path.GetFileName(full).Equals("user.config", StringComparison.OrdinalIgnoreCase), "Unexpected user config filename");
        // LocalFileSettingsProvider shortens long executable names to 25 characters.
        // Require the exact truncated QA executable basename AND its independent
        // URL evidence hash directory, not a loose search of the entire path.
        var versionDirectory = Path.GetDirectoryName(full);
        var evidence = Path.GetFileName(Path.GetDirectoryName(versionDirectory));
        var expected = prefix + "_Url_";
        Need(evidence.StartsWith(expected, StringComparison.OrdinalIgnoreCase) &&
            evidence.Length > expected.Length, "User config is not scoped to the QA executable evidence");
    }

    private static void VerifyIsolatedConfiguration()
    {
        const string expectedEntry = "AnnotationIconLifetimeProbe.exe";
        var entry = Path.GetFullPath(Assembly.GetEntryAssembly().Location);
        string processPath;
        using (var process = Process.GetCurrentProcess()) processPath = process.MainModule.FileName;
        var appConfig = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        var effectiveAppConfig = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None).FilePath;
        var local = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
        var roaming = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoaming).FilePath;
        Console.WriteLine("Config isolation: entry={0}", entry);
        Console.WriteLine("Config isolation: process={0}", processPath);
        Console.WriteLine("Config isolation: app={0}", appConfig);
        Console.WriteLine("Config isolation: effective={0}", effectiveAppConfig);
        Console.WriteLine("Config isolation: local={0}", local);
        Console.WriteLine("Config isolation: roaming={0}", roaming);
        Need(Path.GetFileName(entry).Equals(expectedEntry, StringComparison.OrdinalIgnoreCase) &&
            SamePath(entry, processPath), "Probe is not its own isolated executable");
        Need(SamePath(appConfig, entry + ".config") && SamePath(effectiveAppConfig, entry + ".config"),
            "Probe does not own its application configuration");
        string stem = Path.GetFileNameWithoutExtension(expectedEntry);
        string prefix = stem.Substring(0, Math.Min(25, stem.Length));
        VerifyUserConfig(local, Environment.SpecialFolder.LocalApplicationData, prefix);
        VerifyUserConfig(roaming, Environment.SpecialFolder.ApplicationData, prefix);
        Need(!SamePath(local, roaming), "Local/roaming config unexpectedly alias each other");
        Console.WriteLine("PASS QA executable, app config and local/roaming user config isolated");
    }

    private sealed class Fixture
    {
        internal readonly string Name;
        internal readonly Button Button;
        internal readonly ContextMenuStrip Menu;
        internal readonly int Count;
        internal Image[] Current = new Image[0];

        internal Fixture(Form snap, string name, string button, string menu, int count)
        {
            Name = name;
            Button = (Button)Field(snap, button);
            Menu = (ContextMenuStrip)Field(snap, menu);
            Count = count;
        }

        internal void Reopen()
        {
            Need(Button.Visible && Button.Enabled, Name + " button unavailable");
            Button.PerformClick();
            Pump(15);
            Need(Menu.Visible, Name + " menu failed to open");
            var images = Menu.Items.OfType<ToolStripMenuItem>()
                .Select(item => item.Image).Where(image => image != null).ToArray();
            Need(images.Length == Count, Name + " icon count " + images.Length + " != " + Count);
            Need(images.All(image => !Dead(image)), Name + " menu references disposed image");
            Need(Current.All(Dead), Name + " previous menu image alive after reopening");
            // The new images, not the disposed old images, must be retained until
            // the next open/owner close.
            Current = images;
            Menu.Hide();
            Pump(10);
            Need(!Menu.Visible && Current.All(image => !Dead(image)), Name + " image lifetime ended on menu hide");
        }
    }

    [STAThread] private static int Main(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            VerifyIsolatedConfiguration();
            // Check the guard on its own without creating windows or loading the app.
            if (args.Length == 1 && args[0] == "--check-config") return 0;
            Need(args.Length == 1 && Path.GetFileName(args[0]).Equals("Kiritori.exe", StringComparison.OrdinalIgnoreCase),
                "Expected candidate Kiritori.exe path");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var asm = Assembly.LoadFrom(args[0]);
            var loggerOptions = Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions", true));
            loggerOptions.GetType().GetField("Enabled").SetValue(loggerOptions, false);
            asm.GetType("Kiritori.Services.Logging.Log", true).GetMethod("Configure").Invoke(null, new[] { loggerOptions });
            var snapType = asm.GetType("Kiritori.SnapWindow", true);
            var toolType = snapType.GetNestedType("AnnotationTool", All);
            var settingsType = asm.GetType("Kiritori.Properties.Settings", true);
            var settings = settingsType.GetProperty("Default", All).GetValue(null, null);
            var theme = settingsType.GetProperty("UiTheme", All);
            var themeBefore = theme.GetValue(settings, null);
            Fixture[] fixtures = null;
            Exception failure = null;
            try
            {
                theme.SetValue(settings, "Light", null);
                using (var snap = (Form)Activator.CreateInstance(snapType, new object[] { null }))
                {
                    var area = Screen.PrimaryScreen.WorkingArea;
                    snap.StartPosition = FormStartPosition.Manual;
                    snap.Location = new Point(area.Left + 42, area.Top + 42);
                    var source = new Bitmap(400, 220);
                    using (var g = Graphics.FromImage(source)) g.Clear(Color.CadetBlue);
                    Call(snap, "SetImageAndResetZoom", source, null);
                    snap.Shown += (sender, e) => snap.BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            Call(snap, "EnterAnnotationMode");
                            Pump(50);
                            var rectangle = Enum.Parse(toolType, "Rectangle");
                            Call(snap, "SetAnnotationTool", rectangle);
                            var shape = Call(snap, "CreateAnnotationShape", rectangle, new Point(25, 25), new Point(100, 85));
                            Call(snap, "FinalizeCreatedAnnotation", shape);
                            Pump(30);
                            fixtures = new[]
                            {
                                new Fixture(snap, "Tools", "_annotationToolPickerButton", "_annotationToolPickerMenu", 5),
                                new Fixture(snap, "Style", "_annotationStyleButton", "_annotationStyleMenu", 2),
                                new Fixture(snap, "Color", "_annotationColorMenuButton", "_annotationColorMenu", 12),
                                new Fixture(snap, "Overflow", "_annotationClearButton", "_annotationOverflowMenu", 1)
                            };
                            // Warm all WinForms menus and both renderers before measuring.
                            foreach (string mode in new[] { "Light", "Dark", "Light" })
                            {
                                theme.SetValue(settings, mode, null);
                                foreach (var fixture in fixtures) fixture.Reopen();
                            }
                            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                            uint baseline = Gdi(), largest = baseline;
                            for (int i = 0; i < 24; i++)
                            {
                                theme.SetValue(settings, i < 12 ? "Light" : "Dark", null);
                                foreach (var fixture in fixtures) fixture.Reopen();
                                largest = Math.Max(largest, Gdi());
                            }
                            Pump(40);
                            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                            uint final = Gdi();
                            Console.WriteLine("PASS 24 reopen cycles x 4 menus; all 20 pending/current bitmap ownership transitions verified per cycle");
                            Console.WriteLine("GDI warmed = {0}, peak = {1}, final = {2}", baseline, largest, final);
                            Need(final <= baseline + 12, "Sustained GDI growth after repeated menu opening");
                        }
                        catch (Exception ex) { failure = ex; }
                        finally { snap.Close(); }
                    }));
                    Application.Run(snap);
                    if (failure != null) throw failure;
                    Need(fixtures != null && fixtures.SelectMany(f => f.Current).All(Dead),
                        "Last menu previews not disposed with owner");
                    Need(fixtures.All(f => f.Menu.IsDisposed), "Menu survived owner close");
                    Console.WriteLine("PASS all final current preview bitmaps and menus disposed on owner close");
                }
            }
            finally { theme.SetValue(settings, themeBefore, null); }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }
}
