using System;
using System.Collections;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

internal static class LogTabRegressionProbe
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Type buffer;
    private static MethodInfo add;
    private static object info, debug, warn, error;
    private static int Batches(Form form) => (int)Field(form, "_logRenderBatches");
    private static object Field(object obj, string key) => obj.GetType().GetField(key, All).GetValue(obj);
    private static void Set(object obj, string key, object value) => obj.GetType().GetProperty(key, All).SetValue(obj, value);
    private static object Get(object obj, string key) => obj.GetType().GetProperty(key, All).GetValue(obj);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Pump(int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(2); }
    }
    private static void Until(Func<bool> condition, string message)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < 8000) Pump(20);
        Require(condition(), message);
    }
    private static void Add(object level, string message) => add.Invoke(null, new[] { (object)DateTime.Now, level, message });
    private static void SelectLevel(ComboBox combo, string level)
    {
        int index = combo.FindStringExact(level);
        Require(index >= 0, "Missing level: " + level);
        combo.SelectedIndex = index;
    }
    private static int CountText(string text, string term)
    {
        int count=0, offset=0;
        while ((offset = text.IndexOf(term, offset, StringComparison.Ordinal)) >= 0) { count++; offset += term.Length; }
        return count;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Type log = null;
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            log = assembly.GetType("Kiritori.Services.Logging.Log", true);
            var options = Activator.CreateInstance(assembly.GetType("Kiritori.Services.Logging.LoggerOptions", true));
            options.GetType().GetField("WriteToFile").SetValue(options, false);
            options.GetType().GetField("WriteToDebug").SetValue(options, false);
            options.GetType().GetField("Enabled").SetValue(options, true);
            buffer = assembly.GetType("Kiritori.Services.Logging.LogViewSharedBuffer", true);
            add = buffer.GetMethod("Add", All);
            var levelType = add.GetParameters()[1].ParameterType;
            info = Enum.Parse(levelType, "Info"); debug = Enum.Parse(levelType, "Debug");
            warn = Enum.Parse(levelType, "Warn"); error = Enum.Parse(levelType, "Error");
            options.GetType().GetField("MinLevel").SetValue(options, info);
            log.GetMethod("Configure", All).Invoke(null, new[] { options });
            assembly.GetType("Kiritori.Services.Logging.LogViewSharedSink", true).GetMethod("EnsureRegistered", All).Invoke(null, null);
            var sr = assembly.GetType("Kiritori.Helpers.SR", true);
            sr.GetMethod("SetCulture", All).Invoke(null, new object[] { "en" });
            var settings = assembly.GetType("Kiritori.Properties.Settings", true).GetProperty("Default", All).GetValue(null, null);
            Set(settings, "LogViewLevel", "Warn"); Set(settings, "LogViewAutoScroll", false);
            Set(settings, "LogEnabled", true); Set(settings, "LogMinLevel", 2);
            settings.GetType().GetMethod("Save", All).Invoke(settings, null);

            var oldTop = (bool)Get(settings, "AlwaysOnTop");
            using (var form = (Form)Activator.CreateInstance(assembly.GetType("Kiritori.PrefForm", true)))
            {
                // Exercise the real preferences window without placing a visible probe on the user's desktop.
                form.ShowInTaskbar = false; form.Opacity = 0;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.Size = new Size(940, 700);
                form.Show(); Pump(350);
                var tabs = (TabControl)Field(form, "tabControl");
                var logs = (TabPage)Field(form, "tabLogs");
                var general = (TabPage)Field(form, "tabGeneral");
                var box = (RichTextBox)Field(form, "_rtbLog");
                var display = (ComboBox)Field(form, "_cmbLogLevel");
                var capture = (ComboBox)Field(form, "_cmbCaptureLogLevel");
                var auto = (CheckBox)Field(form, "_chkAutoScroll");
                var search = (TextBox)Field(form, "_txtLogSearch");
                var pause = (Button)Field(form, "_btnPauseLog");
                var clear = (Button)Field(form, "_btnClear");
                var timer = (System.Windows.Forms.Timer)Field(form, "_logRefreshTimer");
                var copy = form.GetType().GetMethod("GetLogCopyText", All);
                string currentLevel() => log.GetMethod("GetCurrentOptions", All).Invoke(null, null).GetType()
                    .GetField("MinLevel").GetValue(log.GetMethod("GetCurrentOptions", All).Invoke(null, null)).ToString();

                Require(display.Text == "WARN" && capture.Text == "INFO" && !auto.Checked, "Legacy settings did not load separately.");
                tabs.SelectedTab = general; Pump(100);
                int before = Batches(form);
                Add(info, "test-info"); Add(warn, "test-warn");
                Pump(250);
                Require(!timer.Enabled && Batches(form) == before, "Hidden log tab rendered a record.");
                tabs.SelectedTab = logs;
                Until(() => box.Text.Contains("test-warn"), "Log activation did not render the shared buffer.");
                Require(!box.Text.Contains("test-info") && timer.Enabled, "Display filter not independent.");

                // Real logger emits through the shared sink exactly once; display controls never change capture.
                SelectLevel(display, "TRACE");
                Require(currentLevel() == "Info", "Display choice changed recording level.");
                Until(() => box.Text.Contains("test-info"), "Display filter failed to render historical info.");
                log.GetMethod("Info", All).Invoke(null, new object[] { "single-sink-record", "Probe" });
                Until(() => box.Text.Contains("single-sink-record"), "Real logger did not feed the shared ring.");
                Require(CountText(box.Text, "single-sink-record") == 1, "Logger record duplicated.");
                SelectLevel(capture, "TRACE");
                Require(currentLevel() == "Trace" && display.Text == "TRACE", "Capture level did not update independently.");
                log.GetMethod("Debug", All).Invoke(null, new object[] { "debug-captured", "Probe" });
                Until(() => box.Text.Contains("debug-captured"), "Selected recording level did not capture debug.");
                SelectLevel(capture, "OFF");
                log.GetMethod("Error", All).Invoke(null, new object[] { "off-should-not-capture", "Probe", null });
                Pump(250);
                Require(!box.Text.Contains("off-should-not-capture"), "OFF recorded a new message.");
                SelectLevel(capture, "INFO");

                // Persist an explicit log setting without saving another tab's unsaved draft.
                Set(settings, "AlwaysOnTop", !oldTop);
                SelectLevel(display, "DEBUG");
                Require((bool)Get(settings, "AlwaysOnTop") == !oldTop, "Changing display lost unrelated draft.");
                var property = ((ApplicationSettingsBase)settings).Properties["AlwaysOnTop"];
                var persisted = property.Provider.GetPropertyValues(((ApplicationSettingsBase)settings).Context,
                    new SettingsPropertyCollection { property });
                Require((bool)persisted["AlwaysOnTop"].PropertyValue == oldTop, "Changing display saved unrelated draft.");
                Set(settings, "AlwaysOnTop", oldTop);

                search.Text = "SINGLE-SINK";
                Until(() => box.Text.Contains("single-sink-record") && !box.Text.Contains("test-info"), "Case-insensitive search failed.");
                box.Select(box.Text.IndexOf("single-sink-record", StringComparison.Ordinal), "single-sink-record".Length);
                Require((string)copy.Invoke(form, null) == "single-sink-record", "Copy selection is incorrect.");
                box.Select(0,0);
                Require((string)copy.Invoke(form, null) == box.Text, "Copy-all is incorrect.");

                pause.PerformClick(); Pump(30);
                before = Batches(form);
                string frozen = box.Text;
                Add(warn, "paused-new");
                search.Text = "paused";
                Pump(300);
                Require(!timer.Enabled && box.Text == frozen && Batches(form) == before, "Paused view rendered or changed text.");
                pause.PerformClick();
                Until(() => box.Text.Contains("paused-new"), "Resume failed.");
                Require(Batches(form) == before + 1, "Resume should apply one batch.");
                pause.PerformClick();
                clear.PerformClick();
                Require(box.TextLength == 0, "Clear view did not clear.");
                Add(warn, "fresh-after-clear");
                search.Text = "";
                pause.PerformClick();
                Until(() => box.Text.Contains("fresh-after-clear"), "Resume after clear did not append.");
                Require(!box.Text.Contains("paused-new") && !box.Text.Contains("single-sink-record"), "Cleared records resurrected.");
                tabs.SelectedTab = general; Pump(80);
                before = Batches(form);
                Add(error, "hidden-after-clear"); Pump(200);
                Require(Batches(form) == before && !timer.Enabled, "Hidden view continued drawing.");
                tabs.SelectedTab = logs;
                Until(() => box.Text.Contains("hidden-after-clear"), "Reactivation did not catch up.");
                Require(!box.Text.Contains("paused-new") && Batches(form) == before + 1, "Reactivation duplicated or resurrected old logs.");

                form.WindowState = FormWindowState.Minimized;
                Pump(80);
                before = Batches(form);
                Add(info, "minimized-late"); Pump(250);
                Require(!timer.Enabled && Batches(form) == before, "Minimized view kept drawing.");
                form.WindowState = FormWindowState.Normal;
                Until(() => box.Text.Contains("minimized-late"), "Restored view did not catch up.");
                Require(Batches(form) == before + 1, "Restore rendered multiple batches.");

                before = Batches(form);
                for (int i=0; i<300; i++) Add(info, "burst-" + i.ToString("D4"));
                Until(() => box.Text.Contains("burst-0299"), "Burst did not reach view.");
                Require(Batches(form) == before + 1 && CountText(box.Text, "burst-") == 300, "Visible burst was not one batch.");

                // Verify cursor wrap and incremental removal against the actual RichTextBox lengths.
                clear.PerformClick();
                search.Text = "ring-";
                for (int i=0; i<10000; i++) Add(info, "ring-" + i.ToString("D5"));
                Until(() => box.Text.Contains("ring-09999"), "Full ring was not rendered.");
                Require(CountText(box.Text, "ring-") == 10000 && box.Text.Contains("ring-00000"), "Ring capacity mismatch.");
                box.Select(box.Text.IndexOf("ring-00100", StringComparison.Ordinal), "ring-00100".Length);
                box.ScrollToCaret();
                for (int i=10000; i<10020; i++) Add(info, "ring-" + i.ToString("D5"));
                Until(() => box.Text.Contains("ring-10019"), "Ring wrap did not catch up.");
                Console.WriteLine("WRAP count="+CountText(box.Text, "ring-")+" chars="+box.TextLength+" text="+box.Text.Length+" head="+box.Text.Substring(0,Math.Min(150,box.Text.Length)).Replace("\r","<CR>").Replace("\n","<LF>"));
                Require(CountText(box.Text, "ring-") == 10000 && !box.Text.Contains("ring-00000") && box.Text.Contains("ring-00020"),
                    "Incremental eviction kept stale rows or removed wrong text.");

                Require(box.SelectedText == "ring-00100", "Incremental eviction changed the reader selection.");

                foreach (var culture in new[] { "en", "ja" })
                {
                    sr.GetMethod("SetCulture", All).Invoke(null, new object[] { culture });
                    form.Width = 680; form.Height = 500; Pump(200);
                    Require(display.AccessibleName == (culture == "en" ? "Display filter" : "表示レベル"),
                        "Localized accessible name didn't switch.");
                    foreach (var control in new Control[] { display, capture, search, pause, clear, auto, box })
                    {
                        var bounds = logs.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                        Require(control.Visible && logs.ClientRectangle.Contains(bounds), "Narrow log control clipped: " + control.Name + " " + bounds + " " + logs.ClientRectangle);
                    }
                }
            }
            Console.WriteLine("PASS: real PrefForm log activation, independent collection/filter, typed prefs and draft isolation, search/copy payload, pause/resume/clear, hidden and visible batching, 10k ring wrap, JA/EN narrow geometry.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
        finally { if (log != null) try { log.GetMethod("Shutdown", All).Invoke(null, null); } catch { } }
    }
}
