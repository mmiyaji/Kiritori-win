using Kiritori.Helpers;
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Kiritori.Services.History
{
    internal sealed class HistoryIndexRecord
    {
        internal string Path, Description;
        internal DateTime LoadedAt;
        internal int Width, Height;
        internal LoadMethod Method;
        internal bool RetentionProtected;
    }

    internal static class HistoryIndexCodec
    {
        // The first five columns remain backward-compatible. An optional sixth
        // base64 UTF-8 column holds multi-line OCR text without breaking TSV.
        internal static string Encode(HistoryIndexRecord record)
        {
            var line = string.Join("\t", record.Path.Replace('\t', ' '),
                record.LoadedAt.Ticks.ToString(CultureInfo.InvariantCulture),
                record.Width.ToString(CultureInfo.InvariantCulture),
                record.Height.ToString(CultureInfo.InvariantCulture),
                ((int)record.Method).ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(record.Description) || record.RetentionProtected)
                line += "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(record.Description ?? string.Empty));
            if (record.RetentionProtected) line += "\tprotected";
            return line;
        }

        internal static bool TryDecode(string line, out HistoryIndexRecord record)
        {
            record = null;
            if (string.IsNullOrWhiteSpace(line)) return false;
            var columns = line.Split('\t');
            if (columns.Length < 5 || columns.Length > 7 || string.IsNullOrWhiteSpace(columns[0])) return false;
            if (columns.Length == 7 && !string.Equals(columns[6], "protected", StringComparison.Ordinal)) return false;
            if (!long.TryParse(columns[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)
                || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) return false;
            if (!int.TryParse(columns[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width) || width < 0 ||
                !int.TryParse(columns[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) || height < 0 ||
                !int.TryParse(columns[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int method) ||
                !Enum.IsDefined(typeof(LoadMethod), method)) return false;
            string description = null;
            if (columns.Length > 5 && !string.IsNullOrEmpty(columns[5]))
            {
                try
                {
                    var bytes = Convert.FromBase64String(columns[5]);
                    // A noncanonical or invalid field might use future
                    // semantics. Preserve its raw original row instead of
                    // silently replacing it with an empty description.
                    if (!string.Equals(Convert.ToBase64String(bytes), columns[5], StringComparison.Ordinal)) return false;
                    description = new UTF8Encoding(false, true).GetString(bytes);
                }
                catch (FormatException) { return false; }
                catch (DecoderFallbackException) { return false; }
            }
            record = new HistoryIndexRecord { Path = columns[0], LoadedAt = new DateTime(ticks),
                Width = width, Height = height, Method = (LoadMethod)method,
                Description = description, RetentionProtected = columns.Length == 7 };
            return true;
        }

        internal static void WriteAtomic(string path, string content)
        {
            var full = Path.GetFullPath(path);
            var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, Encoding.UTF8))
                {
                    writer.Write(content);
                    writer.Flush();
                    stream.Flush(true);
                }
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(full)) File.Replace(temporary, full, null);
                        else File.Move(temporary, full);
                        break;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        System.Threading.Thread.Sleep(10);
                    }
                }
            }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
        }
    }
}
