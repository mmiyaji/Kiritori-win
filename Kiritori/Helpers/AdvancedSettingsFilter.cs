using System;
using System.Collections.Generic;
using System.Linq;

namespace Kiritori.Helpers
{
    internal enum AdvancedSettingsFilterMode { All, Unsaved, NonDefault }

    // A projection must preserve object identity and never mutate the backing
    // inventory. The Advanced screen saves/imports/exports/resets the backing
    // inventory, not this result.
    internal static class AdvancedSettingsFilter
    {
        internal static List<T> Project<T>(IEnumerable<T> rows, string query, AdvancedSettingsFilterMode mode,
            Func<T, IEnumerable<string>> searchable, Func<T, bool> isUnsaved, Func<T, bool> isNonDefault)
        {
            if (rows == null) return new List<T>();
            var terms = (query ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            return rows.Where(row =>
            {
                if (mode == AdvancedSettingsFilterMode.Unsaved && !isUnsaved(row)) return false;
                if (mode == AdvancedSettingsFilterMode.NonDefault && !isNonDefault(row)) return false;
                if (terms.Length == 0) return true;
                var fields = searchable(row).Where(value => value != null).ToArray();
                return terms.All(term => fields.Any(value =>
                    value.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0));
            }).ToList();
        }
    }
}
