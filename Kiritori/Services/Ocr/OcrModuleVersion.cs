using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kiritori.Services.Ocr
{
    // Module identity is independent of the app CalVer. A stable package
    // sorts after all previews of the same semantic version.
    internal sealed class OcrModuleVersion : IComparable<OcrModuleVersion>
    {
        private static readonly Regex Pattern = new Regex(
            @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-preview\.([1-9][0-9]*))?\z",
            RegexOptions.CultureInvariant);
        internal string Value { get; }
        private readonly Version number;
        private readonly int? preview;
        private OcrModuleVersion(string value, Version number, int? preview)
        { Value = value; this.number = number; this.preview = preview; }
        internal static OcrModuleVersion Parse(string value)
        {
            if (value == null || value.Length > 64) throw new FormatException("Invalid OCR package version.");
            var m = Pattern.Match(value);
            if (!m.Success || !Version.TryParse(m.Groups[1].Value + "." + m.Groups[2].Value + "." + m.Groups[3].Value, out var n))
                throw new FormatException("Invalid OCR package version.");
            int? p = null;
            if (m.Groups[4].Success)
            {
                if (!int.TryParse(m.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                    throw new FormatException("Invalid OCR package preview.");
                p = index;
            }
            return new OcrModuleVersion(value, n, p);
        }
        public int CompareTo(OcrModuleVersion other)
        {
            if (other == null) return 1;
            int c = number.CompareTo(other.number);
            if (c != 0) return c;
            if (preview.HasValue != other.preview.HasValue) return preview.HasValue ? -1 : 1;
            return preview.HasValue ? preview.Value.CompareTo(other.preview.Value) : 0;
        }
        // Keep the originally prepared initial preview asset name compatible.
        internal string AssetVersion => Value == "1.0.0-preview.1" ? "preview1" : Value;
    }
}
