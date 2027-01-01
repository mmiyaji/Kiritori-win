using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Configuration;
using System.Xml;
using System.Linq;
using System.Text;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;

internal static class HistoryRetentionProbe
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run(Assembly.LoadFrom(args[0]), args[1]);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException());
            System.Threading.Thread.Sleep(200);
            if (args.Length > 1 && File.Exists(Path.Combine(args[1], "probe.log")))
                foreach (var line in File.ReadAllLines(Path.Combine(args[1], "probe.log")).Where(x => x.Contains("HistoryToIndex error") || x.Contains("HistoryFromIndex error"))) Console.Error.WriteLine(line);
            Environment.ExitCode = 1;
        }
    }

    private static void Run(Assembly app, string temp)
    {
        // Probe logging is also isolated; do not write the installed app's log.
        var logType = app.GetType("Kiritori.Services.Logging.Log", true);
        var options = Activator.CreateInstance(app.GetType("Kiritori.Services.Logging.LoggerOptions", true));
        options.GetType().GetField("FilePath").SetValue(options, Path.Combine(temp, "probe.log"));
        options.GetType().GetField("MinLevel").SetValue(options, Enum.Parse(options.GetType().GetField("MinLevel").FieldType, "Debug"));
        logType.GetMethod("Configure").Invoke(null, new[] { options });
        var mainType = app.GetType("Kiritori.MainApplication", true);
        var snapType = app.GetType("Kiritori.SnapWindow", true);
        var settingsType = app.GetType("Kiritori.Properties.Settings", true);
        var settings = settingsType.GetProperty("Default").GetValue(null, null);
        var limit = settingsType.GetProperty("HistoryLimit");
        settingsType.GetProperty("HistoryIncludeOcr").SetValue(settings, false, null);

        // Supply the history menu without registering tray icons, hotkeys, or application exit handlers.
        var main = FormatterServices.GetUninitializedObject(mainType);
        var history = Path.Combine(temp, "Kiritori", "History");
        var index = Path.Combine(history, "history.index.tsv");
        var actualHistory = (string)mainType.GetField("HistoryTempDir", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        Require(String.Equals(history, actualHistory, StringComparison.OrdinalIgnoreCase), "History root is not isolated");
        using (var menu = new ToolStripMenuItem())
        {
            mainType.GetField("historyToolStripMenuItem", Instance).SetValue(main, menu);
            mainType.GetField("_historyLoaded", Instance).SetValue(main, true);
            try
            {
                limit.SetValue(settings, 0, null);
                Paste(snapType, main, Color.Red);
                Require(!Directory.Exists(history), "Clipboard bitmap with history off wrote to disk");
                Console.WriteLine("PASS: clipboard bitmap remains usable with no history files");

                limit.SetValue(settings, 1, null);
                Call(main, "ApplyCommittedHistoryLimit");
                Paste(snapType, main, Color.Blue);
                var first = GetOnlyHistoryPath(main, index, history);
                Paste(snapType, main, Color.Green);
                var second = GetOnlyHistoryPath(main, index, history);
                limit.SetValue(settings, 0, null); // uncommitted preference draft
                Require(File.Exists(second) && ((IList)Call(main, "GetHistoryEntriesSnapshot")).Count == 1, "Unsaved limit destroyed history");
                limit.SetValue(settings, 1, null); // Cancel restores saved value
                VerifyHistoryLimitDraft(app, settings);
                Console.WriteLine("PASS: unsaved HistoryLimit change does not prune existing images");
                Require(first != second && !File.Exists(first), "Evicted clipboard PNG still exists");
                Console.WriteLine("PASS: clipboard retains exactly one indexed PNG at limit 1");

                var clipboardEntry = ((IList)Call(main, "GetHistoryEntriesSnapshot"))[0];
                VerifyManualDeletion(app, clipboardEntry, second, temp);

                using (var window = (Form)Activator.CreateInstance(snapType, new[] { main }))
                using (var source = new Bitmap(32, 32))
                {
                    var capture = snapType.GetMethod("CaptureFromBitmap", Instance);
                    var method = Enum.Parse(capture.GetParameters()[3].ParameterType, "Capture");
                    capture.Invoke(window, new object[] { source, new Rectangle(0, 0, 32, 32), Point.Empty, method });
                    var firstCapture = GetOnlyHistoryPath(main, index, history, "Capture");
                    capture.Invoke(window, new object[] { source, new Rectangle(0, 0, 32, 32), Point.Empty, method });
                    GetOnlyHistoryPath(main, index, history, "Capture");
                    Require(!File.Exists(firstCapture) && !File.Exists(second), "Evicted PNG still exists after capture");
                }
                Console.WriteLine("PASS: capture evicts the previous indexed capture PNG");

                VerifyProtectedRetention(app, main, menu, settings, snapType, history, index, temp);
                BenchmarkMetadataLoad(main, menu, history, temp);
                VerifyManualOcrResultGuard(app, main, menu, index);
                VerifyHistoryShutdown(app, main, menu, settings, index);
            }
            finally
            {
                ClearMenu(menu);
            }
        }
        VerifyJunctionOwnership(mainType, settings, history, temp);
    }

    private static void VerifyManualOcrResultGuard(Assembly app, object main, ToolStripMenuItem menu, string index)
    {
        var entry = menu.DropDownItems[0].Tag;
        var entryType = entry.GetType();
        var description = entryType.GetField("Description");
        var path = entryType.GetField("Path");
        var bridge = app.GetType("Kiritori.Services.History.HistoryBridge", true);
        var changed = bridge.GetEvent("HistoryChanged");
        int notifications = 0;
        EventHandler handler = delegate { notifications++; };
        changed.AddEventHandler(null, handler);
        try
        {
            Require((bool)Call(main, "TryApplyManualHistoryOcrResult", entry, "manual current"), "Live manual result not applied");
            Require((string)description.GetValue(entry) == "manual current", "Live result not retained");
            var committed = File.ReadAllText(index);
            Require(committed.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("manual current"))), "Live manual result not persisted");
            Require(notifications == 1, "Manual result produced duplicate history notifications");

            // Even a matching path, timestamp and resolution cannot authorize a stale reference.
            var detached = Activator.CreateInstance(entryType);
            foreach (var field in entryType.GetFields())
                if (field.Name != "Thumb") field.SetValue(detached, field.GetValue(entry));
            Require(!(bool)Call(main, "TryApplyManualHistoryOcrResult", detached, "evicted result"), "Detached result accepted");
            Call(main, "RefreshHistoryMenuText", detached);
            Require((string)description.GetValue(detached) == "manual current", "Detached result mutated");

            var previousPath = (string)path.GetValue(entry);
            path.SetValue(entry, previousPath + ".missing-fixture");
            try
            {
                Require(!(bool)Call(main, "TryApplyManualHistoryOcrResult", entry, "deleted result"), "Deleted file result accepted");
            }
            finally { path.SetValue(entry, previousPath); }
            Require((string)description.GetValue(entry) == "manual current", "Rejected result mutated live entry");
            Require(File.ReadAllText(index) == committed && notifications == 1, "Rejected result saved index or raised notification");
        }
        finally { changed.RemoveEventHandler(null, handler); }
        Console.WriteLine("PASS: manual OCR commits live result once, rejects missing/evicted result and duplicate notifications");
    }

    private static readonly ManualResetEventSlim ActiveEntered = new ManualResetEventSlim();
    private static readonly TaskCompletionSource<bool> ActiveRelease = new TaskCompletionSource<bool>();
    private static int WorkedCount;
    private static Task WorkGate(object item)
    {
        Interlocked.Increment(ref WorkedCount);
        ActiveEntered.Set();
        return ActiveRelease.Task;
    }

    private static void VerifyHistoryShutdown(Assembly app, object main, ToolStripMenuItem menu, object settings, string index)
    {
        var entry = menu.DropDownItems[0].Tag;
        var entryType = entry.GetType();
        var description = entryType.GetField("Description");
        var path = entryType.GetField("Path");
        settings.GetType().GetProperty("HistoryIncludeOcr").SetValue(settings, true, null);
        // A deliberately invalid PNG would fault if auto OCR tried to decode it.
        var previousPath = (string)path.GetValue(entry);
        var badPath = Path.Combine(Path.GetDirectoryName(previousPath), "invalid-ocr-fixture.png");
        File.WriteAllText(badPath, "invalid PNG");
        path.SetValue(entry, badPath);
        description.SetValue(entry, "Manual result");
        ((Task)Call(main, "ProcessHistoryOcrAsync", entry)).GetAwaiter().GetResult();
        Require((string)description.GetValue(entry) == "Manual result", "Auto OCR overwrote an existing manual result");
        path.SetValue(entry, previousPath);
        description.SetValue(entry, "shutdown committed");

        var queueType = app.GetType("Kiritori.Services.History.HistoryWorkQueue`1").MakeGenericType(entryType);
        var funcType = typeof(Func<,>).MakeGenericType(entryType, typeof(Task));
        var gate = Delegate.CreateDelegate(funcType, typeof(HistoryRetentionProbe).GetMethod("WorkGate", BindingFlags.Static|BindingFlags.NonPublic));
        var queue = Activator.CreateInstance(queueType, Instance, null, new object[]{ 5, gate, null }, null);
        var mainType = main.GetType();
        mainType.GetField("_historyOcrQueue", Instance).SetValue(main, queue);
        mainType.GetField("_historyDirty", Instance).SetValue(main, true);
        Call(queue, "Enqueue", entry);
        Require(ActiveEntered.Wait(5000), "Queue did not start");
        Call(queue, "Enqueue", menu.DropDownItems[1].Tag);
        try
        {
            var watch = Stopwatch.StartNew();
            Call(main, "StopHistoryWorkAndCommit");
            Require(watch.ElapsedMilliseconds < 2000, "Shutdown blocked on active work");
            Require((int)queueType.GetProperty("PendingCount", Instance).GetValue(queue, null) == 0, "Shutdown retained pending OCR");
            var committed = File.ReadAllText(index);
            Require(committed.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("shutdown committed"))), "Shutdown failed to commit dirty history index");

            description.SetValue(entry, "after-stop ignored");
            mainType.GetField("_historyDirty", Instance).SetValue(main, true);
            Call(main, "StopHistoryWorkAndCommit");
            Require(File.ReadAllText(index) == committed, "Shutdown committed twice");
            Require(!(bool)Call(main, "TryApplyManualHistoryOcrResult", entry, "late manual"), "Shutdown accepted late manual result");
            Call(main, "RefreshHistoryMenuText", entry);
            Require((string)description.GetValue(entry) == "after-stop ignored" && File.ReadAllText(index) == committed,
                "Late manual result mutated entry or rewrote closed index");
            Call(queue, "Enqueue", menu.DropDownItems[2].Tag);
            ((Task)Call(main, "ProcessHistoryOcrAsync", entry)).GetAwaiter().GetResult();
        }
        finally { ActiveRelease.TrySetResult(true); }
        Require(((Task)Call(queue, "WhenIdle")).Wait(5000), "Stopped queue did not become idle");
        Require(WorkedCount == 1, "Stopped queue executed pending or late work");
        Console.WriteLine("PASS: manual OCR is preserved; shutdown cancels pending work, does not wait for active work, commits dirty index once, rejects late work");
    }

    private static bool Protected(object entry)
    { return (bool)entry.GetType().GetField("RetentionProtected", Instance).GetValue(entry); }

    private static int ProtectedCount(object main)
    { return ((IList)Call(main, "GetHistoryEntriesSnapshot")).Cast<object>().Count(Protected); }

    private static void VerifyProtectedRetention(Assembly app, object main, ToolStripMenuItem menu, object settings,
        Type snapType, string history, string index, string temp)
    {
        var mainType = main.GetType();
        var limit = settings.GetType().GetProperty("HistoryLimit");
        var legacy = Path.Combine(history, "20260101_120000000.png");
        var user = Path.Combine(history, "20260101_120000001.png");
        var outside = Path.Combine(temp, "20260101_120000002.png");
        foreach (var path in new[] { legacy, user, outside }) File.WriteAllText(path, "fixture");
        var fields = "\t" + DateTime.Now.Ticks + "\t32\t32\t";
        var returnedPath = Path.Combine(history, "missing-fixture.png");
        var unresolved = returnedPath + "\t" + DateTime.Now.AddDays(1).Ticks + "\t32\t32\t1";
        File.WriteAllLines(index, new[]
        {
            legacy + fields + "1",
            Path.Combine(history, ".", Path.GetFileName(legacy)) + fields + "1",
            user + fields + "0",
            outside + fields + "1",
            unresolved, "malformed fixture", outside + "\t" + DateTime.Now.Ticks + "\tbad\t32\t1\t\tfuture"
        });
        var originalIndex = File.ReadAllText(index);
        ClearMenu(menu);
        mainType.GetField("_historyLoaded", Instance).SetValue(main, false);
        mainType.GetField("_committedHistoryLimit", Instance).SetValue(main, 1);
        Require((bool)Call(main, "EnsureHistoryLoaded"), "Mismatching startup load failed");
        Require(ProtectedCount(main) == 4, "Mismatching startup did not protect all existing metadata");
        Require(File.ReadAllText(index) == originalIndex && File.Exists(legacy) && File.Exists(user) && File.Exists(outside),
            "Startup rewrote index or deleted history");
        Console.WriteLine("PASS: startup config mismatch keeps all records and files without writing index");

        // A clean exit with no captures must persist protection before any
        // external preference reset/increase. Use a fresh synthetic owner.
        using (var exitMenu = new ToolStripMenuItem())
        {
            var exitOwner = FormatterServices.GetUninitializedObject(mainType);
            mainType.GetField("historyToolStripMenuItem", Instance).SetValue(exitOwner, exitMenu);
            mainType.GetField("_committedHistoryLimit", Instance).SetValue(exitOwner, 1);
            Require((bool)Call(exitOwner, "EnsureHistoryLoaded"), "Initial shutdown fixture load failed");
            Call(exitOwner, "StopHistoryWorkAndCommit");
            Require(File.ReadAllText(index).Contains("\tprotected") && File.Exists(legacy), "Shutdown lost startup protection marker");
            ClearMenu(exitMenu);
        }
        using (var restartMenu = new ToolStripMenuItem())
        {
            var increasedOwner = FormatterServices.GetUninitializedObject(mainType);
            mainType.GetField("historyToolStripMenuItem", Instance).SetValue(increasedOwner, restartMenu);
            mainType.GetField("_committedHistoryLimit", Instance).SetValue(increasedOwner, 10);
            Require((bool)Call(increasedOwner, "EnsureHistoryLoaded") && ProtectedCount(increasedOwner) == 4,
                "External limit increase silently removed protection");
            Paste(snapType, increasedOwner, Color.Brown);
            Require(ProtectedCount(increasedOwner) == 4 && ((IList)Call(increasedOwner, "GetHistoryEntriesSnapshot")).Count == 5 && File.Exists(legacy),
                "Capture after external config change lost protected history");
            ClearMenu(restartMenu);
        }
        ClearMenu(menu);
        mainType.GetField("_historyLoaded", Instance).SetValue(main, false);
        Require((bool)Call(main, "EnsureHistoryLoaded") && ProtectedCount(main) == 4,
            "Original owner could not reload durable protection");
        var unresolvedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Call(main, "AddUnresolvedHistoryPaths", unresolvedPaths);
        Require(unresolvedPaths.Contains(outside) && unresolvedPaths.Contains(returnedPath), "Unresolved reference paths did not reach deletion guard");
        Console.WriteLine("PASS: clean shutdown persists markers; external limit change/restart/capture keeps protection and unresolved references");

        // New items use only their own configured quota, without trimming old
        // protected entries, and the seventh-column marker survives reload.
        Paste(snapType, main, Color.Teal);
        var newest = ((IList)Call(main, "GetHistoryEntriesSnapshot"))[0];
        var priorNew = (string)newest.GetType().GetField("Path").GetValue(newest);
        Paste(snapType, main, Color.Purple);
        Require(!File.Exists(priorNew) && ProtectedCount(main) == 4 &&
            ((IList)Call(main, "GetHistoryEntriesSnapshot")).Count == 5, "New quota trimmed protected rows or exceeded limit");
        Require(File.ReadAllText(index).Contains("\tprotected") && File.ReadAllText(index).Contains(unresolved),
            "Protected/unresolved metadata did not persist");
        ClearMenu(menu);
        mainType.GetField("_historyLoaded", Instance).SetValue(main, false);
        Require((bool)Call(main, "EnsureHistoryLoaded") && ProtectedCount(main) == 4,
            "Restart grew protected set");
        Paste(snapType, main, Color.Orange);
        Require(((IList)Call(main, "GetHistoryEntriesSnapshot")).Count == 5 && ProtectedCount(main) == 4 && File.Exists(legacy),
            "Capture after restart changed old protected count");
        Console.WriteLine("PASS: protected flags survive restart; normal new history stays within quota");

        limit.SetValue(settings, 0, null);
        Call(main, "ApplyCommittedHistoryLimit");
        Require(ProtectedCount(main) == 5 && File.Exists(legacy) && ((IList)Call(main, "GetHistoryEntriesSnapshot")).Count == 5,
            "Unconfirmed zero limit deleted protected history");
        limit.SetValue(settings, 150, null);
        Call(main, "ApplyCommittedHistoryLimit");
        var conf = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
        Require(conf.IndexOf("HistoryRetentionProbe", StringComparison.OrdinalIgnoreCase) >= 0, "Unsafe settings config");
        settings.GetType().GetMethod("Save").Invoke(settings, null);
        var before = File.ReadAllText(index);
        var prefType = app.GetType("Kiritori.PrefForm");
        using (var form = (Form)Activator.CreateInstance(prefType))
        {
            prefType.GetProperty("_mainApp", Instance).SetValue(form, main, null);
            form.ShowInTaskbar = false; form.Opacity = 0;
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-20000,-20000);
            form.Show();
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 200) { Application.DoEvents(); Thread.Sleep(2); }
            var number = (NumericUpDown)prefType.GetField("textBoxHistory", Instance).GetValue(form);
            var ordinary = (CheckBox)prefType.GetField("chkOpenMenuOnAppStart", Instance).GetValue(form);
            var oldOrdinary = ordinary.Checked;
            Require(number.Value == 150 && number.Maximum >= 150 && (int)limit.GetValue(settings,null) == 150,
                "Opening Preferences clamped legacy >100 history limit");
            Require(File.ReadAllText(index) == before, "Opening Preferences changed index");
            number.Value = 0;
            ordinary.Checked = !oldOrdinary;
            int asked = 0;
            Require(!(bool)Call(form, "SaveSettingsAndUpdateBaselineCore", (Func<int,int,bool>)((count,next) =>
            {
                asked = count; return false;
            })), "Cancel did not stop settings Save");
            Require(asked == 5 && (int)limit.GetValue(settings,null) == 150 && number.Value == 0 &&
                ordinary.Checked == !oldOrdinary && (bool)prefType.GetField("_isDirty",Instance).GetValue(form) &&
                File.ReadAllText(index) == before && File.Exists(legacy), "Cancel discarded drafts or deleted history");
            Require((bool)Call(form, "SaveSettingsAndUpdateBaselineCore", (Func<int,int,bool>)((count,next) => count == 5 && next == 0)),
                "Confirmed history cleanup did not save");
            Require((int)limit.GetValue(settings,null) == 0 && ((IList)Call(main, "GetHistoryEntriesSnapshot")).Count == 0 &&
                !File.Exists(legacy) && File.Exists(user) && File.Exists(outside),
                "Confirmed trim did not remove only app-owned unreferenced records");
            Require(File.ReadAllText(index).Contains(unresolved) && File.ReadAllText(index).Contains("malformed fixture"),
                "Confirmed cleanup lost unresolved metadata");
            Console.WriteLine("PASS: legacy >100 displayed unchanged; Cancel retains all drafts/files; confirmation removes only known owned history");
        }

        // Simulate a missing file that becomes available again after its raw
        // row has survived the previous writes. Its timestamp, not appended
        // position, controls which older entry is removed.
        File.WriteAllText(returnedPath, "returned fixture");
        var older = Path.Combine(history, "20260101_120000009.png");
        File.WriteAllText(older, "older fixture");
        File.AppendAllText(index, older + fields + "1" + Environment.NewLine);
        ClearMenu(menu);
        mainType.GetField("_historyLoaded", Instance).SetValue(main, false);
        mainType.GetField("_committedHistoryLimit", Instance).SetValue(main, 1);
        Require((bool)Call(main, "EnsureHistoryLoaded"), "Reappeared history load failed");
        var latest = ((IList)Call(main, "GetHistoryEntriesSnapshot"))[0];
        Require((string)latest.GetType().GetField("Path").GetValue(latest) == returnedPath, "Reappeared latest record was treated as oldest");
        limit.SetValue(settings, 1, null);
        Call(main, "ApplyConfirmedHistoryLimit");
        Require(File.Exists(returnedPath) && !File.Exists(older) && ((IList)Call(main, "GetHistoryEntriesSnapshot")).Count == 1,
            "Confirmed trim removed reappeared newer record instead of older");
        Console.WriteLine("PASS: missing row survives save, reappears in timestamp order, and confirmed trim preserves the newer record");
    }

    private static void VerifyJunctionOwnership(Type mainType, object settings, string history, string temp)
    {
        Require(String.Equals(Path.GetFullPath(history), Path.Combine(Path.GetFullPath(temp), "Kiritori", "History"), StringComparison.OrdinalIgnoreCase),
            "Junction fixture must use the isolated history root");
        var backup = history + "-backup";
        var target = Path.Combine(temp, "junction-target");
        Directory.CreateDirectory(target);
        Directory.Move(history, backup);
        bool linked = false;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe",
                "/d /c mklink /J \"" + history + "\" \"" + target + "\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var process = Process.Start(psi))
            {
                Require(process.WaitForExit(5000) && process.ExitCode == 0, "Could not create isolated junction");
            }
            linked = true;
            var name = "20260101_120000010.png";
            var external = Path.Combine(target, name);
            var alias = Path.Combine(history, name);
            File.WriteAllText(external, "outside fixture");
            var owner = mainType.GetMethod("TryGetOwnedHistoryImagePath", BindingFlags.Static | BindingFlags.NonPublic);
            var method = Enum.Parse(owner.GetParameters()[1].ParameterType, "Capture");
            var args = new object[] { alias, method, null };
            Require(!(bool)owner.Invoke(null,args) && args[2] == null, "Junction path passed owned-file classification");
            mainType.GetMethod("SafeDelete", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,new object[]{alias});
            Require(File.Exists(external), "SafeDelete followed a junction");

            var linkedIndex = Path.Combine(target, "history.index.tsv");
            File.WriteAllText(linkedIndex, alias + "\t" + DateTime.Now.Ticks + "\t32\t32\t1" + Environment.NewLine);
            string old = File.ReadAllText(linkedIndex);
            using (var menu = new ToolStripMenuItem())
            {
                var fixture = FormatterServices.GetUninitializedObject(mainType);
                mainType.GetField("historyToolStripMenuItem", Instance).SetValue(fixture, menu);
                mainType.GetField("_committedHistoryLimit", Instance).SetValue(fixture, 0);
                Require((bool)Call(fixture, "EnsureHistoryLoaded"), "Could not read linked history metadata");
                settings.GetType().GetProperty("HistoryLimit").SetValue(settings, 0, null);
                Call(fixture, "ApplyConfirmedHistoryLimit");
                Require(ProtectedCount(fixture) == 1 && File.Exists(external) && File.ReadAllText(linkedIndex) == old,
                    "Retention modified data through a junction");
                ClearMenu(menu);
            }
            Console.WriteLine("PASS: junction path is not app-owned; cleanup preserves linked image and metadata");
        }
        finally
        {
            if (linked && Directory.Exists(history))
            {
                Require((File.GetAttributes(history) & FileAttributes.ReparsePoint) != 0, "Refusing to remove non-junction");
                Directory.Delete(history, false);
            }
            Directory.Move(backup, history);
        }
    }

    private static void VerifyHistoryLimitDraft(Assembly app, object settings)
    {
        var prefType = app.GetType("Kiritori.PrefForm", true);
        var pref = FormatterServices.GetUninitializedObject(prefType);
        var limit = settings.GetType().GetProperty("HistoryLimit");
        var unrelated = settings.GetType().GetProperty("LivePreviewShowStats");
        var oldUnrelated = unrelated.GetValue(settings, null);
        var config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
        Require(config.IndexOf("HistoryRetentionProbe", StringComparison.OrdinalIgnoreCase) >= 0,
            "Refusing settings write outside isolated probe config");
        byte[] backup = File.Exists(config) ? File.ReadAllBytes(config) : null;
        try
        {
            using (var number = new NumericUpDown())
            {
                prefType.GetField("textBoxHistory", Instance).SetValue(pref, number);
                Call(pref, "ConfigureHistoryLimitDraft");
                int saved = (int)limit.GetValue(settings, null);
                Require(number.Value == saved, "HistoryLimit draft not initialized");
                number.Value = saved == 0 ? 10 : 0;
                Require((bool)Call(pref, "HasHistoryLimitDraftChanges"), "HistoryLimit draft not dirty");
                Require((int)limit.GetValue(settings, null) == saved, "HistoryLimit draft leaked to Settings");
                unrelated.SetValue(settings, !(bool)oldUnrelated, null);
                settings.GetType().GetMethod("Save").Invoke(settings, null);
                var xml = new XmlDocument();
                xml.Load(config);
                var node = xml.SelectSingleNode("//setting[@name='HistoryLimit']/value");
                Require(node != null && node.InnerText == saved.ToString(), "Unrelated full save persisted the uncommitted limit");
                Console.WriteLine("PASS: actual HistoryLimit numeric draft survives an unrelated full settings save without leaking");
            }
        }
        finally
        {
            unrelated.SetValue(settings, oldUnrelated, null);
            if (backup != null) File.WriteAllBytes(config, backup);
            else if (File.Exists(config)) File.Delete(config);
        }
    }

    private static void BenchmarkMetadataLoad(object main, ToolStripMenuItem menu, string history, string temp)
    {
        Directory.CreateDirectory(history);
        var small = Path.Combine(temp, "small-fixture.png");
        var large = Path.Combine(temp, "4k-fixture.png");
        using (var b = new Bitmap(640, 360)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.Teal); b.Save(small, System.Drawing.Imaging.ImageFormat.Png); }
        using (var b = new Bitmap(3840, 2160)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.SteelBlue); b.Save(large, System.Drawing.Imaging.ImageFormat.Png); }
        var lines = new List<string>();
        for (int i = 0; i < 100; i++)
        {
            bool isLarge = i < 6;
            var path = Path.Combine(history, "bench-" + i + ".png");
            File.Copy(isLarge ? large : small, path);
            string description = i == 0 ? "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes("OCR: JP\nline2")) : "";
            lines.Add(path + "\t" + DateTime.Now.Ticks + "\t" + (isLarge ? 3840 : 640) + "\t" + (isLarge ? 2160 : 360) + "\t0" + description);
        }
        File.WriteAllLines(Path.Combine(history, "history.index.tsv"), lines);
        main.GetType().GetField("_committedHistoryLimit", Instance).SetValue(main, 100);
        var thumbMethod = main.GetType().GetMethod("CreateThumb", BindingFlags.Static | BindingFlags.NonPublic);

        Func<bool, double> measure = delegate(bool eager)
        {
            ClearMenu(menu); // cleanup outside measured startup
            var sw = Stopwatch.StartNew();
            Require((bool)Call(main, "LoadHistoryFromIndex"), "metadata load failed");
            Require(menu.DropDownItems.Count == 100, "expected 100 metadata records");
            foreach (ToolStripMenuItem item in menu.DropDownItems)
            {
                var he = item.Tag;
                var thumb = he.GetType().GetField("Thumb");
                Require(thumb.GetValue(he) == null, "metadata load decoded a bitmap");
                if (!eager) continue;
                var path = (string)he.GetType().GetField("Path").GetValue(he);
                // Equivalent to previous SafeLoadImageForThumb + CreateThumb,
                // full detached source bitmap, then 64px frame and tray item.
                using (var fs = File.OpenRead(path))
                using (var img = Image.FromStream(fs, false, false))
                using (var copy = new Bitmap(img))
                {
                    var frame = (Bitmap)thumbMethod.Invoke(null, new object[] { copy, 64, 64, Color.Transparent });
                    thumb.SetValue(he, frame);
                    item.Image = frame;
                }
            }
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        };

        measure(true); // warm JIT and filesystem cache
        measure(false);
        var lazy = new List<double>(); var old = new List<double>();
        for (int i = 0; i < 3; i++) { lazy.Add(measure(false)); old.Add(measure(true)); }
        Require(menu.DropDownItems.Cast<ToolStripMenuItem>().Any(item =>
            (string)item.Tag.GetType().GetField("Description").GetValue(item.Tag) == "OCR: JP\nline2"), "OCR text did not reload");
        lazy.Sort(); old.Sort();
        Console.WriteLine("PASS: metadata-only load, OCR index text round-trip");
        Console.WriteLine("BENCH warm 100 PNG (6x4K,94x640x360), median of 3: metadata=" + lazy[1].ToString("F1")
            + " ms, equivalent old eager decode=" + old[1].ToString("F1") + " ms");
        Console.WriteLine("BENCH runs metadata=" + String.Join(",", lazy.Select(x => x.ToString("F1")))
            + " eager=" + String.Join(",", old.Select(x => x.ToString("F1"))));
    }

    private static void VerifyManualDeletion(Assembly app, object entry, string ownedPath, string temp)
    {
        var prefType = app.GetType("Kiritori.PrefForm", true);
        var classify = prefType.GetMethod("GetHistoryFileToRecycle", BindingFlags.Static | BindingFlags.NonPublic);
        Require(classify != null, "Build Kiritori with manual history deletion before running this probe");
        var retainedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var arguments = new[] { entry, retainedPaths };
        Require((string)classify.Invoke(null, arguments) == ownedPath, "Manual deletion would orphan the clipboard PNG");

        retainedPaths.Add(ownedPath);
        Require(classify.Invoke(null, arguments) == null, "Manual deletion would recycle a retained duplicate");
        retainedPaths.Clear();

        var externalPath = Path.Combine(temp, Path.GetFileName(ownedPath));
        File.Copy(ownedPath, externalPath);
        var external = Activator.CreateInstance(entry.GetType());
        entry.GetType().GetField("Path").SetValue(external, externalPath);
        var method = entry.GetType().GetField("Method");
        method.SetValue(external, method.GetValue(entry));
        Require(classify.Invoke(null, new[] { external, retainedPaths }) == null,
            "Manual deletion would recycle an external file");

        entry.GetType().GetField("Path").SetValue(external, ownedPath);
        method.SetValue(external, Enum.Parse(method.FieldType, "Path"));
        Require(classify.Invoke(null, new[] { external, retainedPaths }) == null,
            "Manual deletion would recycle a user file opened from the history directory");
        Console.WriteLine("PASS: manual deletion selects only unreferenced, app-owned clipboard PNGs");
    }

    private static void ClearMenu(ToolStripMenuItem menu)
    {
        while (menu.DropDownItems.Count > 0)
        {
            var item = menu.DropDownItems[0];
            menu.DropDownItems.RemoveAt(0);
            if (item.Image != null) item.Image.Dispose();
            item.Dispose();
        }
    }

    private static void Paste(Type snapType, object main, Color color)
    {
        using (var window = (Form)Activator.CreateInstance(snapType, new[] { main }))
        {
            using (var source = new Bitmap(32, 32))
            {
                source.SetPixel(3, 4, color);
                Call(window, "SetImageFromClipboard", source);
            }
            using (var image = (Bitmap)Call(window, "GetCurrentBitmapClone"))
            {
                Require(image.GetPixel(3, 4).ToArgb() == color.ToArgb(), "Clipboard bitmap was blank or prematurely disposed");
            }
        }
    }

    private static string GetOnlyHistoryPath(object main, string index, string directory, string method = "Clipboard")
    {
        var entries = (IList)Call(main, "GetHistoryEntriesSnapshot");
        Require(entries.Count == 1, "Expected one history entry");
        var entry = entries[0];
        var path = (string)entry.GetType().GetField("Path").GetValue(entry);
        Require(entry.GetType().GetField("Method").GetValue(entry).ToString() == method, "Incorrect history load method");
        var lines = File.ReadAllLines(index);
        Require(lines.Length == 1 && lines[0].Split('\t')[0] == path, "Index does not match the retained PNG: path=" + path + " lines=" + String.Join("|", lines));
        Require(File.Exists(path) && Directory.GetFiles(directory, "*.png").Length == 1, "Expected exactly one saved PNG");
        return path;
    }

    private static object Call(object target, string method, params object[] args)
    {
        return target.GetType().GetMethod(method, Instance).Invoke(target, args);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
