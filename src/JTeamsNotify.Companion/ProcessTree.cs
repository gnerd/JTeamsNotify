using System.IO;
using System.Runtime.InteropServices;

namespace JTeamsNotify.Companion;

internal static class ProcessTree
{
    private const uint SnapshotProcesses = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public static bool HasAncestor(int processId, params string[] ancestorNames)
    {
        var processes = Snapshot();
        var currentId = (uint)processId;

        for (var depth = 0; depth < 32 && processes.TryGetValue(currentId, out var process); depth++)
        {
            if (ancestorNames.Contains(
                Path.GetFileNameWithoutExtension(process.Name),
                StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            if (process.ParentId == 0 || process.ParentId == currentId)
            {
                break;
            }

            currentId = process.ParentId;
        }

        return false;
    }

    private static Dictionary<uint, ProcessEntry> Snapshot()
    {
        var result = new Dictionary<uint, ProcessEntry>();
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == InvalidHandleValue)
        {
            return result;
        }

        try
        {
            var entry = new NativeProcessEntry
            {
                Size = (uint)Marshal.SizeOf<NativeProcessEntry>(),
            };

            if (!Process32First(snapshot, ref entry))
            {
                return result;
            }

            do
            {
                result[entry.ProcessId] = new ProcessEntry(entry.ParentProcessId, entry.ExecutableFile);
                entry.Size = (uint)Marshal.SizeOf<NativeProcessEntry>();
            }
            while (Process32Next(snapshot, ref entry));

            return result;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    private sealed record ProcessEntry(uint ParentId, string Name);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint ThreadCount;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExecutableFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref NativeProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref NativeProcessEntry entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}