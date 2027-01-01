using System;

namespace Kiritori.Views.LiveCapture
{
    // Single monotonic phase accumulator per independent consumer. A late
    // frame can fill one slot, but a stall must never create a backlog burst.
    // Caller supplies Stopwatch.GetTimestamp() (or an injected test clock).
    internal sealed class FrameRateDeadline
    {
        private readonly long _frequency;
        private readonly object _sync = new object();
        private int _fps = -1;
        private double _next;
        private bool _started;

        internal FrameRateDeadline(long frequency)
        {
            if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
            _frequency = frequency;
        }

        internal void Reset()
        {
            lock (_sync)
            {
                _fps = -1;
                _started = false;
            }
        }

        private void Configure(int fps)
        {
            if (fps < 0) throw new ArgumentOutOfRangeException(nameof(fps));
            if (_fps == fps) return;
            _fps = fps;
            _started = false;
        }

        private long DueTick => (long)Math.Round(_next, MidpointRounding.AwayFromZero);

        internal bool TryTake(long timestamp, int fps)
        {
            lock (_sync)
            {
                Configure(fps);
                if (fps == 0) return true;
                double period = (double)_frequency / fps;
                if (!_started)
                {
                    _next = timestamp + period;
                    _started = true;
                    return true;
                }
                if (timestamp < DueTick) return false;
                _next += period;
                // If a complete subsequent slot elapsed, abandon backlog.
                if (timestamp >= DueTick) _next = timestamp + period;
                return true;
            }
        }

        internal int DelayMilliseconds(long timestamp, int fps)
        {
            lock (_sync)
            {
                Configure(fps);
                if (fps == 0 || !_started) return 0;
                long ticks = Math.Max(0, DueTick - timestamp);
                return (int)Math.Min(int.MaxValue, Math.Ceiling((double)ticks * 1000 / _frequency));
            }
        }
    }

    internal static class LiveFrameDemand
    {
        internal const int DefaultFps = 15;
        internal const int AdaptiveFps = 5;
        internal const int IdleFps = 1;
        internal static int NormalizePreviewFps(int fps) => fps < 0 ? DefaultFps : Math.Min(fps, 240);

        // Recording rates are positive while active, zero while inactive.
        // Unlimited preview (0) propagates only while the preview is active.
        internal static int ProducerFps(int preview, bool previewActive, bool adaptiveIdle, int mp4, int gif)
        {
            preview = NormalizePreviewFps(preview);
            int recording = Math.Max(mp4, gif);
            if (previewActive && preview == 0 && (!adaptiveIdle || recording > 0)) return 0;
            if (!previewActive) return recording > 0 ? recording : IdleFps;
            if (recording > 0) return Math.Max(preview, recording);
            if (adaptiveIdle) return preview == 0 ? AdaptiveFps : Math.Min(preview, AdaptiveFps);
            return preview;
        }

        internal static bool NeedsPreviewSampling(int preview, int producer)
            => preview > 0 && (producer == 0 || producer > preview);
    }
}
