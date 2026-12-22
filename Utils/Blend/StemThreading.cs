using System;
using System.Runtime.InteropServices;

namespace Pickles_Playlist_Editor.Utils.Blend
{
    /// <summary>How hard stem separation may push the machine: ORT threads and the memory one model run needs.</summary>
    internal static class StemThreading
    {
        /// <summary>Peak working set of one HTDemucs run (arena off) plus the model file: 2.43 + 0.17 GB at the gate.</summary>
        internal const long PerRunBytes = 2_600_000_000L;

        /// <summary>Fallback below this much available memory.</summary>
        internal const long MinAvailableBytes = PerRunBytes + PerRunBytes / 4;

        /// <summary>Never prompt on machines with less total memory than this.</summary>
        internal const long MinTotalBytes = MinAvailableBytes + 1_000_000_000L;

        /// <summary>Intra-op threads: half the physical cores, at most 6, so the game keeps the other half.</summary>
        public static int IntraOp(int physicalCores) => Math.Max(1, Math.Min(physicalCores / 2, 6));

        public static int PhysicalCores()
        {
            try
            {
                uint len = 0;
                GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
                if (len == 0) return Fallback();
                IntPtr buf = Marshal.AllocHGlobal((int)len);
                try
                {
                    if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len)) return Fallback();
                    int cores = 0;
                    for (int off = 0; off < len;)
                    {
                        int size = Marshal.ReadInt32(buf, off + 4); // Relationship, then Size
                        if (size <= 0) break;
                        cores++;
                        off += size;
                    }
                    return cores > 0 ? cores : Fallback();
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { return Fallback(); }

            static int Fallback() => Math.Max(1, Environment.ProcessorCount / 2);
        }

        /// <summary>(available, total) physical memory in bytes; (-1, -1) when unknown.</summary>
        public static (long Available, long Total) Memory()
        {
            var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref m) ? ((long)m.AvailPhys, (long)m.TotalPhys) : (-1, -1);
        }

        private const int RelationProcessorCore = 0;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    }
}
