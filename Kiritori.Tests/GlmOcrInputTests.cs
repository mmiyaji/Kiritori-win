using System.Drawing;
using System.Drawing.Imaging;
using Kiritori.Services.Ocr;
using Xunit;

public class GlmOcrInputTests
{
    [Theory]
    [InlineData(1,1)]
    [InlineData(7,5)]
    [InlineData(960,210)]
    public void SolidColorHasNoVisibleText(int w,int h)
    {
        using(var bmp=new Bitmap(w,h,PixelFormat.Format24bppRgb))
        {
            using(var g=Graphics.FromImage(bmp))g.Clear(Color.MidnightBlue);
            Assert.True(GlmOcrInput.IsUniform(bmp));
        }
    }
    [Fact] public void SingleLowContrastPixelIsNotDiscarded()
    {
        using(var bmp=new Bitmap(7,5,PixelFormat.Format24bppRgb))
        {
            using(var g=Graphics.FromImage(bmp))g.Clear(Color.White);
            bmp.SetPixel(6,4,Color.FromArgb(254,255,255));
            Assert.False(GlmOcrInput.IsUniform(bmp));
        }
    }
}
