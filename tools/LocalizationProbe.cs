using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static class LocalizationProbe
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static Assembly _assembly;
    private static Type _snapType;
    private static Type _srType;

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        _assembly = Assembly.LoadFrom(args[0]);
        _snapType = _assembly.GetType("Kiritori.SnapWindow", true);
        _srType = _assembly.GetType("Kiritori.Helpers.SR", true);
        using (var context = new ApplicationContext())
        {
            EventHandler start = null;
            start = (sender, e) =>
            {
                Application.Idle -= start;
                try
                {
                    VerifyCultureSettingsRoundTrip();
                    VerifyOpenWindowRelocalizes();
                    VerifyFixedSizeDialogAndHistoryOrder();
                    VerifyCaptureSettingChoices();
                    VerifyLiveMenuAndOverlays();
                    Console.WriteLine("PASS: EN/JA settings, fixed-size dialog, history sort, live menu and overlays, annotation menus and text editor");
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error.GetBaseException());
                    Environment.ExitCode = 1;
                }
                finally { context.ExitThread(); }
            };
            Application.Idle += start;
            Application.Run(context);
        }
    }

    private static object Get(object target, string name)
    {
        return target.GetType().GetField(name, Instance).GetValue(target);
    }

    private static object Call(object target, string name, params object[] arguments)
    {
        return target.GetType().GetMethod(name, Instance).Invoke(target, arguments);
    }

    private static string Text(string key)
    {
        return (string)_srType.GetMethod("T", Static, null, new[] { typeof(string) }, null).Invoke(null, new object[] { key });
    }

    private static void SetCulture(string culture)
    {
        _srType.GetMethod("SetCulture", Static).Invoke(null, new object[] { culture });
        Application.DoEvents();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }


    private static void VerifyFixedSizeDialogAndHistoryOrder()
    {
        var fixedType = _assembly.GetType("Kiritori.Views.Capture.FixedSizePresetDialog", true);
        var prefType = _assembly.GetType("Kiritori.PrefForm", true);
        foreach (var culture in new[] { "ja", "en" })
        {
            SetCulture(culture);
            using (var fixedSize = (Form)Activator.CreateInstance(fixedType, true))
            {
                Require(fixedSize.Text == Text("Capture.FixedSize.Title"), culture + " fixed-size title");
                var cancel = (Button)Get(fixedSize, "_cancel");
                var remember = (CheckBox)Get(fixedSize, "_chkRemember");
                var preset = (ComboBox)Get(fixedSize, "_cmbPreset");
                Require(cancel.Text == (culture == "ja" ? "キャンセル" : "Cancel"), culture + " fixed-size cancel");
                Require(remember.Text == (culture == "ja" ? "このサイズを記憶する" : "Remember this size"), culture + " fixed-size remember");
                Require(preset.Items[preset.Items.Count - 1].ToString() == (culture == "ja" ? "カスタム" : "Custom"), culture + " custom preset");
                fixedSize.Show();
                Application.DoEvents();
                Require(fixedSize.Visible, culture + " fixed-size dialog not shown");
                fixedSize.Hide();
            }
            using (var pref = (Form)Activator.CreateInstance(prefType))
            {
                SetCulture(culture);
                Call(pref, "BuildHistoryTab");
                var order = (ComboBox)Get(pref, "_cboOrder");
                Require(order.Items.Count == 2, culture + " missing history order choices");
                Require(order.Items[0].ToString() == (culture == "ja" ? "降順" : "Descending"), culture + " history descending");
                Require(order.Items[1].ToString() == (culture == "ja" ? "昇順" : "Ascending"), culture + " history ascending");
            }
        }
    }


    private static void VerifyCaptureSettingChoices()
    {
        SetCulture("en");
        var settingsType = _assembly.GetType("Kiritori.Properties.Settings", true);
        var settings = settingsType.GetProperty("Default", Static).GetValue(null, null);
        string[] names = { "CapturePostActionPreset", "CaptureBackgroundColor", "CaptureBackgroundAlphaPercent",
            "HoverHighlightColor", "HoverHighlightAlphaPercent" };
        var props = names.Select(name => settingsType.GetProperty(name)).ToArray();
        var original = props.Select(p => p.GetValue(settings, null)).ToArray();
        try
        {
            using(var pref=(Form)Activator.CreateInstance(_assembly.GetType("Kiritori.PrefForm", true)))
            {
                var handle = pref.Handle;
                Call(pref, "BuildCaptureTab");
                Call(pref, "BuildAppearanceTab");
                var action=(ComboBox)Get(pref,"cmbPostCapturePreset");
                var bg=(ComboBox)Get(pref,"cmbBgPreset");
                var hover=(ComboBox)Get(pref,"cmbHoverPreset");
                action.SelectedIndex=1;
                bg.SelectedIndex=1;
                hover.SelectedIndex=0;
                Require((string)props[0].GetValue(settings,null)=="CopyImage", "English post capture selection");
                Require((int)props[2].GetValue(settings,null)==30, "English background selection");
                Require(((Color)props[3].GetValue(settings,null)).ToArgb()==Color.Red.ToArgb(), "English color selection");
                var before=props.Select(p=>p.GetValue(settings,null)).ToArray();
                foreach(var culture in new[]{"ja","en","ja"})
                {
                    SetCulture(culture);
                    Require(((GroupBox)Get(pref,"grpPostCaptureActions")).Text==(culture=="ja" ? "キャプチャー後" : "After capture"),culture+" post capture heading");
                    Require(action.GetItemText(action.SelectedItem)==(culture=="ja" ? "画像をコピー" : "Copy image"),culture+" post capture selected choice");
                    Require(action.Items.Count==9 && action.SelectedIndex==1,culture+" post capture selection changed");
                    Require(((Label)Get(pref,"labelPostCaptureHelp")).Text.StartsWith(Text("PostCapture.Option.CopyImage.Summary")),culture+" post capture summary");
                    Require(((Button)Get(pref,"btnPostCaptureBrowseFolder")).Text==Text("Button.Browse"),culture+" browse button not localized");
                    Require(bg.GetItemText(bg.SelectedItem)==(culture=="ja" ? "暗色 (30%)" : "Dark (30%)"),culture+" background selection");
                    Require(hover.GetItemText(hover.SelectedItem)==(culture=="ja" ? "赤" : "Red"),culture+" hover color selection");
                    Require(before.SequenceEqual(props.Select(p=>p.GetValue(settings,null))),culture+" changed semantic settings");
                }
                bg.SelectedIndex=4; hover.SelectedIndex=1;
                Require((int)props[2].GetValue(settings,null)==60 && ((Color)props[1].GetValue(settings,null)).ToArgb()==Color.White.ToArgb(),"Japanese background choice wrote invalid settings");
                Require(((Color)props[3].GetValue(settings,null)).ToArgb()==Color.Cyan.ToArgb(),"Japanese color choice wrote invalid settings");
                props[1].SetValue(settings,Color.Purple,null);props[2].SetValue(settings,43,null);
                Call(pref,"RefreshPreparedPageTexts");
                Require(bg.SelectedIndex==5 && bg.GetItemText(bg.SelectedItem)=="（カスタム）","Japanese custom preset absent");
                SetCulture("en");
                Require(bg.SelectedIndex==5 && bg.GetItemText(bg.SelectedItem)=="(Custom)" && (int)props[2].GetValue(settings,null)==43,"English custom preset lost");
            }
        }
        finally
        {
            for(int i=0;i<props.Length;i++)props[i].SetValue(settings,original[i],null);
            SetCulture("en");
        }
    }

    private static void VerifyLiveMenuAndOverlays()
    {
        SetCulture("en");
        var liveType = _assembly.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow", true);
        using (var live = (Form)Activator.CreateInstance(liveType))
        {
            var menu = live.ContextMenuStrip;
            var save = (ToolStripMenuItem)Get(live, "_miSaveCurrentFrame");
            var open = (ToolStripMenuItem)Get(live, "_miOpenPausedFrame");
            var opacity = (ToolStripMenuItem)Get(live, "_miOpacity");
            var choice = (ToolStripMenuItem)opacity.DropDownItems[0];
            var top = (ToolStripMenuItem)Get(live, "_miTopMost");
            var selected = top.Checked;
            Require(save.Text == "Save current frame", "Initial English live menu");
            foreach (var culture in new[] { "ja", "en", "ja" })
            {
                SetCulture(culture);
                menu.Show(new Point(60, 60));
                Application.DoEvents();
                Require(menu.Visible, "Live menu was not shown");
                Require(save.Text == (culture == "ja" ? "現在の画像を保存" : "Save current frame"), culture + " save frame");
                Require(open.Text == (culture == "ja" ? "現在の画像をスナップ表示" : "Open current frame as SnapWindow"), culture + " open frame");
                Require(choice.Text == (culture == "ja" ? "不透明度 100%" : "Opacity 100%"), culture + " opacity choice");
                Require((int)choice.Tag == 100 && top.Checked == selected && ReferenceEquals(live.ContextMenuStrip, menu), "Live menu state changed on language switch");
                menu.Close();
                Application.DoEvents();
                live.ClientSize = new Size(460, 260);
                liveType.GetField("OverlayEnabled", Instance).SetValue(live, true);
                Call(live, "TogglePause");
                var paused = (bool)Get(live, "_paused");
                Require((string)Get(live, "_overlayText") == (paused ? Text("Overlay.Paused") : Text("Overlay.Resumed")), culture + " live pause overlay");
                var toggle = (ToolStripMenuItem)Get(live, "_miPauseResume");
                Require(toggle.Text == (paused ? Text("Menu.Resume") : Text("Menu.Pause")), culture + " live pause menu");
            }
            // No live capture was started; the menu and overlay are exercised in the actual form.
        }
        foreach (var culture in new[] { "ja", "en" })
        {
            SetCulture(culture);
            using (var snap = (Form)Activator.CreateInstance(_snapType, new object[] { null }))
            {
                Call(snap, "SetImageAndResetZoom", new Bitmap(480, 280), null);
                snap.ClientSize = new Size(480, 280);
                _snapType.GetField("OverlayEnabled", Instance).SetValue(snap, true);
                snap.Show();
                Application.DoEvents();
                Call(snap, "ToggleHoverHighlight", true);
                Require((string)Get(snap, "_overlayText") == (culture == "ja" ? "ホバー強調：オン" : "HOVER HIGHLIGHT: ON"), culture + " snap hover status");
                Call(snap, "ZoomToPercent", 100);
                Require((string)Get(snap, "_overlayText") == (culture == "ja" ? "拡大率 100%" : "ZOOM 100%"), culture + " snap zoom status");
                snap.Close();
            }
        }
        SetCulture("en");
    }

    private static void VerifyCultureSettingsRoundTrip()
    {
        var settingsType = _assembly.GetType("Kiritori.Properties.Settings", true);
        var defaultSettings = settingsType.GetProperty("Default", Static).GetValue(null, null);
        var culture = settingsType.GetProperty("UICulture");
        var save = settingsType.GetMethod("Save", Instance);
        var reload = settingsType.GetMethod("Reload", Instance);
        var original = (string)culture.GetValue(defaultSettings, null);
        try
        {
            culture.SetValue(defaultSettings, "ja", null);
            save.Invoke(defaultSettings, null);
            reload.Invoke(defaultSettings, null);
            Require((string)culture.GetValue(defaultSettings, null) == "ja", "Japanese UICulture did not survive settings save/reload");
            culture.SetValue(defaultSettings, "en", null);
            save.Invoke(defaultSettings, null);
            reload.Invoke(defaultSettings, null);
            Require((string)culture.GetValue(defaultSettings, null) == "en", "English UICulture did not survive settings save/reload");
        }
        finally
        {
            culture.SetValue(defaultSettings, original, null);
            save.Invoke(defaultSettings, null);
            reload.Invoke(defaultSettings, null);
        }
    }

    private static void VerifyOpenWindowRelocalizes()
    {
        SetCulture("en");
        var window = (Form)Activator.CreateInstance(_snapType, new object[] { null });
        Call(window, "SetImageAndResetZoom", new Bitmap(80, 60), null);
        window.Show();
        Call(window, "EnterAnnotationMode");
        Application.DoEvents();

        try
        {
            VerifyWindowText(window, "en");
            SetCulture("ja");
            VerifyWindowText(window, "ja");
            SetCulture("en");
            VerifyWindowText(window, "en");

            VerifyTextEditorOpensLocalized(window, "en");
            VerifyTextEditorOpensLocalized(window, "ja");
        }
        finally
        {
            SetCulture("en");
            window.Close();
            window.Dispose();
        }
    }

    private static void VerifyWindowText(Form window, string culture)
    {
        var effectMenu = (ToolStripMenuItem)Get(window, "_imageEffectMenu");
        Require(effectMenu.Text == Text("ImageEffect.Menu"), culture + " image effect menu title did not update");
        var effectItems = effectMenu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        var effectKeys = new[] { "ImageEffect.None", "ImageEffect.Mosaic", "ImageEffect.Sepia", "ImageEffect.Grayscale" };
        for (int i = 0; i < effectKeys.Length; i++)
            Require(effectItems[i].Text == Text(effectKeys[i]), culture + " image effect menu item did not update: " + effectKeys[i]);
        var strengthKeys = new[] { "ImageEffect.MosaicWeak", "ImageEffect.MosaicMedium", "ImageEffect.MosaicStrong" };
        var strengthItems = effectItems[1].DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        for (int i = 0; i < strengthKeys.Length; i++)
            Require(strengthItems[i].Text == Text(strengthKeys[i]), culture + " mosaic strength did not update: " + strengthKeys[i]);

        var colorMenu = (ContextMenuStrip)Get(window, "_annotationColorMenu");
        var more = colorMenu.Items.OfType<ToolStripMenuItem>().Single(item => item.Name == "Annotation.Color.More");
        Require(more.Text == Text("Annotation.Color.More") && more.AccessibleName == Text("Annotation.Color.More"),
            culture + " color dropdown label/accessibility did not update");
        Require(more.AccessibleDescription == Text("Annotation.Color.MoreHint"), culture + " color dropdown description did not update");
        var tips = (ToolTip)Get(window, "_annotationPaletteTips");
        var colorButton = (Control)Get(window, "_annotationColorMenuButton");
        Require(tips.GetToolTip(colorButton).Contains(Text("Annotation.Color.MoreHint")), culture + " color dropdown tooltip did not update");

        var toolButtons = (RadioButton[])Get(window, "_annotationToolButtons");
        Require(toolButtons[0].AccessibleName == Text("Annotation.Move"), culture + " annotation toolbar label did not update");
        var backgroundAccessible = (string)toolButtons[0].AccessibleDescription;
        Require(backgroundAccessible == Text("Annotation.MoveHint"), culture + " annotation toolbar hint did not update");
        var picker = (Control)Get(window, "_annotationToolPickerButton");
        var pickerMenu = (ContextMenuStrip)Get(window, "_annotationToolPickerMenu");
        Require(picker.AccessibleName.Contains(Text("Annotation.ToolPicker")), culture + " tool picker label did not localize");
        foreach (var key in new[] { "Ellipse", "Pen", "Highlighter", "Step", "Mosaic" })
        {
            var item = pickerMenu.Items.OfType<ToolStripMenuItem>().Single(candidate => candidate.Name == "Annotation." + key);
            Require(item.Text == Text("Annotation." + key), culture + " secondary tool not localized: " + key);
        }
        var clear = (ToolStripMenuItem)Get(window, "_annotationClearOverflowItem");
        Require(clear.Text == Text("Annotation.Clear") && clear.AccessibleDescription == Text("Annotation.ClearHint"),
            culture + " overflow clear accessibility did not localize");
        var editAnnotation = (ToolStripMenuItem)Get(window, "_annotationModeMenuItem");
        Require(editAnnotation.Text == Text("Annotation.Done"), culture + " annotation menu command did not update");
        var undoItem = (ToolStripMenuItem)Get(window, "_annotationUndoMenuItem");
        Require(undoItem.Text == Text("Menu.UndoLastAnnotation"), culture + " annotation undo menu did not update");

        Call(window, "SetAnnotationTool", Enum.Parse(_snapType.GetNestedType("AnnotationTool", BindingFlags.NonPublic), "Text"));
        Call(window, "ShowAnnotationStyleMenu");
        var styleMenu = (ContextMenuStrip)Get(window, "_annotationStyleMenu");
        var styleKeys = new[] { "Annotation.Style.TextOutline", "Annotation.Style.TextOutlineBlack",
            "Annotation.Style.TextOutlineWhite", "Annotation.Style.TextBackground" };
        var styleItems = styleMenu.Items.OfType<ToolStripMenuItem>().ToArray();
        for (int i = 0; i < styleKeys.Length; i++)
            Require(styleItems[i].Text == Text(styleKeys[i]), culture + " text style menu did not localize: " + styleKeys[i]);
        styleMenu.Hide();
    }

    private static void VerifyTextEditorOpensLocalized(Form owner, string culture)
    {
        SetCulture(culture);
        Exception failure = null;
        using (var timer = new Timer { Interval = 40 })
        {
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                Form dialog = null;
                try
                {
                    dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form =>
                        !ReferenceEquals(form, owner) && form.FormBorderStyle == FormBorderStyle.FixedDialog);
                    Require(dialog != null, "Text editor dialog did not appear");
                    Require(dialog.Text == Text("Annotation.TextEditor.Title"), culture + " text editor title did not localize");
                    var labels = dialog.Controls.OfType<Label>().ToArray();
                    Require(labels.Single(label => label.Top == 130).Text == Text("Annotation.FontFamily"), culture + " font label did not localize");
                    Require(labels.Single(label => label.Top == 163 && label.Left == 12).Text == Text("Annotation.TextEditor.OutlineColor"), culture + " outline label did not localize");
                    Require(labels.Single(label => label.Top == 163 && label.Left == 265).Text == Text("Annotation.FontSize"), culture + " size label did not localize");
                    var outline = dialog.Controls.OfType<ComboBox>().Single(combo => combo.Top == 163);
                    Require(outline.Items[0].ToString() == Text("Annotation.TextEditor.OutlineBlack") &&
                        outline.Items[1].ToString() == Text("Annotation.TextEditor.OutlineWhite"), culture + " outline choices did not localize");
                    var background = dialog.Controls.OfType<CheckBox>().Single();
                    Require(background.Text == Text("Annotation.TextEditor.Background"), culture + " background checkbox did not localize");
                    var buttons = dialog.Controls.OfType<Button>().ToArray();
                    Require(buttons.Any(button => button.Text == Text("Annotation.TextEditor.Ok")) &&
                        buttons.Any(button => button.Text == Text("Annotation.TextEditor.Cancel")), culture + " text editor buttons did not localize");
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    if (dialog != null && !dialog.IsDisposed) dialog.Close();
                }
            };
            timer.Start();
            var method = _snapType.GetMethod("ShowAnnotationTextEditor", Instance);
            var arguments = new object[] { "Localization probe", 24, "Segoe UI", Color.Black, false };
            method.Invoke(owner, arguments);
            timer.Stop();
        }
        if (failure != null) throw failure;
    }
}

