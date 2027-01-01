using System;

namespace Kiritori.Views.LiveCapture
{
    internal enum CaptureExclusionState { Unknown, Included, Excluded }

    internal static class CaptureExclusionPolicy
    {
        internal static bool MustStop(bool required, CaptureExclusionState actual)
            => required && actual != CaptureExclusionState.Excluded;

        internal static CaptureExclusionState Query(Func<uint?> query)
        {
            try
            {
                var mode = query();
                return mode == 0x11 ? CaptureExclusionState.Excluded
                    : mode == 0 ? CaptureExclusionState.Included : CaptureExclusionState.Unknown;
            }
            catch { return CaptureExclusionState.Unknown; }
        }

        internal static bool Apply(bool exclude, Func<uint, bool> setter,
            Func<CaptureExclusionState> query, out CaptureExclusionState actual)
        {
            try { setter(exclude ? 0x11u : 0u); }
            catch { }
            try { actual = query(); }
            catch { actual = CaptureExclusionState.Unknown; }
            return actual == (exclude ? CaptureExclusionState.Excluded : CaptureExclusionState.Included);
        }
    }
}
