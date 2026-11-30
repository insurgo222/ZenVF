using ZenVF.Interop;
using ZenVF.Models;

namespace ZenVF.Tests;

public class SmuControllerSafetyTests
{
    [Fact]
    public void RestoreRetrySucceedsOnFirstAttemptWithoutSleeping()
    {
        int attempts = 0;
        int sleeps = 0;

        SmuWriteResult result = SmuController.ExecuteRestoreWithRetry(
            maxAttempts: 3,
            retryDelayMs: 500,
            target: 5450,
            attemptWrite: () =>
            {
                attempts++;
                return new SmuWriteResult(true, 5450, "ok");
            },
            isRestored: () => true,
            sleep: _ => sleeps++);

        Assert.True(result.Success);
        Assert.Equal(1, attempts);
        Assert.Equal(0, sleeps);
    }

    [Fact]
    public void RestoreRetryRetriesTransientFailuresAndRecovers()
    {
        int attempts = 0;
        List<int> delays = new();

        SmuWriteResult result = SmuController.ExecuteRestoreWithRetry(
            maxAttempts: 3,
            retryDelayMs: 500,
            target: 5450,
            attemptWrite: () =>
            {
                attempts++;
                return attempts < 3
                    ? new SmuWriteResult(false, 0, "busy")
                    : new SmuWriteResult(true, 5450, "restored");
            },
            isRestored: () => attempts >= 3,
            sleep: ms => delays.Add(ms));

        Assert.True(result.Success);
        Assert.Equal(3, attempts);
        Assert.Equal(new[] { 500, 500 }, delays);
    }

    [Fact]
    public void RestoreRetryReportsFailureWhenReadBackDoesNotMatch()
    {
        int attempts = 0;

        SmuWriteResult result = SmuController.ExecuteRestoreWithRetry(
            maxAttempts: 3,
            retryDelayMs: 100,
            target: 5450,
            attemptWrite: () =>
            {
                attempts++;
                return new SmuWriteResult(true, 5200, "wrote");
            },
            isRestored: () => false,
            sleep: _ => { });

        Assert.False(result.Success);
        Assert.Equal(3, attempts);
        Assert.Contains("不一致", result.Message);
    }

    [Fact]
    public void PciBusLockAcquiresAndReleasesCleanly()
    {
        using (PciBusLock first = new(timeoutMs: 1000))
        {
            Assert.False(first.Unavailable);
            Assert.True(first.Acquired);
        }

        using PciBusLock second = new(timeoutMs: 1000);
        Assert.False(second.Unavailable);
        Assert.True(second.Acquired);
    }

    [Fact]
    public void DisposedSmuControllerIsIdempotentAndRefusesOperationsSafely()
    {
        CpuDescriptor cpu = new()
        {
            Name = "AMD Ryzen 7 9800X3D 8-Core Processor",
            Vendor = "AuthenticAMD",
            Family = 0x1A,
            Model = 0x44,
            IsAmd = true,
            IsZen5 = true
        };
        SmuController smu = new(cpu);

        smu.Dispose();
        smu.Dispose();

        Assert.False(smu.IsAvailable);
        Assert.False(smu.TryGetFMaxCeiling(out _));
        Assert.False(smu.TryReadCoreVoltages(8, out _));
        Assert.False(smu.SetFMaxCeiling(5200).Success);
        Assert.False(smu.RestoreFMax().Success);
    }
}
