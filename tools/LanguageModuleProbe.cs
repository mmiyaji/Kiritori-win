using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class LanguageModuleProbe
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string English = "Include Beta releases";
    private const string Japanese = "ベータ版も更新対象にする";
    private const string StaleJapanese = "ダータ版も更新対象にする";
    private const string Key = "Update.IncludePrereleases";

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var assembly = Assembly.LoadFrom(args[0]);
            DisableLog(assembly);
            var localization = assembly.GetType("Kiritori.Helpers.SatelliteBootstrapper", true);
            var sr = assembly.GetType("Kiritori.Helpers.SR", true);
            var read = localization.GetMethod("ReadJapanese", Static);
            var version = assembly.GetName().Version;
            byte[] payload;
            using (var stream = assembly.GetManifestResourceStream("Kiritori.i18n.ja.Kiritori.resources.dll"))
            using (var memory = new MemoryStream())
            {
                Require(stream != null, "Japanese resources are not embedded.");
                stream.CopyTo(memory);
                payload = memory.ToArray();
            }

            Require(!assembly.GetManifestResourceNames().Any(name =>
                name.EndsWith(".lang_ja.json", StringComparison.OrdinalIgnoreCase)),
                "Built-in Japanese is still a downloadable extension.");
            Require(Read(read, payload, version)[Key] == Japanese, "Exact embedded Japanese string differs.");
            ExpectRejected(read, payload, new Version(0, 0, 0, 0));
            ExpectRejected(read, new byte[] { 1, 2, 3, 4 }, version);

            if (args.Length > 1 && args[1] == "stale")
            {
                var stale = (byte[])payload.Clone();
                ReplaceUnique(stale, Encoding.UTF8.GetBytes(Japanese), Encoding.UTF8.GetBytes(StaleJapanese));
                Require(Read(read, stale, version)[Key] == StaleJapanese,
                    "Stale fixture must have the same assembly identity and remain valid.");
                var appDir = Path.GetDirectoryName(args[0]);
                foreach (var dir in new[] { Path.Combine(appDir, "ja"), Path.Combine(appDir, "i18n", "ja") })
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(Path.Combine(dir, "Kiritori.resources.dll"), stale);
                }
            }

            // Actual application UI strings must not bind to any sidecar or
            // an unrelated culture, nor require a download after EN startup.
            var setCulture = sr.GetMethod("SetCulture", Static);
            var text = sr.GetMethod("T", Static, null, new[] { typeof(string) }, null);
            Action<string> set = culture => setCulture.Invoke(null, new object[] { culture });
            Func<string, string> get = key => (string)text.Invoke(null, new object[] { key });
            localization.GetMethod("Init", Static).Invoke(null, null);
            Require((bool)localization.GetProperty("JapaneseAvailable", Static).GetValue(null, null),
                "Japanese resources could not be loaded.");
            set("en");
            Require(get(Key) == English, "English text is incorrect.");
            set("fr-FR");
            Require(get(Key) == English && Thread.CurrentThread.CurrentUICulture.Name == "en",
                "Unsupported language did not fall back to English.");
            set("ja-JP");
            Require(get(Key) == Japanese && Thread.CurrentThread.CurrentUICulture.Name == "ja",
                "Japanese alias used stale or missing strings.");
            Require((string)sr.GetMethod("T", Static, null, new[] { typeof(string), typeof(string) }, null)
                .Invoke(null, new object[] { "missing.test.key", "Fallback" }) == "Fallback",
                "Missing translation did not use explicit fallback.");
            set("en");
            Require(get(Key) == English, "JA to EN switch did not restore neutral English.");

            // Drive the same ComboBox event the person uses. The probe
            // executable has its own user.config path, not Kiritori.exe's.
            var settingsType = assembly.GetType("Kiritori.Properties.Settings", true);
            var settings = settingsType.GetProperty("Default", Static).GetValue(null, null);
            var uiCulture = settingsType.GetProperty("UICulture");
            var save = settingsType.GetMethod("Save", Instance);
            var reload = settingsType.GetMethod("Reload", Instance);
            var original = (string)uiCulture.GetValue(settings, null);
            try
            {
                uiCulture.SetValue(settings, "ja-JP", null);
                save.Invoke(settings, null);
                set("ja-JP");
                var prefType = assembly.GetType("Kiritori.PrefForm", true);
                using (var form = (Form)Activator.CreateInstance(prefType))
                {
                    var combo = (ComboBox)prefType.GetField("cmbLanguage", Instance).GetValue(form);
                    Require(combo.Items.Count == 2 && combo.SelectedIndex == 1,
                        "Built-in language list or saved Japanese alias is incorrect.");
                    // Create the actual HWND without showing or activating a user window.
                    var handle = form.Handle;
                    Require(handle != IntPtr.Zero && !form.Visible, "Probe must remain hidden.");
                    prefType.GetMethod("PrefForm_LoadAsync", Instance).Invoke(form, new object[] { form, EventArgs.Empty });
                    prefType.GetMethod("SafeApplyTextsAndLayout", Instance).Invoke(form, null);
                    var label = (Label)prefType.GetField("labelLanguage", Instance).GetValue(form);
                    var japaneseLabel = get("Text.Language");
                    Require(label.Text == japaneseLabel, "Initial Japanese label is incorrect.");
                    var dirty = prefType.GetField("_isDirty", Instance);
                    Require(!(bool)dirty.GetValue(form), "New preferences form is dirty.");
                    combo.SelectedIndex = 0;
                    WaitForLanguageChange(form, prefType);
                    var englishLabel = get("Text.Language");
                    Require(englishLabel != japaneseLabel && label.Text == englishLabel,
                        "Visible language label did not update to English.");
                    Require(!(bool)dirty.GetValue(form), "Language-only selection triggered unsaved changes.");
                    combo.SelectedIndex = 1;
                    WaitForLanguageChange(form, prefType);
                    Require(label.Text == japaneseLabel && !(bool)dirty.GetValue(form),
                        "Japanese label or clean preference state did not update.");
                    // The current Advanced tab builds its shell separately from
                    // data. Exercise both production activation stages.
                    var tabs = (TabControl)prefType.GetField("tabControl", Instance).GetValue(form);
                    var advanced = (TabPage)prefType.GetField("tabAdvanced", Instance).GetValue(form);
                    tabs.SelectedTab = advanced;
                    if (!(bool)prefType.GetField("_advancedBuilt", Instance).GetValue(form))
                        prefType.GetMethod("PreparePageStep", Instance).Invoke(form, new object[] { advanced });
                    var grid = (DataGridView)prefType.GetField("_gridSettings", Instance).GetValue(form);
                    // A hidden fixture must initialize the native grid/binding context
                    // that a real visible tab creates automatically.
                    var gridHandle = grid.Handle;
                    grid.BindingContext = form.BindingContext ?? new BindingContext();
                    prefType.GetMethod("ActivatePageData", Instance).Invoke(form, new object[] { advanced });
                    var rows = (System.Collections.IEnumerable)prefType.GetField("_rows", Instance).GetValue(form);
                    Require(rows != null, "Advanced activation did not populate settings.");
                    var rowNames = rows.Cast<object>().Select(row => (string)row.GetType().GetProperty("Name").GetValue(row, null)).ToList();
                    Require(!rowNames.Contains("UICulture") && rowNames.Contains("AlwaysOnTop"),
                        "Advanced grid exposes language or lost an ordinary setting.");
                    var unrelated = settingsType.GetProperty("AlwaysOnTop");
                    var persisted = (bool)unrelated.GetValue(settings, null);
                    unrelated.SetValue(settings, !persisted, null);
                    combo.SelectedIndex = 0;
                    WaitForLanguageChange(form, prefType);
                    Require((bool)dirty.GetValue(form), "An unrelated draft was not tracked after language selection.");
                    var tracker = assembly.GetType("Kiritori.Services.Settings.SettingsDirtyTracker", true);
                    var baselineMap = prefType.GetField("_baselineMap", Instance).GetValue(form);
                    object[] diffArgs = { 6, 0, baselineMap };
                    tracker.GetMethod("FormatSettingsDiff", Static).Invoke(null, diffArgs);
                    Require((int)diffArgs[1] == 1, "Language appeared in the unsaved settings diff.");
                    Require((bool)unrelated.GetValue(settings, null) == !persisted,
                        "Language switch discarded an unsaved unrelated setting.");
                    Require(get(Key) == English && (string)uiCulture.GetValue(settings, null) == "en",
                        "English selection did not switch and persist.");
                    combo.SelectedIndex = 1;
                    WaitForLanguageChange(form, prefType);
                    Require(get(Key) == Japanese && (string)uiCulture.GetValue(settings, null) == "ja",
                        "Japanese selection did not switch and persist.");
                    reload.Invoke(settings, null);
                    Require((string)uiCulture.GetValue(settings, null) == "ja",
                        "Japanese selection did not survive a settings reload.");
                    Require((bool)unrelated.GetValue(settings, null) == persisted,
                        "Language switch silently saved an unrelated draft setting.");
                    Require(combo.Items.Count == 2, "Language list changed after switching.");
                }
                // Exercise image/capture form resource lookups too. Even the
                // valid stale sidecar must not be loaded into this AppDomain.
                using (var snap = (Form)Activator.CreateInstance(assembly.GetType("Kiritori.SnapWindow", true), new object[] { null }))
                using (var screen = (Form)Activator.CreateInstance(assembly.GetType("Kiritori.ScreenWindow", true),
                    new object[] { null, (Func<int>)(() => 96) }))
                {
                    Require(snap.Icon != null && screen.Icon != null, "Neutral form resources are missing.");
                }
                Require(!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Kiritori.resources"),
                    "A language satellite was loaded as executable assembly.");
            }
            finally
            {
                uiCulture.SetValue(settings, original, null);
                save.Invoke(settings, null);
            }

            Console.WriteLine("PASS: " + version + " " + (args.Length > 1 ? args[1] : "bare") +
                " embedded identity, EN/JA switching, stale sidecar rejection, settings roundtrip");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException());
            return 1;
        }
    }

    private static void WaitForLanguageChange(Form form, Type prefType)
    {
        var pending = prefType.GetField("_pendingLanguageCulture", Instance);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (pending.GetValue(form) != null && watch.ElapsedMilliseconds < 10000)
        {
            Application.DoEvents(); // Test fixture only; production never pumps input.
            Thread.Sleep(1);
        }
        Require(pending.GetValue(form) == null, "Queued language change did not finish.");
    }

    private static void DisableLog(Assembly assembly)
    {
        var optionsType = assembly.GetType("Kiritori.Services.Logging.LoggerOptions", true);
        var options = Activator.CreateInstance(optionsType);
        optionsType.GetField("Enabled").SetValue(options, false);
        assembly.GetType("Kiritori.Services.Logging.Log", true)
            .GetMethod("Configure", Static).Invoke(null, new[] { options });
    }

    private static Dictionary<string, string> Read(MethodInfo method, byte[] bytes, Version expected)
    {
        using (var memory = new MemoryStream(bytes, false))
            return (Dictionary<string, string>)method.Invoke(null, new object[] { memory, expected });
    }

    private static void ExpectRejected(MethodInfo method, byte[] bytes, Version expected)
    {
        try { Read(method, bytes, expected); }
        catch (TargetInvocationException ex)
        {
            if (ex.InnerException is InvalidDataException || ex.InnerException is BadImageFormatException)
                return;
            throw;
        }
        throw new InvalidOperationException("Malformed or wrong-version satellite was accepted.");
    }

    private static void ReplaceUnique(byte[] bytes, byte[] before, byte[] after)
    {
        Require(before.Length == after.Length, "Stale fixture must be equal length.");
        var offset = -1;
        for (var i = 0; i <= bytes.Length - before.Length; i++)
        {
            var matches = true;
            for (var j = 0; j < before.Length; j++)
            {
                if (bytes[i + j] == before[j]) continue;
                matches = false;
                break;
            }
            if (!matches) continue;
            Require(offset < 0, "Stale fixture string was found twice.");
            offset = i;
        }
        Require(offset >= 0, "Stale fixture string was not found.");
        Buffer.BlockCopy(after, 0, bytes, offset, after.Length);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
