using ZenVF.Models;
using ZenVF.Services;

namespace ZenVF.Tests;

public class LoadGeneratorTests
{
    [Fact]
    public void ActiveThreadCountIsExactAcrossRestarts()
    {
        // Logical CPU 0 always exists; one SMT-free "core" keeps the test light.
        PhysicalCoreRef core = new(0, 0, 0, 0, new[] { 0 });
        using LoadGenerator load = new();

        for (int run = 0; run < 3; run++)
        {
            Assert.Empty(load.StartSingleCore(core));
            Assert.True(SpinWait.SpinUntil(() => load.ActiveThreads == 1, 2000), $"run {run}: thread did not start");

            load.Stop();
            Assert.Equal(0, load.ActiveThreads);
        }
    }

    [Fact]
    public void StopWithoutStartLeavesZero()
    {
        using LoadGenerator load = new();

        load.Stop();

        Assert.Equal(0, load.ActiveThreads);
    }

    [Fact]
    public void ScalarIntProfileStartsAndStopsCleanlyOnSingleCoreAndAllCore()
    {
        PhysicalCoreRef core = new(0, 0, 0, 0, new[] { 0 });
        CpuTopology topology = new()
        {
            Ccds = new[]
            {
                new CcdInfo
                {
                    Index = 0,
                    Name = "CCD0",
                    ProcessorMask = 0x1UL,
                    PhysicalCoreCount = 1,
                    LogicalProcessors = new[] { 0 },
                    CoreLogicalProcessors = new IReadOnlyList<int>[] { new[] { 0 } }
                }
            }
        };

        using LoadGenerator load = new();

        Assert.Empty(load.StartSingleCore(core, LoadProfile.IntSerial));
        Assert.Equal(LoadProfile.IntSerial, load.CurrentProfile);
        Assert.True(SpinWait.SpinUntil(() => load.ActiveThreads == 1, 2000), "IntSerial single-core thread did not start");
        Thread.Sleep(120);
        Assert.Null(load.LastError);
        load.Stop();
        Assert.Equal(0, load.ActiveThreads);

        Assert.Empty(load.Start(topology, new[] { 0 }, LoadProfile.IntSerial));
        Assert.Equal(LoadProfile.IntSerial, load.CurrentProfile);
        Assert.True(SpinWait.SpinUntil(() => load.ActiveThreads == 1, 2000), "IntSerial all-core thread did not start");
        Thread.Sleep(120);
        Assert.Null(load.LastError);
        load.Stop();
        Assert.Equal(0, load.ActiveThreads);
    }

    [Fact]
    public void DescribeProfileCoversScalarIntSweepProfile()
    {
        Assert.Equal("标量整数（单链极轻 ALU）", LoadGenerator.DescribeProfile(LoadProfile.IntSerial));
    }
}
