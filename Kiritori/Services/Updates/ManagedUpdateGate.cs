using System;
using System.Threading;

namespace Kiritori.Services.Updates
{
    // An explicit managed install can restart/terminate this process.
    // Acquire before checking UI-owned work, and keep the gate through
    // the asynchronous Store/ClickOnce operation.
    internal sealed class ManagedUpdateGate
    {
        internal static readonly ManagedUpdateGate Shared = new ManagedUpdateGate();
        private int active;
        private int pendingWork;
        internal bool IsActive => Volatile.Read(ref active) != 0;

        internal bool TryBegin(Func<bool> hasUnfinishedWork)
        {
            if (hasUnfinishedWork == null) throw new ArgumentNullException(nameof(hasUnfinishedWork));
            if (Interlocked.CompareExchange(ref active, 1, 0) != 0) return false;
            try
            {
                if (Volatile.Read(ref pendingWork) == 0 && !hasUnfinishedWork()) return true;
            }
            catch
            {
                End();
                throw;
            }
            End();
            return false;
        }

        // Process-level reservation: remains held if an originating window closes.
        // Increment before testing active so an installer cannot slip between
        // the scheduling decision and registration of unfinished work.
        internal bool TryReserveWork(out IDisposable reservation)
        {
            Interlocked.Increment(ref pendingWork);
            if (IsActive)
            {
                Interlocked.Decrement(ref pendingWork);
                reservation = null;
                return false;
            }
            reservation = new WorkReservation(this);
            return true;
        }

        private sealed class WorkReservation : IDisposable
        {
            private ManagedUpdateGate owner;
            internal WorkReservation(ManagedUpdateGate owner) => this.owner = owner;
            public void Dispose()
            {
                var gate = Interlocked.Exchange(ref owner, null);
                if (gate != null) Interlocked.Decrement(ref gate.pendingWork);
            }
        }

        internal void End() => Interlocked.Exchange(ref active, 0);
    }
}
