using System;
using System.Drawing;
using System.Linq;
using Kiritori.Services.Ocr;
using Xunit;

namespace Kiritori.Tests
{
    public sealed class OcrSelectionDocumentTests
    {
        private static OcrWordBox Word(string text, int x, int y, int width = 30) =>
            new OcrWordBox { Text = text, Bounds = new Rectangle(x, y, width, 20) };

        private static OcrSelectionDocument EnglishDocument() => new OcrSelectionDocument(new OcrResult
        {
            LanguageTag = "en-US",
            SelectionLines = new[] {
                new OcrTextLine("SECRET alpha beta", new[] {
                    Word("SECRET", 4, 8), Word("alpha", 40, 8), Word("beta", 80, 8)
                }),
                new OcrTextLine("gamma delta HIDDEN", new[] {
                    Word("gamma", 4, 40), Word("delta", 40, 40), Word("HIDDEN", 80, 40)
                })
            }
        }, new Size(150, 80));

        [Fact]
        public void RangeAcrossLinesCopiesOnlySelectedWordsInReadingOrder()
        {
            var doc = EnglishDocument();
            Assert.Equal("alpha beta\r\ngamma delta", doc.GetText(1, 4));
            Assert.Equal(doc.GetText(1, 4), doc.GetText(4, 1));
            Assert.Equal("beta", doc.GetText(2, 2));
            Assert.Equal("", doc.GetText(-1, 3));
        }

        [Fact]
        public void NativeMismatchNeverExpandsSelection()
        {
            var line = new OcrTextLine("DO NOT COPY THIS LINE", new[] {
                Word("secret", 4, 8), Word("selected", 40, 8), Word("tail", 80, 8)
            });
            Assert.Equal("selected", OcrTextFormatter.FormatSelectionLine(line, 1, 1, "en-US", true));
            Assert.Equal("selected tail", OcrTextFormatter.FormatSelectionLine(line, 1, 2, "en-US", true));
        }

        [Fact]
        public void JapaneseNativeTextAndTokensPreserveBoundaries()
        {
            var line = new OcrTextLine("前 日本 語 後", new[] {
                Word("前", 0, 0, 15), Word("日本", 16, 0, 30),
                Word("語", 48, 0, 15), Word("後", 64, 0, 15)
            });
            Assert.Equal("日本語", OcrTextFormatter.FormatSelectionLine(line, 1, 2, "ja-JP", true));
            Assert.Equal("日本語", OcrTextFormatter.FormatSelectionLine(
                new OcrTextLine("MISMATCH", line.Words), 1, 2, "ja-JP", true));
        }

        [Fact]
        public void NonuniformZoomAndLetterboxUseActualViewport()
        {
            var doc = EnglishDocument();
            var viewport = new Rectangle(12, 24, 300, 120);
            Assert.Equal(new Rectangle(92, 36, 60, 30), doc.DisplayBounds(1, viewport));
            Assert.Equal(1, doc.HitTest(new Point(115, 48), viewport, 0, false));
            Assert.Equal(-1, doc.HitTest(new Point(2, 2), viewport, 4, false));
            Assert.Equal(2, doc.HitTest(new Point(400, 45), viewport, 0, true));
        }

        [Fact]
        public void WordHitToleranceAndOutsideContinuation()
        {
            var doc = EnglishDocument();
            var viewport = new Rectangle(0, 0, 150, 80);
            Assert.Equal(0, doc.HitTest(new Point(1, 18), viewport, 4, false));
            Assert.Equal(-1, doc.HitTest(new Point(140, 20), viewport, 4, false));
            Assert.Equal(5, doc.HitTest(new Point(145, 100), viewport, 0, true));
        }

        [Fact]
        public void TinyViewportRightBottomWordsStayWithinVisiblePixel()
        {
            var doc = new OcrSelectionDocument(new OcrResult
            {
                SelectionLines = new[] { new OcrTextLine("edge", new[] {
                    Word("edge", 90, 80, 10)
                }) }
            }, new Size(100, 100));
            var viewport = new Rectangle(15, 18, 1, 1);
            Assert.Equal(viewport, doc.DisplayBounds(0, viewport));
            Assert.Equal(0, doc.HitTest(viewport.Location, viewport, 0, false));
        }

        [Fact]
        public void MissingOrInvalidGeometryDoesNotExposeNativeText()
        {
            var doc = new OcrSelectionDocument(new OcrResult
            {
                LanguageTag = "en-US",
                SelectionLines = new[] { new OcrTextLine("SECRET keep OTHER", new[] {
                    Word("SECRET", -20, 0), Word("keep", 20, 0), Word("OTHER", 190, 0)
                }) }
            }, new Size(100, 50));
            Assert.Equal(1, doc.Count);
            Assert.Equal("keep", doc.GetText(0, 0));
            var empty = new OcrSelectionDocument(new OcrResult { Text = "not word geometry" }, new Size(100, 50));
            Assert.Equal(0, empty.Count);
            Assert.Equal(-1, empty.HitTest(Point.Empty, new Rectangle(0, 0, 100, 50), 4, true));
            Assert.Equal("", empty.GetText(0, 0));
        }
    }
}
