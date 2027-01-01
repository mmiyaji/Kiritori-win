using System;
using System.Drawing;
using System.Linq;
using Kiritori.Services.Ocr;
using Xunit;
public class OcrTilePlannerTests
{
    [Theory]
    [InlineData(11100,140,10000)]
    [InlineData(400,10337,10000)]
    [InlineData(6000,6000,10000)]
    [InlineData(4000,3000,2600)]
    [InlineData(300,200,10000)]
    public void CoversEveryPixelOnceWithBoundedCrops(int w,int h,int limit)
    {
        var tiles=OcrTilePlanner.Plan(new Size(w,h),limit);
        Assert.NotEmpty(tiles);
        Assert.Equal((long)w*h,tiles.Sum(t=>(long)t.Core.Width*t.Core.Height));
        foreach(var t in tiles)
        {
            Assert.True(new Rectangle(0,0,w,h).Contains(t.Crop));
            Assert.True(t.Crop.Contains(t.Core));
            Assert.True(t.Crop.Width<=limit && t.Crop.Height<=limit);
            Assert.True((long)t.Crop.Width*t.Crop.Height<=OcrTilePlanner.MaxRecognitionPixels);
            Assert.DoesNotContain(tiles,other=>!ReferenceEquals(t,other)&&t.Core.IntersectsWith(other.Core));
        }
    }
    [Fact] public void ExtremeTileCountFallsBack()
    { Assert.Empty(OcrTilePlanner.Plan(new Size(1000000,1000000),2600)); }
    [Fact] public void HorizontalSeamKeepsEachWordAndNativeSpacing()
    {
        var tiles=OcrTilePlanner.Plan(new Size(12000,100),10000);
        int seam=tiles[0].Core.Right;
        var a=new OcrWordBox{Text="CAPTURE",Bounds=new Rectangle(seam-101,20,90,22)};
        var b=new OcrWordBox{Text="READY",Bounds=new Rectangle(seam+1,20,90,22)};
        var l=new OcrTextLine("CAPTURE READY",new[]{a,b});
        var owned=tiles.SelectMany(t=>OcrTilePlanner.SelectOwnedLines(new[]{l},t));
        var merged=OcrTilePlanner.MergeHorizontalFragments(owned,new[]{seam});
        Assert.Single(merged);
        Assert.Equal("CAPTURE READY",merged[0].NativeText);
        Assert.Equal(2,merged[0].Words.Count);
    }
    [Fact] public void CrossSeamAtExactlyCenterHasOneOwner()
    {
        var tiles=OcrTilePlanner.Plan(new Size(200,12000),10000);
        int seam=tiles[0].Core.Bottom;
        var w=new OcrWordBox{Text="LINE",Bounds=new Rectangle(10,seam-10,40,20)};
        var l=new OcrTextLine("LINE",new[]{w});
        Assert.Single(tiles.SelectMany(t=>OcrTilePlanner.SelectOwnedLines(new[]{l},t)));
    }
    [Fact] public void DuplicatesOnlyWhenBoundsOverlap()
    {
        var a=new OcrTextLine("same",new[]{new OcrWordBox{Text="same",Bounds=new Rectangle(50,50,40,20)}});
        var b=new OcrTextLine("same",new[]{new OcrWordBox{Text="same",Bounds=new Rectangle(51,51,40,20)}});
        var c=new OcrTextLine("same",new[]{new OcrWordBox{Text="same",Bounds=new Rectangle(50,80,40,20)}});
        Assert.Equal(2,OcrTilePlanner.RemoveDuplicates(new[]{a,b,c}).Count);
    }
}

