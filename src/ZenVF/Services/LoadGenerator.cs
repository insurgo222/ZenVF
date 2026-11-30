using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using ZenVF.Models;

namespace ZenVF.Services;

public enum LoadProfile
{
    Sse2 = 0,
    HeavyHeat = 1,
    Avx2Game = 2,
    Avx2Heavy = 3,
    Avx512Heavy = 4
}

/// <summary>
/// Starts one pinned stress thread per logical processor on the selected CCDs.
/// Default sweeps use 128-bit SSE2 (Prime95 SSE style, avoiding AVX/FMA
/// downclocking/power). Thermal experiments can start with <see cref="LoadProfile.HeavyHeat"/>
/// (AVX-512 FMA or AVX2 FMA + L1D cache traffic) to heat the die and cooler, then
/// switch live back to <see cref="LoadProfile.Sse2"/> without pausing or releasing C0.
/// Single-core tests load both SMT threads of one physical core so per-core
/// effective clocks report the real clock.
/// </summary>
public sealed class LoadGenerator : IDisposable
{
    private sealed class RunState
    {
        public volatile bool Running = true;
        public volatile int Profile = (int)LoadProfile.Sse2;
        public volatile int HeatDutyPermille;
    }

    private readonly List<Thread> _threads = new();
    private readonly ConcurrentBag<int> _observedCpus = new();
    private RunState? _runState;
    private int _activeThreads;
    // Bumped by Stop(). A thread only touches _activeThreads while its own
    // generation is current, so a straggler that outlives Stop()'s join
    // cannot push the next run's count below zero.
    private int _generation;
    private string? _lastError;

    public static string HeavyProfileName =>
        Avx512F.IsSupported ? "AVX-512 FP64 FMA + L1D"
        : Avx2.IsSupported && Fma.IsSupported ? "AVX2 FP64 FMA + L1D"
        : Sse2.IsSupported ? "128-bit SSE2"
        : "Scalar";

    public static string DescribeProfile(LoadProfile profile) => profile switch
    {
        LoadProfile.Sse2 => "128-bit SSE2",
        LoadProfile.Avx2Game => Avx2.IsSupported ? "AVX2 游戏混合 (FP32+INT+L2)" : "128-bit SSE2",
        LoadProfile.Avx2Heavy => Avx2.IsSupported && Fma.IsSupported ? "AVX2 FP64 FMA + L1D" : "128-bit SSE2",
        LoadProfile.Avx512Heavy => Avx512F.IsSupported ? "AVX-512 FP64 FMA + L1D" : HeavyProfileName,
        LoadProfile.HeavyHeat => HeavyProfileName,
        _ => "128-bit SSE2"
    };

    public LoadProfile CurrentProfile =>
        _runState is { } state ? (LoadProfile)state.Profile : LoadProfile.Sse2;

    public double CurrentHeatDuty =>
        _runState is { } state ? Math.Clamp(state.HeatDutyPermille, 0, 1000) / 1000.0 : 0.0;

    public string? LastError => _lastError;
    public int ActiveThreads => Volatile.Read(ref _activeThreads);

    public void SetProfile(LoadProfile profile)
    {
        if (_runState is { } state)
        {
            state.HeatDutyPermille = profile == LoadProfile.HeavyHeat ? 1000 : 0;
            state.Profile = (int)profile;
        }
    }

    /// <summary>
    /// Adjusts heavy-load duty cycle in [0, 1] without putting worker threads to sleep;
    /// inactive slices keep executing 128-bit SSE2 so cores never enter C-states.
    /// </summary>
    public void SetHeatDuty(double duty)
    {
        if (_runState is { } state)
        {
            double clamped = double.IsFinite(duty) ? Math.Clamp(duty, 0.0, 1.0) : 0.0;
            int permille = Math.Clamp((int)Math.Round(clamped * 1000.0), 0, 1000);
            state.HeatDutyPermille = permille;
            state.Profile = permille > 0 ? (int)LoadProfile.HeavyHeat : (int)LoadProfile.Sse2;
        }
    }

    /// <summary>
    /// Logical processors on which the current load threads actually ran.
    /// Used for diagnostics; affinity is set before the workload starts.
    /// </summary>
    public IReadOnlyList<int> ObservedProcessors => _observedCpus
        .Distinct()
        .OrderBy(cpu => cpu)
        .ToList();

    public IReadOnlyList<string> Start(
        CpuTopology topology,
        IEnumerable<int> ccdIndices,
        LoadProfile initialProfile = LoadProfile.Sse2)
    {
        Stop();
        List<string> warnings = new();
        RunState state = new()
        {
            Profile = (int)initialProfile,
            HeatDutyPermille = initialProfile == LoadProfile.HeavyHeat ? 1000 : 0
        };
        _runState = state;
        _lastError = null;

        HashSet<int> requested = ccdIndices.Distinct().OrderBy(i => i).ToHashSet();
        foreach (int ccdIndex in requested)
        {
            if (topology.Ccds.All(c => c.Index != ccdIndex))
            {
                warnings.Add($"CCD{ccdIndex} 不存在，已跳过。");
            }
        }

        HashSet<int> assignedCpus = new();
        foreach (CcdInfo ccd in topology.Ccds.Where(c => requested.Contains(c.Index)).OrderBy(c => c.Index))
        {
            List<int> cpus = ccd.LogicalProcessors.Distinct().OrderBy(i => i).ToList();
            if (cpus.Count == 0)
            {
                warnings.Add($"CCD{ccd.Index} 没有可用的逻辑处理器，无法启动 SSE2 负载。");
                continue;
            }

            foreach (int cpu in cpus)
            {
                if (!assignedCpus.Add(cpu))
                {
                    continue;
                }

                int generation = Volatile.Read(ref _generation);
                Thread thread = new(() => LoadLoop(cpu, generation, state))
                {
                    IsBackground = true,
                    Name = $"ZenVF-SSE2-CCD{ccd.Index}-CPU{cpu}",
                    Priority = ThreadPriority.Normal
                };
                _threads.Add(thread);
                thread.Start();
            }
        }

        if (_threads.Count == 0)
        {
            state.Running = false;
            _runState = null;
            warnings.Add("没有启动任何 SSE2 负载线程。");
        }

        return warnings;
    }

    /// <summary>
    /// Starts one SSE2 thread per logical processor of the requested physical
    /// core (both SMT siblings on a normal desktop Ryzen). Loading the whole
    /// physical core is required for LHM's per-core effective clock, which is
    /// the average of the core's SMT threads; loading only one sibling makes
    /// that sensor report roughly half the actual core clock.
    /// </summary>
    public IReadOnlyList<string> StartSingleCore(PhysicalCoreRef core)
    {
        Stop();
        List<string> warnings = new();
        RunState state = new();
        _runState = state;
        _lastError = null;

        List<int> cpus = (core.LogicalProcessors ?? Array.Empty<int>())
            .Where(cpu => cpu >= 0)
            .Distinct()
            .OrderBy(cpu => cpu)
            .ToList();
        if (cpus.Count == 0 && core.LogicalProcessor >= 0)
        {
            cpus.Add(core.LogicalProcessor);
        }

        if (cpus.Count == 0)
        {
            state.Running = false;
            _runState = null;
            warnings.Add($"Core #{core.DisplayCoreId} 没有可用的逻辑处理器，无法启动单核负载。");
            return warnings;
        }

        foreach (int cpu in cpus)
        {
            if (cpu >= 64)
            {
                warnings.Add($"Core #{core.DisplayCoreId} 的逻辑处理器编号 {cpu} 超出单处理器组绑定范围，负载可能无法固定到该核心。");
            }

            int targetCpu = cpu;
            int generation = Volatile.Read(ref _generation);
            Thread thread = new(() => LoadLoop(targetCpu, generation, state))
            {
                IsBackground = true,
                Name = $"ZenVF-SSE2-Single-CCD{core.CcdIndex}-Core{core.DisplayCoreId}-CPU{targetCpu}",
                Priority = ThreadPriority.Normal
            };
            _threads.Add(thread);
            thread.Start();
        }

        return warnings;
    }

    public void Stop()
    {
        RunState? state = _runState;
        _runState = null;
        if (state is not null)
        {
            state.Running = false;
        }

        const int totalStopTimeoutMs = 2000;
        Stopwatch stopWatch = Stopwatch.StartNew();
        foreach (Thread thread in _threads)
        {
            try
            {
                int remaining = Math.Max(0, totalStopTimeoutMs - (int)stopWatch.ElapsedMilliseconds);
                thread.Join(remaining);
            }
            catch
            {
                // Ignore join failures during shutdown.
            }
        }

        _threads.Clear();
        _observedCpus.Clear();
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _activeThreads, 0);
    }

    public void Dispose() => Stop();

    private void LoadLoop(int cpu, int generation, RunState state)
    {
        bool counted = false;
        try
        {
            Thread.BeginThreadAffinity();
            bool affinitySet = false;
            if (cpu is >= 0 and < 64)
            {
                UIntPtr mask = (UIntPtr)(1UL << cpu);
                UIntPtr previous = NativeMethods.SetThreadAffinityMask(NativeMethods.GetCurrentThread(), mask);
                affinitySet = previous != UIntPtr.Zero;
                if (!affinitySet)
                {
                    NativeMethods.GroupAffinity group = new()
                    {
                        Mask = mask,
                        Group = 0
                    };
                    affinitySet = NativeMethods.SetThreadGroupAffinity(
                        NativeMethods.GetCurrentThread(),
                        ref group,
                        out _);
                }
            }

            if (!affinitySet)
            {
                _lastError = $"无法把负载线程绑定到 CPU{cpu}。";
            }

            // Let a pending affinity migration take effect before recording
            // the logical processor for diagnostics.
            Thread.Sleep(1);
            _observedCpus.Add(NativeMethods.GetCurrentProcessorNumber());

            if (generation == Volatile.Read(ref _generation))
            {
                Interlocked.Increment(ref _activeThreads);
                counted = true;
            }

            RunDynamicLoop(state);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            Debug.WriteLine($"SSE2 load thread {cpu} failed: {ex}");
        }
        finally
        {
            // Only undo our own increment, and only within our generation;
            // a thread that failed before counting itself must not subtract.
            if (counted && generation == Volatile.Read(ref _generation))
            {
                Interlocked.Decrement(ref _activeThreads);
            }

            Thread.EndThreadAffinity();
        }
    }

    private static void RunDynamicLoop(RunState state)
    {
        Vector128<float> factor128 = Vector128.Create(0.99999988f);
        Vector128<float> bias128 = Vector128.Create(0.00000012f);
        Vector128<float> s0 = Vector128.Create(1.01f, 1.02f, 1.03f, 1.04f);
        Vector128<float> s1 = Vector128.Create(1.05f, 1.06f, 1.07f, 1.08f);
        Vector128<float> s2 = Vector128.Create(1.09f, 1.10f, 1.11f, 1.12f);
        Vector128<float> s3 = Vector128.Create(1.13f, 1.14f, 1.15f, 1.16f);
        Vector128<float> s4 = Vector128.Create(1.17f, 1.18f, 1.19f, 1.20f);
        Vector128<float> s5 = Vector128.Create(1.21f, 1.22f, 1.23f, 1.24f);
        Vector128<float> s6 = Vector128.Create(1.25f, 1.26f, 1.27f, 1.28f);
        Vector128<float> s7 = Vector128.Create(1.29f, 1.30f, 1.31f, 1.32f);
        Vector128<float> s8 = Vector128.Create(1.33f, 1.34f, 1.35f, 1.36f);
        Vector128<float> s9 = Vector128.Create(1.37f, 1.38f, 1.39f, 1.40f);
        Vector128<float> s10 = Vector128.Create(1.41f, 1.42f, 1.43f, 1.44f);
        Vector128<float> s11 = Vector128.Create(1.45f, 1.46f, 1.47f, 1.48f);

        Vector512<double> alpha512 = Vector512.Create(
            1.6180339887498949,
            1.4142135623730951,
            1.7320508075688772,
            1.2720196495140690,
            1.5436890126920760,
            1.3247179572447460,
            1.6817928305074290,
            1.4832396974191326);
        Vector512<double> negAlpha512 = Vector512.Negate(alpha512);
        Vector512<double> damp512 = Vector512.Create(0.25);

        Vector512<double> x0 = Vector512.Create(0.51, -0.73, 0.91, -1.13, 1.31, -1.49, 0.67, -0.89);
        Vector512<double> x1 = Vector512.Create(-0.61, 0.83, -1.01, 1.19, -1.37, 1.43, -0.59, 0.97);
        Vector512<double> x2 = Vector512.Create(0.71, -0.93, 1.07, -1.23, 1.41, -0.63, 0.79, -1.11);
        Vector512<double> x3 = Vector512.Create(-0.81, 1.03, -1.17, 1.33, -0.57, 0.75, -0.99, 1.29);
        Vector512<double> x4 = Vector512.Create(0.87, -1.09, 1.25, -0.53, 0.69, -0.95, 1.15, -1.45);
        Vector512<double> x5 = Vector512.Create(-0.97, 1.21, -1.39, 0.55, -0.77, 1.05, -1.27, 1.47);
        Vector512<double> x6 = Vector512.Create(1.13, -1.35, 0.63, -0.85, 1.09, -1.31, 0.49, -0.71);
        Vector512<double> x7 = Vector512.Create(-1.29, 0.57, -0.83, 1.01, -1.25, 1.45, -0.65, 0.93);

        Vector512<double> y0 = Vector512.Create(-0.62, 0.84, -1.02, 1.24, -1.42, 0.58, -0.76, 0.98);
        Vector512<double> y1 = Vector512.Create(0.68, -0.92, 1.12, -1.34, 0.52, -0.74, 0.94, -1.18);
        Vector512<double> y2 = Vector512.Create(-0.78, 1.04, -1.22, 1.44, -0.64, 0.86, -1.08, 1.28);
        Vector512<double> y3 = Vector512.Create(0.88, -1.14, 1.32, -0.54, 0.72, -0.96, 1.16, -1.38);
        Vector512<double> y4 = Vector512.Create(-0.96, 1.18, -1.36, 0.62, -0.82, 1.06, -1.26, 1.46);
        Vector512<double> y5 = Vector512.Create(1.06, -1.28, 0.56, -0.78, 0.98, -1.22, 1.42, -0.66);
        Vector512<double> y6 = Vector512.Create(-1.16, 1.38, -0.68, 0.88, -1.12, 1.34, -0.52, 0.74);
        Vector512<double> y7 = Vector512.Create(1.26, -0.58, 0.82, -1.04, 1.24, -1.44, 0.64, -0.86);

        Vector256<double> alpha256 = Vector256.Create(
            1.6180339887498949,
            1.4142135623730951,
            1.7320508075688772,
            1.2720196495140690);
        Vector256<double> negAlpha256 = Vector256.Negate(alpha256);
        Vector256<double> damp256 = Vector256.Create(0.25);

        Vector256<double> ax0 = Vector256.Create(0.51, -0.73, 0.91, -1.13);
        Vector256<double> ax1 = Vector256.Create(-0.61, 0.83, -1.01, 1.19);
        Vector256<double> ax2 = Vector256.Create(0.71, -0.93, 1.07, -1.23);
        Vector256<double> ax3 = Vector256.Create(-0.81, 1.03, -1.17, 1.33);
        Vector256<double> ax4 = Vector256.Create(0.87, -1.09, 1.25, -0.53);
        Vector256<double> ax5 = Vector256.Create(-0.97, 1.21, -1.39, 0.55);

        Vector256<double> ay0 = Vector256.Create(-0.62, 0.84, -1.02, 1.24);
        Vector256<double> ay1 = Vector256.Create(0.68, -0.92, 1.12, -1.34);
        Vector256<double> ay2 = Vector256.Create(-0.78, 1.04, -1.22, 1.44);
        Vector256<double> ay3 = Vector256.Create(0.88, -1.14, 1.32, -0.54);
        Vector256<double> ay4 = Vector256.Create(-0.96, 1.18, -1.36, 0.62);
        Vector256<double> ay5 = Vector256.Create(1.06, -1.28, 0.56, -0.78);

        double[] l1Scratch = new double[2048];
        for (int i = 0; i < l1Scratch.Length; i++)
        {
            double sign = (i & 1) == 0 ? 1.0 : -1.0;
            l1Scratch[i] = sign * (0.75 + ((i & 31) * 0.025));
        }

        ref double l1Base = ref MemoryMarshal.GetArrayDataReference(l1Scratch);
        int scratchCursor = 0;

        float[] l2GameBuf = new float[65536];
        for (int i = 0; i < l2GameBuf.Length; i++)
        {
            float sign = (i & 1) == 0 ? 1.0f : -1.0f;
            l2GameBuf[i] = sign * (0.5f + ((i & 31) * 0.02f));
        }

        ref float l2Base = ref MemoryMarshal.GetArrayDataReference(l2GameBuf);
        int l2Cursor = 0;
        Vector256<float> gAlpha = Vector256.Create(0.11f, -0.13f, 0.09f, -0.07f, 0.12f, -0.10f, 0.08f, -0.06f);
        Vector256<float> gNegAlpha = Vector256.Create(-0.11f, 0.13f, -0.09f, 0.07f, -0.12f, 0.10f, -0.08f, 0.06f);
        Vector256<float> gDamp = Vector256.Create(0.25f);
        Vector256<float> g0 = Vector256.Create(0.51f, -0.62f, 0.73f, -0.84f, 0.45f, -0.56f, 0.67f, -0.78f);
        Vector256<float> g1 = Vector256.Create(-0.41f, 0.52f, -0.63f, 0.74f, -0.35f, 0.46f, -0.57f, 0.68f);
        Vector256<float> g2 = Vector256.Create(0.61f, -0.71f, 0.81f, -0.91f, 0.55f, -0.65f, 0.75f, -0.85f);
        Vector256<float> g3 = Vector256.Create(-0.51f, 0.61f, -0.71f, 0.81f, -0.45f, 0.55f, -0.65f, 0.75f);
        Vector256<int> gi0 = Vector256.Create(0x13572468, 0x24681357, 0x369CF147, 0x48C0159D, 0x5AD126AE, 0x6BE237BF, 0x7CF348C0, 0x10203040);
        Vector256<int> gi1 = Vector256.Create(0x01020304, 0x05060708, 0x090A0B0C, 0x0D0E0F10, 0x11121314, 0x15161718, 0x191A1B1C, 0x1D1E1F20);
        Vector256<int> gi2 = Vector256.Create(3, 5, 7, 11, 13, 17, 19, 23);
        Vector256<int> gi3 = Vector256.Create(0x5A5A5A5A, 0x3C3C3C3C, 0x69696969, 0x1E1E1E1E, 0x2D2D2D2D, 0x4B4B4B4B, 0x78787878, 0x0F0F0F0F);

        double scalarA = 1.01;
        double scalarB = 1.02;
        double scalarC = 1.03;
        double scalarD = 1.04;

        bool canAvx512 = Avx512F.IsSupported;
        bool canAvx2 = Avx2.IsSupported;
        bool canAvx2Fma = canAvx2 && Fma.IsSupported;
        bool canSse2 = Sse2.IsSupported;
        int dutyAccumulator = 0;

        while (state.Running)
        {
            int activeProfile = state.Profile;

            if (activeProfile == (int)LoadProfile.Avx2Game && canAvx2)
            {
                dutyAccumulator = 0;
                for (int i = 0; i < 128; i++)
                {
                    if (canAvx2Fma)
                    {
                        g0 = Fma.MultiplyAdd(g1, gAlpha, g0);
                        g2 = Fma.MultiplyAdd(g3, gAlpha, g2);
                        g1 = Fma.MultiplyAdd(g0, gNegAlpha, g1);
                        g3 = Fma.MultiplyAdd(g2, gNegAlpha, g3);
                    }
                    else
                    {
                        g0 = Avx.Add(Avx.Multiply(g1, gAlpha), g0);
                        g2 = Avx.Add(Avx.Multiply(g3, gAlpha), g2);
                        g1 = Avx.Add(Avx.Multiply(g0, gNegAlpha), g1);
                        g3 = Avx.Add(Avx.Multiply(g2, gNegAlpha), g3);
                    }

                    gi0 = Avx2.Add(Avx2.Xor(gi0, gi1), gi2);
                    gi1 = Avx2.Xor(Avx2.ShiftLeftLogical(gi1, 1), Avx2.MultiplyLow(gi0, gi2));
                    gi3 = Avx2.Add(gi3, gi1);

                    Vector256<float> lm0 = Vector256.LoadUnsafe(ref l2Base, (nuint)l2Cursor);
                    Vector256<float> lm1 = Vector256.LoadUnsafe(ref l2Base, (nuint)((l2Cursor + 8) & 65528));
                    Vector256<float> mix = Avx.Add(Avx.Multiply(Avx.Add(lm0, lm1), gDamp), g0);
                    Vector256.StoreUnsafe(mix, ref l2Base, (nuint)(l2Cursor ^ 32768));
                    l2Cursor = (l2Cursor + 64) & 65528;
                }

                float probe = g0.ToScalar();
                if (!float.IsFinite(probe) || MathF.Abs(probe) > 100f)
                {
                    g0 = Vector256.Create(0.51f, -0.62f, 0.73f, -0.84f, 0.45f, -0.56f, 0.67f, -0.78f);
                    g1 = Vector256.Create(-0.41f, 0.52f, -0.63f, 0.74f, -0.35f, 0.46f, -0.57f, 0.68f);
                    g2 = Vector256.Create(0.61f, -0.71f, 0.81f, -0.91f, 0.55f, -0.65f, 0.75f, -0.85f);
                    g3 = Vector256.Create(-0.51f, 0.61f, -0.71f, 0.81f, -0.45f, 0.55f, -0.65f, 0.75f);
                }

                continue;
            }

            bool preferAvx512 = canAvx512;
            int dutyPermille;
            if (activeProfile == (int)LoadProfile.Avx512Heavy && (canAvx512 || canAvx2Fma))
            {
                dutyPermille = 1000;
            }
            else if (activeProfile == (int)LoadProfile.Avx2Heavy && canAvx2Fma)
            {
                dutyPermille = 1000;
                preferAvx512 = false;
            }
            else if (activeProfile == (int)LoadProfile.HeavyHeat && (canAvx512 || canAvx2Fma))
            {
                dutyPermille = Math.Clamp(state.HeatDutyPermille, 0, 1000);
            }
            else
            {
                dutyPermille = 0;
            }

            bool runHeavy;
            int heavyIters;
            int sseIters;
            if (dutyPermille <= 0 || !(canAvx512 || canAvx2Fma))
            {
                runHeavy = false;
                heavyIters = 0;
                sseIters = 512;
                dutyAccumulator = 0;
            }
            else if (dutyPermille >= 1000)
            {
                runHeavy = true;
                heavyIters = 128;
                sseIters = 0;
                dutyAccumulator = 0;
            }
            else
            {
                // Sigma-delta / Bresenham mixing keeps 100% active utilization via SSE2 between heavy slices.
                dutyAccumulator += dutyPermille;
                if (dutyAccumulator >= 1000)
                {
                    dutyAccumulator -= 1000;
                    runHeavy = true;
                    heavyIters = 32;
                    sseIters = 0;
                }
                else
                {
                    runHeavy = false;
                    heavyIters = 0;
                    sseIters = 128;
                }
            }

            if (runHeavy)
            {
                if (preferAvx512)
                {
                    for (int i = 0; i < heavyIters; i++)
                    {
                        x0 = Avx512F.FusedMultiplyAdd(y0, alpha512, x0);
                        x1 = Avx512F.FusedMultiplyAdd(y1, alpha512, x1);
                        x2 = Avx512F.FusedMultiplyAdd(y2, alpha512, x2);
                        x3 = Avx512F.FusedMultiplyAdd(y3, alpha512, x3);
                        x4 = Avx512F.FusedMultiplyAdd(y4, alpha512, x4);
                        x5 = Avx512F.FusedMultiplyAdd(y5, alpha512, x5);
                        x6 = Avx512F.FusedMultiplyAdd(y6, alpha512, x6);
                        x7 = Avx512F.FusedMultiplyAdd(y7, alpha512, x7);

                        y0 = Avx512F.FusedMultiplyAdd(x0, negAlpha512, y0);
                        y1 = Avx512F.FusedMultiplyAdd(x1, negAlpha512, y1);
                        y2 = Avx512F.FusedMultiplyAdd(x2, negAlpha512, y2);
                        y3 = Avx512F.FusedMultiplyAdd(x3, negAlpha512, y3);
                        y4 = Avx512F.FusedMultiplyAdd(x4, negAlpha512, y4);
                        y5 = Avx512F.FusedMultiplyAdd(x5, negAlpha512, y5);
                        y6 = Avx512F.FusedMultiplyAdd(x6, negAlpha512, y6);
                        y7 = Avx512F.FusedMultiplyAdd(x7, negAlpha512, y7);

                        Vector512<double> m0 = Vector512.LoadUnsafe(ref l1Base, (nuint)scratchCursor);
                        Vector512<double> m1 = Vector512.LoadUnsafe(ref l1Base, (nuint)(scratchCursor + 8));
                        Vector512<double> mix = Avx512F.FusedMultiplyAdd(m0, alpha512, m1);
                        mix = Avx512F.FusedMultiplyAdd(mix, damp512, x0);
                        Vector512.StoreUnsafe(mix, ref l1Base, (nuint)(scratchCursor ^ 1024));
                        scratchCursor = (scratchCursor + 16) & 2032;
                    }

                    double probe = x0.ToScalar();
                    if (!double.IsFinite(probe) || Math.Abs(probe) > 100.0)
                    {
                        x0 = Vector512.Create(0.51, -0.73, 0.91, -1.13, 1.31, -1.49, 0.67, -0.89);
                        x1 = Vector512.Create(-0.61, 0.83, -1.01, 1.19, -1.37, 1.43, -0.59, 0.97);
                        x2 = Vector512.Create(0.71, -0.93, 1.07, -1.23, 1.41, -0.63, 0.79, -1.11);
                        x3 = Vector512.Create(-0.81, 1.03, -1.17, 1.33, -0.57, 0.75, -0.99, 1.29);
                        x4 = Vector512.Create(0.87, -1.09, 1.25, -0.53, 0.69, -0.95, 1.15, -1.45);
                        x5 = Vector512.Create(-0.97, 1.21, -1.39, 0.55, -0.77, 1.05, -1.27, 1.47);
                        x6 = Vector512.Create(1.13, -1.35, 0.63, -0.85, 1.09, -1.31, 0.49, -0.71);
                        x7 = Vector512.Create(-1.29, 0.57, -0.83, 1.01, -1.25, 1.45, -0.65, 0.93);
                        y0 = Vector512.Create(-0.62, 0.84, -1.02, 1.24, -1.42, 0.58, -0.76, 0.98);
                        y1 = Vector512.Create(0.68, -0.92, 1.12, -1.34, 0.52, -0.74, 0.94, -1.18);
                        y2 = Vector512.Create(-0.78, 1.04, -1.22, 1.44, -0.64, 0.86, -1.08, 1.28);
                        y3 = Vector512.Create(0.88, -1.14, 1.32, -0.54, 0.72, -0.96, 1.16, -1.38);
                        y4 = Vector512.Create(-0.96, 1.18, -1.36, 0.62, -0.82, 1.06, -1.26, 1.46);
                        y5 = Vector512.Create(1.06, -1.28, 0.56, -0.78, 0.98, -1.22, 1.42, -0.66);
                        y6 = Vector512.Create(-1.16, 1.38, -0.68, 0.88, -1.12, 1.34, -0.52, 0.74);
                        y7 = Vector512.Create(1.26, -0.58, 0.82, -1.04, 1.24, -1.44, 0.64, -0.86);
                    }
                }
                else
                {
                    for (int i = 0; i < heavyIters; i++)
                    {
                        ax0 = Fma.MultiplyAdd(ay0, alpha256, ax0);
                        ax1 = Fma.MultiplyAdd(ay1, alpha256, ax1);
                        ax2 = Fma.MultiplyAdd(ay2, alpha256, ax2);
                        ax3 = Fma.MultiplyAdd(ay3, alpha256, ax3);
                        ax4 = Fma.MultiplyAdd(ay4, alpha256, ax4);
                        ax5 = Fma.MultiplyAdd(ay5, alpha256, ax5);

                        ay0 = Fma.MultiplyAdd(ax0, negAlpha256, ay0);
                        ay1 = Fma.MultiplyAdd(ax1, negAlpha256, ay1);
                        ay2 = Fma.MultiplyAdd(ax2, negAlpha256, ay2);
                        ay3 = Fma.MultiplyAdd(ax3, negAlpha256, ay3);
                        ay4 = Fma.MultiplyAdd(ax4, negAlpha256, ay4);
                        ay5 = Fma.MultiplyAdd(ax5, negAlpha256, ay5);

                        Vector256<double> m0 = Vector256.LoadUnsafe(ref l1Base, (nuint)scratchCursor);
                        Vector256<double> m1 = Vector256.LoadUnsafe(ref l1Base, (nuint)(scratchCursor + 4));
                        Vector256<double> mix = Fma.MultiplyAdd(m0, alpha256, m1);
                        mix = Fma.MultiplyAdd(mix, damp256, ax0);
                        Vector256.StoreUnsafe(mix, ref l1Base, (nuint)(scratchCursor ^ 1024));
                        scratchCursor = (scratchCursor + 8) & 2040;
                    }

                    double probe = ax0.ToScalar();
                    if (!double.IsFinite(probe) || Math.Abs(probe) > 100.0)
                    {
                        ax0 = Vector256.Create(0.51, -0.73, 0.91, -1.13);
                        ax1 = Vector256.Create(-0.61, 0.83, -1.01, 1.19);
                        ax2 = Vector256.Create(0.71, -0.93, 1.07, -1.23);
                        ax3 = Vector256.Create(-0.81, 1.03, -1.17, 1.33);
                        ax4 = Vector256.Create(0.87, -1.09, 1.25, -0.53);
                        ax5 = Vector256.Create(-0.97, 1.21, -1.39, 0.55);
                        ay0 = Vector256.Create(-0.62, 0.84, -1.02, 1.24);
                        ay1 = Vector256.Create(0.68, -0.92, 1.12, -1.34);
                        ay2 = Vector256.Create(-0.78, 1.04, -1.22, 1.44);
                        ay3 = Vector256.Create(0.88, -1.14, 1.32, -0.54);
                        ay4 = Vector256.Create(-0.96, 1.18, -1.36, 0.62);
                        ay5 = Vector256.Create(1.06, -1.28, 0.56, -0.78);
                    }
                }

                continue;
            }

            if (canSse2)
            {
                for (int i = 0; i < sseIters; i++)
                {
                    s0 = Sse.Add(Sse.Multiply(s0, factor128), bias128);
                    s1 = Sse.Add(Sse.Multiply(s1, factor128), bias128);
                    s2 = Sse.Add(Sse.Multiply(s2, factor128), bias128);
                    s3 = Sse.Add(Sse.Multiply(s3, factor128), bias128);
                    s4 = Sse.Sqrt(Sse.Add(Sse.Multiply(s4, factor128), bias128));
                    s5 = Sse.Add(Sse.Multiply(s5, factor128), bias128);
                    s6 = Sse.Add(Sse.Multiply(s6, factor128), bias128);
                    s7 = Sse.Add(Sse.Multiply(s7, factor128), bias128);
                    s8 = Sse.Add(Sse.Multiply(s8, factor128), bias128);
                    s9 = Sse.Add(Sse.Multiply(s9, factor128), bias128);
                    s10 = Sse.Add(Sse.Multiply(s10, factor128), bias128);
                    s11 = Sse.Sqrt(Sse.Add(Sse.Multiply(s11, factor128), bias128));
                }

                s0 = Sse.Add(s0, Sse.Multiply(s1, bias128));
                s2 = Sse.Add(s2, Sse.Multiply(s3, bias128));
                s4 = Sse.Add(s4, Sse.Multiply(s5, bias128));
                s6 = Sse.Add(s6, Sse.Multiply(s7, bias128));
                s8 = Sse.Add(s8, Sse.Multiply(s9, bias128));
                s10 = Sse.Add(s10, Sse.Multiply(s11, bias128));
            }
            else
            {
                int scalarIters = Math.Max(256, sseIters * 8);
                for (int i = 0; i < scalarIters; i++)
                {
                    scalarA = (scalarA * 0.9999999) + 0.0000001;
                    scalarB = (scalarB * 0.9999998) + 0.0000002;
                    scalarC = Math.Sqrt((scalarC * 0.9999999) + 0.0000001);
                    scalarD = Math.Sqrt((scalarD * 0.9999998) + 0.0000002);
                }
            }
        }

        Vector128<float> sink128 = (s0 + s1) + (s2 + s3) + (s4 + s5) + (s6 + s7) + (s8 + s9) + (s10 + s11);
        GC.KeepAlive(sink128);
        GC.KeepAlive(ax0);
        GC.KeepAlive(x0);
        GC.KeepAlive(l1Scratch);
        GC.KeepAlive(g0);
        GC.KeepAlive(gi3);
        GC.KeepAlive(l2GameBuf);
        GC.KeepAlive(scalarA + scalarB + scalarC + scalarD);
    }
}
