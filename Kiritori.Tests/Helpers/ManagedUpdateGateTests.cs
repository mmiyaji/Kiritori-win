using System;
using Kiritori.Services.Updates;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public sealed class ManagedUpdateGateTests
    {
        [Fact]
        public void ProcessReservationBlocksInstallerUntilAllWorkCompletes()
        {
            var gate = new ManagedUpdateGate();
            Assert.True(gate.TryReserveWork(out var directOcr));
            Assert.True(gate.TryReserveWork(out var previewFrame));
            Assert.False(gate.TryBegin(() => false));
            directOcr.Dispose();
            directOcr.Dispose(); // once only; independent frame work is still pending
            Assert.False(gate.TryBegin(() => false));
            previewFrame.Dispose();
            Assert.True(gate.TryBegin(() => false));
            Assert.False(gate.TryReserveWork(out var denied));
            Assert.Null(denied);
            gate.End();
            Assert.True(gate.TryReserveWork(out var retry));
            retry.Dispose();
        }

        [Fact]
        public void RefusesUnfinishedWorkAndAllowsRetry()
        {
            var gate = new ManagedUpdateGate();
            Assert.False(gate.TryBegin(() => { Assert.True(gate.IsActive); return true; }));
            Assert.False(gate.IsActive);
            Assert.True(gate.TryBegin(() => false));
            Assert.True(gate.IsActive);
            Assert.False(gate.TryBegin(() => throw new InvalidOperationException("must not run")));
            gate.End();
            Assert.False(gate.IsActive);
            Assert.True(gate.TryBegin(() => false));
            gate.End();
        }

        [Fact]
        public void ValidationFailureNeverLeavesGateHeld()
        {
            var gate = new ManagedUpdateGate();
            Assert.Throws<InvalidOperationException>(() => gate.TryBegin(() => throw new InvalidOperationException()));
            Assert.False(gate.IsActive);
            Assert.True(gate.TryBegin(() => false));
            gate.End();
        }
    }
}
