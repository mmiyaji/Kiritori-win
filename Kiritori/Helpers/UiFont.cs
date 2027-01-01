using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Kiritori.Helpers
{
    // System-installed Windows typefaces only. The app does not ship any fonts.
    // "Bold" here denotes a UI heading emphasis: use a genuine installed
    // Semibold face at its regular weight, then fall back to Segoe UI Bold.
    internal static class UiFont
    {
        private sealed class Face
        {
            internal readonly string Family;
            internal readonly FontStyle Style;
            internal Face(string family, FontStyle style) { Family = family; Style = style; }
        }

        private static readonly object FaceLock = new object();
        private static readonly Dictionary<string, Face> Faces = new Dictionary<string, Face>();
        private static bool Japanese => string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
            "ja", StringComparison.OrdinalIgnoreCase);
        private static string Language => Japanese ? "ja" : "en";

        private static Face FindFace(bool japanese, string optical, bool semibold)
        {
            // GDI's LOGFONT name limit shortens some variable-font aliases
            // ("Small Semibol", "Display Semib"). Accept only those exact
            // aliases, never a generic name substitution.
            var families = new List<Face>();
            if (japanese)
            {
                if (semibold) families.Add(new Face("Yu Gothic UI Semibold", FontStyle.Regular));
                families.Add(new Face("Yu Gothic UI", semibold ? FontStyle.Bold : FontStyle.Regular));
            }
            else
            {
                if (semibold)
                {
                    families.Add(new Face("Segoe UI Variable " + optical + " Semibold", FontStyle.Regular));
                    if (optical != "Text")
                        families.Add(new Face("Segoe UI Variable Text Semibold", FontStyle.Regular));
                }
                else
                {
                    families.Add(new Face("Segoe UI Variable " + optical, FontStyle.Regular));
                    if (optical != "Text")
                        families.Add(new Face("Segoe UI Variable Text", FontStyle.Regular));
                }
            }
            if (semibold) families.Add(new Face("Segoe UI Semibold", FontStyle.Regular));
            families.Add(new Face("Segoe UI", semibold ? FontStyle.Bold : FontStyle.Regular));

            foreach (var choice in families)
            {
                try
                {
                    using (var family = new FontFamily(choice.Family))
                    {
                        string actual = family.Name;
                        string shortName = choice.Family.Substring(0, Math.Min(31, choice.Family.Length));
                        if ((string.Equals(actual, choice.Family, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(actual, shortName, StringComparison.OrdinalIgnoreCase)) &&
                            family.IsStyleAvailable(choice.Style))
                            return new Face(actual, choice.Style);
                    }
                }
                catch (ArgumentException) { /* family not installed */ }
            }
            return new Face(FontFamily.GenericSansSerif.Name, semibold ? FontStyle.Bold : FontStyle.Regular);
        }

        // A logical point size chooses the appropriate optical design; a pixel
        // font is typically already DPI-scaled by the caller, so keep Text.
        internal static Font Create(float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point)
        {
            return CreateForLanguage(size, style, unit, Japanese);
        }

        private static Font CreateForLanguage(float size, FontStyle style, GraphicsUnit unit, bool japanese)
        {
            bool semibold = (style & FontStyle.Bold) != 0;
            string optical = unit == GraphicsUnit.Point ? (size <= 9f ? "Small" : size >= 20f ? "Display" : "Text") : "Text";
            string key = (japanese ? "ja" : optical) + (semibold ? ":semi" : ":regular");
            Face face;
            lock (FaceLock)
            {
                if (!Faces.TryGetValue(key, out face))
                    Faces[key] = face = FindFace(japanese, optical, semibold);
            }
            var attributes = face.Style | (style & ~FontStyle.Bold);
            try
            {
                var font = new Font(face.Family, size, attributes, unit);
                if (string.Equals(font.Name, face.Family, StringComparison.OrdinalIgnoreCase)) return font;
                // GDI+ can substitute a different family without throwing.
                font.Dispose();
            }
            catch (ArgumentException) { }
            // A font can disappear after the app starts. Fall back to Windows'
            // legacy UI face rather than accepting an unrelated substitution.
            try { return new Font("Segoe UI", size, style, unit); }
            catch (ArgumentException) { return new Font(FontFamily.GenericSansSerif, size, FontStyle.Regular, unit); }
        }

        private sealed class Binding
        {
            internal float Size;
            internal FontStyle Style;
            internal GraphicsUnit Unit;
            internal string Language;
            internal string ContentLanguage;
            internal Font Owned;
            internal Font Applied;
        }

        // Bind only explicitly owned application UI fonts. Ambient child fonts
        // follow parents normally; authored annotations/log content are not
        // registered and therefore never changed by a UI language switch.
        private static readonly ConditionalWeakTable<Control, Binding> Bindings =
            new ConditionalWeakTable<Control, Binding>();

        internal static void Bind(Control control, float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point)
        {
            BindCore(control, size, style, unit, null);
        }

        // Data text (OCR, license/notice) is not the localized UI. Select its
        // base face from its content, not CurrentUICulture. In particular a
        // mixed Japanese/Latin paragraph uses the Japanese Windows UI face
        // instead of letting RichEdit pick a legacy CJK fallback for each run.
        internal static void BindReadingText(Control control, string text, float size = 10f)
        {
            bool cjk = false;
            if (text != null)
                foreach (char ch in text)
                    if ((ch >= '\u3040' && ch <= '\u30ff') ||
                        (ch >= '\u3400' && ch <= '\u9fff') ||
                        (ch >= '\uf900' && ch <= '\ufaff') ||
                        (ch >= '\uff66' && ch <= '\uff9f'))
                    { cjk = true; break; }
            BindCore(control, size, FontStyle.Regular, GraphicsUnit.Point, cjk ? "ja" : "en");
        }

        private static void BindCore(Control control, float size, FontStyle style, GraphicsUnit unit, string contentLanguage)
        {
            if (control == null || control.IsDisposed) return;
            var binding = Bindings.GetValue(control, c =>
            {
                c.Disposed += Release;
                if (c is ToolStripDropDown menu) menu.Opening += RefreshOpeningMenu;
                return new Binding();
            });
            if (binding.Size != size || binding.Style != style || binding.Unit != unit || binding.ContentLanguage != contentLanguage)
            {
                binding.Size = size; binding.Style = style; binding.Unit = unit; binding.ContentLanguage = contentLanguage;
                binding.Language = null;
            }
            Apply(control, binding);
            if (control is ToolStrip strip) BindSubmenus(strip, binding);
        }

        private static void Apply(Control control, Binding binding)
        {
            var current = control.Font;
            string language = binding.ContentLanguage ?? Language;
            if (binding.Language == language && ReferenceEquals(current, binding.Applied)) return;
            var next = CreateForLanguage(binding.Size, binding.Style, binding.Unit, language == "ja");
            var old = binding.Owned;
            if (current.Equals(next))
            {
                // WinForms keeps the existing instance when two Fonts compare
                // equal, even for ToolStrip. Do not dispose that live instance.
                next.Dispose();
                binding.Owned = ReferenceEquals(current, old) ? old : null;
                binding.Applied = current;
                binding.Language = language;
                if (old != null && !ReferenceEquals(old, binding.Owned)) old.Dispose();
                return;
            }

            try { control.Font = next; }
            catch { next.Dispose(); throw; }
            var actual = control.Font;
            // Own only the instance actually adopted by the control. This
            // also avoids disposing framework-owned/ambient fonts.
            binding.Owned = ReferenceEquals(actual, next) ? next :
                ReferenceEquals(actual, old) ? old : null;
            binding.Applied = actual;
            binding.Language = language;
            if (!ReferenceEquals(next, binding.Owned)) next.Dispose();
            if (old != null && !ReferenceEquals(old, binding.Owned)) old.Dispose();
        }

        private static void BindSubmenus(ToolStrip strip, Binding owner)
        {
            foreach (ToolStripItem item in strip.Items)
                if (item is ToolStripDropDownItem drop && drop.HasDropDownItems)
                    Bind(drop.DropDown, owner.Size, owner.Style, owner.Unit);
        }

        private static void RefreshOpeningMenu(object sender, CancelEventArgs args)
        {
            if (sender is ToolStripDropDown menu && Bindings.TryGetValue(menu, out var binding))
            {
                Apply(menu, binding);
                BindSubmenus(menu, binding);
            }
        }

        private static void Release(object sender, EventArgs args)
        {
            if (!(sender is Control control) || !Bindings.TryGetValue(control, out var binding)) return;
            Bindings.Remove(control);
            control.Disposed -= Release;
            if (control is ToolStripDropDown menu) menu.Opening -= RefreshOpeningMenu;
            binding.Owned?.Dispose();
            binding.Owned = null;
            binding.Applied = null;
        }

        internal static void RefreshTree(Control root)
        {
            if (root == null || root.IsDisposed) return;
            root.SuspendLayout();
            try { RefreshTree(root, new HashSet<Control>()); }
            finally { root.ResumeLayout(true); }
        }

        private static void RefreshTree(Control root, HashSet<Control> visited)
        {
            if (root == null || root.IsDisposed || !visited.Add(root)) return;
            if (Bindings.TryGetValue(root, out var binding))
            {
                Apply(root, binding);
                if (root is ToolStrip strip) BindSubmenus(strip, binding);
            }
            if (root.ContextMenuStrip != null) RefreshTree(root.ContextMenuStrip, visited);
            foreach (Control child in root.Controls) RefreshTree(child, visited);
        }
    }
}
