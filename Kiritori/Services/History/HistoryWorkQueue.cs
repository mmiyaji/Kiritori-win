using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Kiritori.Services.History
{
    // Only immutable request metadata is queued. At most one item consumes a
    // decoder/OCR bitmap at a time. Removing an item cancels pending work.
    internal sealed class HistoryWorkQueue<T> : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Queue<T> _pending = new Queue<T>();
        private readonly int _capacity;
        private readonly Func<T, Task> _process;
        private readonly Action<Exception> _error;
        private bool _running, _disposed, _hasActive;
        private T _active;
        private TaskCompletionSource<bool> _idle;

        internal HistoryWorkQueue(int capacity, Func<T, Task> process, Action<Exception> error = null)
        {
            _capacity = Math.Max(1, capacity);
            _process = process ?? throw new ArgumentNullException(nameof(process));
            _error = error;
        }

        internal void Enqueue(T item)
        {
            lock (_gate)
            {
                if (_disposed || _pending.Contains(item) || (_hasActive && EqualityComparer<T>.Default.Equals(_active, item))) return;
                while (_pending.Count >= _capacity) _pending.Dequeue();
                _pending.Enqueue(item);
                if (_running) return;
                _running = true;
                _idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task.Run(DrainAsync);
            }
        }

        internal int PendingCount { get { lock (_gate) return _pending.Count; } }
        internal Task WhenIdle() { lock (_gate) return _idle?.Task ?? Task.CompletedTask; }

        internal void Remove(T item)
        {
            lock (_gate)
            {
                int n = _pending.Count;
                for (int i = 0; i < n; i++)
                {
                    T queued = _pending.Dequeue();
                    if (!EqualityComparer<T>.Default.Equals(queued, item)) _pending.Enqueue(queued);
                }
            }
        }

        internal void ClearPending() { lock (_gate) _pending.Clear(); }

        private async Task DrainAsync()
        {
            while (true)
            {
                T item;
                lock (_gate)
                {
                    if (_disposed || _pending.Count == 0)
                    {
                        _running = false;
                        _idle?.TrySetResult(true);
                        return;
                    }
                    item = _pending.Dequeue();
                    _active = item;
                    _hasActive = true;
                }
                try { await _process(item).ConfigureAwait(false); }
                catch (Exception ex) { try { _error?.Invoke(ex); } catch { } }
                finally { lock (_gate) { _active = default; _hasActive = false; } }
            }
        }

        public void Dispose()
        {
            lock (_gate) { _disposed = true; _pending.Clear(); }
        }
    }
}
