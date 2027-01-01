using System;
using System.Collections.Generic;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests
{
    public class HistorySearchIndexTests
    {
        [Fact]
        public void SearchKeepsUnicodePunctuationQuotesAndAllTokens()
        {
            var tokens = HistorySearchIndex.TokenizeHistorySearchQuery("ＡＢＣ \"日本 語\" 1920×1080");
            var corpus = HistorySearchIndex.NormalizeHistorySearchText("ABC: 日本 語 1920×1080");
            Assert.True(HistorySearchIndex.Matches(corpus, tokens));
            Assert.False(HistorySearchIndex.Matches("abc 日本 語 1920", tokens));
        }
        [Fact]
        public void CachedCorpusReusedUntilDescriptionChanges()
        {
            var i = new HistorySearchIndex(); int calls = 0;
            Assert.Equal("first", i.Corpus("a","first",()=>{calls++;return "first";}));
            Assert.Equal("first", i.Corpus("a","first",()=>throw new InvalidOperationException()));
            Assert.Equal(1,calls);
            Assert.Equal("second", i.Corpus("a","second",()=>{calls++;return "second";}));
            Assert.Equal(2,calls);
            Assert.Equal(6,i.CachedCharacters);
        }
        [Fact]
        public void CacheBudgetAndPruneDoNotTruncateSearch()
        {
            var i = new HistorySearchIndex(8);
            Assert.Equal("abcdefgh",i.Corpus("a","",()=> "abcdefgh"));
            Assert.Equal("longer than budget",i.Corpus("b","",()=> "longer than budget"));
            Assert.Equal(1,i.Count);
            Assert.Equal(8,i.CachedCharacters);
            i.Prune(new HashSet<string>{"b"});
            Assert.Equal(0,i.Count);
            Assert.Equal(0,i.CachedCharacters);
        }
        [Fact]
        public void MalformedUnicodeDoesNotBreakSearch()
        {
            string malformed = "abc" + (char)0xd800;
            Assert.Contains("abc",HistorySearchIndex.NormalizeHistorySearchText(malformed));
        }
    }
}
