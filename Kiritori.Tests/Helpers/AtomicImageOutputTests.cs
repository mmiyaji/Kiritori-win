using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests
{
    public class AtomicImageOutputTests
    {
        private static void WithDirectory(Action<string> action)
        {
            var folder = Path.Combine(Path.GetTempPath(), "Kiritori-AtomicImageTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try { action(folder); }
            finally { Directory.Delete(folder, true); }
        }
        [Fact]
        public void DocumentedNoRenameReplacementFailureRetriesWithoutDeletingDestination()
        {
            WithDirectory(folder =>
            {
                var old = Path.Combine(folder, "old.png");
                var stage = Path.Combine(folder, "stage.tmp");
                File.WriteAllBytes(old, new byte[] {1});
                File.WriteAllBytes(stage, new byte[] {2});
                int calls = 0;
                AtomicImageOutput.ReplaceWithTransientRetry(stage, old, (from, to) =>
                {
                    calls++;
                    if (calls == 1) throw new IOException("synthetic ERROR_UNABLE_TO_REMOVE_REPLACED", unchecked((int)0x80070497));
                    Assert.Equal(new byte[] {1}, File.ReadAllBytes(to));
                    File.Replace(from, to, null);
                });
                Assert.InRange(calls, 2, 4);
                Assert.Equal(new byte[] {2}, File.ReadAllBytes(old));
            });
        }

        [Fact]
        public void AmbiguousMoveReplacementFailureNeverRetries()
        {
            WithDirectory(folder =>
            {
                var old = Path.Combine(folder, "old.png");
                var stage = Path.Combine(folder, "stage.tmp");
                File.WriteAllBytes(old, new byte[] {1});
                File.WriteAllBytes(stage, new byte[] {2});
                int calls = 0;
                Assert.Throws<IOException>(() => AtomicImageOutput.ReplaceWithTransientRetry(stage, old, (from, to) =>
                {
                    calls++;
                    throw new IOException("synthetic ERROR_UNABLE_TO_MOVE_REPLACEMENT", unchecked((int)0x80070498));
                }));
                Assert.Equal(1, calls);
                Assert.Equal(new byte[] {1}, File.ReadAllBytes(old));
                Assert.Equal(new byte[] {2}, File.ReadAllBytes(stage));
            });
        }

        [Fact]
        public void FailedEncodePreservesExistingFileAndRemovesStage()
        {
            WithDirectory(folder =>
            {
                var dest = Path.Combine(folder, "capture.png");
                File.WriteAllBytes(dest, new byte[] { 9, 8, 7 });
                Assert.Throws<IOException>(() => AtomicImageOutput.Write(dest, true, stream => { stream.WriteByte(1); throw new IOException("synthetic encoder failure"); }));
                Assert.Equal(new byte[] {9,8,7}, File.ReadAllBytes(dest));
                Assert.Single(Directory.GetFiles(folder));
            });
        }
        [Fact]
        public void NoOverwriteNeverClobbersExistingOutput()
        {
            WithDirectory(folder =>
            {
                var dest = Path.Combine(folder, "capture.png");
                File.WriteAllBytes(dest, new byte[] { 4 });
                Assert.Throws<IOException>(() => AtomicImageOutput.Write(dest, false, stream => stream.WriteByte(5)));
                Assert.Equal(new byte[] {4}, File.ReadAllBytes(dest));
                Assert.Single(Directory.GetFiles(folder));
            });
        }
        [Fact]
        public void PngIsCompleteAndExplicitReplacementWorks()
        {
            WithDirectory(folder =>
            {
                var dest = Path.Combine(folder, "capture.png");
                using (var bmp = new Bitmap(8, 6))
                {
                    bmp.SetPixel(2, 3, Color.Magenta);
                    AtomicImageOutput.SavePng(bmp, dest, false);
                    bmp.SetPixel(2, 3, Color.Green);
                    AtomicImageOutput.SavePng(bmp, dest, true);
                }
                using (var check = new Bitmap(dest)) Assert.Equal(Color.Green.ToArgb(), check.GetPixel(2,3).ToArgb());
                Assert.Single(Directory.GetFiles(folder));
            });
        }

        [Theory]
        [InlineData("sample.PNG", 1)]
        [InlineData("sample.jpg", 2)]
        [InlineData("sample.JpEg", 2)]
        [InlineData("sample.BMP", 3)]
        public void SelectedFormatEncodesMatchingFileAndPreservesSource(string fileName, int filterIndex)
        {
            WithDirectory(folder =>
            {
                string dest = Path.Combine(folder, fileName);
                Assert.True(AtomicImageOutput.TryResolveDialogFormat(dest, filterIndex, out var format, out var error));
                Assert.Equal(ImageOutputFormatError.None, error);
                using (var source = CreateAlphaFixture())
                {
                    var alphaBefore = source.GetPixel(48, 32);
                    Assert.Equal(128, alphaBefore.A);
                    AtomicImageOutput.Save(source, dest, format, overwrite: false);
                    Assert.Equal(alphaBefore.ToArgb(), source.GetPixel(48, 32).ToArgb());
                    Assert.Equal(0, source.GetPixel(12, 32).A);
                    byte[] bytes = File.ReadAllBytes(dest);
                    using (var reopened = new Bitmap(dest))
                    {
                        Assert.Equal(source.Size, reopened.Size);
                        if (format == ImageOutputFormat.Png)
                        {
                            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, bytes.Take(8));
                            Assert.Equal(ImageFormat.Png.Guid, reopened.RawFormat.Guid);
                            Assert.Equal(0, reopened.GetPixel(12, 32).A);
                            Assert.Equal(alphaBefore.ToArgb(), reopened.GetPixel(48, 32).ToArgb());
                            Assert.Equal(source.GetPixel(84, 32).ToArgb(), reopened.GetPixel(84, 32).ToArgb());
                        }
                        else
                        {
                            int tolerance = format == ImageOutputFormat.Jpeg ? 12 : 2;
                            if (format == ImageOutputFormat.Jpeg)
                            {
                                Assert.Equal(new byte[] { 255, 216, 255 }, bytes.Take(3));
                                Assert.Equal(new byte[] { 255, 217 }, bytes.Skip(bytes.Length - 2));
                                Assert.Equal(ImageFormat.Jpeg.Guid, reopened.RawFormat.Guid);
                            }
                            else
                            {
                                Assert.Equal(new byte[] { 66, 77 }, bytes.Take(2));
                                Assert.Equal(24, BitConverter.ToUInt16(bytes, 28));
                                Assert.Equal(ImageFormat.Bmp.Guid, reopened.RawFormat.Guid);
                            }
                            AssertNearOpaque(Color.White, reopened.GetPixel(12, 32), tolerance);
                            AssertNearOpaque(Color.FromArgb(255, 127, 127), reopened.GetPixel(48, 32), tolerance);
                            AssertNearOpaque(source.GetPixel(84, 32), reopened.GetPixel(84, 32), tolerance);
                        }
                    }
                }
                Assert.Single(Directory.GetFiles(folder));
            });
        }

        [Theory]
        [InlineData("capture.jpg", 1, "ExtensionMismatch")]
        [InlineData("capture.png", 2, "ExtensionMismatch")]
        [InlineData("capture.bmp", 2, "ExtensionMismatch")]
        [InlineData("capture.jpeg", 3, "ExtensionMismatch")]
        [InlineData("capture.gif", 1, "UnsupportedExtension")]
        [InlineData("capture.tiff", 3, "UnsupportedExtension")]
        [InlineData("capture", 1, "UnsupportedExtension")]
        [InlineData("capture.png.", 1, "UnsupportedExtension")]
        [InlineData("", 1, "UnsupportedExtension")]
        [InlineData("capture.png", 0, "UnsupportedFilter")]
        [InlineData("capture.png", 4, "UnsupportedFilter")]
        public void DialogRejectsMismatchOrUnsupportedExtension(string fileName, int filter, string expectedError)
        {
            Assert.False(AtomicImageOutput.TryResolveDialogFormat(fileName, filter, out _, out var error));
            Assert.Equal(expectedError, error.ToString());
        }

        [Theory]
        [InlineData("existing.jpg", 0)]
        [InlineData("existing.jpeg", 2)]
        [InlineData("existing.bmp", 1)]
        [InlineData("existing.png", 1)]
        [InlineData("existing.xyz", 0)]
        public void EncodingBoundaryRejectsMismatchedExtensionBeforeWrite(string fileName, int formatValue)
        {
            WithDirectory(folder =>
            {
                string dest = Path.Combine(folder, fileName);
                byte[] original = { 33, 44, 55 };
                File.WriteAllBytes(dest, original);
                using (var image = CreateAlphaFixture())
                    Assert.Throws<ArgumentException>(() => AtomicImageOutput.Save(image, dest, (ImageOutputFormat)formatValue, overwrite: true));
                Assert.Equal(original, File.ReadAllBytes(dest));
                Assert.Single(Directory.GetFiles(folder));
            });
        }

        [Fact]
        public void LegacySavePngRejectsJpegExtension()
        {
            WithDirectory(folder =>
            {
                using (var image = CreateAlphaFixture())
                    Assert.Throws<ArgumentException>(() => AtomicImageOutput.SavePng(image, Path.Combine(folder, "capture.jpg"), overwrite: true));
                Assert.Empty(Directory.GetFiles(folder));
            });
        }

        [Theory]
        [InlineData("capture.png", 0)]
        [InlineData("capture.jpeg", 1)]
        [InlineData("capture.bmp", 2)]
        public void AllFormatsRespectOverwriteAndEncoderFailure(string fileName, int formatValue)
        {
            WithDirectory(folder =>
            {
                var format = (ImageOutputFormat)formatValue;
                string dest = Path.Combine(folder, fileName);
                using (var image = CreateAlphaFixture())
                {
                    AtomicImageOutput.Save(image, dest, format, overwrite: false);
                    byte[] original = File.ReadAllBytes(dest);
                    using (var g = Graphics.FromImage(image)) g.Clear(Color.Blue);
                    Assert.Throws<IOException>(() => AtomicImageOutput.Save(image, dest, format, overwrite: false));
                    Assert.Equal(original, File.ReadAllBytes(dest));
                    using (var dead = new Bitmap(8, 8))
                    {
                        dead.Dispose();
                        Assert.ThrowsAny<Exception>(() => AtomicImageOutput.Save(dead, dest, format, overwrite: true));
                    }
                    Assert.Equal(original, File.ReadAllBytes(dest));
                    AtomicImageOutput.Save(image, dest, format, overwrite: true);
                    using (var reopened = new Bitmap(dest))
                        AssertNearOpaque(Color.Blue, reopened.GetPixel(48, 32), format == ImageOutputFormat.Jpeg ? 12 : 0);
                }
                Assert.Single(Directory.GetFiles(folder));
            });
        }

        [Fact]
        public void FormatMetadataAndUnavailableFormatAreExplicit()
        {
            Assert.Equal(".png", AtomicImageOutput.FormatExtensions(ImageOutputFormat.Png));
            Assert.Equal(".jpg / .jpeg", AtomicImageOutput.FormatExtensions(ImageOutputFormat.Jpeg));
            Assert.Equal(".bmp", AtomicImageOutput.FormatExtensions(ImageOutputFormat.Bmp));
            Assert.Throws<ArgumentOutOfRangeException>(() => AtomicImageOutput.FormatExtensions((ImageOutputFormat)99));
            using (var image = CreateAlphaFixture())
                Assert.Throws<ArgumentOutOfRangeException>(() => AtomicImageOutput.Save(image, "ignored.png", (ImageOutputFormat)99, overwrite: false));
        }

        private static Bitmap CreateAlphaFixture()
        {
            var bmp = new Bitmap(96, 64, PixelFormat.Format32bppArgb);
            bmp.SetResolution(96, 96);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var semi = new SolidBrush(Color.FromArgb(128, 255, 0, 0)))
                    g.FillRectangle(semi, 32, 0, 32, 64);
                using (var opaque = new SolidBrush(Color.FromArgb(20, 120, 210)))
                    g.FillRectangle(opaque, 64, 0, 32, 64);
            }
            return bmp;
        }

        private static void AssertNearOpaque(Color expected, Color actual, int tolerance)
        {
            Assert.Equal(255, actual.A);
            Assert.InRange(Math.Abs(expected.R - actual.R), 0, tolerance);
            Assert.InRange(Math.Abs(expected.G - actual.G), 0, tolerance);
            Assert.InRange(Math.Abs(expected.B - actual.B), 0, tolerance);
        }
    }
}
