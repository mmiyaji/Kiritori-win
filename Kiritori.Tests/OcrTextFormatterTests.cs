using System;
using System.Drawing;
using System.Collections.Generic;
using Kiritori.Services.Ocr;
using Xunit;

public class OcrTextFormatterTests
{
    private static OcrWordBox W(string t, int x, int y, int width, int h = 20) =>
        new OcrWordBox { Text = t, Bounds = new Rectangle(x,y,width,h) };
    private static OcrTextLine L(string t, params OcrWordBox[] words) => new OcrTextLine(t, words);

    [Fact] public void KeepsNativeLatinWhitespaceAndPunctuation()
    {
        var l = L("  if (x != 0)  {", W("if",10,0,10), W("(x",27,0,12), W("!=",46,0,12),
            W("0)",65,0,16), W("{",101,0,6));
        Assert.Equal("  if (x != 0)  {", OcrTextFormatter.Format(new[]{l}, "en-US"));
    }
    [Fact] public void JapaneseJoinsTightCharactersButRetainsRealMixedSpaces()
    {
        var l = L("日 本 語 English の テ ス ト 123", W("日",0,0,18), W("本",20,0,18), W("語",40,0,18),
            W("English",68,0,68), W("の",145,0,18), W("テ",172,0,18), W("ス",192,0,18), W("ト",212,0,18), W("123",239,0,30));
        Assert.Equal("日本語 English の テスト 123", OcrTextFormatter.Format(new[]{l}, "ja"));
    }
    [Fact] public void NarrowJapaneseGlyphDoesNotCreateFakeSpace()
    {
        var l = L("日 本 語", W("日",4,0,14), W("本",24,0,19), W("語",44,0,20));
        Assert.Equal("日本語", OcrTextFormatter.Format(new[]{l}, "ja"));
    }
    [Fact] public void SmallGlyphFixtureAvoidsFalseSpaces()
    {
        var l = L("日 本 語 と English の テ ス ト", W("日",16,10,11,14), W("本",32,8,15,16),
            W("語",48,10,16,14), W("と",66,8,10,15), W("English",84,10,52,17), W("の",142,10,13,14),
            W("テ",161,10,11,14), W("ス",173,10,12,14), W("ト",189,8,8,16));
        Assert.Equal("日本語と English の テスト", OcrTextFormatter.Format(new[]{l}, "ja"));
    }
    [Fact] public void JoinsOnlyVisuallyTightSplitOperators()
    {
        var tight = L("x ! = 0", W("x",0,0,12),W("!",19,0,4),W("=",25,4,10),W("0",42,0,10));
        Assert.Equal("x != 0", OcrTextFormatter.Format(new[]{tight}, "en"));
        var wide = L("! =", W("!",0,0,4),W("=",13,4,10));
        Assert.Equal("! =", OcrTextFormatter.Format(new[]{wide}, "en"));
    }
    [Fact] public void WideCjkGapIsPreserved()
    {
        var l = L("日 本 語 文", W("日",4,0,14), W("本",24,0,19), W("語",44,0,20), W("文",76,0,20));
        Assert.Equal("日本語 文", OcrTextFormatter.Format(new[]{l}, "ja"));
    }
    [Fact] public void PreservesKoreanAndExplicitSpacing()
    {
        var l = L("文 字  한글", W("文",0,0,18),W("字",20,0,18),W("한글",64,0,40));
        Assert.Equal("文 字  한글", OcrTextFormatter.Format(new[]{l}, "ko-KR"));
        var ja = L("文　字", W("文",0,0,18), W("字",36,0,18));
        Assert.Equal("文　字", OcrTextFormatter.Format(new[]{ja}, "ja"));
    }
    [Fact] public void RetainsLineBreaksBlankLinesAndModestIndent()
    {
        var lines = new[]{L("one", W("one",0,0,30)), L("two", W("two",20,30,30)),
            L("three", W("three",0,90,50))};
        Assert.Equal("one\r\n   two\r\n\r\nthree", OcrTextFormatter.Format(lines, "en-US"));
    }
    [Fact] public void RecoversLargeVisualWordGaps()
    {
        var l = L("A B", W("A",0,0,10),W("B",30,0,10));
        Assert.Equal("A   B", OcrTextFormatter.Format(new[]{l}, "en-US"));
    }
    [Fact] public void KeepsNativeWhenTokenAlignmentIsUncertainOrRotated()
    {
        var l = L("日-本", W("日",0,0,18),W("本",20,0,18));
        Assert.Equal("日-本", OcrTextFormatter.Format(new[]{l}, "ja"));
        var l2 = L("日 本", W("日",0,0,18),W("本",20,0,18));
        Assert.Equal("日 本", OcrTextFormatter.Format(new[]{l2}, "ja", false));
    }
    [Fact] public void DoesNotAddIndentToNonMonotonicColumns()
    {
        var lines = new[]{L("a",W("a",0,0,14)),L("b",W("b",0,100,14)),L("c",W("c",108,0,14))};
        Assert.Equal("a\r\nb\r\nc", OcrTextFormatter.Format(lines, "en"));
    }
    [Fact] public void ClipboardPreservesAllSpacingAndNormalizesNewlines()
    {
        Assert.Equal("a  b\r\n  c\r\n\r\nd",
            OcrTextFormatter.ClipboardText("a  b\n  c\r\n\rd"));
        Assert.Equal("a  b c d", OcrTextFormatter.SingleLine("a  b\n  c\r\n  \rd"));
    }
    [Fact] public void EmptyAndNativeFallbackPreserveText()
    {
        Assert.Equal("", OcrTextFormatter.Format(Array.Empty<OcrTextLine>(), "ja"));
        Assert.Equal("  text  ", OcrTextFormatter.Format(new[]{L("  text  ")}, "ja"));
    }
}

