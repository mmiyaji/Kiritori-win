using System;
using Kiritori.Views.LiveCapture;
using Xunit;

public sealed class CaptureExclusionPolicyTests
{
    [Theory]
    [InlineData(0u, 1)]
    [InlineData(0x11u, 2)]
    [InlineData(1u, 0)]
    [InlineData(0x10u, 0)]
    public void OnlyExactNativeModeCanBeClaimed(uint mode, int state)
        => Assert.Equal((CaptureExclusionState)state, CaptureExclusionPolicy.Query(() => mode));

    [Fact]
    public void UnsupportedAndFailedQueriesAreUnknown()
    {
        Assert.Equal(CaptureExclusionState.Unknown, CaptureExclusionPolicy.Query(() => null));
        Assert.Equal(CaptureExclusionState.Unknown,
            CaptureExclusionPolicy.Query(() => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(true, true, 0x11u, true)]
    [InlineData(true, true, 1u, false)]
    [InlineData(true, true, 0u, false)]
    [InlineData(true, false, 0x11u, true)]
    [InlineData(true, false, 0u, false)]
    [InlineData(false, true, 0u, true)]
    [InlineData(false, true, 0x11u, false)]
    [InlineData(false, false, 1u, false)]
    public void VerifiedReadbackDeterminesSuccessfulChange(bool required, bool nativeSuccess, uint mode, bool expected)
    {
        uint requested = uint.MaxValue;
        var success = CaptureExclusionPolicy.Apply(required,
            value => { requested = value; return nativeSuccess; },
            () => CaptureExclusionPolicy.Query(() => mode), out var actual);
        Assert.Equal(required ? 0x11u : 0u, requested);
        Assert.Equal(expected, success);
        Assert.Equal(CaptureExclusionPolicy.Query(() => mode), actual);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, false)]
    [InlineData(false, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(false, 2, false)]
    public void RequiredProtectionFailsClosedOnlyWhenUnverified(bool required, int state, bool stop)
        => Assert.Equal(stop, CaptureExclusionPolicy.MustStop(required, (CaptureExclusionState)state));

    [Fact]
    public void SetterAndQueryErrorsCannotClaimProtection()
    {
        Assert.False(CaptureExclusionPolicy.Apply(true,
            value => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), out var actual));
        Assert.Equal(CaptureExclusionState.Unknown, actual);
    }
}
