using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FFmpegFreeUI.Ext.PluginSdk;
using LakeUI;
using VideoEnhancer;

internal static partial class Program
{
    private static void TestUpstream1318()
    {
        System.Console.WriteLine("运行：1.3.18 NCNN 补帧兼容及后端补丁链");
        SynchronizationContext.SetSynchronizationContext(null);
        BackendServices.ConfigureRuntime(Path.Combine(_root, "upstream-1318"));
        var config = videoenhancer.PluginConfig.FromStateJson(
            """{"InterpBackend":"ncnn","InterpEnabled":false,"AutoCheckUpdates":false}""");
        using (var panel = new videoenhancer.PluginPanel(config, previewOnly: true, parameterMode: true))
        {
            var combo = (ModernComboBox)typeof(videoenhancer.PluginPanel)
                .GetField("_cmbInterpBackend", Rgb48Flags)!.GetValue(panel)!;
            Check(combo.SelectedIndex == 2 && combo.SelectedItem!.ToString()!.Contains("8bit") && combo.Enabled,
                "NCNN 兼容模式正确回显，补帧关闭时仍能先选择后端");
            string parsed = (string)typeof(videoenhancer.PluginPanel).GetMethod("InterpBackendValue", Rgb48Flags)!
                .Invoke(null, [combo.SelectedItem])!;
            Check(parsed == "ncnn" && config.InterpBackend == "ncnn", "NCNN 菜单映射不误用 CUDA");
        }
        var host = new TestHost();
        using (var pipeline = new ExtVideoPipeline(host, () => Ffmpeg, () => Ffprobe))
        {
            var settings = new EnhancementSettings { InterpEnabled = true, InterpBackend = "ncnn", InterpModel = "RIFE/test" };
            var overview = new ExtPluginPresetOverviewContext("videoenhancer", Preset(settings), settings.ToJson());
            foreach (var provider in host.Overview.Rows) provider.Callback(overview);
            Check(overview.Rows.Any(row => row.Text.Contains("ncnn（8bit 兼容）")),
                "参数总览对用户选择的 NCNN 后端明确标注计算精度");
        }
        TestBackendPatchChain();
        BackendServices.ConfigureRuntime(Path.Combine(_root, "runtime"));
        SynchronizationContext.SetSynchronizationContext(null);
    }

    private static void TestBackendPatchChain()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var extractor = typeof(BackendServices).Assembly.GetType("VideoEnhancer.NativeSevenZipExtractor", true)!;
        Check((bool)extractor.GetMethod("EnsureAvailable", flags)!.Invoke(null, null)!, "补丁夹具使用真实锁定 7za");
        string sevenZip = (string)extractor.GetProperty("Executable", flags)!.GetValue(null)!;
        string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        void Put(string path, string value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, value, new UTF8Encoding(false));
        }
        string MakePatch(string directory, string name, string from, string to, string oldValue, string newValue,
            bool addExtra, bool badPayload = false)
        {
            string source = Path.Combine(directory, name + "-source");
            string relative = "backend/rve-backend.py", extra = "backend/extra.py";
            Put(Path.Combine(source, "payload", relative), badPayload ? "bad-payload" : newValue);
            Put(Path.Combine(source, "payload", extra), newValue + "-extra");
            var operations = new[] {
                new { action = "replace", path = relative, oldSha256 = Hash(oldValue), newSha256 = Hash(newValue), size = Encoding.UTF8.GetByteCount(newValue) },
                new { action = addExtra ? "add" : "replace", path = extra, oldSha256 = addExtra ? "" : Hash(oldValue + "-extra"),
                    newSha256 = Hash(newValue + "-extra"), size = Encoding.UTF8.GetByteCount(newValue + "-extra") }
            };
            Put(Path.Combine(source, "backend-patch.json"), JsonSerializer.Serialize(new {
                schemaVersion = 1, baseVersion = from, targetVersion = to, pythonProbe = false,
                healthCheckFiles = new[] { relative, extra }, operations
            }));
            string archive = Path.Combine(directory, name + ".7z");
            if (File.Exists(archive)) File.Delete(archive);
            PackNative(sevenZip, source, ["a", "-t7z", archive, "."]);
            return archive;
        }

        foreach (string mode in new[] { "base", "ahead", "partial", "unknown", "archive-hash", "manifest", "payload", "cancel" })
        {
            string directory = Path.Combine(_root, "patch-chain-" + mode), runtime = Path.Combine(directory, "runtime");
            string python = Path.Combine(runtime, "python"), file = Path.Combine(python, "backend/rve-backend.py");
            string extra = Path.Combine(python, "backend/extra.py"), marker = Path.Combine(python, ".videoenhancer-backend.json");
            Put(Path.Combine(python, "python/python.exe"), "fixture");
            string initial = mode is "ahead" or "partial" ? "final" : mode == "unknown" ? "unknown-user-file" : "base";
            Put(file, initial);
            if (mode == "ahead") Put(extra, "final-extra");
            Put(marker, """{"version":"one"}""");
            string first = MakePatch(directory, "one-to-two", "one", "two", "base", "middle", true);
            string second = MakePatch(directory, "two-to-three", "two", mode == "manifest" ? "wrong" : "three",
                "middle", "final", false, mode == "payload");
            string channel = Path.Combine(directory, "channel.json");
            void WriteChannel()
            {
                object Edge(string archive, string from, string to, bool invalidHash = false) => new {
                    baseVersion = from, targetVersion = to, path = Path.GetFileName(archive), size = new FileInfo(archive).Length,
                    sha256 = invalidHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant()
                };
                Put(channel, JsonSerializer.Serialize(new {
                    schemaVersion = 1, latestVersion = "three", full = new { path = "full.7z", size = 999999, sha256 = "" },
                    patches = new[] { Edge(first, "one", "two"), Edge(second, "two", "three", mode == "archive-hash") }
                }));
            }
            WriteChannel();
            BackendServices.ConfigureRuntime(runtime);
            using var canceled = new CancellationTokenSource();
            if (mode == "cancel") canceled.Cancel();
            var result = Capture(new(BackendAction.UpdateBackend) { ChannelSource = channel }, canceled.Token);
            string Version() => JsonDocument.Parse(File.ReadAllText(marker)).RootElement.GetProperty("version").GetString()!;
            bool success = mode is "base" or "ahead" or "partial";
            Check((result.Code == 0) == success, "补丁链实际执行结果：" + mode + "\n" + result.Output + "\n" + result.Error);
            if (success)
            {
                Check(File.ReadAllText(file) == "final" && File.ReadAllText(extra) == "final-extra" && Version() == "three",
                    "已提前同步的文件不倒退，缺少的前序新增文件仍补齐：" + mode);
                Check(result.Output.Contains("BACKEND_PATCH_COMPLETE|two") && result.Output.Contains("BACKEND_PATCH_COMPLETE|three"),
                    "完整补丁链推进各阶段版本标记：" + mode);
            }
            else if (mode == "payload")
            {
                Check(Version() == "two" && File.ReadAllText(file) == "middle" && File.ReadAllText(extra) == "middle-extra",
                    "后续补丁 payload 校验失败保留已完成的前序版本");
                second = MakePatch(directory, "two-to-three", "two", "three", "middle", "final", false);
                WriteChannel();
                var resumed = Capture(new(BackendAction.UpdateBackend) { ChannelSource = channel });
                Check(resumed.Code == 0 && Version() == "three" && File.ReadAllText(extra) == "final-extra",
                    "修复归档后从已完成版本续接，替换不匹配下载缓存");
            }
            else
            {
                Check(Version() == "one" && File.ReadAllText(file) == initial && !File.Exists(extra),
                    "失败或取消不会写入未校验的补丁：" + mode);
                if (mode == "unknown") Check(result.Error.Contains("旧文件 SHA256 不匹配"), "未知用户文件仍被哈希校验保护");
            }
            string state = Path.Combine(runtime, ".videoenhancer-backend-update");
            Check(!File.Exists(Path.Combine(state, "pending.json")) &&
                (!Directory.Exists(state) || !Directory.EnumerateDirectories(state, "patch-chain-*").Any()),
                "成功、失败和取消均清理补丁暂存及事务：" + mode);
        }
    }
}
