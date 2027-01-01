using System;
using System.Windows.Forms;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests
{
    public class HotkeyCaptureSessionTests
    {
        [Fact]
        public void InitialValueRemainsUnchangedForNavigationOrModifier()
        {
            var session = new HotkeyCaptureSession("Ctrl+Shift+5", null);
            foreach (var key in new[] { Keys.Escape, Keys.Tab, Keys.Shift | Keys.Tab,
                Keys.ControlKey, Keys.LControlKey, Keys.ShiftKey, Keys.Menu, Keys.LWin, Keys.None })
                Assert.False(session.Offer(key));
            Assert.Equal("Ctrl+Shift+5", session.CandidateText);
            Assert.True(session.CanConfirm);
        }

        [Theory]
        [InlineData(Keys.Control | Keys.Shift | Keys.D7, "Ctrl+Shift+7")]
        [InlineData(Keys.Alt | Keys.F10, "Alt+F10")]
        [InlineData(Keys.Enter, "Return")]
        [InlineData(Keys.Left, "Left")]
        [InlineData(Keys.Control | Keys.Tab, "Ctrl+Tab")]
        [InlineData(Keys.Control | Keys.Escape, "Ctrl+Escape")]
        public void CapturesCompleteCombination(Keys input, string expected)
        {
            var session = new HotkeyCaptureSession("Ctrl+Shift+5", null);
            Assert.True(session.Offer(input));
            Assert.Equal(expected, session.CandidateText);
            Assert.True(session.CanConfirm);
        }

        [Fact]
        public void ValidatorKeepsDuplicateUnconfirmableAndCanRecover()
        {
            var session = new HotkeyCaptureSession("Ctrl+Shift+5", spec =>
                spec.Key == Keys.D4 ? "Duplicate" : null);
            Assert.True(session.Offer(Keys.Control | Keys.Shift | Keys.D4));
            Assert.Equal("Duplicate", session.Error);
            Assert.False(session.Revalidate());
            Assert.True(session.Offer(Keys.Control | Keys.Shift | Keys.D9));
            Assert.Null(session.Error);
            Assert.True(session.Revalidate());
        }

        [Fact]
        public void ConfirmRevalidatesAgainstCurrentAssignments()
        {
            bool conflict = false;
            var session = new HotkeyCaptureSession("Ctrl+Shift+5", spec => conflict ? "Duplicate" : null);
            Assert.True(session.Offer(Keys.Control | Keys.F3));
            Assert.True(session.CanConfirm);
            conflict = true;
            Assert.False(session.Revalidate());
        }

        [Fact]
        public void DecodeRegisteredShortcut()
        {
            var native = new IntPtr(((int)Keys.D4 << 16) | 2 | 4 | 0x4000);
            Assert.Equal(Keys.Control | Keys.Shift | Keys.D4, HotkeyCaptureSession.DecodeRegisteredHotkey(native));
            Assert.Equal(Keys.None, HotkeyCaptureSession.DecodeRegisteredHotkey(new IntPtr(((int)Keys.D4 << 16) | 8)));
        }

        [Fact]
        public void EmptyOrInvalidCurrentRequiresInput()
        {
            var session = new HotkeyCaptureSession("", null);
            Assert.False(session.CanConfirm);
            Assert.True(session.Offer(Keys.Control | Keys.F1));
            Assert.True(session.CanConfirm);
        }
    }
}
