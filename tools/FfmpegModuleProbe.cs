using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Diagnostics;

// Standalone reflection probe of the actual Release/x64 assembly, in a
// disposable portable root. Only hidden test controls; never launch the installed application.
internal static class FfmpegModuleProbe
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Type Manager, StateType, ItemType, Locator, SettingType;
    static object Manifest;
    static string Archive, ExternalExe, VerifierExe;
    static int Passed;
    static object Call(Type t, string name, params object[] args)
    {
        var m = t.GetMethods(All).Single(x => x.Name == name && x.GetParameters().Length == args.Length);
        try { return m.Invoke(null, args); }
        catch (TargetInvocationException e) { throw e.InnerException; }
    }
    static object Prop(object target, string name) => target.GetType().GetProperty(name, All).GetValue(target);
    static void Set(object target, string name, object value) => target.GetType().GetProperty(name, All).SetValue(target, value);
    static object State() => Call(StateType, "Load");
    static IDictionary Items(object s) => (IDictionary)Prop(s, "Items");
    static void Save(object s) => Call(StateType, "SaveState", s);
    static string DirectoryPath() => (string)Call(Manager, "GetInstallDir", "ffmpeg");
    static bool Installed() => (bool)Call(Manager, "IsInstalled", "ffmpeg");
    static string Await(object task) { ((Task)task).GetAwaiter().GetResult(); return (string)Prop(task, "Result"); }
    static void Assert(bool result, string detail) { if (!result) throw new Exception(detail); }
    static void Check(string name, Action action) { action(); Console.WriteLine("PASS " + name); Passed++; }
    static void ExpectFailure(Action action) { try { action(); } catch (Exception) { return; } throw new Exception("expected failure"); }
    public class CancelProgress<T> : IProgress<T>
    {
        private readonly CancellationTokenSource cts;
        private readonly string stage;
        public CancelProgress(CancellationTokenSource ct, string stage) { cts = ct; this.stage = stage; }
        public void Report(T value)
        {
            if ((string)value.GetType().GetField("Phase", All).GetValue(value) == stage) cts.Cancel();
        }
    }
    static string InstallOffline(CancellationToken ct, object progress = null, string archive = null) =>
        Await(Call(Manager, "InstallPinnedArchiveAsync", Manifest, archive ?? Archive, progress, ct));
    static string Resolve() => (string)Call(Locator, "Resolve", false, null);
    static void WaitUi(Func<bool> predicate, string phase = "refresh")
    {
        var sw = Stopwatch.StartNew();
        while (!predicate() && sw.Elapsed.TotalSeconds < 10)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
        Assert(predicate(), "UI operation did not settle: " + phase);
    }
    static object Progress(string phase, int percent)
    {
        var t = Manager.GetNestedType("DownloadProgress", All);
        var value = Activator.CreateInstance(t);
        t.GetField("Phase", All).SetValue(value, phase);
        t.GetField("Percent", All).SetValue(value, percent);
        return value;
    }
    // A real STA message loop is required for asynchronous WinForms card
    // continuations; DoEvents alone does not own a stable UI thread context.
    static void RunHiddenUiLoop(Action action)
    {
        Exception failure = null;
        using (var context = new ApplicationContext())
        using (var timer = new System.Windows.Forms.Timer { Interval = 1 })
        {
            timer.Tick += (_, __) =>
            {
                timer.Stop();
                try { action(); }
                catch (Exception error) { failure = error; }
                finally { context.ExitThread(); }
            };
            timer.Start();
            Application.Run(context);
        }
        if (failure != null) throw failure;
    }
    static void CheckHiddenModuleUi(Assembly asm)
    {
        var pref = asm.GetType("Kiritori.PrefForm", true);
        using (var form = (Form)Activator.CreateInstance(pref))
        {
            var handle = form.Handle;
            Assert(!form.Visible, "preferences fixture must be hidden");
            var busy = pref.GetField("_extensionsBusy", All);
            var refresh = pref.GetMethod("ReloadExtensionsIntoGrid", All);
            // Use the production lazy card shell and data activation, with real
            // control handles but no shown or activated preference window.
            var tabs = (TabControl)pref.GetField("tabControl", All).GetValue(form);
            var extensions = (TabPage)pref.GetField("tabExtensions", All).GetValue(form);
            tabs.SelectedTab = extensions;
            var sw = Stopwatch.StartNew();
            if (!(bool)pref.GetField("_extensionsBuilt", All).GetValue(form))
                pref.GetMethod("PreparePageStep", All).Invoke(form, new object[] { extensions });
            var cards = (TableLayoutPanel)pref.GetField("_moduleCards", All).GetValue(form);
            var refreshButton = (Button)pref.GetField("_btnExtRefresh", All).GetValue(form);
            var cardHandle = cards.Handle;
            pref.GetMethod("ActivatePageData", All).Invoke(form, new object[] { extensions });
            Assert(sw.Elapsed.TotalSeconds < 2 && (bool)busy.GetValue(form), "extension refresh did not hand digest validation to a worker");
            Assert(!refreshButton.Enabled && cards.Controls.Count == 0, "actions enabled during initial validation");
            refresh.Invoke(form, null); // Repeat clicks cannot start a competing refresh.
            WaitUi(() => !(bool)busy.GetValue(form), "initial card load");
            var rows = ((IEnumerable)pref.GetField("_extRows", All).GetValue(form)).Cast<object>().ToList();
            var views = ((IEnumerable)pref.GetField("_moduleViews", All).GetValue(form)).Cast<object>().ToList();
            Assert(rows.Count == 1 && (bool)Prop(rows[0], "Installed") && (bool)Prop(rows[0], "HasManagedSelection"), "actual managed row mismatch");
            Assert(views.Count == 1 && cards.Controls.Count == 1, "bound FFmpeg card missing");
            var view = views[0];
            var viewType = view.GetType();
            Assert(ReferenceEquals(viewType.GetField("Row", All).GetValue(view), rows[0]), "card not bound to current verified row");
            var primary = (Button)viewType.GetField("Primary", All).GetValue(view);
            var toggle = (Button)viewType.GetField("Toggle", All).GetValue(view);
            var more = (Button)viewType.GetField("More", All).GetValue(view);
            var reinstall = (ToolStripMenuItem)viewType.GetField("Reinstall", All).GetValue(view);
            var open = (ToolStripMenuItem)viewType.GetField("OpenFolder", All).GetValue(view);
            var uninstall = (ToolStripMenuItem)viewType.GetField("Uninstall", All).GetValue(view);
            var actionable = pref.GetMethod("GetActionableRow", All);
            Assert(toggle.Enabled && more.Enabled && reinstall.Enabled && open.Enabled && uninstall.Enabled &&
                ReferenceEquals(actionable.Invoke(form, new[] { rows[0] }), rows[0]), "verified card actions unavailable");
            refresh.Invoke(form, null);
            Assert((bool)busy.GetValue(form), "second refresh did not enter operation gate");
            Assert(!refreshButton.Enabled && !primary.Enabled && !toggle.Enabled && !more.Enabled &&
                !reinstall.Enabled && !open.Enabled && !uninstall.Enabled &&
                actionable.Invoke(form, new[] { rows[0] }) == null, "stale actions enabled during digest validation");
            WaitUi(() => !(bool)busy.GetValue(form), "repeated card refresh");
            Assert(actionable.Invoke(form, new[] { rows[0] }) == null, "disposed card row became actionable after refresh");
            Assert(toggle.IsDisposed && more.IsDisposed, "outdated card controls were retained");
            refresh.Invoke(form, null);
            Assert((bool)busy.GetValue(form), "final refresh did not enter operation gate");
            form.Dispose(); // No stale continuation may use disposed cards.
            WaitUi(() => !(bool)busy.GetValue(form), "disposed card refresh");
        }
        var dialogType = asm.GetType("Kiritori.Services.Extensions.ExtDownloadDialog", true);
        var dialog = (Form)Activator.CreateInstance(dialogType, All, null, new[] { Manifest }, null);
        using (dialog)
        using (var cts = new CancellationTokenSource())
        {
            var handle = dialog.Handle;
            Assert(!dialog.Visible, "installer fixture must be hidden");
            var working = dialogType.GetField("_working", All);
            working.SetValue(dialog, true);
            dialogType.GetField("_cts", All).SetValue(dialog, cts);
            var bar = (ProgressBar)dialogType.GetField("_bar", All).GetValue(dialog);
            var cancel = (Button)dialogType.GetField("_btnCancel", All).GetValue(dialog);
            var status = (Label)dialogType.GetField("_lblStatus", All).GetValue(dialog);
            var update = dialogType.GetMethod("UpdateProgress", All);
            update.Invoke(dialog, new[] { Progress("download", 43) });
            Assert(bar.Style == ProgressBarStyle.Continuous && bar.Value == 43, "download progress");
            foreach (var phase in new[] {"verify","extract","activate"})
            {
                update.Invoke(dialog, new[] { Progress(phase, 100) });
                Assert(bar.Style == ProgressBarStyle.Marquee, "phase should be indeterminate: " + phase);
            }
            dialogType.GetMethod("RequestCancel", All).Invoke(dialog, null);
            Assert(cts.IsCancellationRequested && !cancel.Enabled && bar.Style == ProgressBarStyle.Marquee, "cancel state");
            string cancelling = status.Text;
            update.Invoke(dialog, new[] { Progress("download", 90) });
            Assert(status.Text == cancelling && !cancel.Enabled && bar.Style == ProgressBarStyle.Marquee, "late progress overwrote cancellation");
            var close = new FormClosingEventArgs(CloseReason.UserClosing, false);
            dialogType.GetMethod("OnFormClosing", All).Invoke(dialog, new object[] { close });
            Assert(close.Cancel, "modal closed before transaction completion");
            working.SetValue(dialog, false);
            dialogType.GetField("_cts", All).SetValue(dialog, null);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--binary-input-proof")
        {
            using (var input = Console.OpenStandardInput())
            using (var bytes = new MemoryStream())
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                input.CopyTo(bytes);
                Console.WriteLine(bytes.Length + ":" + BitConverter.ToString(hash.ComputeHash(bytes.ToArray())));
            }
            return 0;
        }
        // Probe self as deliberately non-H264-capable PE, without launching UI.
        if (args.Length > 0 && args[0] == "-hide_banner")
        {
            if (args[1] == "-version") Console.WriteLine("ffmpeg version fake-test");
            else if (args[1] == "-encoders") Console.WriteLine(" V..... mpeg4");
            return 0;
        }
        try
        {
            if (args.Length < 5 || args.Length > 6) throw new ArgumentException("assembly archive externalExe verifier mode [legacyDir]");
            var root = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            if (!root.Contains("module-probe-")) throw new Exception("Disposable test root required.");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new System.Globalization.CultureInfo("en-US");
            Archive = Path.GetFullPath(args[1]); ExternalExe = Path.GetFullPath(args[2]); VerifierExe = Path.GetFullPath(args[3]);
            bool offline = args[4] == "offline";
            var asm = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var optionsType = asm.GetType("Kiritori.Services.Logging.LoggerOptions", true);
            var logOptions = Activator.CreateInstance(optionsType);
            optionsType.GetField("Enabled").SetValue(logOptions, false);
            asm.GetType("Kiritori.Services.Logging.Log", true).GetMethod("Configure", All).Invoke(null, new[] { logOptions });
            Manager = asm.GetType("Kiritori.Services.Extensions.ExtensionsManager", true);
            StateType = asm.GetType("Kiritori.Services.Extensions.ExtensionState", true);
            ItemType = StateType.GetNestedType("Item", All);
            Locator = asm.GetType("Kiritori.Services.Recording.FfmpegLocator", true);
            SettingType = asm.GetType("Kiritori.Properties.Settings", true);
            var paths = asm.GetType("Kiritori.Services.Extensions.ExtensionsPaths", true);
            var actualRoot = (string)paths.GetProperty("Root", All).GetValue(null);
            Assert(Path.GetFullPath(actualRoot).TrimEnd('\\') == root.TrimEnd('\\'), "Unexpected managed root");
            Manifest = ((IEnumerable)Call(Manager, "LoadRepoManifests")).Cast<object>().Single();
            var expectedBuild = (string)Prop(Manifest, "UpstreamBuild");
            var expectedVersion = (string)Prop(Manifest, "Version");
            int expectedRevision = (int)Prop(Manifest, "PackageRevision");
            var retired = ((IEnumerable)Call(asm.GetType("Kiritori.Services.Extensions.ExtensionsEmbedded", true), "LoadEmbedded")).Cast<object>().SingleOrDefault(m => (bool)Prop(m, "Retired"));
            var legacyManifest = retired ?? Manifest;
            var legacyVersion = (retired == null || args.Length == 6) ? (string)Prop(legacyManifest, "LegacyVersion") : null;
            var legacyExe = retired != null && args.Length == 6 ? Path.Combine(args[5], "ffmpeg.exe") : ExternalExe;
            Assert(!string.IsNullOrWhiteSpace(expectedBuild) && expectedRevision > 0, "official manifest identity");

            Check("built-in toast available through bare application assembly", () => {
                var toast = asm.GetType("Kiritori.Services.Notifications.ToastRuntime", true);
                Assert((bool)Call(toast, "EnsureAvailable", null, false), "built-in toast unavailable");
                Assert(AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "CommunityToolkit.WinUI.Notifications"), "toast dependency not loaded");
            });
            Check("typed version 8.10 > 8.9; revision independent", () => {
                var t = asm.GetType("Kiritori.Services.Extensions.ModuleVersion", true);
                var method = t.GetMethod("TryParse", All);
                object[] a = { "8.9.0", 2, null }, b = { "8.10.0", 1, null }, c = { "8.9.0", 1, null };
                Assert((bool)method.Invoke(null, a) && (bool)method.Invoke(null, b) && (bool)method.Invoke(null, c), "parse");
                Assert((int)t.GetMethod("CompareTo").Invoke(b[2], new[]{a[2]}) > 0 && (int)t.GetMethod("CompareTo").Invoke(a[2], new[]{c[2]}) > 0, "compare");
            });
            Check("stale adjacent and local catalog ignored; no language install rows", () => {
                foreach (var dir in new[] { "manifests", "ThirdPartyManifests" })
                {
                    Directory.CreateDirectory(Path.Combine(root, dir));
                    File.WriteAllText(Path.Combine(root, dir, "ffmpeg.json"), "{\"id\":\"ffmpeg\",\"version\":\"1.0.0\"}");
                    File.WriteAllText(Path.Combine(root, dir, "lang_ja.json"), "{\"id\":\"lang_ja\",\"kind\":\"satellite\"}");
                }
                var m = ((IEnumerable)Call(Manager, "LoadRepoManifests")).Cast<object>().Single();
                Assert((string)Prop(m, "UpstreamBuild") == expectedBuild && (string)Prop(m, "Version") == expectedVersion && (int)Prop(m, "PackageRevision") == expectedRevision, "official pin");
            });
            Check("malformed authoritative manifest fails closed instead of falling back", () => {
                var embedded = asm.GetType("Kiritori.Services.Extensions.ExtensionsEmbedded", true);
                const string resource = "Kiritori.ThirdPartyManifests.ffmpeg.json";
                foreach (var invalid in new[] { "{", "null", "{}" })
                using (var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(invalid)))
                {
                    try { Call(embedded, "ParseManifest", stream, resource); }
                    catch (InvalidDataException) { continue; }
                    throw new Exception("invalid authoritative manifest was accepted");
                }
                ExpectFailure(() => Call(embedded, "ParseManifest", null, resource));
                string resourceName = asm.GetManifestResourceNames().Single(n => n.EndsWith(".ThirdPartyManifests.ffmpeg.json"));
                using (var stream = asm.GetManifestResourceStream(resourceName))
                    Assert((string)Prop(Call(embedded, "ParseManifest", stream, resourceName), "UpstreamBuild") == expectedBuild, "valid official resource rejected");
            });
            Check("legacy language state removed without touching disk; exact old FFmpeg pin migrates if declared", () => {
                var state = State();
                string legacy = null;
                if (!string.IsNullOrEmpty(legacyVersion))
                {
                    legacy = Path.Combine(root, "bin", "ffmpeg", legacyVersion);
                    Directory.CreateDirectory(legacy);
                    File.Copy(legacyExe, Path.Combine(legacy, "ffmpeg.exe"));
                    File.Copy(Path.Combine(Path.GetDirectoryName(legacyExe), "LICENSE.txt"), Path.Combine(legacy, "LICENSE.txt"));
                    var ff = Activator.CreateInstance(ItemType);
                    Set(ff, "Installed", true); Set(ff, "Enabled", true); Set(ff, "Version", legacyVersion); Set(ff, "Location", legacy);
                    Items(state)["ffmpeg"] = ff;
                }
                Items(state)["lang_ja"] = Activator.CreateInstance(ItemType);
                Save(state);
                Directory.CreateDirectory(Path.Combine(root, "i18n", "ja"));
                var untouched = Path.Combine(root, "i18n", "ja", "keep.txt");
                File.WriteAllText(untouched, "preserve");
                Call(Manager, "RepairStateIfMissing");
                Assert(!Items(State()).Contains("lang_ja") && File.ReadAllText(untouched) == "preserve", "language cleanup");
                if (legacy != null)
                    {
                    var item = Items(State())["ffmpeg"];
                    Assert((bool)Prop(item, "Installed") && (int)Prop(item, "PackageRevision") == (int)Prop(legacyManifest, "PackageRevision") &&
                        (string)Prop(item, "UpstreamBuild") == (string)Prop(legacyManifest, "UpstreamBuild"), "legacy migration");
                    if (retired != null)
                        Assert((bool)Call(Manager, "RequiresSecurityUpgrade", "ffmpeg") && DirectoryPath() == null && Resolve() == null, "retired executable still selected");
                    else Assert(Installed() && DirectoryPath() == legacy, "legacy selection");
                }
                else Assert(!Installed(), "unexpected inferred managed installation");
            });
            Check("pinned " + (offline ? "offline" : "HTTPS") + " transaction verifies and activates binary", () => {
                string path = offline ? InstallOffline(CancellationToken.None) : Await(Call(Manager, "InstallAsync", Manifest, null, CancellationToken.None));
                Assert(path == DirectoryPath() && Installed() && File.Exists(Path.Combine(path, "ffmpeg.exe")), "activation");
                if (!string.IsNullOrEmpty(legacyVersion)) Assert(Directory.Exists(Path.Combine(root, "bin", "ffmpeg", legacyVersion)), "legacy previous preserved");
            });
            Check("binary stdin preserves exact PNG bytes under concurrent BOM starts and restores console encoding", () => {
                var inputHelper = asm.GetType("Kiritori.Helpers.BinaryProcessInput", true);
                var original = Console.InputEncoding;
                try
                {
                    Console.InputEncoding = new System.Text.UTF8Encoding(true);
                    byte[] png;
                    using (var bitmap = new System.Drawing.Bitmap(13, 17))
                    using (var stream = new MemoryStream())
                    {
                        using (var graphics = System.Drawing.Graphics.FromImage(bitmap)) graphics.Clear(System.Drawing.Color.Blue);
                        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                        png = stream.ToArray();
                    }
                    string expected;
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                        expected = png.Length + ":" + BitConverter.ToString(hash.ComputeHash(png));
                    var probeExe = Assembly.GetExecutingAssembly().Location;
                    var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() => {
                        using (var child = new Process { StartInfo = new ProcessStartInfo(probeExe, "--binary-input-proof") {
                            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true } })
                        {
                            Assert((bool)Call(inputHelper, "Start", child), "binary process start failed");
                            child.StandardInput.BaseStream.Write(png, 0, png.Length);
                            child.StandardInput.Close();
                            var text = child.StandardOutput.ReadToEndAsync();
                            if (!child.WaitForExit(10000)) { child.Kill(); throw new Exception("binary process timeout"); }
                            Assert(child.ExitCode == 0 && text.GetAwaiter().GetResult().Trim() == expected, "binary input changed");
                        }
                    })).ToArray();
                    Task.WaitAll(tasks);
                    Assert(Console.InputEncoding.CodePage == 65001 && Console.InputEncoding.GetPreamble().Length == 3, "concurrent starts did not restore encoding");
                    using (var missing = new Process { StartInfo = new ProcessStartInfo(Path.Combine(root, Guid.NewGuid().ToString("N") + ".exe")) {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true } })
                        ExpectFailure(() => Call(inputHelper, "Start", missing));
                    Assert(Console.InputEncoding.CodePage == 65001 && Console.InputEncoding.GetPreamble().Length == 3, "failed start did not restore encoding");
                }
                finally { Console.InputEncoding = original; }
            });
            Check("managed exact selected binary records MP4 and GIF with original and BOM input encoding", () => {
                string exe = Resolve();
                Assert(exe == Path.Combine(DirectoryPath(), "ffmpeg.exe"), "wrong recorder selection");
                using (var hash = System.Security.Cryptography.SHA256.Create())
                using (var stream = File.OpenRead(exe))
                    Assert(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") == (string)((IDictionary)Prop(Prop(Manifest, "Install"), "FileSha256"))["ffmpeg.exe"], "managed hash");
                var recType = asm.GetType("Kiritori.Services.Recording.FfmpegPipeRecorder", true);
                var optType = asm.GetType("Kiritori.Services.Recording.FfmpegPipeOptions", true);
                var originalEncoding = Console.InputEncoding;
                try
                {
                    foreach (var encodingLabel in new[] { "original", "utf8-bom" })
                    {
                        var expectedEncoding = encodingLabel == "original" ? originalEncoding : new System.Text.UTF8Encoding(true);
                        Console.InputEncoding = expectedEncoding;
                        Assert(Console.InputEncoding.GetPreamble().SequenceEqual(expectedEncoding.GetPreamble()), "test input preamble mismatch");
                        foreach (var kind in new[] { "Mp4", "Gif" })
                        {
                            if (kind == "Gif" && retired == null) continue;
                            var path = Path.Combine(root, "managed-proof-" + encodingLabel + "." + kind.ToLowerInvariant());
                            var opt = Activator.CreateInstance(optType);
                            optType.GetField("OutputPath").SetValue(opt, path);
                            optType.GetField("Width").SetValue(opt, 33);
                            optType.GetField("Height").SetValue(opt, 31);
                            optType.GetField("Fps").SetValue(opt, 10);
                            optType.GetField("FfmpegPath").SetValue(opt, exe);
                            var kindField = optType.GetField("Kind");
                            kindField.SetValue(opt, Enum.Parse(kindField.FieldType, kind));
                            using (var rec = (IDisposable)Activator.CreateInstance(recType, opt))
                            using (var bitmap = new System.Drawing.Bitmap(33,31))
                            {
                                using (var g = System.Drawing.Graphics.FromImage(bitmap)) g.Clear(System.Drawing.Color.Red);
                                try
                                {
                                    recType.GetMethod("Start").Invoke(rec, new object[] { null, null });
                                    Assert(Console.InputEncoding.CodePage == expectedEncoding.CodePage &&
                                        Console.InputEncoding.GetPreamble().SequenceEqual(expectedEncoding.GetPreamble()), "console input encoding changed");
                                    recType.GetMethod("UpdateLatestFrame").Invoke(rec, new object[] { bitmap });
                                    WaitUi(() => (int)recType.GetField("_writtenFrames", All).GetValue(rec) >= 3);
                                    ((Task)recType.GetMethod("StopAsync").Invoke(rec, new object[] { 10000 })).GetAwaiter().GetResult();
                                }
                                catch (Exception error)
                                {
                                    Console.Error.WriteLine("Recorder failure " + kind + " / " + encodingLabel + ": " + error.GetBaseException());
                                    Console.Error.WriteLine(recType.GetField("_stderrBuf", All).GetValue(rec));
                                    throw;
                                }
                            }
                            Assert(new FileInfo(path).Length > 0, "recording empty");
                            if (kind == "Mp4")
                            {
                                var bytes = File.ReadAllBytes(path);
                                var text = System.Text.Encoding.ASCII.GetString(bytes);
                                Assert(text.IndexOf("moov", StringComparison.Ordinal) >= 0 && text.IndexOf("moov", StringComparison.Ordinal) < text.IndexOf("mdat", StringComparison.Ordinal), "missing faststart");
                            }
                            var psi = new ProcessStartInfo(VerifierExe, "-hide_banner -xerror -i \"" + path + "\" -f null -") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                            using (var process = Process.Start(psi))
                            {
                                var output = process.StandardError.ReadToEndAsync();
                                if (!process.WaitForExit(15000)) { process.Kill(); throw new Exception("decode timeout"); }
                                Assert(process.ExitCode == 0 && output.GetAwaiter().GetResult().Contains(kind == "Mp4" ? "Video: h264" : "Video: gif"), "diagnostic decode failed");
                            }
                        }
                    }
                }
                finally { Console.InputEncoding = originalEncoding; }
            });
            Check("hidden module UI refresh gate, verified card, modal progress and cancel state", () => RunHiddenUiLoop(() => CheckHiddenModuleUi(asm)));
            Check("locked state prevents uninstall without moving or deleting active bytes", () => {
                string before = DirectoryPath(), statePath = Path.Combine(root, "state", "extensions.json");
                var beforeState = File.ReadAllBytes(statePath);
                var beforeDirs = Directory.GetDirectories(Path.Combine(root, "bin", "ffmpeg")).OrderBy(x=>x).ToArray();
                using (var exclusiveDeleteLock = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    ExpectFailure(() => Call(Manager, "Uninstall", "ffmpeg"));
                Assert(DirectoryPath() == before && Installed() && File.Exists(Path.Combine(before, "ffmpeg.exe")), "uninstall failure detached active payload");
                Assert(beforeState.SequenceEqual(File.ReadAllBytes(statePath)), "uninstall failure changed durable state");
                Assert(beforeDirs.SequenceEqual(Directory.GetDirectories(Path.Combine(root, "bin", "ffmpeg")).OrderBy(x=>x)), "uninstall failure moved active directory");
            });
            Check("explicit uninstall survives startup repair with retained historical legacy pin; reinstall works", () => {
                var before = DirectoryPath();
                if (!string.IsNullOrEmpty(legacyVersion))
                {
                    var legacy = Path.Combine(root, "bin", "ffmpeg", legacyVersion);
                    Assert((string)Prop(Items(State())["ffmpeg"], "PreviousLocation") == legacy, "legacy upgrade predecessor");
                }
                Call(Manager, "Uninstall", "ffmpeg");
                var tombstone = Items(State())["ffmpeg"];
                Assert(tombstone != null && !(bool)Prop(tombstone, "Installed") && !(bool)Prop(tombstone, "Enabled") &&
                    Prop(tombstone, "Location") == null && Prop(tombstone, "PreviousLocation") == null, "durable uninstall record");
                Call(StateType, "InvalidateCache");
                Call(Manager, "RepairStateIfMissing");
                Assert(!Installed() && DirectoryPath() == null && !(bool)Call(Manager, "HasManagedSelection"), "startup rediscovered explicit uninstall");
                if (!string.IsNullOrEmpty(legacyVersion))
                    Assert(File.Exists(Path.Combine(root, "bin", "ffmpeg", legacyVersion, "ffmpeg.exe")), "historical predecessor removed");
                Assert((bool)Call(Manager, "CanInstall", Manifest), "explicit reinstall blocked");
                var after = InstallOffline(CancellationToken.None);
                Assert(after != before && after == DirectoryPath() && Installed(), "reinstall did not activate a new generation");
            });
            Check("external configured path still works, separate from disabled managed tool", () => {
                var settings = SettingType.GetProperty("Default", All).GetValue(null);
                Set(settings, "FfmpegPath", ExternalExe);
                Call(Manager, "SetEnabled", "ffmpeg", false);
                Assert(Resolve() == ExternalExe, "explicit external resolution");
                Set(settings, "FfmpegPath", "");
                Assert(Resolve() == null, "disabled managed blocks implicit fallback");
                Call(Manager, "SetEnabled", "ffmpeg", true);
                Assert(Resolve() == Path.Combine(DirectoryPath(), "ffmpeg.exe"), "enabled managed resolution");
            });
            Check("PE with ffmpeg-like version but without libx264 rejected", () => {
                Assert(!(bool)Call(Locator, "Probe", Assembly.GetExecutingAssembly().Location, null, CancellationToken.None), "missing encoder accepted");
            });
            Check("missing binary repair same version; previous good path preserved on failure", () => {
                string path = DirectoryPath(), exe = Path.Combine(path, "ffmpeg.exe");
                File.Move(exe, exe + ".missing");
                Assert(!Installed() && DirectoryPath() == null, "missing binary considered installed");
                var adjacent = Path.Combine(root, "ffmpeg.exe");
                File.Copy(ExternalExe, adjacent);
                try { Assert(Resolve() == null, "broken managed selection silently replaced by adjacent external tool"); }
                finally { File.Delete(adjacent); }
                File.Move(exe + ".missing", exe);
                // Do not overwrite an executable that Windows still has mapped.
                // Replace only the disposable test copy with a short corrupt file.
                File.Move(exe, exe + ".valid");
                File.WriteAllBytes(exe, new byte[] { 1, 2, 3 });
                Assert(!Installed(), "corrupt executable accepted");
                File.Delete(exe);
                File.Move(exe + ".valid", exe);
                // Actual missing-file repair exercises the same install path.
                File.Move(exe, exe + ".missing");
                Assert(!Installed() && DirectoryPath() == null, "corrupt executable accepted");
                string repaired = InstallOffline(CancellationToken.None);
                Assert(repaired != path && Installed() && DirectoryPath() == repaired, "same version repair");
            });
            Check("archive SHA mismatch and size mismatch keep active generation", () => {
                string before = DirectoryPath(), bad = Path.Combine(root, "bad.zip");
                File.WriteAllBytes(bad, new byte[10]);
                ExpectFailure(() => InstallOffline(CancellationToken.None, archive: bad));
                File.Copy(Archive, bad, true);
                using (var f = new FileStream(bad, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                { int old = f.ReadByte(); f.Position = 0; f.WriteByte((byte)(old ^ 1)); }
                ExpectFailure(() => InstallOffline(CancellationToken.None, archive: bad));
                Assert(DirectoryPath() == before && Installed(), "rollback");
                File.Delete(bad);
            });
            Check("cancel at extraction preserves current generation and no stage files", () => {
                string before = DirectoryPath();
                using (var cts = new CancellationTokenSource())
                {
                    var type = Manager.GetNestedType("DownloadProgress", All);
                    object progress = Activator.CreateInstance(typeof(CancelProgress<>).MakeGenericType(type), cts, "extract");
                    ExpectFailure(() => InstallOffline(cts.Token, progress));
                }
                Assert(DirectoryPath() == before && Installed(), "cancel rollback");
                Assert(!Directory.EnumerateDirectories(Path.Combine(root, "bin", "ffmpeg"), ".stage-*").Any(), "staging leak");
            });
            Check("cancel just before activation keeps old state and removes unpublished generation", () => {
                string before = DirectoryPath();
                var generationPaths = Directory.GetDirectories(Path.Combine(root, "bin", "ffmpeg")).OrderBy(x=>x).ToArray();
                using (var cts = new CancellationTokenSource())
                {
                    var type = Manager.GetNestedType("DownloadProgress", All);
                    object progress = Activator.CreateInstance(typeof(CancelProgress<>).MakeGenericType(type), cts, "activate");
                    ExpectFailure(() => InstallOffline(cts.Token, progress));
                }
                Assert(DirectoryPath() == before && Installed(), "late cancellation changed active generation");
                Assert(generationPaths.SequenceEqual(Directory.GetDirectories(Path.Combine(root, "bin", "ffmpeg")).OrderBy(x=>x)), "unpublished generation/stage leaked");
            });
            Check("locked state publication keeps old active generation", () => {
                string before = DirectoryPath(), statePath = Path.Combine(root, "state", "extensions.json");
                using (var exclusiveDeleteLock = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    ExpectFailure(() => InstallOffline(CancellationToken.None));
                Assert(DirectoryPath() == before && Installed(), "state rollback");
            });
            Check("newer typed version cannot be implicitly downgraded", () => {
                var previous = State();
                var next = Call(StateType, "Load");
                var item = Items(next)["ffmpeg"];
                var official = Version.Parse(expectedVersion);
                Assert(official.Major < int.MaxValue, "version increment bound");
                Set(item, "Version", new Version(checked(official.Major+1), 0, 0).ToString()); Set(item, "PackageRevision", 1); Set(item, "UpstreamBuild", "future-test-fixture");
                Save(next);
                Assert(!(bool)Call(Manager, "CanInstall", Manifest), "downgrade allowed");
                ExpectFailure(() => InstallOffline(CancellationToken.None));
                Save(previous);
                Assert(Installed(), "restore fixture");
            });
            Check("managed uninstall does not remove external executable", () => {
                Call(Manager, "Uninstall", "ffmpeg");
                Assert(!Installed() && DirectoryPath() == null && File.Exists(ExternalExe), "uninstall");
            });
            Check("relative setting and relative PATH candidates cannot execute current-directory tools", () => {
                var setting = SettingType.GetProperty("Default", All).GetValue(null);
                var oldPath = Environment.GetEnvironmentVariable("PATH");
                var oldCwd = Environment.CurrentDirectory;
                try
                {
                    Environment.CurrentDirectory = Path.GetDirectoryName(ExternalExe);
                    Set(setting, "FfmpegPath", "");
                    Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(ExternalExe));
                    var adjacent = Path.Combine(root, "ffmpeg.exe");
                    File.Copy(ExternalExe, adjacent);
                    try { Assert(Resolve() == null, "implicit absolute PATH or adjacent executable used"); }
                    finally { File.Delete(adjacent); }
                    Set(setting, "FfmpegPath", "ffmpeg.exe");
                    Environment.SetEnvironmentVariable("PATH", ".;relative");
                    Assert(Resolve() == null, "relative tool was executed");
                }
                finally {
                    Environment.CurrentDirectory = oldCwd;
                    Environment.SetEnvironmentVariable("PATH", oldPath);
                    Set(setting, "FfmpegPath", "");
                }
            });
            Console.WriteLine("PASS total=" + Passed);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
