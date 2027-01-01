using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

// Exercises actual SnapWindow.ProcessCmdKey and native menu shortcut changes.
// The settings object is changed in this isolated process only; no Save call.
internal static class WindowShortcutRuntimeProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static bool SendKey(Form snap, Keys keys)
    {
        var msg = new Message();
        return (bool)snap.GetType().GetMethod("ProcessCmdKey", All).Invoke(snap, new object[] { msg, keys });
    }

    private static ToolStripMenuItem Menu(Form snap, string name) =>
        (ToolStripMenuItem)snap.GetType().GetField(name, All).GetValue(snap);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            Application.EnableVisualStyles();
            var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var settingsType = assembly.GetType("Kiritori.Properties.Settings", true);
            var settings = settingsType.GetProperty("Default", All).GetValue(null, null);
            var property = settingsType.GetProperty("WindowOperationShortcuts", All);
            property.SetValue(settings, "", null);
            var map = assembly.GetType("Kiritori.Helpers.WindowShortcutMap", true);
            var commit = map.GetMethod("CommitSettings", All);
            commit.Invoke(null, null);
            var windowType = assembly.GetType("Kiritori.SnapWindow", true);
            using (var snap = (Form)Activator.CreateInstance(windowType, new object[] { null }))
            {
                snap.StartPosition = FormStartPosition.Manual;
                snap.Location = new Point(300, 300);
                var before = snap.Location;
                Require(SendKey(snap, Keys.Left) && snap.Location.X == before.X - 3, "Default Left move");
                before = snap.Location;
                Require(SendKey(snap, Keys.Shift | Keys.Up) && snap.Location.Y == before.Y - 30, "Default Shift+Up move");
                Require(Menu(snap, "copyCtrlCToolStripMenuItem").ShortcutKeys == (Keys.Control | Keys.C), "Default native menu");

                // Simulate a stored setting value before committing. The active map must remain intact.
                var newSetting = "MoveLeft=" + (int)(Keys.Control | Keys.F8) +
                    ";FastMoveUp=" + (int)(Keys.Alt | Keys.Up) +
                    ";Copy=" + (int)(Keys.Control | Keys.Shift | Keys.C);
                property.SetValue(settings, newSetting, null);
                before = snap.Location;
                Require(SendKey(snap, Keys.Left) && snap.Location.X == before.X - 3, "Draft affected runtime early");
                Require(Menu(snap, "copyCtrlCToolStripMenuItem").ShortcutKeys == (Keys.Control | Keys.C), "Draft affected menu");

                commit.Invoke(null, null);
                before = snap.Location;
                SendKey(snap, Keys.Left);
                Require(snap.Location == before, "Old move shortcut remained active");
                Require(SendKey(snap, Keys.Control | Keys.F8) && snap.Location.X == before.X - 3, "New move shortcut didn't apply");
                before = snap.Location;
                SendKey(snap, Keys.Shift | Keys.Up);
                Require(snap.Location == before, "Old fast move shortcut remained active");
                Require(SendKey(snap, Keys.Alt | Keys.Up) && snap.Location.Y == before.Y - 30, "New fast move shortcut didn't apply");
                Require(Menu(snap, "copyCtrlCToolStripMenuItem").ShortcutKeys == (Keys.Control | Keys.Shift | Keys.C), "Existing menu failed to refresh");
                Require(Menu(snap, "copyCtrlCToolStripMenuItem").ShortcutKeyDisplayString == "Ctrl+Shift+C", "Displayed shortcut stale");

                using (var another = (Form)Activator.CreateInstance(windowType, new object[] { null }))
                    Require(Menu(another, "copyCtrlCToolStripMenuItem").ShortcutKeys == (Keys.Control | Keys.Shift | Keys.C), "New window received stale shortcut");
                property.SetValue(settings, "", null);
                commit.Invoke(null, null);
                Require(Menu(snap, "copyCtrlCToolStripMenuItem").ShortcutKeys == (Keys.Control | Keys.C), "Reset did not update menu");
                Console.WriteLine("PASS: native SnapWindow movement, active map isolation, reassignment and reset, existing/new windows and menu metadata");
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.GetBaseException());
            return 1;
        }
    }
}
