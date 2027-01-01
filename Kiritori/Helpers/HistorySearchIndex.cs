using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Kiritori.Helpers
{
    // UI-owned index. History is small, but OCR descriptions can be long;
    // avoid normalizing the same content for each typed character. A hard
    // character budget keeps the extra normalized strings bounded.
    internal sealed class HistorySearchIndex
    {
        private sealed class Entry
        {
            internal string Description, Corpus;
        }
        private readonly Dictionary<string, Entry> _cache = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly int _maxCharacters;
        private int _characters;
        internal HistorySearchIndex(int maxCharacters = 2097152) { _maxCharacters = Math.Max(0, maxCharacters); }
        internal int CachedCharacters => _characters;
        internal int Count => _cache.Count;

        internal string Corpus(string key, string description, Func<string> build)
        {
            if (_cache.TryGetValue(key, out var existing))
            {
                if (string.Equals(existing.Description, description, StringComparison.Ordinal)) return existing.Corpus;
                _characters -= existing.Corpus.Length;
                _cache.Remove(key);
            }
            var corpus = build() ?? string.Empty;
            if (corpus.Length <= _maxCharacters - _characters)
            {
                _cache.Add(key, new Entry { Description = description, Corpus = corpus });
                _characters += corpus.Length;
            }
            return corpus;
        }

        internal void Prune(ISet<string> live)
        {
            foreach (var key in _cache.Keys.Where(key => !live.Contains(key)).ToArray())
            {
                _characters -= _cache[key].Corpus.Length;
                _cache.Remove(key);
            }
        }
        internal void Clear() { _cache.Clear(); _characters = 0; }
        internal static bool Matches(string corpus, IList<string> tokens)
            => tokens.All(token => corpus.IndexOf(token, StringComparison.Ordinal) >= 0);

        internal static string NormalizeHistorySearchText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;

            var sb = new StringBuilder(text.Length);
            bool previousWasSpace = false;

            string normalized;
            try { normalized = text.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { normalized = text; }
            foreach (char raw in normalized)
            {
                char c = char.ToLowerInvariant(raw);
                bool isSeparator = char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c);
                if (isSeparator)
                {
                    if (!previousWasSpace)
                    {
                        sb.Append(' ');
                        previousWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    previousWasSpace = false;
                }
            }

            return sb.ToString().Trim();
        }

        internal static List<string> TokenizeHistorySearchQuery(string query)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(query)) return tokens;

            var current = new StringBuilder(query.Length);
            bool inQuotes = false;

            foreach (char c in query)
            {
                if (c == '"')
                {
                    if (inQuotes && current.Length > 0)
                    {
                        var phrase = NormalizeHistorySearchText(current.ToString());
                        if (!string.IsNullOrEmpty(phrase)) tokens.Add(phrase);
                        current.Clear();
                    }
                    inQuotes = !inQuotes;
                    continue;
                }

                if (!inQuotes && char.IsWhiteSpace(c))
                {
                    if (current.Length == 0) continue;

                    var token = NormalizeHistorySearchText(current.ToString());
                    if (!string.IsNullOrEmpty(token)) tokens.Add(token);
                    current.Clear();
                    continue;
                }

                current.Append(c);
            }

            if (current.Length > 0)
            {
                var token = NormalizeHistorySearchText(current.ToString());
                if (!string.IsNullOrEmpty(token)) tokens.Add(token);
            }

            return tokens;
        }

    }
}
