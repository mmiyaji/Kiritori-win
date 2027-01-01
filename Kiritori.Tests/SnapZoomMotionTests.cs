using System;
using Xunit;

namespace Kiritori.Tests
{
    public sealed class SnapZoomMotionTests
    {
        [Fact]
        public void SamplesAreTimeBasedMonotonicAndFinishExactlyAtTarget()
        {
            var motion = new SnapZoomMotion();
            motion.Retarget(1.1f, 1000, 140);
            float current = 1f;
            foreach (double time in new[] { 1016d, 1032d, 1080d, 1139d })
            {
                float next = motion.Sample(current, time, out bool complete);
                Assert.False(complete);
                Assert.True(next > current && next <= 1.1f);
                current = next;
            }
            Assert.Equal(1.1f, motion.Sample(current, 1140d, out bool finished));
            Assert.True(finished);
        }

        [Fact]
        public void RepeatedRetargetDoesNotRestartLastSampleClock()
        {
            var motion = new SnapZoomMotion();
            motion.Retarget(1.1f, 1000, 140);
            float first = motion.Sample(1f, 1015, out _);
            motion.Retarget(1.2f, 1027, 160);
            float next = motion.Sample(first, 1030, out bool complete);
            // Elapsed since previous frame is 15ms, not just the 3ms since the key.
            Assert.False(complete);
            Assert.True(next - first > .025f);
            Assert.True(next < 1.2f);
        }

        [Fact]
        public void SameGoalDoesNotExtendDeadlineAndLateTickSkipsOldFrames()
        {
            var motion = new SnapZoomMotion();
            motion.Retarget(2f, 0, 200);
            float current = motion.Sample(1f, 20, out _);
            motion.Retarget(2f, 180, 200);
            Assert.Equal(2f, motion.Sample(current, 245, out bool complete));
            Assert.True(complete);
        }

        [Fact]
        public void DirectionChangeNeverOvershootsAndUsesVisibleCurrentScale()
        {
            var motion = new SnapZoomMotion();
            motion.Retarget(1.8f, 0, 220);
            float current = motion.Sample(1f, 60, out _);
            Assert.True(current > 1f);
            motion.Retarget(.9f, 65, 140);
            float next = motion.Sample(current, 75, out bool complete);
            Assert.False(complete);
            Assert.InRange(next, .9f, current);
            Assert.True(next < current);
            Assert.Equal(.9f, motion.Sample(next, 205, out complete));
            Assert.True(complete);
        }

        [Fact]
        public void NegativeClockDeltaAndResetCannotJumpOrReanimate()
        {
            var motion = new SnapZoomMotion();
            motion.Retarget(2f, 1000, 200);
            float first = motion.Sample(1f, 1015, out _);
            Assert.Equal(first, motion.Sample(first, 1005, out _));
            motion.Reset();
            Assert.Equal(first, motion.Sample(first, 2000, out bool complete));
            Assert.True(complete);
        }
    }
}
