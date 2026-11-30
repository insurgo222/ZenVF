using System.Runtime.InteropServices;

namespace ZenVF.Models;

internal static class NativeMethods
{
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint returnedLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr affinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetThreadGroupAffinity(IntPtr thread, ref GroupAffinity groupAffinity, out GroupAffinity previousGroupAffinity);

    [DllImport("kernel32.dll")]
    public static extern int GetCurrentProcessorNumber();

    [StructLayout(LayoutKind.Sequential)]
    public struct GroupAffinity
    {
        public UIntPtr Mask;
        public ushort Group;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CacheDescriptor
    {
        public byte Level;
        public byte Associativity;
        public ushort LineSize;
        public uint Size;
        public int Type;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct SystemLogicalProcessorInformationUnion
    {
        [FieldOffset(0)] public byte ProcessorCoreFlags;
        [FieldOffset(0)] public uint NumaNodeNumber;
        [FieldOffset(0)] public CacheDescriptor Cache;
        [FieldOffset(0)] public ulong Reserved1;
        [FieldOffset(8)] public ulong Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemLogicalProcessorInformation
    {
        public UIntPtr ProcessorMask;
        public int Relationship;
        public SystemLogicalProcessorInformationUnion Union;
    }

    public static SystemLogicalProcessorInformation[] ReadLogicalProcessorInformation()
    {
        uint length = 0;
        GetLogicalProcessorInformation(IntPtr.Zero, ref length);
        if (length == 0)
        {
            return Array.Empty<SystemLogicalProcessorInformation>();
        }

        int recordSize = Marshal.SizeOf<SystemLogicalProcessorInformation>();
        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformation(buffer, ref length))
            {
                return Array.Empty<SystemLogicalProcessorInformation>();
            }

            int count = (int)(length / (uint)recordSize);
            if (count <= 0)
            {
                return Array.Empty<SystemLogicalProcessorInformation>();
            }

            SystemLogicalProcessorInformation[] records = new SystemLogicalProcessorInformation[count];
            for (int i = 0; i < count; i++)
            {
                records[i] = Marshal.PtrToStructure<SystemLogicalProcessorInformation>(
                    IntPtr.Add(buffer, i * recordSize));
            }

            return records;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
