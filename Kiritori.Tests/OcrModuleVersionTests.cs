using System;
using Kiritori.Services.Ocr;
using Xunit;

public class OcrModuleVersionTests
{
    [Theory]
    [InlineData("1.0.0-preview.1","1.0.0-preview.2")]
    [InlineData("1.0.0-preview.9","1.0.0")]
    [InlineData("1.0.0","1.1.0-preview.1")]
    [InlineData("1.9.9","2.0.0")]
    public void MonotonicOrder(string old,string newer)
        => Assert.True(OcrModuleVersion.Parse(old).CompareTo(OcrModuleVersion.Parse(newer))<0);
    [Theory]
    [InlineData("01.0.0")]
    [InlineData("1.0.0-preview.0")]
    [InlineData("1.0.0-preview.01")]
    [InlineData("27.105.1-beta.2")]
    public void RejectsNoncanonicalVersion(string version)
        => Assert.Throws<FormatException>(()=>OcrModuleVersion.Parse(version));
    [Fact] public void FirstAssetCompatibility()
    {
        Assert.Equal("preview1",OcrModuleVersion.Parse("1.0.0-preview.1").AssetVersion);
        Assert.Equal("1.0.0-preview.2",OcrModuleVersion.Parse("1.0.0-preview.2").AssetVersion);
    }
}
