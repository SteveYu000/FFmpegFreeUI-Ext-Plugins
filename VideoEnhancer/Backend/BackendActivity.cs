using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VideoEnhancer;

internal sealed class BackendBusyException(string message, BackendProcess? stoppableProcess = null) : IOException(message)
{
    internal BackendProcess? StoppableProcess { get; } = stoppableProcess;
}

internal sealed record BackendProcess(BackendProcessIdentity Identity, string Path)
{
    internal string Name => System.IO.Path.GetFileName(Path);
}

internal static class BackendActivity
{
    private const int QueryLimitedInformation = 0x1000;
    private const int Terminate = 0x0001;
    private const int Synchronize = 0x00100000;
    private const uint WaitTimeout = 258;
    private const int InvalidParameter = 87;
    private const int NoMoreFiles = 18;
    private const uint SnapshotProcesses = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        SafeProcessHandle handle, int flags, StringBuilder executable, ref int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        SafeProcessHandle handle, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
    }

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    internal static FileStream Open(string coreRoot, bool updating)
    {
        // 锁文件在运行目录之外，整包替换或进程退出不会留下持锁状态。
        var directory = BackendUpdateManager.StateRoot(coreRoot);
        Directory.CreateDirectory(directory);
        try
        {
            return new FileStream(Path.Combine(directory, "activity.lock"), FileMode.OpenOrCreate,
                updating ? FileAccess.ReadWrite : FileAccess.Read, updating ? FileShare.None : FileShare.Read);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new BackendBusyException(updating
                ? "此安装的后端任务或更新正在进行。请等待操作结束后重试。"
                : "此安装正在更新后端。请等待更新结束后重试。");
        }
    }

    internal static bool IsSharingViolation(IOException error) => (error.HResult & 0xffff) is 32 or 33;

    internal static void EnsureIdle(string coreRoot, CancellationToken token)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(BackendUpdateManager.PythonRoot(coreRoot)))
            + Path.DirectorySeparatorChar;
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var blocker = FindPython(root);
            if (blocker is null) return;
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2))
            {
                var stoppable = CanStop(coreRoot, blocker) ? blocker : null;
                throw new BackendBusyException(
                    $"后端正在使用（{blocker.Name}，PID {blocker.Identity.ProcessId}）。请关闭占用程序后重试。", stoppable);
            }
            token.WaitHandle.WaitOne(200);
        }
    }

    internal static void StopConfirmedPython(string coreRoot, BackendProcessIdentity identity)
    {
        if (identity.ProcessId <= 0 || identity.StartedAt <= 0)
            throw new ArgumentException("无效的后端进程身份，请重新检查占用。", nameof(identity));

        // 用同一 Windows 句柄核验身份和结束进程，避免误操作被复用的 PID。
        using var handle = OpenProcess(QueryLimitedInformation | Terminate | Synchronize, false, identity.ProcessId);
        if (handle.IsInvalid)
        {
            if (Marshal.GetLastWin32Error() == InvalidParameter) return;
            throw new BackendBusyException("无法打开选定进程。请手动关闭占用程序后重试。");
        }
        if (WaitForSingleObject(handle, 0) == 0) return;
        var process = ReadProcess(handle, identity.ProcessId);
        if (process is null)
            throw new BackendBusyException("无法核实选定进程的身份，请重新检查占用。");
        if (process.Identity != identity) return;
        if (!CanStop(coreRoot, process))
            throw new BackendBusyException("选定进程仍在被调用，或无法确认其归属。请关闭相关程序后重试。");

        DownloadCancellation.Check();
        if (!TerminateProcess(handle, 1) && WaitForSingleObject(handle, 0) != 0)
            throw new BackendBusyException("无法结束选定进程。请手动关闭占用程序后重试。");
        if (WaitForSingleObject(handle, 5000) != 0)
            throw new BackendBusyException("选定进程尚未退出，请稍后重试。");
        Console.WriteLine($"BACKEND_PROCESS_STOPPED|{identity.ProcessId}");
    }

    private static BackendProcess? FindPython(string root)
    {
        BackendProcess? blocker = null;
        foreach (var name in new[] { "python", "pythonw" })
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (blocker is not null) continue;
                using var handle = OpenProcess(QueryLimitedInformation | Synchronize, false, process.Id);
                var candidate = ReadProcess(handle, process.Id);
                if (candidate is not null && candidate.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    blocker = candidate;
            }
        }
        return blocker;
    }

    private static BackendProcess? ReadProcess(SafeProcessHandle handle, int pid)
    {
        if (handle.IsInvalid || WaitForSingleObject(handle, 0) != WaitTimeout ||
            !GetProcessTimes(handle, out var started, out _, out _, out _))
            return null;
        var buffer = new StringBuilder(32768);
        var size = buffer.Capacity;
        return QueryFullProcessImageName(handle, 0, buffer, ref size)
            ? new BackendProcess(new BackendProcessIdentity(pid, started), Path.GetFullPath(buffer.ToString()))
            : null;
    }

    private static bool CanStop(string coreRoot, BackendProcess process)
    {
        // 活动任务先由使用锁保护。未持锁的进程只允许结束同一安装中失去父进程、也无子进程的便携 Python。
        var interpreter = Path.Combine(BackendUpdateManager.PythonRoot(coreRoot), "python");
        if (!process.Path.Equals(Path.Combine(interpreter, "python.exe"), StringComparison.OrdinalIgnoreCase) &&
            !process.Path.Equals(Path.Combine(interpreter, "pythonw.exe"), StringComparison.OrdinalIgnoreCase))
            return false;

        using var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32First(snapshot, ref entry)) return false;
        uint? parentId = null;
        do
        {
            if (entry.ParentId == process.Identity.ProcessId) return false;
            if (entry.ProcessId == process.Identity.ProcessId) parentId = entry.ParentId;
        } while (Process32Next(snapshot, ref entry));
        if (Marshal.GetLastWin32Error() != NoMoreFiles || parentId is null or 0) return false;

        using var parent = OpenProcess(QueryLimitedInformation | Synchronize, false, (int)parentId.Value);
        if (parent.IsInvalid) return Marshal.GetLastWin32Error() == InvalidParameter;
        var state = WaitForSingleObject(parent, 0);
        return state == 0 || (state == WaitTimeout
            && GetProcessTimes(parent, out var started, out _, out _, out _)
            && started > process.Identity.StartedAt);
    }
}
