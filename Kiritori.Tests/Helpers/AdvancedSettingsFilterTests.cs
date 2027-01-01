using System.Collections.Generic;
using System.Linq;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests
{
    public class AdvancedSettingsFilterTests
    {
        private sealed class Row
        {
            internal string Key, Description, Current, Saved, Default;
        }
        private static List<Row> Inventory() => new List<Row>
        {
            new Row { Key = "Opacity", Description = "Window transparence", Current = "80", Saved = "80", Default = "100" },
            new Row { Key = "Language", Description = "OCR 認識", Current = "ja", Saved = "en", Default = "en" },
            new Row { Key = "Recording", Description = "Video output", Current = "mp4", Saved = "mp4", Default = "mp4" }
        };

        private static List<Row> Project(List<Row> rows, string query, AdvancedSettingsFilterMode mode)
            => AdvancedSettingsFilter.Project(rows, query, mode,
                row => new[] { row.Key, row.Description, row.Current },
                row => row.Current != row.Saved, row => row.Current != row.Default);

        [Fact]
        public void UnsavedAndNonDefaultAreDistinct()
        {
            var rows = Inventory();
            Assert.Equal(new[] { "Language" }, Project(rows, "", AdvancedSettingsFilterMode.Unsaved).Select(x => x.Key));
            Assert.Equal(new[] { "Opacity", "Language" }, Project(rows, "", AdvancedSettingsFilterMode.NonDefault).Select(x => x.Key));
        }

        [Fact]
        public void SearchUsesTokensAcrossFieldsAndJapaneseText()
        {
            var rows = Inventory();
            Assert.Same(rows[1], Assert.Single(Project(rows, "OCR ja", AdvancedSettingsFilterMode.All)));
            Assert.Same(rows[1], Assert.Single(Project(rows, "認識", AdvancedSettingsFilterMode.Unsaved)));
            Assert.DoesNotContain(Project(rows, "認識", AdvancedSettingsFilterMode.NonDefault), x => x.Key == "Opacity");
        }

        [Fact]
        public void FilteringPreservesObjectIdentityAndHiddenDraft()
        {
            var rows = Inventory();
            var view = Project(rows, "Opacity", AdvancedSettingsFilterMode.All);
            Assert.Same(rows[0], Assert.Single(view));
            view[0].Current = "60";
            Assert.Same(rows[1], Assert.Single(Project(rows, "Language", AdvancedSettingsFilterMode.Unsaved)));
            Assert.Equal(2, Project(rows, "", AdvancedSettingsFilterMode.Unsaved).Count);
            Assert.Equal("60", rows[0].Current);
            Assert.Equal("ja", rows[1].Current);
            Assert.Equal(3, rows.Count);
        }

        [Fact]
        public void BulkOperationsCanActOnOriginalInventoryWhileRowsAreHidden()
        {
            var rows = Inventory();
            var filtered = Project(rows, "Recording", AdvancedSettingsFilterMode.All);
            Assert.Single(filtered);
            var export = rows.ToDictionary(x => x.Key, x => x.Current);
            Assert.Equal(3, export.Count);
            foreach (var row in rows) row.Current = row.Default;
            Assert.Empty(Project(rows, "", AdvancedSettingsFilterMode.NonDefault));
            Assert.Equal("100", rows[0].Current);
            Assert.Equal("en", rows[1].Current);
            foreach (var row in rows) row.Current = export[row.Key];
            Assert.Equal("ja", rows[1].Current);
            Assert.Equal("80", rows[0].Current);
        }
    }
}
