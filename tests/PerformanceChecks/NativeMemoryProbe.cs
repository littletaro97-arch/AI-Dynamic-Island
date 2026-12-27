using System.Diagnostics;
using System.Runtime.InteropServices;

// Region/residency classification only, not an allocation-owner attribution or a dump.
internal static class NativeMemoryProbe
{
    internal static object Capture(Process process)
    {
        var groups = new Dictionary<string, (long Commit, long Resident, int Regions)>();
        var pages = new PageInfo[8192];
        ulong address = 0;
        while (VirtualQueryEx(process.Handle, (IntPtr)(long)address, out var region,
            (UIntPtr)Marshal.SizeOf<RegionInfo>()) != UIntPtr.Zero)
        {
            var size = region.Size.ToUInt64();
            if (size == 0 || address + size <= address) break;
            address = (ulong)region.Base.ToInt64() + size;
            if (region.State != 0x1000) continue; // MEM_COMMIT
            var kind = region.Type switch { 0x20000 => "private", 0x1000000 => "image", 0x40000 => "mapped", _ => "other" };
            var existing = groups.GetValueOrDefault(kind);
            long resident = 0;
            for (ulong offset = 0; offset < size;)
            {
                var count = (int)Math.Min((ulong)pages.Length, (size - offset + (ulong)Environment.SystemPageSize - 1) / (ulong)Environment.SystemPageSize);
                for (var i = 0; i < count; i++) pages[i] = new PageInfo { Address = new IntPtr(region.Base.ToInt64() + (long)offset + (long)i * Environment.SystemPageSize) };
                if (!QueryWorkingSetEx(process.Handle, pages, checked((uint)(count * Marshal.SizeOf<PageInfo>()))))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                for (var i = 0; i < count; i++) if ((pages[i].Attributes.ToUInt64() & 1) != 0) resident += Environment.SystemPageSize;
                offset += (ulong)count * (ulong)Environment.SystemPageSize;
            }
            groups[kind] = (existing.Commit + (long)size, existing.Resident + resident, existing.Regions + 1);
        }
        return groups.ToDictionary(item => item.Key, item => new
        { virtualCommittedMiB = item.Value.Commit / 1048576d, residentMiB = item.Value.Resident / 1048576d, regions = item.Value.Regions });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RegionInfo
    {
        public IntPtr Base, AllocationBase;
        public uint AllocationProtection;
        public ushort Partition;
        public UIntPtr Size;
        public uint State, Protection, Type;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PageInfo { public IntPtr Address; public UIntPtr Attributes; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr VirtualQueryEx(IntPtr process, IntPtr address, out RegionInfo information, UIntPtr size);
    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryWorkingSetEx(IntPtr process, [In, Out] PageInfo[] pages, uint length);
}
