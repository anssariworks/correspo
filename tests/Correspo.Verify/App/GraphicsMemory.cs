using System.Runtime.InteropServices;

namespace Correspo.Verify;

/// <summary>
/// What Windows' own drawing takes on the graphics chip for one program. On a PC whose chip has no memory of its own it is ordinary memory, and Windows counts it as the program's.
/// Without telling the two apart, a limit for a program is mostly a limit for the graphics driver.
/// </summary>
static class GraphicsMemory
{
    const uint AsDouble = 0x200, More = 0x800007D2;
    [StructLayout(LayoutKind.Sequential)] struct Value { public uint Status; public double Number; }
    [StructLayout(LayoutKind.Sequential)] struct Item { public IntPtr Name; public Value Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

    /// <summary>In megabytes. Null when Windows doesn't say, as on a PC without a graphics driver.</summary>
    public static double? Of(int process)
    {
        if (PdhOpenQueryW(null, 0, out var query) != 0) return null;
        try
        {
            if (PdhAddEnglishCounterW(query, $@"\GPU Process Memory(pid_{process}_*)\Total Committed", 0, out var counter) != 0 || PdhCollectQueryData(query) != 0) return null;
            uint size = 0; if (PdhGetFormattedCounterArrayW(counter, AsDouble, ref size, out _, 0) != More) return null;
            var room = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, AsDouble, ref size, out uint count, room) != 0 || count == 0) return null;
                double sum = 0; for (int i = 0; i < count; i++) sum += Marshal.PtrToStructure<Item>(room + i * Marshal.SizeOf<Item>()).Value.Number;
                return sum / 1048576;
            }
            finally { Marshal.FreeHGlobal(room); }
        }
        finally { PdhCloseQuery(query); }
    }
}
