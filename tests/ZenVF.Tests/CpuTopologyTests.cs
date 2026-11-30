using System.Runtime.InteropServices;
using ZenVF.Models;

namespace ZenVF.Tests;

public class CpuTopologyTests
{
    [Fact]
    public void SystemLogicalProcessorInformationMatchesWindowsAbi()
    {
        if (IntPtr.Size == 8)
        {
            Assert.Equal(32, Marshal.SizeOf<NativeMethods.SystemLogicalProcessorInformation>());
            Assert.Equal(16, Marshal.OffsetOf<NativeMethods.SystemLogicalProcessorInformation>(
                nameof(NativeMethods.SystemLogicalProcessorInformation.Union)).ToInt32());
        }

        Assert.Equal(4, Marshal.OffsetOf<NativeMethods.CacheDescriptor>(
            nameof(NativeMethods.CacheDescriptor.Size)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<NativeMethods.CacheDescriptor>(
            nameof(NativeMethods.CacheDescriptor.Type)).ToInt32());
    }

    [Theory]
    [InlineData(1, 0x1UL)]
    [InlineData(16, 0xFFFFUL)]
    [InlineData(64, ulong.MaxValue)]
    [InlineData(128, ulong.MaxValue)]
    public void BuildAllProcessorMaskHandles64AndMoreThreadsWithoutWrapping(int processorCount, ulong expected)
    {
        Assert.Equal(expected, CpuTopology.BuildAllProcessorMask(processorCount));
    }

    [Fact]
    public void SingleCcdX3dMarksCcd0As3DCache()
    {
        CpuDescriptor cpu = MakeCpu("AMD Ryzen 7 9800X3D 8-Core Processor");
        ulong[] cores = CoreMasks(0, 8);
        var caches = new[] { (Mask: 0xFFFFUL, Level: 3, Type: 0, Size: 96 * 1024 * 1024) };

        CpuTopology topology = CpuTopology.BuildFromLogicalInfo(cpu, cores, caches);

        Assert.Single(topology.Ccds);
        Assert.True(topology.Ccds[0].Is3DCache);
        Assert.Equal(8, topology.Ccds[0].PhysicalCoreCount);
    }

    [Fact]
    public void DualCcdX3dMarksOnlyLargerL3CcdAs3DCache()
    {
        CpuDescriptor cpu = MakeCpu("AMD Ryzen 9 9950X3D 16-Core Processor");
        ulong[] cores = CoreMasks(0, 16);
        var caches = new[]
        {
            (Mask: 0x0000FFFFUL, Level: 3, Type: 0, Size: 96 * 1024 * 1024),
            (Mask: 0xFFFF0000UL, Level: 3, Type: 0, Size: 32 * 1024 * 1024)
        };

        CpuTopology topology = CpuTopology.BuildFromLogicalInfo(cpu, cores, caches);

        Assert.Equal(2, topology.CcdCount);
        Assert.True(topology.Ccds[0].Is3DCache);
        Assert.False(topology.Ccds[1].Is3DCache);
    }

    [Fact]
    public void Dual96MbX3dMarksBothCcdsAs3DCache()
    {
        CpuDescriptor cpu = MakeCpu("AMD Ryzen 9 9950X3D2 16-Core Processor");
        ulong[] cores = CoreMasks(0, 16);
        var caches = new[]
        {
            (Mask: 0x0000FFFFUL, Level: 3, Type: 0, Size: 96 * 1024 * 1024),
            (Mask: 0xFFFF0000UL, Level: 3, Type: 0, Size: 96 * 1024 * 1024)
        };

        CpuTopology topology = CpuTopology.BuildFromLogicalInfo(cpu, cores, caches);

        Assert.Equal(2, topology.CcdCount);
        Assert.True(topology.Ccds[0].Is3DCache);
        Assert.True(topology.Ccds[1].Is3DCache);
    }

    [Fact]
    public void NonX3dDualCcdNeverMarks3DCache()
    {
        CpuDescriptor cpu = MakeCpu("AMD Ryzen 9 9950X 16-Core Processor");
        ulong[] cores = CoreMasks(0, 16);
        var caches = new[]
        {
            (Mask: 0x0000FFFFUL, Level: 3, Type: 0, Size: 32 * 1024 * 1024),
            (Mask: 0xFFFF0000UL, Level: 3, Type: 0, Size: 32 * 1024 * 1024)
        };

        CpuTopology topology = CpuTopology.BuildFromLogicalInfo(cpu, cores, caches);

        Assert.All(topology.Ccds, ccd => Assert.False(ccd.Is3DCache));
    }

    [Fact]
    public void AsymmetricNonX3dApuDoesNotFalselyMark3DCache()
    {
        CpuDescriptor cpu = MakeCpu("AMD Ryzen AI 9 HX 370 w/ Radeon 890M");
        ulong[] cores = CoreMasks(0, 12);
        var caches = new[]
        {
            (Mask: 0x0000FFUL, Level: 3, Type: 0, Size: 16 * 1024 * 1024),
            (Mask: 0xFFFF00UL, Level: 3, Type: 0, Size: 8 * 1024 * 1024)
        };

        CpuTopology topology = CpuTopology.BuildFromLogicalInfo(cpu, cores, caches);

        Assert.Equal(2, topology.CcdCount);
        Assert.All(topology.Ccds, ccd => Assert.False(ccd.Is3DCache));
    }

    [Fact]
    public void DualCcdX3dWithMissingCacheInfoDoesNotMarkBothAs3DCache()
    {
        CpuDescriptor cpu = MakeCpu("AMD Ryzen 9 9950X3D 16-Core Processor");
        ulong[] cores = CoreMasks(0, 16);

        CpuTopology topology = CpuTopology.BuildFromLogicalInfo(
            cpu,
            cores,
            Array.Empty<(ulong Mask, int Level, int Type, int Size)>());

        Assert.Equal(2, topology.CcdCount);
        Assert.All(topology.Ccds, ccd => Assert.False(ccd.Is3DCache));
    }

    private static CpuDescriptor MakeCpu(string name) => new()
    {
        Name = name,
        Vendor = "AuthenticAMD",
        IsAmd = true,
        IsZen5 = true
    };

    private static ulong[] CoreMasks(int startCore, int count)
    {
        ulong[] masks = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            int bit0 = (startCore + i) * 2;
            masks[i] = (1UL << bit0) | (1UL << (bit0 + 1));
        }

        return masks;
    }
}
