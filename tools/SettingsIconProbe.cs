using System;
using System.Collections;
using System.Collections.Generic;
using System.Configuration;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

internal static class SettingsIconProbe
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type _formType;
    private static object Field(Form form, string name) => _formType.GetField(name, All).GetValue(form);
    private static object Call(Form form, string name, params object[] args) => _formType.GetMethod(name, All).Invoke(form, args);
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Require(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal)
                .FilePath.IndexOf("SettingsIconProbe", StringComparison.OrdinalIgnoreCase) >= 0, "Unsafe config");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var asm = Assembly.LoadFrom(args[0]);
            var loggerOptions = Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions", true));
            loggerOptions.GetType().GetField("Enabled").SetValue(loggerOptions, false);
            asm.GetType("Kiritori.Services.Logging.Log", true).GetMethod("Configure").Invoke(null, new[] { loggerOptions });

            var settingsType = asm.GetType("Kiritori.Properties.Settings", true);
            var settings = settingsType.GetProperty("Default", All).GetValue(null, null);
            var property = settingsType.GetProperty("UiTheme", All);
            var oldTheme = property.GetValue(settings, null);
            _formType = asm.GetType("Kiritori.PrefForm", true);
            Type entryType = asm.GetType("Kiritori.Services.History.HistoryEntry", true);
            var hcField = typeof(SystemInformation).GetField("highContrast", All);
            var dirtyField = typeof(SystemInformation).GetField("systemEventsDirty", All);
            Require(hcField != null && dirtyField != null, "Unsupported High Contrast cache fixture");
            bool readHc = SystemInformation.HighContrast;
            object oldHc = hcField.GetValue(null), oldDirty = dirtyField.GetValue(null);
            try
            {
                hcField.SetValue(null, false);
                dirtyField.SetValue(null, false);
                property.SetValue(settings, "Light", null);
                using (var form = (Form)Activator.CreateInstance(_formType))
                {
                    Call(form, "BuildHistoryTab");
                    VerifyMapping(form);
                    var images = (ImageList)Field(form, "_imgThumbs");
                    var nativeHandle = images.Handle;
                    var placeholder = (Bitmap)Field(form, "_placeholder");
                    var failed = (HashSet<string>)Field(form, "_historyThumbFailedKeys");
                    var cache = (Dictionary<string, Bitmap>)Field(form, "_historyThumbCache");
                    var failedItem = new ListViewItem { Tag = Entry(entryType, "failed-fixture.png") };
                    string failedKey = (string)Call(form, "GetStableKey", failedItem.Tag);
                    failed.Add(failedKey);
                    var cachedItem = new ListViewItem { Tag = Entry(entryType, "cached-fixture.png") };
                    string cachedKey = (string)Call(form, "GetStableKey", cachedItem.Tag);

                    using (var fixture = new Bitmap(96, 54))
                    using (var sheet = new Bitmap(384, 320))
                    using (var g = Graphics.FromImage(sheet))
                    {
                        using (var fg = Graphics.FromImage(fixture)) fg.Clear(Color.Magenta);
                        cache.Add(cachedKey, fixture);
                        try
                        {
                            g.Clear(Color.White);
                            string[] modes = { "Light", "Dark", "Light", "HighContrast" };
                            int row = 0;
                            foreach (var mode in modes)
                            {
                                bool hc = mode == "HighContrast";
                                hcField.SetValue(null, hc);
                                dirtyField.SetValue(null, false);
                                Require(SystemInformation.HighContrast == hc, "Theme fixture not applied");
                                property.SetValue(settings, mode == "Dark" ? "Dark" : "Light", null);
                                Call(form, "ApplyPreferencesTheme");
                                var bg = hc ? SystemColors.Window :
                                    mode == "Dark" ? Color.FromArgb(32, 33, 36) : Color.FromArgb(248, 249, 251);
                                using (var pending = Paint(form, new ListViewItem()))
                                using (var missing = Paint(form, failedItem))
                                using (var cached = Paint(form, cachedItem))
                                {
                                    Require(pending.GetPixel(0, 0).ToArgb() == bg.ToArgb(), mode + " pending stale background");
                                    Require(missing.GetPixel(0, 0).ToArgb() == bg.ToArgb(), mode + " failed stale background");
                                    Require(MaxContrast(pending, bg) >= 3.0, mode + " pending contrast");
                                    Require(MaxContrast(missing, bg) >= 3.0, mode + " failed contrast");
                                    Require(DifferentPixels(pending, missing) > 6, mode + " failed/pending glyph indistinguishable");
                                    Require(cached.GetPixel(48, 27).ToArgb() == Color.Magenta.ToArgb(), mode + " real image replaced");
                                    Require(ReferenceEquals(images, Field(form, "_imgThumbs")) && images.Handle == nativeHandle &&
                                        images.Images.Count == 1 && ReferenceEquals(placeholder, Field(form, "_placeholder")),
                                        mode + " native ImageList replaced");
                                    Require(failed.Contains(failedKey) && cache.TryGetValue(cachedKey, out var saved) && ReferenceEquals(saved, fixture),
                                        mode + " thumbnail cache or failure state reset");
                                    g.DrawString(mode, SystemFonts.MessageBoxFont, Brushes.Black, 2, row * 80 + 5);
                                    g.DrawImageUnscaled(pending, 84, row * 80 + 8);
                                    g.DrawImageUnscaled(missing, 184, row * 80 + 8);
                                    g.DrawImageUnscaled(cached, 284, row * 80 + 8);
                                    Console.WriteLine("PASS {0}: pending contrast={1:F2} missing={2:F2} distinct={3} native handle and cache unchanged",
                                        mode, MaxContrast(pending, bg), MaxContrast(missing, bg), DifferentPixels(pending, missing));
                                }
                                row++;
                            }
                            if (args.Length > 1) sheet.Save(Path.Combine(args[1], "history-icon-theme-states.png"), ImageFormat.Png);
                        }
                        finally
                        {
                            cache.Remove(cachedKey);
                            failed.Remove(failedKey);
                        }
                    }
                }
            }
            finally
            {
                hcField.SetValue(null, oldHc);
                dirtyField.SetValue(null, oldDirty);
                property.SetValue(settings, oldTheme, null);
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.GetBaseException()); return 1; }
    }

    private static object Entry(Type entryType, string path)
    {
        object entry = Activator.CreateInstance(entryType);
        entryType.GetField("Path").SetValue(entry, path);
        entryType.GetField("LoadedAt").SetValue(entry, new DateTime(2026, 12, 31));
        entryType.GetField("Resolution").SetValue(entry, new Size(96, 54));
        return entry;
    }

    private static void VerifyMapping(Form form)
    {
        var navigation = (IDictionary)Field(form, "_navButtons");
        string[] pages = { "tabGeneral", "tabCapture", "tabAppearance", "tabRecording", "tabShortcuts",
            "tabHistory", "tabExtensions", "tabUpdates", "tabAdvanced", "tabLogs" };
        string[] icons = { "Settings", "Capture", "Monitor", "Video", "Keyboard", "History", "Puzzle", "Refresh", "Sliders", "Log" };
        Require(navigation.Count == pages.Length, "Unexpected navigation count");
        for (int i = 0; i < pages.Length; i++)
        {
            var button = navigation[Field(form, pages[i])];
            Require(button != null && button.GetType().GetProperty("Icon", All).GetValue(button, null).ToString() == icons[i],
                pages[i] + " glyph mismatch");
        }
        string[] actions = { "_historyOpen", "_historyFolder", "_historyCopy", "_historyDelete", "_historyRunOcr", "_historyCopyOcr" };
        string[] types = { "OpenImage", "Folder", "Copy", "Delete", "ScanText", "Copy" };
        for (int i = 0; i < actions.Length; i++)
        {
            var button = Field(form, actions[i]);
            Require(button != null && button.GetType().GetProperty("ActionIcon", All).GetValue(button, null).ToString() == types[i],
                actions[i] + " glyph meaning mismatch");
        }
        Console.WriteLine("PASS semantic navigation 10/10 and history actions 6/6");
    }

    private static Bitmap Paint(Form form, ListViewItem item)
    {
        var bitmap = new Bitmap(96, 54);
        using (var g = Graphics.FromImage(bitmap))
            Call(form, "DrawHistoryThumbnail", g, item, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        return bitmap;
    }

    private static int DifferentPixels(Bitmap a, Bitmap b)
    {
        int count = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y).ToArgb() != b.GetPixel(x, y).ToArgb()) count++;
        return count;
    }

    private static double MaxContrast(Bitmap a, Color bg)
    {
        double max = 1.0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                double xlum = Luminance(a.GetPixel(x, y)), ylum = Luminance(bg);
                max = Math.Max(max, (Math.Max(xlum, ylum) + .05) / (Math.Min(xlum, ylum) + .05));
            }
        return max;
    }

    private static double Luminance(Color c)
    {
        return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
    }

    private static double Linear(int value)
    {
        double s = value / 255.0;
        return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
    }
}
