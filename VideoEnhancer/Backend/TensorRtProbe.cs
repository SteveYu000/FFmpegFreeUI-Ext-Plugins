using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VideoEnhancer;

/// <summary>在同一 Python 进程读取 TensorRT 运行环境并验证缓存 Engine。</summary>
internal sealed class TensorRtProbe : IDisposable
{
    private readonly Process _process;
    private readonly Task<string> _stderr;
    private bool _disposed;

    internal TensorRtProbe(string python, string validator, int width, int height)
    {
        const string script = """
            import runpy, sys
            from pathlib import Path
            import torch, tensorrt, torch_tensorrt

            assert torch.cuda.is_available(), 'CUDA is unavailable'
            print('TRT_ENV|' + '|'.join([torch.cuda.get_device_name(0).replace('|', '/'),
                                         str(tensorrt.__version__), str(torch_tensorrt.__version__)]), flush=True)
            request = sys.stdin.readline().rstrip('\r\n')
            if request:
                validator = Path(sys.argv[1])
                sys.path.insert(0, str(validator.parent))
                validate = runpy.run_path(str(validator))['validate']
                valid, detail = validate(Path(request), 0, int(sys.argv[2]), int(sys.argv[3]))
                print(('TRT_OK|' if valid else 'TRT_INVALID|') + ' '.join(str(detail).splitlines()), flush=True)
            """;
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["PYTHONUTF8"] = "1";
        foreach (var argument in new[] { "-u", "-c", script, validator,
                     width.ToString(CultureInfo.InvariantCulture), height.ToString(CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(argument);
        // 使用 DLL 服务的子进程类型，以便取消时清理探测进程。
        _process = Process.Start(start);
        _stderr = _process.StandardError.ReadToEndAsync();
    }

    internal string ReadEnvironment() => ReadReply(TimeSpan.FromSeconds(60), "TRT_ENV|");

    internal bool Validate(string path)
    {
        DownloadCancellation.Check();
        try
        {
            _process.StandardInput.WriteLine(path);
            _process.StandardInput.Flush();
        }
        catch (IOException) when (DownloadCancellation.Token.IsCancellationRequested)
        {
            DownloadCancellation.Check();
            throw;
        }
        const string invalid = "TRT_INVALID|";
        var reply = ReadReply(TimeSpan.FromSeconds(120), "TRT_OK|", invalid);
        if (reply.StartsWith("TRT_OK|", StringComparison.Ordinal)) return true;
        Console.Error.WriteLine("[TensorRT 不兼容] " + reply[invalid.Length..]);
        return false;
    }

    private string ReadReply(TimeSpan timeout, params string[] prefixes)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(DownloadCancellation.Token);
        limit.CancelAfter(timeout);
        try
        {
            while (_process.StandardOutput.ReadLineAsync(limit.Token).AsTask().GetAwaiter().GetResult() is { } line)
                if (prefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal))) return line;
            DownloadCancellation.Check();
            var detail = _stderr.WaitAsync(limit.Token).GetAwaiter().GetResult().Trim();
            throw new IOException("TensorRT 探测进程提前退出" + (detail.Length == 0 ? "。" : "：" + detail));
        }
        catch (OperationCanceledException ex) when (!DownloadCancellation.Token.IsCancellationRequested)
        {
            throw new TimeoutException("等待 TensorRT 探测结果超时。", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            try { _process.StandardInput.Close(); }
            catch (IOException) { /* 探测进程可能已关闭输入管道。 */ }
            if (!_process.WaitForExit(1500))
            {
                try { _process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* 取消期间可能已经结束。 */ }
                _process.WaitForExit(5000);
            }
        }
        finally { _process.Dispose(); }
    }
}
