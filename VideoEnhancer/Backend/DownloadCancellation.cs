using System.Text;

namespace VideoEnhancer;

/// <summary>使用当前 DLL 调用的取消令牌；安装事务开始后由更新器保证原子恢复。</summary>
internal static class DownloadCancellation
{
    internal static CancellationToken Token => BackendInvocation.Current?.Cancellation.Token ?? CancellationToken.None;
    internal static void Check() => Token.ThrowIfCancellationRequested();

    internal static void Log(string operation, Exception error)
    {
        try
        {
            var folder = Path.Combine(PortablePaths.CoreRoot, "logs");
            Directory.CreateDirectory(folder);
            // 前后端共用同一文件，独占写入期间检查长度并按整条记录截断（上限 2 MiB）。
            const int limit = 2 * 1024 * 1024;
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {operation}{Environment.NewLine}{error}{Environment.NewLine}";
            if (Encoding.UTF8.GetByteCount(entry) > limit)
                entry = entry[..(limit / 3 - 32)] + "…[日志已截断]" + Environment.NewLine;
            var bytes = Encoding.UTF8.GetBytes(entry);
            using var stream = new FileStream(Path.Combine(folder, "downloads.log"),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            if (stream.Length + bytes.Length > limit) stream.SetLength(0);
            stream.Seek(0, SeekOrigin.End);
            stream.Write(bytes);
        }
        catch (Exception logError) { System.Diagnostics.Trace.WriteLine(logError); }
    }
}
