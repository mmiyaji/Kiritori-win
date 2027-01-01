using Kiritori.Helpers;
using System;
using System.Collections.Generic;

namespace Kiritori.Services.Logging
{
    // The shared bounded ring is the only source of rendered log records. A
    // monotonically increasing sequence distinguishes records with equal time
    // stamps and supports cursors, including a view-only clear watermark.
    internal static class LogViewSharedBuffer
    {
        private static readonly object _sync = new object();
        public const int MaxBuffer = 10000;
        private static readonly LogItem[] _buffer = new LogItem[MaxBuffer];
        private static int _count;
        private static long _latest;

        public static long LatestSequence { get { lock (_sync) return _latest; } }

        public static void Add(DateTime time, LogLevel level, string message)
        {
            lock (_sync)
            {
                long sequence = ++_latest;
                _buffer[(int)((sequence - 1) % MaxBuffer)] = new LogItem
                {
                    Sequence = sequence, Time = time, Level = level, Message = message ?? string.Empty
                };
                if (_count < MaxBuffer) _count++;
            }
        }

        public static LogViewBatch ReadAfter(long sequence)
        {
            lock (_sync)
            {
                long first = _latest - _count + 1;
                long start = sequence >= _latest ? _latest + 1 : Math.Max(first, sequence + 1);
                var result = new List<LogItem>((int)(_latest - start + 1));
                for (long next = start; next <= _latest; next++)
                    result.Add(_buffer[(int)((next - 1) % MaxBuffer)]);
                return new LogViewBatch(first, _latest, result);
            }
        }

        public static List<LogItem> Snapshot() => ReadAfter(0).Items;

        public static void Clear()
        {
            lock (_sync)
            {
                Array.Clear(_buffer, 0, _buffer.Length);
                _count = 0;
                // Cursor/clear watermarks must not be reused after a clear.
            }
        }
    }

    internal sealed class LogViewBatch
    {
        public long FirstSequence { get; }
        public long LatestSequence { get; }
        public List<LogItem> Items { get; }

        internal LogViewBatch(long first, long latest, List<LogItem> items)
        {
            FirstSequence = first;
            LatestSequence = latest;
            Items = items;
        }
    }

    internal struct LogItem
    {
        public long Sequence;
        public DateTime Time;
        public LogLevel Level;
        public string Message;
    }
}
