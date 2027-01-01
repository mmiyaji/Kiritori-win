using System;

namespace Kiritori
{
    // UI-thread motion math, using monotonic milliseconds supplied by the
    // caller. Retargeting never restarts the sample clock, so repeated input
    // can update the goal without stalling the next animation frame.
    internal sealed class SnapZoomMotion
    {
        private double _lastSampleMs;
        private double _targetChangedMs;
        private double _durationMs;
        private float _target;
        private bool _active;

        internal void Retarget(float target, double nowMs, int durationMs)
        {
            if (_active && target == _target) return;
            if (!_active) _lastSampleMs = nowMs;
            _active = true;
            _target = target;
            _targetChangedMs = Math.Max(_lastSampleMs, nowMs);
            _durationMs = Math.Max(1, durationMs);
        }

        internal float Sample(float current, double nowMs, out bool complete)
        {
            if (!_active) { complete = true; return current; }
            nowMs = Math.Max(_lastSampleMs, nowMs);
            double delta = nowMs - _lastSampleMs;
            _lastSampleMs = nowMs;
            // A late UI timer never queues old frames. Finish directly once
            // the most recent goal's bounded settling time has elapsed.
            if (nowMs - _targetChangedMs >= _durationMs || Math.Abs(_target - current) < .000001f)
            {
                complete = true;
                _active = false;
                return _target;
            }
            // One-pole following, based on elapsed time rather than tick
            // count. No overshoot; retargeting reverses at the visible scale.
            double blend = 1d - Math.Exp(-delta / (_durationMs / 3.5d));
            float next = (float)(current + (_target - current) * blend);
            complete = false;
            return _target >= current ? Math.Min(_target, next) : Math.Max(_target, next);
        }

        internal void Reset() => _active = false;
    }
}
