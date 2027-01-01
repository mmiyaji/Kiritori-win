using Kiritori.Helpers;
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class SnapWindow
    {
        private Button _annotationRedoButton;
        private Button _annotationCopyButton, _annotationSaveButton;
        private PaletteActionButton _annotationToolPickerButton, _annotationArrowPickerButton;
        private ContextMenuStrip _annotationArrowPickerMenu;
        private readonly List<Bitmap> _annotationArrowMenuImages = new List<Bitmap>();
        private static readonly AnnotationArrowStyle[] ArrowPickerOrder =
        {
            AnnotationArrowStyle.Tapered, AnnotationArrowStyle.Single, AnnotationArrowStyle.Double,
            AnnotationArrowStyle.Line, AnnotationArrowStyle.Block
        };
        private ContextMenuStrip _annotationToolPickerMenu, _annotationOverflowMenu;
        private ToolStripMenuItem _annotationClearOverflowItem;
        private AnnotationTool _annotationSecondaryTool = AnnotationTool.Step;
        private int _annotationPaletteLayoutDpi;
        private Size _annotationPaletteLayoutArea;
        private Panel _annotationTopSpacer;
        private PaletteNumericFrame _annotationWidthFrame;
        private ToolStripMenuItem _annotationRedoMenuItem;
        private static readonly Color[] AnnotationColors =
        {
            Color.FromArgb(255, 138, 61), Color.FromArgb(88, 166, 255),
            Color.FromArgb(78, 201, 140), Color.FromArgb(255, 105, 180)
        };
        private static readonly string[] AnnotationColorKeys = { "Orange", "Blue", "Green", "Pink" };
        private static readonly Color[] AnnotationExtendedColors =
        {
            Color.Black, Color.White, Color.Red, Color.Yellow, Color.Cyan, Color.Purple,
            Color.Gray, Color.DarkBlue, Color.DarkGreen, Color.Gold, Color.Brown, Color.Magenta
        };
        private static readonly string[] AnnotationExtendedColorKeys =
        {
            "Black", "White", "Red", "Yellow", "Cyan", "Purple",
            "Gray", "DarkBlue", "DarkGreen", "Gold", "Brown", "Magenta"
        };

        private void InitializeAnnotationFeature()
        {
            if (_annotationFeatureInitialized || pictureBox1 == null) return;
            _annotationFeatureInitialized = true;
            pictureBox1.Paint += PictureBox1_PaintAnnotations;
            pictureBox1.MouseDown += PictureBox1_MouseDownAnnotations;
            pictureBox1.MouseMove += PictureBox1_MouseMoveAnnotations;
            pictureBox1.MouseUp += PictureBox1_MouseUpAnnotations;
            pictureBox1.MouseDoubleClick += (s, e) =>
            {
                if (_annotationMode && _annotationTool == AnnotationTool.Move && e.Button == MouseButtons.Left) BeginInlineSelectedText();
            };
            pictureBox1.Disposed += (s, e) => RestoreStandardMouseHandlers();
            CreateAnnotationPalette();
            CreateAnnotationMenuItems();
            LocationChanged += (s, e) => RepositionAnnotationPalette();
            Resize += (s, e) => SyncAnnotationPaletteVisibility();
            VisibleChanged += (s, e) => SyncAnnotationPaletteVisibility();
            DpiChanged += (s, e) => QueueAnnotationPaletteLayout();
        }

        private void CreateAnnotationMenuItems()
        {
            _annotationModeMenuItem = editPaintToolStripMenuItem ?? new ToolStripMenuItem();
            _annotationModeMenuItem.Tag = "loc:Menu.EditAnnotations";
            _annotationModeMenuItem.ShortcutKeys = (Keys)HOTS.EDIT_MSPAINT;
            _annotationUndoMenuItem = new ToolStripMenuItem(SR.T("Menu.UndoLastAnnotation"));
            _annotationUndoMenuItem.Tag = "loc:Menu.UndoLastAnnotation";
            _annotationUndoMenuItem.Click += (s, e) => UndoLastAnnotation();
            _annotationRedoMenuItem = new ToolStripMenuItem(SR.T("Annotation.Redo")) { Tag = "loc:Annotation.Redo" };
            _annotationRedoMenuItem.Click += (s, e) => RedoAnnotation();
            _annotationClearMenuItem = new ToolStripMenuItem(SR.T("Menu.ClearAnnotations"));
            _annotationClearMenuItem.Tag = "loc:Menu.ClearAnnotations";
            _annotationClearMenuItem.Click += (s, e) => ClearAnnotations();
            if (editParentMenu != null)
            {
                editParentMenu.DropDownItems.Add(new ToolStripSeparator());
                editParentMenu.DropDownItems.Add(_annotationUndoMenuItem);
                editParentMenu.DropDownItems.Add(_annotationRedoMenuItem);
                editParentMenu.DropDownItems.Add(_annotationClearMenuItem);
            }
            InitializeImageEffectMenu();
            UpdateAnnotationMenuState();
        }

        // The palette is an owned top-level window: it never consumes image pixels,
        // appears with this capture, and is omitted from Alt+Tab and the taskbar.
        private void CreateAnnotationPalette()
        {
            if (_annotationPalette != null) return;
            ThemeColors.Refresh();
            _annotationPalette = new AnnotationPaletteWindow(this)
            {
                Name = "AnnotationPalette",
                Tag = "loc:Annotation.Title",
                StartPosition = FormStartPosition.Manual,
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                MaximizeBox = false,
                MinimizeBox = false,
                AutoScaleMode = AutoScaleMode.None,
                BackColor = SettingsPalette.Canvas,
                ForeColor = SettingsPalette.Text,
                AutoScroll = false
            };
            _annotationPaletteTips = new ToolTip { ShowAlways = true, AutoPopDelay = 10000 };
            var toolsRow = NewAnnotationRow(0);
            var optionsRow = NewAnnotationRow(1);
            _annotationPaletteRows = new[] { toolsRow, optionsRow };
            _annotationPalette.Controls.AddRange(_annotationPaletteRows);

            // Frequently used tools have their own button. Secondary tools
            // share a picker whose icon remembers the last selected tool.
            var toolKeys = new[] { "Move", "Rectangle", "Arrow", "Text" };
            _annotationToolButtons = new RadioButton[toolKeys.Length];
            for (var i = 0; i < toolKeys.Length; i++)
            {
                var tool = (AnnotationTool)i;
                var glyph = toolKeys[i];
                var button = CreateAnnotationChoice("Annotation." + glyph, 34);
                button.ContentPaint = g => DrawAnnotationGlyph(g, button.ClientRectangle,
                    tool == AnnotationTool.Arrow ? GetAnnotationArrowGlyph(CurrentAnnotationArrowStyle()) : GetAnnotationToolGlyph(tool),
                    button.GlyphColor, _annotationPalette.UiDpi);
                button.CheckedChanged += (s, e) =>
                {
                    if (button.Checked && !_updatingAnnotationPalette) SetAnnotationTool(tool);
                };
                _annotationToolButtons[i] = button;
                toolsRow.Controls.Add(button);
                if (tool == AnnotationTool.Arrow)
                {
                    _annotationArrowPickerMenu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = true };
                    _annotationArrowPickerButton = CreateAnnotationAction("Annotation.ArrowStyles", 26, (s, e) => ShowAnnotationArrowPicker());
                    _annotationArrowPickerButton.AccessibleRole = AccessibleRole.ButtonDropDown;
                    _annotationArrowPickerButton.Outlined = true;
                    _annotationArrowPickerButton.ContentPaint = g => DrawPaletteChevron(g,
                        _annotationArrowPickerButton.Width / 2f, _annotationArrowPickerButton.Height / 2f,
                        _annotationPalette.UiDpi / 96f, _annotationArrowPickerButton.GlyphColor);
                    toolsRow.Controls.Add(_annotationArrowPickerButton);
                }
            }
            _annotationToolPickerMenu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = true };
            foreach (var candidate in new[] { AnnotationTool.Ellipse, AnnotationTool.Pen, AnnotationTool.Highlighter, AnnotationTool.Step, AnnotationTool.Mosaic })
            {
                var tool = candidate;
                if (tool == AnnotationTool.Step) _annotationToolPickerMenu.Items.Add(new ToolStripSeparator());
                var item = new AnnotationIconMenuItem(GetAnnotationToolGlyph(tool)) { Name = "Annotation." + tool, Tag = tool };
                item.Click += (s, e) => SetAnnotationTool(tool);
                _annotationToolPickerMenu.Items.Add(item);
            }
            _annotationToolPickerButton = CreateAnnotationAction("Annotation.ToolPicker", 46, (s, e) =>
            {
                UpdateAnnotationToolPickerState();
                _annotationToolPickerMenu.Show(_annotationToolPickerButton, new Point(0, _annotationToolPickerButton.Height));
            });
            _annotationToolPickerButton.AccessibleRole = AccessibleRole.ButtonDropDown;
            _annotationToolPickerButton.ContentPaint = g => DrawAnnotationDropdownGlyph(g, _annotationToolPickerButton,
                GetAnnotationToolGlyph(_annotationSecondaryTool));
            toolsRow.Controls.Add(_annotationToolPickerButton);
            _annotationTopSpacer = new Panel { Width = 1, Height = 34, TabStop = false, BackColor = Color.Transparent };
            toolsRow.Controls.Add(_annotationTopSpacer);
            toolsRow.Controls.Add(CreateAnnotationDivider());

            _annotationUndoButton = CreateAnnotationAction("Annotation.Undo", 34, (s, e) => UndoLastAnnotation());
            _annotationRedoButton = CreateAnnotationAction("Annotation.Redo", 34, (s, e) => RedoAnnotation());
            // Clear remains accessible in both the palette overflow and Edit menu.
            _annotationOverflowMenu = new ContextMenuStrip();
            _annotationClearOverflowItem = new AnnotationIconMenuItem(UiIconKind.Delete) { Name = "Annotation.Clear" };
            _annotationClearOverflowItem.Click += (s, e) => ClearAnnotations();
            _annotationOverflowMenu.Items.Add(_annotationClearOverflowItem);
            _annotationClearButton = CreateAnnotationAction("Annotation.MoreActions", 32, (s, e) =>
                _annotationOverflowMenu.Show(_annotationClearButton, new Point(0, _annotationClearButton.Height)));
            _annotationClearButton.AccessibleRole = AccessibleRole.ButtonDropDown;
            _annotationDoneButton = CreateAnnotationAction("Annotation.Done", 40, (s, e) => FinishAnnotationsFromPalette());
            ((PaletteActionButton)_annotationDoneButton).Primary = true;
            BindAnnotationActionGlyph(_annotationUndoButton, UiIconKind.Undo);
            BindAnnotationActionGlyph(_annotationRedoButton, UiIconKind.Redo);
            BindAnnotationActionGlyph(_annotationClearButton, UiIconKind.More);
            BindAnnotationActionGlyph(_annotationDoneButton, UiIconKind.Done);
            toolsRow.Controls.AddRange(new Control[] { _annotationUndoButton, _annotationRedoButton,
                CreateAnnotationDivider(), _annotationDoneButton, _annotationClearButton });

            _annotationColorButtons = new RadioButton[AnnotationColors.Length];
            for (var i = 0; i < AnnotationColors.Length; i++)
            {
                var color = AnnotationColors[i];
                var button = CreateAnnotationChoice("Annotation.Color." + AnnotationColorKeys[i], 30);
                button.AutoCheck = false;
                button.Swatch = true;
                button.ContentPaint = g => DrawAnnotationDirectSwatch(g, button, color);
                button.Click += (s, e) =>
                {
                    if (!_updatingAnnotationPalette)
                        SetAnnotationColor(color, CreateFillColorFromStroke(color));
                };
                _annotationColorButtons[i] = button;
                optionsRow.Controls.Add(button);
            }
            _annotationColorMenu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = true };
            for (var i = 0; i < AnnotationExtendedColors.Length; i++)
                AddAnnotationColorMenuItem(AnnotationExtendedColorKeys[i], AnnotationExtendedColors[i]);
            _annotationColorMenu.Items.Add(new ToolStripSeparator());
            var moreColors = new ToolStripMenuItem(SR.T("Annotation.Color.More"))
            {
                Name = "Annotation.Color.More", AccessibleName = SR.T("Annotation.Color.More"),
                AccessibleDescription = SR.T("Annotation.Color.MoreHint"), AccessibleRole = AccessibleRole.MenuItem
            };
            moreColors.Click += (s, e) => ShowAnnotationCustomColorDialog();
            _annotationColorMenu.Items.Add(moreColors);
            _annotationColorMenuButton = CreateAnnotationAction("Annotation.Color.More", 38, (s, e) => ShowAnnotationColorMenu());
            _annotationColorMenuButton.AccessibleRole = AccessibleRole.ButtonDropDown;
            ((PaletteActionButton)_annotationColorMenuButton).ContentPaint = g => DrawAnnotationColorMenuButton(g);
            optionsRow.Controls.Add(_annotationColorMenuButton);
            optionsRow.Controls.Add(CreateAnnotationDivider());

            _annotationStyleMenu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = true };
            _annotationStyleButton = CreateAnnotationAction("Annotation.Style", 48, (s, e) => ShowAnnotationStyleMenu());
            _annotationStyleButton.AccessibleRole = AccessibleRole.ButtonDropDown;
            ((PaletteActionButton)_annotationStyleButton).Outlined = true;
            ((PaletteActionButton)_annotationStyleButton).ContentPaint = g =>
            {
                var button = (PaletteActionButton)_annotationStyleButton;
                if (button.Enabled) DrawAnnotationDropdownGlyph(g, button, GetCurrentAnnotationStyleGlyph());
                else
                {
                    var scale = _annotationPalette.UiDpi / 96f;
                    using (var pen = new Pen(button.GlyphColor, Math.Max(1f, 1.5f * scale))
                    { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        var state = g.Save();
                        try
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.DrawLine(pen, button.Width / 2f - 4 * scale, button.Height / 2f,
                                button.Width / 2f + 4 * scale, button.Height / 2f);
                        }
                        finally { g.Restore(state); }
                    }
                }
            };
            optionsRow.Controls.Add(_annotationStyleButton);
            _annotationWidthInput = new PaletteWidthInput { Minimum = 2, Maximum = 16, Value = 2, Width = 54,
                BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Center, BackColor = SettingsPalette.Card };
            _annotationWidthInput.ValueChanged += (s, e) =>
            {
                if (_updatingAnnotationPalette) return;
                var width = (int)_annotationWidthInput.Value;
                if (!CommitInlineText()) { RefreshAnnotationUi(); return; }
                var tool = GetAnnotationStyleTool();
                if (tool == AnnotationTool.Text || tool == AnnotationTool.Step) SetAnnotationFontSize(width);
                else
                {
                    BeginAnnotationHistoryChange();
                    ApplyToSelectedShapeOrDefaults(shape => shape.StrokeWidth = width, () => _annotationStrokeWidth = width);
                    ApplyToPreviewShape(shape => shape.StrokeWidth = width);
                    CommitAnnotationHistoryChange();
                }
                RefreshAnnotationUi();
            };
            _annotationWidthFrame = new PaletteNumericFrame(_annotationWidthInput,
                () => GetSelectedAnnotation()?.StrokeColor ?? _annotationStrokeColor,
                () => GetAnnotationStyleTool() == AnnotationTool.Text || GetAnnotationStyleTool() == AnnotationTool.Step);
            optionsRow.Controls.Add(_annotationWidthFrame);
            optionsRow.Controls.Add(CreateAnnotationDivider());
            _annotationCopyButton = CreateAnnotationAction("Annotation.Copy", 64, (s, e) => ExecuteWindowShortcut(WindowShortcutAction.Copy));
            _annotationSaveButton = CreateAnnotationAction("Annotation.Save", 64, (s, e) => ExecuteWindowShortcut(WindowShortcutAction.Save));
            BindAnnotationActionGlyph(_annotationCopyButton, UiIconKind.Copy, true);
            BindAnnotationActionGlyph(_annotationSaveButton, UiIconKind.Save, true);
            optionsRow.Controls.AddRange(new Control[] { _annotationCopyButton, _annotationSaveButton });
            _annotationPalette.DpiChanged += (s, e) => QueueAnnotationPaletteLayout();
            _annotationWidthFrame.RefreshColors();
            foreach (var menu in new[] { _annotationToolPickerMenu, _annotationOverflowMenu, _annotationColorMenu, _annotationStyleMenu, _annotationArrowPickerMenu })
                if (menu != null) menu.Opening += (s, e) => PrepareAnnotationMenu((ContextMenuStrip)s);
            ApplyAnnotationPaletteLocalization();
        }

        private static FlowLayoutPanel NewAnnotationRow(int index)
            => new FlowLayoutPanel { WrapContents = true, TabIndex = index, Margin = Padding.Empty,
                BackColor = Color.Transparent, Padding = Padding.Empty };

        private PaletteChoice CreateAnnotationChoice(string key, int width)
            => new PaletteChoice { Appearance = Appearance.Button, AutoCheck = true,
                Name = key, Width = width, Height = 34, FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false };

        private Control CreateAnnotationDivider()
        {
            var divider = new Panel { Width = 8, Height = 34, TabStop = false, BackColor = Color.Transparent };
            divider.Paint += (s, e) =>
            {
                using (var pen = new Pen(SettingsPalette.Border))
                    e.Graphics.DrawLine(pen, divider.Width / 2, divider.Height / 5, divider.Width / 2, divider.Height * 4 / 5);
            };
            return divider;
        }

        private PaletteActionButton CreateAnnotationAction(string key, int width, EventHandler action)
        {
            var button = new PaletteActionButton { Name = key, Width = width, Height = 34,
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            button.Click += (sender, e) => { if (CommitInlineText()) action(sender, e); };
            return button;
        }

        private void BindAnnotationActionGlyph(Button button, UiIconKind glyph, bool text = false)
        {
            var action = (PaletteActionButton)button;
            action.ContentPaint = graphics =>
            {
                var bounds = action.ClientRectangle;
                if (!text)
                {
                    DrawAnnotationGlyph(graphics, bounds, glyph, action.GlyphColor, _annotationPalette.UiDpi);
                    return;
                }
                var dpi = _annotationPalette.UiDpi;
                int scale(int value) => Math.Max(1, (int)Math.Round(value * dpi / 96f));
                int textWidth = TextRenderer.MeasureText(action.Text, action.Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                var icon = new Rectangle(Math.Max(scale(4), (bounds.Width - textWidth - scale(24)) / 2), 0, scale(20), bounds.Height);
                DrawAnnotationGlyph(graphics, icon, glyph, action.GlyphColor, dpi);
                var caption = new Rectangle(icon.Right + scale(4), 0, Math.Max(1, bounds.Right - icon.Right - scale(7)), bounds.Height);
                TextRenderer.DrawText(graphics, action.Text, action.Font, caption, action.GlyphColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            };
        }

        private void DrawAnnotationDropdownGlyph(Graphics graphics, PaletteActionButton button, UiIconKind glyph)
        {
            var scale = _annotationPalette.UiDpi / 96f;
            var glyphBounds = new Rectangle(0, 0, Math.Max(1, button.Width - (int)(13 * scale)), button.Height);
            DrawAnnotationGlyph(graphics, glyphBounds, glyph, button.GlyphColor, _annotationPalette.UiDpi);
            DrawPaletteChevron(graphics, button.Width - 9 * scale, button.Height / 2f, scale, button.GlyphColor);
        }

        private static void DrawPaletteChevron(Graphics graphics, float x, float y, float scale, Color color)
        {
            int size = Math.Max(1, (int)Math.Round(14 * scale));
            var bounds = new Rectangle((int)Math.Round(x - size / 2f), (int)Math.Round(y - size / 2f), size, size);
            UiIcon.Draw(graphics, bounds, UiIconKind.ChevronDown, color, size);
        }

        private void DrawAnnotationDirectSwatch(Graphics graphics, PaletteChoice button, Color color)
        {
            var scale = _annotationPalette.UiDpi / 96f;
            int size = Math.Max(8, (int)Math.Round(18 * scale));
            var rect = new Rectangle((button.Width - size) / 2, (button.Height - size) / 2, size, size);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(button.Enabled ? color : SystemColors.ControlDark))
            using (var outline = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(130, SettingsPalette.Text), Math.Max(1f, scale)))
            {
                graphics.FillEllipse(brush, rect);
                graphics.DrawEllipse(outline, rect);
            }
            if (button.Checked)
            {
                rect.Inflate(Math.Max(2, (int)Math.Round(3 * scale)), Math.Max(2, (int)Math.Round(3 * scale)));
                using (var ring = new Pen(SettingsPalette.Accent, Math.Max(1.5f, 1.5f * scale)))
                    graphics.DrawEllipse(ring, rect);
            }
        }

        // Keep hint aliases derived from the actual shortcut routing. A custom
        // action (or registered global shortcut) takes precedence over an alias.
        private static bool IsAnnotationAliasAvailable(Keys key, WindowShortcutMap map, HashSet<Keys> globalKeys)
            => !map.TryResolve(key, out _) && !globalKeys.Contains(key);

        private void RefreshAnnotationToolShortcutHints()
        {
            if (_annotationPalette == null || _annotationPalette.IsDisposed || _annotationToolButtons == null) return;
            var keys = new[] { "Move", "Rectangle", "Arrow", "Text" };
            var aliases = new[] { new[] { Keys.M, Keys.V }, new[] { Keys.R }, new[] { Keys.A }, new[] { Keys.T } };
            var map = WindowShortcutMap.Current;
            var globalKeys = new HashSet<Keys>(WindowShortcutMap.GlobalKeys());
            for (int i = 0; i < keys.Length; i++)
            {
                var button = _annotationToolButtons[i];
                var key = "Annotation." + keys[i];
                button.AccessibleName = SR.T(key);
                button.AccessibleDescription = SR.T(key + "Hint");
                var available = aliases[i].Where(keyData => IsAnnotationAliasAvailable(keyData, map, globalKeys)).Select(WindowShortcutMap.ToDisplayText).ToArray();
                var shortcut = available.Length == 0 ? "" : " (" + string.Join(", ", available) + ")";
                _annotationPaletteTips.SetToolTip(button, button.AccessibleName + shortcut + "\n" + button.AccessibleDescription);
            }
            UpdateAnnotationToolPickerState();
        }

        private void UpdateAnnotationToolPickerState()
        {
            if (_annotationToolPickerButton == null) return;
            bool secondary = (int)_annotationTool >= _annotationToolButtons.Length;
            if (secondary) _annotationSecondaryTool = _annotationTool;
            _annotationToolPickerButton.Selected = secondary;
            var map = WindowShortcutMap.Current;
            var globalKeys = new HashSet<Keys>(WindowShortcutMap.GlobalKeys());
            foreach (ToolStripItem toolItem in _annotationToolPickerMenu.Items)
            {
                if (!(toolItem is ToolStripMenuItem item) || !(item.Tag is AnnotationTool tool)) continue;
                var toolKey = "Annotation." + tool;
                var alias = tool == AnnotationTool.Ellipse ? Keys.O : tool == AnnotationTool.Pen ? Keys.P :
                    tool == AnnotationTool.Highlighter ? Keys.H : tool == AnnotationTool.Step ? Keys.N : Keys.B;
                item.Text = SR.T(toolKey);
                item.ShortcutKeyDisplayString = IsAnnotationAliasAvailable(alias, map, globalKeys) ? WindowShortcutMap.ToDisplayText(alias) : "";
                item.AccessibleName = item.Text;
                item.AccessibleDescription = SR.T("Annotation." + tool + "Hint");
                item.Checked = secondary && tool == _annotationTool;
            }
            var key = "Annotation." + _annotationSecondaryTool;
            _annotationToolPickerButton.AccessibleName = SR.T("Annotation.ToolPicker") + ": " +
                string.Format(SR.T(secondary ? "Annotation.ToolPickerSelected" : "Annotation.ToolPickerNotSelected"), SR.T(key));
            _annotationToolPickerButton.AccessibleDescription = SR.T("Annotation.ToolPickerHint");
            _annotationPaletteTips.SetToolTip(_annotationToolPickerButton, _annotationToolPickerButton.AccessibleName + "\n" +
                _annotationToolPickerButton.AccessibleDescription);
            _annotationToolPickerButton.Invalidate();
        }

        private void FocusCurrentAnnotationTool()
        {
            int i = (int)_annotationTool;
            if (i >= 0 && i < _annotationToolButtons.Length) _annotationToolButtons[i].Focus();
            else _annotationToolPickerButton?.Focus();
        }

        private void ApplyAnnotationPaletteLocalization()
        {
            if (_annotationPalette == null || _annotationPalette.IsDisposed) return;
            _annotationPalette.SetUiDpi(_annotationPalette.UiDpi);
            Localizer.Apply(_annotationPalette);
            _annotationWidthInput.AccessibleName = SR.T("Annotation.Width");
            _annotationPaletteTips.SetToolTip(_annotationWidthInput, SR.T("Annotation.WidthHint"));
            foreach (ToolStripItem item in _annotationColorMenu.Items)
            {
                if (string.IsNullOrEmpty(item.Name) || !item.Name.StartsWith("Annotation.Color.", StringComparison.Ordinal)) continue;
                var key = item.Name.Substring("Annotation.Color.".Length);
                item.Text = SR.T("Annotation.Color." + key);
                item.AccessibleName = item.Text;
                var menuItem = item as ToolStripMenuItem;
                if (menuItem != null && key == "More") menuItem.AccessibleDescription = SR.T("Annotation.Color.MoreHint");
            }
            RefreshAnnotationToolShortcutHints();
            UpdateAnnotationArrowPickerState();
            for (var i = 0; i < _annotationColorButtons.Length; i++)
                SetAnnotationControlDescription(_annotationColorButtons[i], "Annotation.Color." + AnnotationColorKeys[i], null);
            SetAnnotationControlDescription(_annotationColorMenuButton, "Annotation.Color.More", "Annotation.Color.MoreHint");
            SetAnnotationControlDescription(_annotationUndoButton, "Annotation.Undo", "Annotation.UndoHint");
            SetAnnotationControlDescription(_annotationRedoButton, "Annotation.Redo", "Annotation.RedoHint");
            SetAnnotationControlDescription(_annotationClearButton, "Annotation.MoreActions", "Annotation.MoreActionsHint");
            _annotationClearOverflowItem.Text = SR.T("Annotation.Clear");
            _annotationClearOverflowItem.AccessibleName = _annotationClearOverflowItem.Text;
            _annotationClearOverflowItem.AccessibleDescription = SR.T("Annotation.ClearHint");
            _annotationCopyButton.Text = SR.T("Text.Copy");
            _annotationSaveButton.Text = SR.T("Text.Save");
            SetAnnotationControlDescription(_annotationCopyButton, "Text.Copy", "Annotation.CopyHint");
            SetAnnotationControlDescription(_annotationSaveButton, "Text.Save", "Annotation.SaveHint");
            SetAnnotationControlDescription(_annotationDoneButton, "Annotation.Done", "Annotation.DoneHint");
            UpdateAnnotationMenuState();
            _annotationPaletteLayoutDpi = 0;
            RepositionAnnotationPalette();
        }

        private void SetAnnotationControlDescription(Control control, string nameKey, string hintKey)
        {
            control.AccessibleName = SR.T(nameKey);
            control.AccessibleDescription = hintKey == null ? null : SR.T(hintKey);
            _annotationPaletteTips.SetToolTip(control, control.AccessibleName + (hintKey == null ? "" : "\n" + control.AccessibleDescription));
        }

        private AnnotationArrowStyle CurrentAnnotationArrowStyle()
        {
            var selected = GetSelectedAnnotation();
            return selected != null && selected.Kind == AnnotationShapeKind.Arrow ? selected.ArrowStyle : _annotationArrowStyle;
        }

        private void UpdateAnnotationArrowPickerState()
        {
            if (_annotationArrowPickerButton == null) return;
            var current = CurrentAnnotationArrowStyle();
            _annotationArrowPickerButton.Selected = _annotationTool == AnnotationTool.Arrow || GetAnnotationStyleTool() == AnnotationTool.Arrow;
            _annotationArrowPickerButton.AccessibleName = SR.T("Annotation.ArrowStyles") + ": " + SR.T("Annotation.Style." + current);
            _annotationArrowPickerButton.AccessibleDescription = SR.T("Annotation.ArrowStylesHint");
            _annotationPaletteTips.SetToolTip(_annotationArrowPickerButton,
                _annotationArrowPickerButton.AccessibleName + "\n" + _annotationArrowPickerButton.AccessibleDescription);
            _annotationArrowPickerButton.Invalidate();
            _annotationToolButtons[(int)AnnotationTool.Arrow]?.Invalidate();
        }

        private void ClearAnnotationArrowPickerItems()
        {
            if (_annotationArrowPickerMenu != null)
                while (_annotationArrowPickerMenu.Items.Count > 0) _annotationArrowPickerMenu.Items[0].Dispose();
            foreach (var image in _annotationArrowMenuImages) image.Dispose();
            _annotationArrowMenuImages.Clear();
        }

        private void DrawAnnotationArrowPreview(Graphics graphics, Rectangle bounds, AnnotationArrowStyle style, Color color)
        {
            // Use the same renderer as the actual shape, not a pictogram approximating the selected style.
            float scale = Math.Min(bounds.Width / 58f, bounds.Height / 22f);
            if (scale <= 0) return;
            var state = graphics.Save();
            try
            {
                graphics.TranslateTransform(bounds.X + (bounds.Width - 58 * scale) / 2f,
                    bounds.Y + (bounds.Height - 22 * scale) / 2f);
                graphics.ScaleTransform(scale, scale);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var shape = new AnnotationShape { Kind = AnnotationShapeKind.Arrow, ArrowStyle = style,
                    Start = new Point(5, 15), End = new Point(53, 7), StrokeWidth = 2, StrokeColor = color };
                DrawArrowAnnotationShape(graphics, shape, null, Size.Empty);
            }
            finally { graphics.Restore(state); }
        }

        private Bitmap CreateAnnotationArrowPreview(AnnotationArrowStyle style, Color color)
        {
            var scale = _annotationPalette.UiDpi / 96f;
            var bitmap = new Bitmap(Math.Max(1, (int)Math.Round(58 * scale)), Math.Max(1, (int)Math.Round(22 * scale)));
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                    DrawAnnotationArrowPreview(graphics, new Rectangle(Point.Empty, bitmap.Size), style, color);
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private void ShowAnnotationArrowPicker()
        {
            ClearAnnotationArrowPickerItems();
            ThemeColors.Refresh();
            var current = CurrentAnnotationArrowStyle();
            foreach (var style in ArrowPickerOrder)
            {
                var key = "Annotation.Style." + style;
                var image = CreateAnnotationArrowPreview(style, SettingsPalette.Text);
                _annotationArrowMenuImages.Add(image);
                var item = new AnnotationIconMenuItem(style)
                {
                    Text = SR.T(key), Image = image, Name = key, AccessibleName = SR.T(key), Checked = style == current,
                    ImageScaling = ToolStripItemImageScaling.None
                };
                item.Click += (s, e) => ChooseAnnotationArrowStyle(style);
                _annotationArrowPickerMenu.Items.Add(item);
            }
            // Anchor the dropdown to the complete arrow control rather than the old style row.
            _annotationArrowPickerMenu.Show(_annotationArrowPickerButton,
                new Point(-_annotationToolButtons[(int)AnnotationTool.Arrow].Width, _annotationArrowPickerButton.Height));
        }

        private void ChooseAnnotationArrowStyle(AnnotationArrowStyle style)
        {
            if (!CommitInlineText()) return;
            var selected = GetSelectedAnnotation();
            if (selected == null || selected.Kind != AnnotationShapeKind.Arrow)
            {
                if (_annotationTool != AnnotationTool.Arrow) SetAnnotationTool(AnnotationTool.Arrow);
            }
            SetAnnotationArrowStyle(style);
            RememberAnnotationArrowStyle(style);
        }

        private void ShowAnnotationStyleMenu()
        {
            if (GetAnnotationStyleTool() == AnnotationTool.Arrow)
            {
                ShowAnnotationArrowPicker();
                return;
            }
            while (_annotationStyleMenu.Items.Count > 0) _annotationStyleMenu.Items[0].Dispose();
            var selected = GetSelectedAnnotation();
            var tool = GetAnnotationStyleTool();
            if (tool == AnnotationTool.Text)
            {
                var background = selected == null ? _annotationTextBackground : selected.TextBackground;
                var outlineColor = selected == null ? _annotationTextOutlineColor : selected.TextOutlineColor;
                AddAnnotationStyleItem("TextOutline", UiIconKind.TextOutline, !background, () => SetAnnotationTextBackground(false));
                AddAnnotationStyleItem("TextOutlineBlack", UiIconKind.TextOutline, outlineColor != Color.White, () => SetAnnotationTextOutlineColor(Color.Black), Color.Black);
                AddAnnotationStyleItem("TextOutlineWhite", UiIconKind.TextOutline, outlineColor == Color.White, () => SetAnnotationTextOutlineColor(Color.White), Color.White);
                AddAnnotationStyleItem("TextBackground", UiIconKind.TextBackground, background, () => SetAnnotationTextBackground(true));
                if (selected != null) AddAnnotationStyleItem("EditText", UiIconKind.Text, false, EditSelectedAnnotationText);
                _annotationStyleMenu.Show(_annotationStyleButton, new Point(0, _annotationStyleButton.Height));
                return;
            }
            if (tool == AnnotationTool.Mosaic)
            {
                var block = selected == null ? _annotationMosaicBlockSize : selected.MosaicBlockSize;
                AddAnnotationStyleItem("MosaicWeak", UiIconKind.MosaicFine, block == 8, () => SetAnnotationMosaicBlockSize(8));
                AddAnnotationStyleItem("MosaicMedium", UiIconKind.MosaicMedium, block == 16, () => SetAnnotationMosaicBlockSize(16));
                AddAnnotationStyleItem("MosaicStrong", UiIconKind.MosaicCoarse, block == 24, () => SetAnnotationMosaicBlockSize(24));
                _annotationStyleMenu.Show(_annotationStyleButton, new Point(0, _annotationStyleButton.Height));
                return;
            }
            var shapeStyle = tool == AnnotationTool.Rectangle || tool == AnnotationTool.Ellipse;
            var keys = new[] { "Filled", "Outline" };
            if (!shapeStyle) return;
            var current = (int)(selected == null ? _annotationRectangleStyle : selected.RectangleStyle);
            for (var i = 0; i < keys.Length; i++)
            {
                var index = i;
                var item = new AnnotationIconMenuItem(GetAnnotationShapeGlyph(tool, (AnnotationRectangleStyle)i))
                { Text = SR.T("Annotation.Style." + keys[i]), Checked = i == current };
                item.Click += (s, e) =>
                {
                    SetAnnotationRectangleStyle((AnnotationRectangleStyle)index);
                };
                _annotationStyleMenu.Items.Add(item);
            }
            _annotationStyleMenu.Show(_annotationStyleButton, new Point(0, _annotationStyleButton.Height));
        }

        private void AddAnnotationStyleItem(string key, UiIconKind glyph, bool selected, Action action, Color? badge = null)
        {
            var item = new AnnotationIconMenuItem(glyph, badge) { Text = SR.T("Annotation.Style." + key), Checked = selected };
            item.Click += (s, e) => action();
            _annotationStyleMenu.Items.Add(item);
        }

        private AnnotationTool GetAnnotationStyleTool()
        {
            var selected = GetSelectedAnnotation();
            if (selected == null) return _annotationTool;
            switch (selected.Kind)
            {
                case AnnotationShapeKind.Rectangle: return AnnotationTool.Rectangle;
                case AnnotationShapeKind.Text: return AnnotationTool.Text;
                case AnnotationShapeKind.Step: return AnnotationTool.Step;
                case AnnotationShapeKind.Mosaic: return AnnotationTool.Mosaic;
                case AnnotationShapeKind.Ellipse: return AnnotationTool.Ellipse;
                case AnnotationShapeKind.Pen: return AnnotationTool.Pen;
                case AnnotationShapeKind.Highlighter: return AnnotationTool.Highlighter;
                default: return AnnotationTool.Arrow;
            }
        }

        private void UpdateAnnotationPaletteState()
        {
            if (_annotationPalette == null || _annotationPalette.IsDisposed) return;
            _updatingAnnotationPalette = true;
            try
            {
                for (var i = 0; i < _annotationToolButtons.Length; i++)
                    SetAnnotationChoiceState(_annotationToolButtons[i], i == (int)_annotationTool);
                UpdateAnnotationToolPickerState();
                UpdateAnnotationArrowPickerState();
                var selected = GetSelectedAnnotation();
                var color = selected == null ? _annotationStrokeColor : selected.StrokeColor;
                for (var i = 0; i < _annotationColorButtons.Length; i++)
                    SetAnnotationChoiceState(_annotationColorButtons[i], color.ToArgb() == AnnotationColors[i].ToArgb());
                var tool = GetAnnotationStyleTool();
                var enabled = tool != AnnotationTool.Move;
                _annotationStyleButton.Visible = tool != AnnotationTool.Arrow;
                _annotationStyleButton.Enabled = enabled && tool != AnnotationTool.Arrow && tool != AnnotationTool.Step && tool != AnnotationTool.Pen && tool != AnnotationTool.Highlighter;
                var style = tool == AnnotationTool.Rectangle || tool == AnnotationTool.Ellipse
                    ? (selected == null ? _annotationRectangleStyle : selected.RectangleStyle).ToString()
                    : tool == AnnotationTool.Arrow ? (selected == null ? _annotationArrowStyle : selected.ArrowStyle).ToString()
                    : tool == AnnotationTool.Text ? ((selected == null ? _annotationTextBackground : selected.TextBackground) ? "TextBackground" : "TextOutline")
                    : tool == AnnotationTool.Mosaic ? ((selected == null ? _annotationMosaicBlockSize : selected.MosaicBlockSize) == 8 ? "MosaicWeak" : (selected == null ? _annotationMosaicBlockSize : selected.MosaicBlockSize) == 24 ? "MosaicStrong" : "MosaicMedium") : "Single";
                _annotationStyleButton.AccessibleName = _annotationStyleButton.Enabled ? SR.T("Annotation.Style") + ": " + SR.T("Annotation.Style." + style) : SR.T("Annotation.Style");
                _annotationPaletteTips.SetToolTip(_annotationStyleButton, _annotationStyleButton.AccessibleName + " ▾");
                _annotationStyleButton.Invalidate();
                var fontTool = tool == AnnotationTool.Text || tool == AnnotationTool.Step;
                _annotationWidthFrame.Enabled = enabled && tool != AnnotationTool.Mosaic;
                _annotationWidthInput.Enabled = enabled && tool != AnnotationTool.Mosaic;
                foreach (var button in _annotationColorButtons) button.Enabled = enabled && tool != AnnotationTool.Mosaic;
                _annotationColorMenuButton.Enabled = enabled && tool != AnnotationTool.Mosaic;
                _annotationColorMenuButton.Invalidate();
                UpdateAnnotationColorMenuState();
                _annotationWidthInput.Maximum = fontTool ? 72 : 16;
                _annotationWidthInput.Minimum = fontTool ? 12 : 2;
                _annotationWidthInput.AccessibleName = SR.T(fontTool ? "Annotation.FontSize" : "Annotation.Width");
                _annotationPaletteTips.SetToolTip(_annotationWidthInput, SR.T(fontTool ? "Annotation.FontSize" : "Annotation.WidthHint"));
                var width = fontTool ? (selected == null ? _annotationFontSize : selected.FontSize) : selected == null ? _annotationStrokeWidth : selected.StrokeWidth;
                _annotationWidthInput.Value = Math.Max(_annotationWidthInput.Minimum, Math.Min(_annotationWidthInput.Maximum, width));
                _annotationWidthFrame.Invalidate();
                _annotationUndoButton.Enabled = CanUndoAnnotations;
                _annotationRedoButton.Enabled = CanRedoAnnotations;
                if (_annotationUndoMenuItem != null) _annotationUndoMenuItem.Enabled = CanUndoAnnotations;
                if (_annotationRedoMenuItem != null) _annotationRedoMenuItem.Enabled = CanRedoAnnotations;
                _annotationClearOverflowItem.Enabled = _annotations.Count > 0;
                var hintKey = selected != null ? "Annotation.SelectedHint" : tool == AnnotationTool.Move ? "Annotation.MoveHint" : "Annotation.DrawHint";
                _annotationPalette.AccessibleDescription = string.Format(SR.T("Annotation.Status"), _annotations.Count, SR.T(hintKey));
            }
            finally { _updatingAnnotationPalette = false; }
        }

        private static void SetAnnotationChoiceState(RadioButton button, bool selected)
        {
            if (button.Checked != selected) button.Checked = selected;
            button.Invalidate();
        }

        private void SetAnnotationPaletteVisible(bool visible)
        {
            if (_annotationPalette == null || _annotationPalette.IsDisposed) return;
            if (!visible || !Visible || WindowState == FormWindowState.Minimized)
            {
                _annotationPalette.Hide();
                return;
            }
            RepositionAnnotationPalette();
            if (!_annotationPalette.Visible)
            {
                ThemeColors.Refresh();
                _annotationPalette.BackColor = SettingsPalette.Canvas;
                _annotationPalette.ForeColor = SettingsPalette.Text;
                _annotationWidthFrame?.RefreshColors();
                _annotationPalette.Show(this);
                _annotationPaletteLayoutDpi = 0;
                _annotationPalette.Invalidate(true);
            }
            // Showing on another DPI monitor can change the final non-client size.
            RepositionAnnotationPalette();
        }

        private void SyncAnnotationPaletteVisibility()
        {
            if (IsDisposed || Disposing) return;
            SetAnnotationPaletteVisible(_annotationMode);
        }

        private void FinishAnnotationsFromPalette()
        {
            // Commit pending native spinner text while the selected annotation
            // still exists. Hiding first can validate against default tool state.
            if (_annotationWidthInput is PaletteWidthInput input && input.ContainsFocus)
                input.CommitPendingEdit();
            ExitAnnotationMode();
            if (Visible && !IsDisposed) Activate();
        }

        private void QueueAnnotationPaletteLayout()
        {
            if (!IsHandleCreated || IsDisposed || Disposing) return;
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed && !Disposing) RepositionAnnotationPalette();
            }));
        }

        private void LayoutAnnotationPalette()
        {
            if (_annotationPalette == null || _annotationPalette.IsDisposed) return;
            var area = Screen.FromRectangle(Bounds).WorkingArea;
            int dpi = IsHandleCreated ? GetAnnotationWindowDpi(Handle) : 96;
            LayoutAnnotationPaletteForArea(area.Size, dpi);
        }

        private void LayoutAnnotationPaletteForArea(Size area, int dpi)
        {
            if (_annotationPaletteLayoutDpi == dpi && _annotationPaletteLayoutArea == area) return;
            _annotationPaletteLayoutDpi = dpi;
            _annotationPaletteLayoutArea = area;
            _annotationPalette.SetUiDpi(dpi);
            var scale = dpi / 96f;
            int px(int value) => Math.Max(1, (int)Math.Round(value * scale));
            int inset = px(8), rowHeight = px(34);
            int availableWidth = Math.Max(px(100), area.Width - px(12));
            _annotationPalette.SuspendLayout();
            try
            {
                _annotationPalette.AutoScroll = false;
                _annotationPalette.AutoScrollMinSize = Size.Empty;
                _annotationPalette.AutoScrollPosition = Point.Empty;
                _annotationPalette.AutoScroll = false;
                _annotationPalette.HorizontalScroll.Visible = false;
                _annotationPalette.VerticalScroll.Visible = false;
                int preferred = 0;
                foreach (var row in _annotationPaletteRows)
                {
                    row.SuspendLayout();
                    int rowWidth = 0;
                    foreach (Control control in row.Controls)
                    {
                        int logicalWidth = control == _annotationToolPickerButton ? 46
                            : control == _annotationArrowPickerButton ? 26
                            : control == _annotationColorMenuButton ? 38
                            : control == _annotationStyleButton ? 48
                            : control == _annotationWidthFrame ? 102
                            : control == _annotationDoneButton ? 40
                            : control == _annotationClearButton ? 32
                            : control == _annotationCopyButton || control == _annotationSaveButton ? 64
                            : control is PaletteChoice choice && choice.Swatch ? 30
                            : control is Button || control is RadioButton ? 34 : 8;
                        int width = control == _annotationTopSpacer ? 1 : px(logicalWidth);
                        if (control == _annotationCopyButton || control == _annotationSaveButton)
                            width = Math.Max(width, TextRenderer.MeasureText(control.Text, _annotationPalette.Font,
                                Size.Empty, TextFormatFlags.NoPadding).Width + px(34));
                        if (control != _annotationTopSpacer) width = Math.Min(width, Math.Max(px(30), availableWidth - inset * 2));
                        control.Size = new Size(width, rowHeight);
                        int top = control == _annotationWidthInput ? Math.Max(0, (rowHeight - control.Height) / 2) : 0;
                        int bottom = control == _annotationWidthInput ? Math.Max(0, rowHeight - control.Height - top) : 0;
                        control.Margin = control == _annotationTopSpacer ? Padding.Empty :
                            new Padding(0, top, control == _annotationToolButtons[(int)AnnotationTool.Arrow] ? 0 : px(2), bottom);
                        rowWidth += control.Width + control.Margin.Horizontal;
                    }
                    preferred = Math.Max(preferred, rowWidth);
                }
                int clientWidth = Math.Min(availableWidth, preferred + inset * 2);
                int innerWidth = Math.Max(1, clientWidth - inset * 2);
                int measureHeight()
                {
                    int total = inset;
                    foreach (var row in _annotationPaletteRows)
                    {
                        int used = 0, lines = 1;
                        foreach (Control child in row.Controls)
                        {
                            int extent = child.Width + child.Margin.Horizontal;
                            if (used > 0 && used + extent > innerWidth) { lines++; used = 0; }
                            used += extent;
                        }
                        total += rowHeight * lines + px(5);
                    }
                    return total - px(5) + inset;
                }
                int heightLimit = Math.Max(px(44), area.Height - px(12));
                if (measureHeight() > heightLimit)
                {
                    // WinForms consumes client width when its vertical scrollbar appears.
                    // Reserve it before wrapping so no horizontal scrollbar or clipped action is needed.
                    innerWidth = Math.Max(1, innerWidth - Math.Max(SystemInformation.VerticalScrollBarWidth, px(18)));
                    foreach (var row in _annotationPaletteRows)
                        foreach (Control child in row.Controls)
                            child.Width = Math.Min(child.Width, Math.Max(1, innerWidth - child.Margin.Horizontal));
                }
                int toolsWidth = 0;
                foreach (Control child in _annotationPaletteRows[0].Controls) toolsWidth += child.Width + child.Margin.Horizontal;
                if (innerWidth > toolsWidth) _annotationTopSpacer.Width += innerWidth - toolsWidth;
                int y = inset;
                foreach (var row in _annotationPaletteRows)
                {
                    int used = 0, lines = 1;
                    foreach (Control child in row.Controls)
                    {
                        int extent = child.Width + child.Margin.Horizontal;
                        if (used > 0 && used + extent > innerWidth) { lines++; used = 0; }
                        used += extent;
                    }
                    row.SetBounds(inset, y, innerWidth, rowHeight * lines);
                    row.ResumeLayout(true);
                    y += row.Height + px(5);
                }
                int contentHeight = y - px(5) + inset;
                int visibleHeight = Math.Min(contentHeight, heightLimit);
                _annotationPalette.SetPhysicalClientSize(new Size(clientWidth, visibleHeight));
                if (visibleHeight < contentHeight)
                {
                    _annotationPalette.AutoScrollMinSize = new Size(0, contentHeight);
                    _annotationPalette.AutoScroll = true;
                }
                else
                {
                    _annotationPalette.AutoScroll = false;
                    _annotationPalette.HorizontalScroll.Visible = false;
                    _annotationPalette.VerticalScroll.Visible = false;
                    // Borderless outer dimensions equal the client when scrollbars are absent.
                    // Direct Size also avoids a stale WinForms scrollbar-width adjustment.
                    _annotationPalette.Size = new Size(clientWidth, visibleHeight);
                }
                _annotationPalette.Invalidate();
            }
            finally { _annotationPalette.ResumeLayout(true); }
        }

        private void RepositionAnnotationPalette()
        {
            if (_annotationPalette == null || _annotationPalette.IsDisposed || _positioningAnnotationPalette || WindowState == FormWindowState.Minimized) return;
            _positioningAnnotationPalette = true;
            try
            {
                LayoutAnnotationPalette();
                var area = Screen.FromRectangle(Bounds).WorkingArea;
                var gap = Math.Max(6, _annotationPalette.UiDpi / 12);
                var location = GetAnnotationPaletteLocation(Bounds, _annotationPalette.Size, area, gap);
                if (_annotationPalette.Location != location) _annotationPalette.Location = location;
            }
            finally { _positioningAnnotationPalette = false; }
        }

        // Screen coordinates support monitors left/above the primary display. Prefer
        // below, then above, then either side; if space is exhausted minimize overlap.
        private static Point GetAnnotationPaletteLocation(Rectangle owner, Size palette, Rectangle area, int gap)
        {
            var centeredX = owner.Left + (owner.Width - palette.Width) / 2;
            var centeredY = owner.Top + (owner.Height - palette.Height) / 2;
            var candidates = new[]
            {
                new Point(centeredX, owner.Bottom + gap), new Point(centeredX, owner.Top - palette.Height - gap),
                new Point(owner.Right + gap, centeredY), new Point(owner.Left - palette.Width - gap, centeredY)
            };
            var best = Point.Empty;
            long bestOverlap = long.MaxValue;
            foreach (var candidate in candidates)
            {
                var point = new Point(Math.Max(area.Left, Math.Min(area.Right - palette.Width, candidate.X)),
                    Math.Max(area.Top, Math.Min(area.Bottom - palette.Height, candidate.Y)));
                var overlap = Rectangle.Intersect(owner, new Rectangle(point, palette));
                var overlapArea = (long)overlap.Width * overlap.Height;
                if (overlapArea < bestOverlap) { bestOverlap = overlapArea; best = point; }
                if (overlapArea == 0) return point;
            }
            return best;
        }

        private void DisposeAnnotationPalette()
        {
            ClearAnnotationArrowPickerItems();
            _annotationArrowPickerMenu?.Dispose();
            _annotationArrowPickerMenu = null;
            _annotationStyleMenu?.Dispose();
            _annotationStyleMenu = null;
            _annotationColorMenu?.Dispose();
            _annotationColorMenu = null;
            _annotationToolPickerMenu?.Dispose();
            _annotationToolPickerMenu = null;
            _annotationOverflowMenu?.Dispose();
            _annotationOverflowMenu = null;
            foreach (var swatch in _annotationColorSwatches) swatch.Dispose();
            _annotationColorSwatches.Clear();
            _annotationPaletteTips?.Dispose();
            _annotationPaletteTips = null;
            _annotationPalette?.Dispose();
            _annotationPalette = null;
        }

        private static UiIconKind GetAnnotationToolGlyph(AnnotationTool tool)
        {
            switch (tool)
            {
                case AnnotationTool.Move: return UiIconKind.Move;
                case AnnotationTool.Rectangle: return UiIconKind.Rectangle;
                case AnnotationTool.Arrow: return UiIconKind.Arrow;
                case AnnotationTool.Text: return UiIconKind.Text;
                case AnnotationTool.Step: return UiIconKind.Step;
                case AnnotationTool.Mosaic: return UiIconKind.Mosaic;
                case AnnotationTool.Ellipse: return UiIconKind.Ellipse;
                case AnnotationTool.Pen: return UiIconKind.Pen;
                case AnnotationTool.Highlighter: return UiIconKind.Highlighter;
                default: throw new ArgumentOutOfRangeException(nameof(tool));
            }
        }

        private static UiIconKind GetAnnotationArrowGlyph(AnnotationArrowStyle style)
        {
            switch (style)
            {
                case AnnotationArrowStyle.Double: return UiIconKind.ArrowDouble;
                case AnnotationArrowStyle.Line: return UiIconKind.ArrowLine;
                case AnnotationArrowStyle.Tapered: return UiIconKind.ArrowTapered;
                case AnnotationArrowStyle.Block: return UiIconKind.ArrowBlock;
                default: return UiIconKind.Arrow;
            }
        }

        private static UiIconKind GetAnnotationShapeGlyph(AnnotationTool tool, AnnotationRectangleStyle style)
        {
            if (tool == AnnotationTool.Ellipse)
                return style == AnnotationRectangleStyle.Filled ? UiIconKind.EllipseFilled : UiIconKind.Ellipse;
            return style == AnnotationRectangleStyle.Filled ? UiIconKind.RectangleFilled : UiIconKind.Rectangle;
        }

        private UiIconKind GetCurrentAnnotationStyleGlyph()
        {
            var selected = GetSelectedAnnotation();
            var tool = GetAnnotationStyleTool();
            if (tool == AnnotationTool.Rectangle || tool == AnnotationTool.Ellipse)
                return GetAnnotationShapeGlyph(tool, selected == null ? _annotationRectangleStyle : selected.RectangleStyle);
            if (tool == AnnotationTool.Text)
                return (selected == null ? _annotationTextBackground : selected.TextBackground)
                    ? UiIconKind.TextBackground : UiIconKind.TextOutline;
            if (tool == AnnotationTool.Mosaic)
            {
                var block = selected == null ? _annotationMosaicBlockSize : selected.MosaicBlockSize;
                return block == 8 ? UiIconKind.MosaicFine : block == 24 ? UiIconKind.MosaicCoarse : UiIconKind.MosaicMedium;
            }
            if (tool == AnnotationTool.Arrow) return GetAnnotationArrowGlyph(CurrentAnnotationArrowStyle());
            return GetAnnotationToolGlyph(tool);
        }

        private static void DrawAnnotationGlyph(Graphics graphics, Rectangle bounds, UiIconKind glyph, Color color, int dpi)
            => UiIcon.Draw(graphics, bounds, glyph, color, Math.Max(1, (int)Math.Round(18f * dpi / 96f)));

        private void PrepareAnnotationMenu(ContextMenuStrip menu)
        {
            ThemeColors.Refresh();
            ThemeColors.ApplyMenu(menu);
            int size = Math.Max(1, (int)Math.Round(18f * _annotationPalette.UiDpi / 96f));
            foreach (var item in menu.Items.OfType<AnnotationIconMenuItem>())
            {
                if (item.Glyph.HasValue)
                    item.RefreshPreview(size, SettingsPalette.Text);
            }
            if (menu == _annotationColorMenu) RefreshAnnotationColorMenuImages(size);
            if (SystemInformation.HighContrast)
                menu.Renderer = new AnnotationHighContrastMenuRenderer(this);
        }

        // Keep preview ownership on dynamic style/tool items, with no long-lived
        // icon cache. Check and image margins remain separate so a checked item
        // retains its shape preview. Arrow images retain their existing owner.
        private sealed class AnnotationIconMenuItem : ToolStripMenuItem
        {
            internal UiIconKind? Glyph { get; }
            internal Color? Badge { get; }
            internal AnnotationArrowStyle? ArrowStyle { get; }
            private Bitmap _preview;

            internal AnnotationIconMenuItem(UiIconKind glyph, Color? badge = null)
            {
                Glyph = glyph;
                Badge = badge;
                ImageScaling = ToolStripItemImageScaling.None;
            }

            internal AnnotationIconMenuItem(AnnotationArrowStyle style) { ArrowStyle = style; }

            internal void DrawGlyph(Graphics graphics, Rectangle bounds, Color color)
            {
                int size = Math.Min(bounds.Width, bounds.Height);
                if (!Glyph.HasValue || size <= 0) return;
                UiIcon.Draw(graphics, bounds, Glyph.Value, color, size);
                if (Badge.HasValue)
                {
                    int diameter = Math.Max(4, size / 3);
                    var rect = new Rectangle(bounds.Right - diameter, bounds.Bottom - diameter, diameter - 1, diameter - 1);
                    var state = graphics.Save();
                    try
                    {
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var brush = new SolidBrush(Badge.Value))
                        using (var pen = new Pen(color))
                        {
                            graphics.FillEllipse(brush, rect);
                            graphics.DrawEllipse(pen, rect);
                        }
                    }
                    finally { graphics.Restore(state); }
                }
            }

            internal void RefreshPreview(int size, Color color)
            {
                var bitmap = new Bitmap(size, size);
                try
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                        DrawGlyph(graphics, new Rectangle(Point.Empty, bitmap.Size), color);
                    Image = bitmap;
                }
                catch { bitmap.Dispose(); throw; }
                var old = _preview;
                _preview = bitmap;
                old?.Dispose();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _preview != null)
                {
                    Image = null;
                    _preview.Dispose();
                    _preview = null;
                }
                base.Dispose(disposing);
            }
        }

        // ToolStrip images otherwise keep the pre-rendered normal foreground
        // when the system highlights the row. Repaint only our monochrome
        // vector previews in the current selection color; never invert color swatches.
        private sealed class AnnotationHighContrastMenuRenderer : ToolStripSystemRenderer
        {
            private readonly SnapWindow _owner;
            internal AnnotationHighContrastMenuRenderer(SnapWindow owner) { _owner = owner; }

            protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
            {
                var item = e.Item as AnnotationIconMenuItem;
                if (item == null) { base.OnRenderItemImage(e); return; }
                var color = !item.Enabled ? SystemColors.GrayText :
                    item.Selected ? SystemColors.HighlightText : SystemColors.WindowText;
                if (item.ArrowStyle.HasValue)
                    _owner.DrawAnnotationArrowPreview(e.Graphics, e.ImageRectangle, item.ArrowStyle.Value, color);
                else item.DrawGlyph(e.Graphics, e.ImageRectangle, color);
            }
        }

        [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
        private static extern uint GetAnnotationWindowDpiNative(IntPtr window);

        private static int GetAnnotationWindowDpi(IntPtr window)
        {
            try { return Math.Max(96, (int)GetAnnotationWindowDpiNative(window)); }
            catch (EntryPointNotFoundException) { return 96; }
        }

        private void AddAnnotationColorMenuItem(string key, Color color)
        {
            var item = new ToolStripMenuItem(SR.T("Annotation.Color." + key))
            {
                Name = "Annotation.Color." + key,
                AccessibleName = SR.T("Annotation.Color." + key),
                AccessibleRole = AccessibleRole.MenuItem,
                Tag = color,
                ImageScaling = ToolStripItemImageScaling.None,
                Image = CreateAnnotationColorSwatch(color, 18)
            };
            _annotationColorSwatches.Add((Bitmap)item.Image);
            item.Click += (s, e) => SetAnnotationColor(color, CreateFillColorFromStroke(color));
            _annotationColorMenu.Items.Add(item);
        }

        private Bitmap CreateAnnotationColorSwatch(Color color, int size)
        {
            var bitmap = new Bitmap(size, size);
            try
            {
                using (var g = Graphics.FromImage(bitmap))
                using (var brush = new SolidBrush(color))
                using (var pen = new Pen(SettingsPalette.Text, Math.Max(1f, size / 18f)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    int inset = Math.Max(1, (int)Math.Round(size / 9f));
                    var circle = new Rectangle(inset, inset, Math.Max(1, size - 2 * inset), Math.Max(1, size - 2 * inset));
                    g.FillEllipse(brush, circle);
                    g.DrawEllipse(pen, circle);
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private void RefreshAnnotationColorMenuImages(int size)
        {
            // Build replacements before touching live items, so failure cannot
            // leave the menu referencing disposed previews.
            var updates = new List<KeyValuePair<ToolStripItem, Bitmap>>();
            try
            {
                foreach (ToolStripItem item in _annotationColorMenu.Items)
                    if (item.Tag is Color color)
                        updates.Add(new KeyValuePair<ToolStripItem, Bitmap>(item, CreateAnnotationColorSwatch(color, size)));
            }
            catch
            {
                foreach (var update in updates) update.Value.Dispose();
                throw;
            }
            foreach (var update in updates) update.Key.Image = update.Value;
            foreach (var swatch in _annotationColorSwatches) swatch.Dispose();
            _annotationColorSwatches.Clear();
            foreach (var update in updates) _annotationColorSwatches.Add(update.Value);
        }

        private void ShowAnnotationColorMenu()
        {
            UpdateAnnotationColorMenuState();
            _annotationColorMenu.Show(_annotationColorMenuButton, new Point(0, _annotationColorMenuButton.Height));
        }

        private void UpdateAnnotationColorMenuState()
        {
            if (_annotationColorMenu == null) return;
            var selected = GetSelectedAnnotation();
            var color = selected == null ? _annotationStrokeColor : selected.StrokeColor;
            foreach (ToolStripItem item in _annotationColorMenu.Items)
            {
                var menuItem = item as ToolStripMenuItem;
                if (menuItem == null || !(menuItem.Tag is Color)) continue;
                menuItem.Checked = ((Color)menuItem.Tag).ToArgb() == color.ToArgb();
            }
        }

        private void DrawAnnotationColorMenuButton(Graphics graphics)
        {
            var button = (PaletteActionButton)_annotationColorMenuButton;
            var selected = GetSelectedAnnotation();
            var color = selected == null ? _annotationStrokeColor : selected.StrokeColor;
            var scale = _annotationPalette.UiDpi / 96f;
            int size = Math.Max(9, (int)Math.Round(15 * scale));
            var swatch = new Rectangle(Math.Max(2, (button.Width - (int)(13 * scale) - size) / 2),
                (button.Height - size) / 2, size, size);
            using (var brush = new SolidBrush(button.Enabled ? color : SystemColors.ControlDark))
            using (var pen = new Pen(ButtonGlyphColor(button.Enabled, false, false)))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillEllipse(brush, swatch);
                graphics.DrawEllipse(pen, swatch);
            }
            DrawPaletteChevron(graphics, button.Width - 8 * scale, button.Height / 2f, scale, button.GlyphColor);
        }

        private void ShowAnnotationCustomColorDialog()
        {
            var selected = GetSelectedAnnotation();
            var initialColor = selected == null ? _annotationStrokeColor : selected.StrokeColor;
            using (var dialog = new ColorDialog { FullOpen = true, AnyColor = true, Color = initialColor })
            {
                if (dialog.ShowDialog(_annotationPalette) != DialogResult.OK) return;
                SetAnnotationColor(dialog.Color, CreateFillColorFromStroke(dialog.Color));
            }
        }

        private static Color ButtonGlyphColor(bool enabled, bool selected, bool primary)
        {
            if (!enabled) return SettingsPalette.Muted;
            if (primary) return SettingsPalette.OnAccent;
            if (selected && SystemInformation.HighContrast) return SystemColors.HighlightText;
            return SettingsPalette.Text;
        }

        private static void DrawPaletteButtonFace(Control control, Graphics graphics, bool hovered,
            bool selected, bool primary, bool outlined)
        {
            var scale = ((control.FindForm() as AnnotationPaletteWindow)?.UiDpi ?? 96) / 96f;
            graphics.Clear(SettingsPalette.Canvas);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = primary && control.Enabled ? SettingsPalette.Accent :
                selected ? SettingsPalette.Selection :
                hovered && control.Enabled ? SettingsPalette.Hover :
                outlined ? SettingsPalette.Card : SettingsPalette.Canvas;
            var rect = new Rectangle(1, 1, Math.Max(1, control.Width - 3), Math.Max(1, control.Height - 3));
            using (var path = SettingsPalette.Rounded(rect, Math.Max(2, (int)Math.Round(6 * scale))))
            using (var brush = new SolidBrush(fill))
            {
                graphics.FillPath(brush, path);
                if (outlined)
                    using (var pen = new Pen(SettingsPalette.Border)) graphics.DrawPath(pen, path);
            }
        }

        // Keep the native numeric editor and its full range/keyboard behavior
        // inside the same rounded surface as the contextual style dropdown.
        private sealed class PaletteWidthInput : NumericUpDown
        {
            internal void CommitPendingEdit()
            {
                if (UserEdit) ValidateEditText();
            }
        }

        private sealed class PaletteNumericFrame : Panel
        {
            private readonly NumericUpDown _input;
            private readonly Label _unit;
            private readonly Func<Color> _sampleColor;
            private readonly Func<bool> _fontTool;
            internal PaletteNumericFrame(NumericUpDown input, Func<Color> sampleColor, Func<bool> fontTool)
            {
                _input = input; _sampleColor = sampleColor; _fontTool = fontTool;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                Width = 102; Height = 34; TabStop = false;
                _unit = new Label { Text = "px", BackColor = SettingsPalette.Card,
                    ForeColor = SettingsPalette.Muted, TextAlign = ContentAlignment.MiddleLeft, TabStop = false };
                Controls.Add(input); Controls.Add(_unit);
                _input.GotFocus += (s, e) => Invalidate();
                _input.LostFocus += (s, e) => Invalidate();
                _input.ValueChanged += (s, e) => Invalidate();
                LayoutChildren();
            }
            internal void RefreshColors() { _input.BackColor = SettingsPalette.Card; _input.ForeColor = SettingsPalette.Text; _unit.BackColor = SettingsPalette.Card; _unit.ForeColor = SettingsPalette.Muted; Invalidate(true); }
            private float DpiScale => ((FindForm() as AnnotationPaletteWindow)?.UiDpi ?? 96) / 96f;
            private int Px(int v) => Math.Max(1, (int)Math.Round(v * DpiScale));
            private void LayoutChildren()
            {
                if (_input == null || _unit == null) return;
                int left = Px(27), right = Px(20);
                int height = Math.Min(Height - Px(6), _input.PreferredHeight);
                _input.SetBounds(left, Math.Max(0, (Height - height) / 2), Math.Max(Px(24), Width - left - right - Px(4)), height);
                _unit.SetBounds(Math.Max(0, Width - right - Px(1)), 0, right, Height);
                // Label background must not paint across the rounded edge.
                _unit.Height = Math.Max(1, Height - Px(8));
                _unit.Top = Px(4);
            }
            protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutChildren(); }
            protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); LayoutChildren(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(SettingsPalette.Canvas);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = SettingsPalette.Rounded(new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3)), Px(6)))
                using (var fill = new SolidBrush(SettingsPalette.Card))
                using (var pen = new Pen(_input.ContainsFocus ? SettingsPalette.Accent : SettingsPalette.Border))
                {
                    e.Graphics.FillPath(fill, path); e.Graphics.DrawPath(pen, path);
                }
                var color = Enabled ? _sampleColor() : SystemColors.GrayText;
                if (_fontTool())
                    TextRenderer.DrawText(e.Graphics, "T", Font,
                        new Rectangle(Px(4), 0, Px(20), Height), Enabled ? SettingsPalette.Text : SettingsPalette.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                else
                {
                    float line = Math.Max(1, Math.Min(Px(7), (float)_input.Value * DpiScale));
                    using (var stroke = new Pen(color, line) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        e.Graphics.DrawLine(stroke, Px(8), Height / 2f, Px(21), Height / 2f);
                }
            }
        }

        private sealed class PaletteChoice : RadioButton
        {
            internal Action<Graphics> ContentPaint;
            internal bool Swatch;
            private bool _hover;
            internal Color GlyphColor => ButtonGlyphColor(Enabled, Checked && !Swatch, false);
            internal PaletteChoice()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                AccessibleRole = AccessibleRole.RadioButton;
                TabStop = true;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                DrawPaletteButtonFace(this, e.Graphics, _hover, Checked && !Swatch, false, false);
                ContentPaint?.Invoke(e.Graphics);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3));
            }
            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
            protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        }

        private sealed class PaletteActionButton : Button
        {
            internal Action<Graphics> ContentPaint;
            internal bool Selected, Primary, Outlined;
            private bool _hover;
            internal Color GlyphColor => ButtonGlyphColor(Enabled, Selected, Primary);
            internal PaletteActionButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
                TabStop = true;
                AccessibleRole = AccessibleRole.PushButton;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                DrawPaletteButtonFace(this, e.Graphics, _hover, Selected, Primary, Outlined);
                ContentPaint?.Invoke(e.Graphics);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3));
            }
            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        }

        private sealed class AnnotationPaletteWindow : Form
        {
            private readonly SnapWindow _capture;
            internal int UiDpi { get; private set; } = 96;
            internal AnnotationPaletteWindow(SnapWindow capture)
            {
                _capture = capture;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            }
            protected override CreateParams CreateParams
            {
                get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; return cp; } // CS_DROPSHADOW
            }
            protected override void OnResize(EventArgs e) { base.OnResize(e); UpdatePaletteRegion(); }
            private void UpdatePaletteRegion()
            {
                if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
                using (var path = SettingsPalette.Rounded(new Rectangle(Point.Empty, Size), Math.Max(4, UiDpi / 10)))
                {
                    var old = Region;
                    Region = new Region(path);
                    old?.Dispose();
                }
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var bounds = new Rectangle(0, 0, Math.Max(1, ClientSize.Width - 1), Math.Max(1, ClientSize.Height - 1));
                using (var path = SettingsPalette.Rounded(bounds, Math.Max(4, UiDpi / 10)))
                using (var pen = new Pen(SettingsPalette.Border)) e.Graphics.DrawPath(pen, path);
                if (_capture._annotationPaletteRows != null && _capture._annotationPaletteRows.Length > 1)
                {
                    var row = _capture._annotationPaletteRows[1];
                    int y = row.Top - Math.Max(1, UiDpi / 48);
                    using (var pen = new Pen(SettingsPalette.Border))
                        e.Graphics.DrawLine(pen, Math.Max(5, UiDpi / 12), y, ClientSize.Width - Math.Max(5, UiDpi / 12), y);
                }
                base.OnPaint(e);
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct ClientRect { public int Left, Top, Right, Bottom; }
            [DllImport("user32.dll")]
            private static extern bool GetClientRect(IntPtr window, out ClientRect rect);
            internal void SetPhysicalClientSize(Size size)
            {
                ClientSize = size;
                // WinForms' cached DeviceDpi can differ from the native window DPI.
                // Correct the outer size against the actual client pixels in that case.
                if (IsHandleCreated && GetClientRect(Handle, out var actual))
                {
                    var delta = new Size(size.Width - actual.Right, size.Height - actual.Bottom);
                    if (delta != Size.Empty) Size = new Size(Width + delta.Width, Height + delta.Height);
                }
            }
            internal void SetUiDpi(int dpi)
            {
                UiDpi = dpi;
                float size = 12F * dpi / 96F;
                UiFont.Bind(this, size, FontStyle.Regular, GraphicsUnit.Pixel);
                foreach (var menu in new[] { _capture._annotationStyleMenu, _capture._annotationArrowPickerMenu,
                    _capture._annotationColorMenu, _capture._annotationToolPickerMenu, _capture._annotationOverflowMenu })
                    UiFont.Bind(menu, size, FontStyle.Regular, GraphicsUnit.Pixel);
                UpdatePaletteRegion();
                Invalidate(true);
            }
            protected override bool ShowWithoutActivation => true;
            protected override void OnSystemColorsChanged(EventArgs e)
            {
                base.OnSystemColorsChanged(e);
                BackColor = SettingsPalette.Canvas;
                _capture._annotationWidthFrame?.RefreshColors();
                Invalidate(true);
            }
            protected override void WndProc(ref Message message)
            {
                base.WndProc(ref message);
                // Work-area/taskbar and monitor changes are broadcast to top-level windows.
                if (message.Msg == 0x001A || message.Msg == 0x007E || message.Msg == 0x02E0) _capture.QueueAnnotationPaletteLayout();
            }
            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (_capture.TryHandleEditorCommand(keyData, true)) return true;
                return base.ProcessCmdKey(ref msg, keyData);
            }
            protected override void OnFormClosing(FormClosingEventArgs e)
            {
                if (e.CloseReason == CloseReason.UserClosing && !_capture.Disposing && !_capture.IsDisposed)
                {
                    e.Cancel = true;
                    _capture.FinishAnnotationsFromPalette();
                }
                base.OnFormClosing(e);
            }
        }
    }

}
