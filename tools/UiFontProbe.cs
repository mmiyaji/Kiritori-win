using System;
using System.Configuration;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class UiFontProbe
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static MethodInfo _create, _bind, _refresh;
    private static void Need(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    private static bool Dead(Font font)
    {
        try { var h = font.ToHfont(); if (h != IntPtr.Zero) DeleteObject(h); return false; }
        catch (ArgumentException) { return true; }
        catch (ObjectDisposedException) { return true; }
    }
    private static Font Create(float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point)
        => (Font)_create.Invoke(null, new object[] { size, style, unit });
    private static void Bind(Control control, float size, FontStyle style = FontStyle.Regular)
        => _bind.Invoke(null, new object[] { control, size, style, GraphicsUnit.Point });
    private static void Refresh(Control control) => _refresh.Invoke(null, new object[] { control });
    private static bool Installed(string name)
    {
        try { using (var family = new FontFamily(name)) return string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(family.Name, name.Substring(0, Math.Min(31, name.Length)), StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }
    private static void VerifyFace(Font font, bool japanese, float size, bool heading)
    {
        string optical = size <= 9 ? "Small" : size >= 20 ? "Display" : "Text";
        string desired = japanese ? "Yu Gothic UI" : "Segoe UI Variable " + optical;
        string weighted = desired + " Semibold";
        string actual = font.FontFamily.Name;
        Need(font.SizeInPoints == size, "Point size changed");
        if (heading && Installed(weighted))
        {
            Need(actual == weighted.Substring(0, Math.Min(31, weighted.Length)) && font.Style == FontStyle.Regular,
                "Genuine installed semibold not selected: " + weighted + " actual=" + actual);
        }
        else if (!heading && Installed(desired))
            Need(actual == desired && font.Style == FontStyle.Regular, "Installed regular face was not selected: " + actual);
        else
            Need(actual.StartsWith("Segoe UI", StringComparison.OrdinalIgnoreCase) ||
                japanese && actual.StartsWith("Yu Gothic UI", StringComparison.OrdinalIgnoreCase),
                "Unexpected fallback: " + actual);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            Need(config.IndexOf("UiFontProbe", StringComparison.OrdinalIgnoreCase) >= 0, "Unsafe config");
            var uiFont = Assembly.LoadFrom(args[0]).GetType("Kiritori.Helpers.UiFont", true);
            _create = uiFont.GetMethod("Create", Static);
            _bind = uiFont.GetMethod("Bind", Static);
            _refresh = uiFont.GetMethod("RefreshTree", Static, null, new[] { typeof(Control) }, null);
            var prior = CultureInfo.CurrentUICulture;
            try
            {
                foreach (string locale in new[] { "en-US", "ja-JP" })
                {
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
                    foreach (float size in new[] { 8f, 9f, 10f, 18f, 20f })
                    foreach (bool heading in new[] { false, true })
                    using (var font = Create(size, heading ? FontStyle.Bold : FontStyle.Regular))
                    {
                        VerifyFace(font, locale.StartsWith("ja"), size, heading);
                        Console.WriteLine("{0} {1} {2}: {3} {4}", locale, size, heading ? "Heading" : "Body", font.FontFamily.Name, font.Style);
                    }
                }
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
                // Create actual WinForms controls, but do not show a window.
                using (var form = new Form())
                using (var body = new Label())
                using (var heading = new Label())
                using (var log = new TextBox())
                using (var mono = new Font("Consolas", 9f))
                using (var menu = new ContextMenuStrip())
                {
                    Bind(form, 10f); Bind(heading, 18f, FontStyle.Bold);
                    log.Font = mono;
                    form.Controls.AddRange(new Control[] { body, heading, log });
                    var parent = new ToolStripMenuItem("Parent");
                    var child = new ToolStripMenuItem("Child");
                    parent.DropDownItems.Add(child);
                    menu.Items.Add(parent);
                    form.ContextMenuStrip = menu;
                    Bind(menu, 9f);
                    for (int i = 0; i < 20; i++)
                    {
                        var oldFonts = new[] { form.Font, heading.Font, menu.Font, parent.DropDown.Font };
                        string locale = i % 2 == 0 ? "ja-JP" : "en-US";
                        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
                        Refresh(form);
                        bool japanese = locale.StartsWith("ja");
                        VerifyFace(form.Font, japanese, 10f, false);
                        VerifyFace(body.Font, japanese, 10f, false);
                        VerifyFace(heading.Font, japanese, 18f, true);
                        foreach (var font in new[] { menu.Font, parent.Font, parent.DropDown.Font, child.Font })
                            VerifyFace(font, japanese, 9f, false);
                        Need(ReferenceEquals(log.Font, mono), "Consolas content changed");
                        foreach (var old in oldFonts) Need(Dead(old), "Old font not disposed");
                        var now = form.Font;
                        Refresh(form);
                        Need(ReferenceEquals(now, form.Font), "Unchanged locale replaced font");
                    }
                    var finalFonts = new[] { form.Font, heading.Font, menu.Font, parent.DropDown.Font };
                    form.Dispose(); menu.Dispose();
                    foreach (var font in finalFonts) Need(Dead(font), "Owner dispose leaked font");
                }
                Console.WriteLine("PASS actual provider families, 20 language changes, ambient inheritance, menu/submenu, same-locale no recreation, old/final font lifetime, Consolas preserved");
            }
            finally { CultureInfo.CurrentUICulture = prior; }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.GetBaseException()); return 1; }
    }
}
