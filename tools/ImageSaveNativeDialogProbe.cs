using System;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

internal static class ImageSaveNativeDialogProbe
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Type _snap;
    private static int _pid;
    private static void Trace(string step) { Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " [" + Process.GetCurrentProcess().Id + "] " + step); Console.Out.Flush(); }
    private static object Call(object target, string name, params object[] args) => _snap.GetMethod(name, Any).Invoke(target, args);
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private delegate bool EnumWindowProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc proc, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int count);

    private static AutomationElement[] TopWindows()
    {
        // Do not enumerate the desktop through UIA (may call unrelated providers).
        var handles = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((hwnd, unused) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == _pid && IsWindowVisible(hwnd)) handles.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        var result = new System.Collections.Generic.List<AutomationElement>();
        foreach (var hwnd in handles)
        {
            var title = new System.Text.StringBuilder(1024);
            GetWindowText(hwnd, title, title.Capacity);
            Trace("UIA FromHandle " + hwnd + " '" + title + "'");
            try { result.Add(AutomationElement.FromHandle(hwnd)); } catch (ElementNotAvailableException) { }
            Trace("UIA FromHandle returned " + hwnd);
        }
        return result.ToArray();
    }

    private static T Wait<T>(Func<T> find, string message, int timeoutMs = 6000) where T : class
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            try { var value = find(); if (value != null) return value; }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            Thread.Sleep(70);
        }
        throw new TimeoutException(message);
    }

    private static AutomationElement[] Descendants(AutomationElement root, ControlType type)
    {
        Trace("UIA descendants " + type.ProgrammaticName);
        var result = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type))
            .Cast<AutomationElement>().ToArray();
        Trace("UIA descendants returned " + result.Length);
        return result;
    }

    private static string ReadValue(AutomationElement element)
    {
        Trace("UIA ReadValue"); if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object raw))
            return ((ValuePattern)raw).Current.Value;
        return null;
    }

    private static AutomationElement FindFileName(AutomationElement window)
    {
        var edits = Descendants(window, ControlType.Edit);
        return edits.FirstOrDefault(e => (ReadValue(e) ?? "").IndexOf("foo.v2", StringComparison.OrdinalIgnoreCase) >= 0)
            ?? edits.FirstOrDefault(e => e.Current.AutomationId == "1001" && e.TryGetCurrentPattern(ValuePattern.Pattern, out _))
            ?? edits.FirstOrDefault(e => e.Current.Name.IndexOf("File name", StringComparison.OrdinalIgnoreCase) >= 0 &&
                e.TryGetCurrentPattern(ValuePattern.Pattern, out _));
    }

    private static AutomationElement FindTypeCombo(AutomationElement window)
    {
        var combos = Descendants(window, ControlType.ComboBox);
        foreach (var combo in combos)
        {
            string id = combo.Current.AutomationId, name = combo.Current.Name;
            if (id.IndexOf("FileType", StringComparison.OrdinalIgnoreCase) >= 0 || id == "1136" ||
                name.IndexOf("Save as type", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("File type", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (ReadValue(combo) ?? "").StartsWith("PNG image", StringComparison.OrdinalIgnoreCase)) return combo;
            if (combo.TryGetCurrentPattern(SelectionPattern.Pattern, out object raw))
            {
                var selection = ((SelectionPattern)raw).Current.GetSelection();
                if (selection.Any(e => e.Current.Name.StartsWith("PNG image", StringComparison.OrdinalIgnoreCase))) return combo;
            }
        }
        return null;
    }

    private static AutomationElement FindButton(AutomationElement window, string id, string fallbackName)
    {
        var buttons = Descendants(window, ControlType.Button);
        return buttons.FirstOrDefault(b => b.Current.AutomationId == id && b.Current.IsEnabled)
            ?? buttons.FirstOrDefault(b => b.Current.Name.Equals(fallbackName, StringComparison.OrdinalIgnoreCase) && b.Current.IsEnabled);
    }

    // Native shell overwrite confirmation is localized by Windows, not by
    // Kiritori's language. Match actual accessible labels in EN/JA.
    private static bool IsNativeOverwritePrompt(AutomationElement window)
    {
        string title = window.Current.Name;
        return title.Equals("Confirm Save As", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("\u540d\u524d\u3092\u4ed8\u3051\u3066\u4fdd\u5b58\u306e\u78ba\u8a8d", StringComparison.Ordinal);
    }
    private static AutomationElement FindOverwriteButton(AutomationElement window, bool accept)
    {
        if (!IsNativeOverwritePrompt(window)) return null;
        var buttons = Descendants(window, ControlType.Button);
        string english = accept ? "Yes" : "No";
        string japanese = accept ? "\u306f\u3044" : "\u3044\u3044\u3048";
        string nativeId = accept ? "6" : "7";
        foreach (var button in buttons)
        {
            string name = button.Current.Name.Normalize(System.Text.NormalizationForm.FormKC).Replace("&", "").Trim();
            string accelerator = accept ? "(Y)" : "(N)";
            if (name.EndsWith(accelerator, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - accelerator.Length).Trim();
            string id = button.Current.AutomationId;
            Trace("Overwrite button '" + name + "' id='" + id + "'");
            if (!button.Current.IsEnabled) continue;
            if (name.Equals(english, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(japanese, StringComparison.Ordinal) || id == nativeId ||
                id.EndsWith("_" + nativeId, StringComparison.Ordinal)) return button;
        }
        return null;
    }

    private static void Click(AutomationElement element)
    {
        object raw = null;
        Need(element != null && element.TryGetCurrentPattern(InvokePattern.Pattern, out raw), "Native button Invoke missing");
        int nativeHandle = element.Current.NativeWindowHandle;
        if (nativeHandle != 0)
        {
            var hwnd = new IntPtr(nativeHandle);
            GetWindowThreadProcessId(hwnd, out uint pid);
            Need(pid == _pid, "Button belongs to another process");
            Trace("PostMessage BM_CLICK " + hwnd);
            Need(PostMessage(hwnd, 0x00F5, IntPtr.Zero, IntPtr.Zero), "Button click failed");
        }
        else
        {
            // Some shell buttons are virtual UIA elements. The invoke may wait
            // for a modal warning to close. Use a separate MTA thread in the
            // external driver and let the watchdog bound blocked providers.
            var thread = new Thread(() =>
            {
                try { Trace("UIA virtual Invoke"); ((InvokePattern)raw).Invoke(); Trace("UIA virtual Invoke returned"); }
                catch (Exception ex) { Trace("UIA Invoke exception " + ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
    }

    private static void SelectFormat(AutomationElement window, AutomationElement combo, string prefix)
    {
        Need(combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object raw), "File type combo cannot expand");
        var expander = (ExpandCollapsePattern)raw;
        Trace("UIA combo Expand"); expander.Expand(); Trace("UIA combo Expand returned");
        // Vista style common dialog may host the list in a separate native
        // popup. Search only windows belonging to this probe process.
        var item = Wait(() =>
        {
            var local = Descendants(combo, ControlType.ListItem).Concat(Descendants(window, ControlType.ListItem));
            var found = local.FirstOrDefault(i => i.Current.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;
            foreach (var ownWindow in TopWindows())
            {
                found = Descendants(ownWindow, ControlType.ListItem).FirstOrDefault(i =>
                    i.Current.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found;
            }
            return null;
        }, "Expanded native file type not found: " + prefix);
        Need(item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object selection), "File type item SelectionItem missing");
        Trace("UIA list Select " + prefix); ((SelectionItemPattern)selection).Select(); Trace("UIA list Select returned");
        try
        {
            if (expander.Current.ExpandCollapseState == ExpandCollapseState.Expanded) expander.Collapse();
        }
        catch (ElementNotAvailableException) { }
    }

    private static bool HasExtension(string name, string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return extensions.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam,
        System.Text.StringBuilder lParam, uint flags, uint timeout, out IntPtr result);
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int cbSize;
        public int flags;
        public IntPtr active, focus, capture, menuOwner, moveSize, caret;
        public Rectangle caretRect;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo info);
    private static bool OwnedWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == _pid;
    }

    private static string ReadNativeText(IntPtr hwnd)
    {
        var text = new System.Text.StringBuilder(4096);
        Trace("WM_GETTEXT " + hwnd);
        Need(SendMessageTimeout(hwnd, 0x000D, new IntPtr(text.Capacity), text, 2, 1000, out _) != IntPtr.Zero,
            "Native edit text unavailable");
        Trace("WM_GETTEXT returned " + text);
        return text.ToString();
    }

    private static void NeedNativeFocus(IntPtr dialog, IntPtr edit)
    {
        IntPtr fg = GetForegroundWindow();
        Need(OwnedWindow(fg) && fg == dialog && OwnedWindow(edit) && IsChild(dialog, edit), "Native filename dialog lost foreground/focus");
        uint thread = GetWindowThreadProcessId(fg, out _);
        var info = new GuiThreadInfo { cbSize = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        Need(GetGUIThreadInfo(thread, ref info) && info.focus == edit, "Native keyboard focus is not the owned filename edit");
    }

    private static void WriteValue(AutomationElement window, AutomationElement combo, string value)
    {
        var edit = Wait(() => FindFileName(window), "Native filename edit missing after type change");
        Trace("UIA focus filename edit");
        edit.SetFocus();
        Trace("UIA focus filename returned");
        IntPtr dialog = new IntPtr(window.Current.NativeWindowHandle);
        IntPtr hwnd = Wait(() =>
        {
            IntPtr fg = GetForegroundWindow();
            if (fg != dialog || !OwnedWindow(fg)) return null;
            uint thread = GetWindowThreadProcessId(fg, out _);
            var info = new GuiThreadInfo { cbSize = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (!GetGUIThreadInfo(thread, ref info) || !OwnedWindow(info.focus) || !IsChild(dialog, info.focus)) return null;
            var kind = new System.Text.StringBuilder(256);
            GetClassName(info.focus, kind, kind.Capacity);
            if (!kind.ToString().Equals("Edit", StringComparison.OrdinalIgnoreCase)) return null;
            var currentText = ReadNativeText(info.focus);
            if (currentText.IndexOf("foo.v2", StringComparison.OrdinalIgnoreCase) < 0) return null;
            return new Tuple<IntPtr>(info.focus);
        }, "Keyboard did not focus the native filename Edit").Item1;
        NeedNativeFocus(dialog, hwnd);
        Trace("SendKeys select existing filename");
        SendKeys.SendWait("^a");
        NeedNativeFocus(dialog, hwnd);
        Trace("SendKeys type " + value);
        SendKeys.SendWait(value);
        NeedNativeFocus(dialog, hwnd);
        Need(ReadNativeText(hwnd).Equals(value, StringComparison.OrdinalIgnoreCase),
            "Typed filename did not arrive at actual native edit");
        Trace("Commit filename with Tab");
        SendKeys.SendWait("{TAB}");
        // The Shell may recreate or hide the edit. Re-read the actual
        // native control, never rely on the stale UIA ValuePattern object.
        Need(OwnedWindow(GetForegroundWindow()) && GetForegroundWindow() == dialog,
            "Filename commit unexpectedly changed dialog");
        var reread = Wait(() =>
        {
            var candidates = Descendants(window, ControlType.Edit);
            return candidates.FirstOrDefault(item => string.Equals(ReadValue(item), value, StringComparison.OrdinalIgnoreCase));
        }, "Committed filename did not match typed value");
        Trace("Committed filename UIA value '" + ReadValue(reread) + "'");
    }

    private static AutomationElement FindWarning(string title, int mainHandle, string expected)
    {
        foreach (var window in TopWindows())
        {
            if (window.Current.NativeWindowHandle == mainHandle || window.Current.Name != title) continue;
            if (Descendants(window, ControlType.Text).Any(e => e.Current.Name.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0))
                return window;
        }
        return null;
    }

    private static void CloseOwnedDialogs(string title, IntPtr formHandle)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            foreach (var element in TopWindows())
            {
                try
                {
                    if (element.Current.Name != title) continue;
                    var hwnd = new IntPtr(element.Current.NativeWindowHandle);
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (hwnd != IntPtr.Zero && hwnd != formHandle && pid == _pid)
                        PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                }
                catch (ElementNotAvailableException) { }
            }
            Thread.Sleep(150);
        }
    }

    private static void ExerciseDialog(string title, long formHandle, string mode)
    {
        Trace("Driver start mode " + mode + " host PID " + _pid);
                var window = Wait(() => TopWindows().FirstOrDefault(w => w.Current.Name == title &&
                    w.Current.NativeWindowHandle != formHandle), "Native Save dialog did not appear");
                int handle = window.Current.NativeWindowHandle;
                var filename = Wait(() => FindFileName(window), "Filename edit unavailable");
                var combo = Wait(() => FindTypeCombo(window), "File type combo unavailable");
                string initial = ReadValue(filename) ?? "";
                Need(initial.EndsWith("foo.v2.png", StringComparison.OrdinalIgnoreCase) ||
                    initial.EndsWith("foo.v2", StringComparison.OrdinalIgnoreCase),
                    "Native default did not preserve dotted base: " + initial);

                string prefix = mode == "jpeg" || mode == "mismatch" ? "JPEG image" : "BMP image";
                SelectFormat(window, combo, prefix);
                var extensions = prefix.StartsWith("BMP") ? new[] { ".bmp" } : new[] { ".jpg", ".jpeg" };
                // The native file picker may hide the known extension in its
                // filename edit according to Explorer settings. Always verify
                // the actual selected result path/encoded file after closing.
                string after = ReadValue(filename);
                Console.WriteLine("Native {0}: filename after type selection '{1}'", mode, after);
                if (!string.IsNullOrEmpty(after) && after.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Native type selector left the old PNG extension");

                if (mode == "mismatch")
                {
                    WriteValue(window, combo, "mismatch.png");
                    Click(Wait(() => FindButton(window, "1", "Save"), "Save button missing"));
                    string expected = "The selected file type requires";
                    var warning = Wait(() => FindWarning(title, handle, expected), "No descriptive FileOk format warning");
                    Click(Wait(() => FindButton(warning, "1", "OK"), "Warning OK missing"));
                    var reopened = Wait(() => TopWindows().FirstOrDefault(w => w.Current.NativeWindowHandle == handle &&
                        w.Current.IsEnabled), "FileOk did not cancel; Save dialog did not remain open");
                    Click(Wait(() => FindButton(reopened, "2", "Cancel"), "Cancel button missing"));
                    Console.WriteLine("PASS native invalid {0} raised a descriptive warning and canceled FileOk", mode);
                    return;
                }
                // Unknown extension follows the native Shell default-extension
                // behavior, preserving the dotted stem (unknown.xyz.bmp).
                // Production validates the final selected path, not pre-Shell input.
                if (mode == "bmp") WriteValue(window, combo, "native-bmp");
                if (mode == "unknown") WriteValue(window, combo, "unknown.xyz");
                bool overwrite = mode == "overwrite-accept" || mode == "overwrite-decline";
                if (overwrite) WriteValue(window, combo, "existing.bmp");
                Click(Wait(() => FindButton(window, "1", "Save"), "Save button missing"));
                if (overwrite)
                {
                    var prompt = Wait(() => TopWindows().FirstOrDefault(w =>
                        w.Current.NativeWindowHandle != handle && w.Current.NativeWindowHandle != formHandle &&
                        IsNativeOverwritePrompt(w) && FindOverwriteButton(w, true) != null && FindOverwriteButton(w, false) != null),
                        "Native overwrite confirmation missing");
                    bool accepted = mode == "overwrite-accept";
                    Click(Wait(() => FindOverwriteButton(prompt, accepted),
                        "Native overwrite confirmation action missing"));
                    if (!accepted)
                    {
                        var reopened = Wait(() => TopWindows().FirstOrDefault(w =>
                            w.Current.NativeWindowHandle == handle && w.Current.IsEnabled), "Declining overwrite did not return to file dialog");
                        Click(Wait(() => FindButton(reopened, "2", "Cancel"), "Cancel button missing"));
                    }
                    Console.WriteLine("PASS explicit native overwrite confirmation: " + mode);
                }
        Trace("Driver selection submitted " + mode);
    }

    [STAThread]
    private static int Host(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            // .NET Framework truncates a long executable basename in the
            // user.config evidence directory. This QA-only prefix is exact.
            string cfg = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            Need(cfg.IndexOf("ImageSaveNativeDialogProb_Url_", StringComparison.OrdinalIgnoreCase) >= 0
                || cfg.IndexOf("ImageSaveNativeDialogProbe", StringComparison.OrdinalIgnoreCase) >= 0, "Unsafe config: " + cfg);
            using (var p = Process.GetCurrentProcess()) _pid = p.Id;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Trace("Host loading application"); var asm = Assembly.LoadFrom(args[0]);
            _snap = asm.GetType("Kiritori.SnapWindow", true);
            asm.GetType("Kiritori.Helpers.SR", true).GetMethod("SetCulture", Any).Invoke(null, new object[] { "en" });
            string folder = Path.Combine(args[1], "fixture");
            Directory.CreateDirectory(folder);
            Exception failure = null;
            using (var form = (Form)Activator.CreateInstance(_snap, new object[] { null }))
            {
                var area = Screen.PrimaryScreen.WorkingArea;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(area.Left + 42, area.Top + 42);
                var source = new Bitmap(64, 48);
                using (var g = Graphics.FromImage(source)) g.Clear(Color.MediumPurple);
                Call(form, "SetImageAndResetZoom", source, null);
                form.Text = Path.Combine(folder, "foo.v2.jpg");
                form.Shown += (s, e) => form.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        foreach (string mode in new[] { "jpeg", "bmp", "mismatch", "unknown", "overwrite-decline", "overwrite-accept" })
                        {
                            string modeFolder = Path.Combine(folder, mode);
                            Directory.CreateDirectory(modeFolder);
                            form.Text = Path.Combine(modeFolder, "foo.v2.jpg");
                            byte[] preexisting = { 11, 22, 33, 44 };
                            string existing = Path.Combine(modeFolder, "existing.bmp");
                            if (mode == "overwrite-decline" || mode == "overwrite-accept")
                                File.WriteAllBytes(existing, preexisting);
                            string actual = null;

                            DialogResult dialogResult = DialogResult.None;
                            Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                            {
                                dialog.InitialDirectory = modeFolder;
                                Trace("Host presenting dialog " + mode);
                                string ready = Path.Combine(args[1], "stage-" + mode + ".ready");
                                File.WriteAllLines(ready + ".tmp", new[] { dialog.Title, form.Handle.ToInt64().ToString() });
                                File.Move(ready + ".tmp", ready);
                                dialogResult = dialog.ShowDialog(form);
                                actual = dialog.FileName;
                                Trace("Host dialog returned " + mode + ": " + dialogResult + " " + actual);
                                return dialogResult;
                            }));

                            if (mode == "mismatch")
                            {
                                Need(dialogResult == DialogResult.Cancel, "Rejected native Save unexpectedly returned OK");
                                Need(Directory.GetFiles(modeFolder).Length == 0, "Invalid native Save published a file");
                                continue;
                            }
                            if (mode == "overwrite-decline")
                            {
                                Need(dialogResult == DialogResult.Cancel, "Declined native overwrite returned OK");
                                Need(File.ReadAllBytes(existing).SequenceEqual(preexisting), "Declined overwrite changed existing file");
                                Need(Directory.GetFiles(modeFolder).Length == 1, "Declined overwrite added output");
                                continue;
                            }
                            Need(dialogResult == DialogResult.OK && File.Exists(actual), "Native Save failed: " + mode + " " + actual);
                            var expected = mode == "jpeg" ? ImageFormat.Jpeg.Guid : ImageFormat.Bmp.Guid;
                            var extensions = mode == "jpeg" ? new[] { ".jpg", ".jpeg" } : new[] { ".bmp" };
                            Need(HasExtension(actual, extensions), "Native Save chose mismatched extension: " + actual);
                            Need(string.Equals(Path.GetDirectoryName(actual), modeFolder, StringComparison.OrdinalIgnoreCase), "Native Save left isolated mode folder");
                            if (mode == "bmp") Need(Path.GetFileName(actual).Equals("native-bmp.bmp", StringComparison.OrdinalIgnoreCase), "Omitted extension filename not committed: " + actual);
                            if (mode == "unknown") Need(Path.GetFileName(actual).Equals("unknown.xyz.bmp", StringComparison.OrdinalIgnoreCase), "Shell-normalized dotted filename not preserved: " + actual);
                            if (mode == "overwrite-accept") Need(string.Equals(actual, existing, StringComparison.OrdinalIgnoreCase), "Approved native overwrite changed output path");
                            using (var encoded = new Bitmap(actual))
                                Need(encoded.RawFormat.Guid == expected && encoded.Width == 64 && encoded.Height == 48, "Native Save selected another encoding");
                            Console.WriteLine("PASS native selection {0}: {1}", mode, Path.GetFileName(actual));
                        }
                        Need(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 5, "Canceled/invalid native output count wrong");
                        Console.WriteLine("PASS real native Save dialog format selection, inferred and Shell-normalized extensions, descriptive mismatch, approved/declined overwrite and cancellation");
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { form.Close(); }
                }));
                Application.Run(form);
                if (failure != null) throw failure;
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.GetBaseException()); return 1; }
    }

    private static int Driver(string[] args)
    {
        _pid = int.Parse(args[0]);
        foreach (string mode in new[] { "jpeg", "bmp", "mismatch", "unknown", "overwrite-decline", "overwrite-accept" })
        {
            string ready = Path.Combine(args[1], "stage-" + mode + ".ready");
            string[] stage = Wait(() => File.Exists(ready) ? File.ReadAllLines(ready) : null, "Host did not start mode " + mode, 12000);
            ExerciseDialog(stage[0], long.Parse(stage[1]), mode);
        }
        return 0;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
    private static Process StartChild(string mode, string arg, string folder)
    {
        var exe = Assembly.GetEntryAssembly().Location;
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(exe, mode + " " + Quote(arg) + " " + Quote(folder))
            {
                UseShellExecute = false, CreateNoWindow = true
            }
        };
        Need(process.Start(), "Failed to start " + mode);
        Trace("Started " + mode + " PID " + process.Id);
        return process;
    }

    private static void StopChild(Process process)
    {
        if (process == null) return;
        try { if (!process.HasExited) { Trace("Watchdog stopping owned PID " + process.Id); process.Kill(); process.WaitForExit(3000); } }
        catch (InvalidOperationException) { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && (args[0] == "--host" || args[0] == "--driver"))
            {
                using (var log = new StreamWriter(Path.Combine(args[2], args[0].Substring(2) + ".log")) { AutoFlush = true })
                {
                    Console.SetOut(log); Console.SetError(log);
                    Trace("Child starting " + args[0]);
                    try { return args[0] == "--host" ? Host(new[] { args[1], args[2] }) : Driver(new[] { args[1], args[2] }); }
                    catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
                }
            }
            Need(args.Length == 2, "Usage: ImageSaveNativeDialogProbe.exe <Kiritori.exe> <QA scratch directory>");
            string folder = Path.Combine(args[1], "native-save-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            Trace("Native Save two-process logs " + folder);
            Process host = null, driver = null;
            try
            {
                host = StartChild("--host", Path.GetFullPath(args[0]), folder);
                driver = StartChild("--driver", host.Id.ToString(), folder);
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 75000)
                {
                    if (host.HasExited && host.ExitCode != 0) throw new InvalidOperationException("Host failure " + host.ExitCode);
                    if (driver.HasExited && driver.ExitCode != 0) throw new InvalidOperationException("Driver failure " + driver.ExitCode);
                    if (host.HasExited && driver.HasExited) return 0;
                    Thread.Sleep(150);
                }
                throw new TimeoutException("Native dialog watchdog 75s");
            }
            finally
            {
                StopChild(driver); StopChild(host);
                foreach (string name in new[] { "host.log", "driver.log" })
                {
                    string path = Path.Combine(folder, name);
                    Trace(name);
                    if (File.Exists(path)) Console.WriteLine(File.ReadAllText(path));
                }
                if (driver != null) driver.Dispose();
                if (host != null) host.Dispose();
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }
}