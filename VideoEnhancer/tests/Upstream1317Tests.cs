using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using FFmpegFreeUI.Ext.PluginSdk;
using VideoEnhancer;
using UltraDetailListView = LakeUI.UltraDetailListView;

internal static partial class Program
{
    private const BindingFlags Rgb48Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    // 仅测试程序提供隔离后端和计划导出，不增加产品 DLL 的命令行入口。
    private static bool RunRgb48ToolFixture(string[] args)
    {
        if (args.Length == 2 && args[0] == "--prepare-rgb48-backend")
        {
            BackendServices.ConfigureRuntime(args[1]);
            typeof(BackendServices).GetMethod("EnsureInterpolationSupportScripts", Rgb48Flags)!.Invoke(null, null);
            return true;
        }
        if (args.Length == 7 && args[0] == "--export-rgb48-plan")
        {
            BackendServices.ConfigureRuntime(args[1]);
            var settings = EnhancementSettings.FromJson(File.ReadAllText(args[2])).ForInput(args[3]);
            typeof(BackendServices).GetMethod("PrepareExtSupport", Rgb48Flags)!.Invoke(null, [settings, args[3]]);
            var media = VideoMediaProbe.ProbeAsync(args[6], args[3], true, CancellationToken.None).GetAwaiter().GetResult();
            var plan = typeof(BackendServices).GetMethod("BuildEnhancementPlan", Rgb48Flags)!.Invoke(null,
                [settings, Preset(settings), args[3], args[4], "", args[5], args[6], media, false])!;
            var steps = (IEnumerable<ExtPluginCommandStep>)plan.GetType().GetField("Steps", Rgb48Flags)!.GetValue(plan)!;
            System.Console.Write(JsonSerializer.Serialize(steps.Select(step => new {
                step.Id, step.ProcessFileName, Arguments = WindowsArguments.Parse(step.Arguments)
            })));
            return true;
        }
        return false;
    }

    private static void TestUpstream1317()
    {
        System.Console.WriteLine("运行：RGB48 同步、独立后端所有权、精度与入口去重");
        SynchronizationContext.SetSynchronizationContext(null);
        var defaults = new EnhancementSettings();
        var config = new videoenhancer.PluginConfig { AutoCheckUpdates = false };
        Check(!defaults.UpscaleHalfPrecision && !defaults.InterpHalfPrecision && defaults.InterpBackend == "cuda"
            && !config.UpscaleHalfPrecision && !config.InterpHalfPrecision && config.InterpBackend == "cuda",
            "前后端新配置一致采用 FP32 和 CUDA 补帧");
        Check(EnhancementSettings.FromJson("""{"UpscaleHalfPrecision":true,"InterpHalfPrecision":true}""").UpscaleHalfPrecision,
            "已明确保存的半精度选择仍保留");

        var services = typeof(BackendServices);
        string Resolve(string model, string backend, string request) =>
            (string)services.GetMethod("ResolveUpscalePrecision", Rgb48Flags)!.Invoke(null, [model, backend, request])!;
        string Engine(string model, string request) =>
            (string)services.GetMethod("TensorRtPrecisionForModel", Rgb48Flags)!.Invoke(null, [model, request])!;
        foreach (string name in new[] { "AniToon-RPLKSRL-2x.pth", "AniSD-DAT2-2x.onnx", "APISR-GRL-4x.pth" })
        {
            Check(Resolve(name, "tensorrt", "float16") == "float32" && Engine(name, "float16") == "fp32",
                "已知 TensorRT FP16 不稳定模型的推理和构建均使用 FP32：" + name);
        }
        Check(Resolve("Compact-2x.pth", "cuda", "auto") == "float32" && Engine("Compact-2x.pth", "auto") == "fp32",
            "自动精度采用 FP32");
        Check(Resolve("Compact-2x.pth", "tensorrt", "float16") == "float16" && Engine("Compact-2x.pth", "float16") == "fp16",
            "稳定模型仍可显式选择 FP16");
        var validate = services.GetMethod("ValidateExtSettings", Rgb48Flags)!;
        validate.Invoke(null, [new EnhancementSettings { InterpEnabled = true, InterpBackend = "ncnn" }]);
        Check(true, "已选择的 NCNN 补帧允许进入RGB48 管道");
        bool rejected = false;

        string runtime = Path.Combine(_root, "rgb48-sync"), backend = Path.Combine(runtime, "python", "backend");
        Directory.CreateDirectory(Path.Combine(backend, "src"));
        File.WriteAllText(Path.Combine(backend, "rve-backend.py"), "# 原始后端\n");
        File.WriteAllText(Path.Combine(backend, "src", "version.py"), "version = '2.4.1-dev17'\n");
        BackendServices.ConfigureRuntime(runtime);
        void Sync() => services.GetMethod("EnsureInterpolationSupportScripts", Rgb48Flags)!.Invoke(null, null);
        Dictionary<string, (string Hash, DateTime Time)> Snapshot() =>
            Directory.EnumerateFiles(backend, "*.py", SearchOption.AllDirectories).ToDictionary(
                file => file, file => (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), File.GetLastWriteTimeUtc(file)));
        Sync();
        Check(File.ReadAllText(Path.Combine(backend, ".videoenhancer-rgb48-owner")).Trim() == "ext",
            "匹配基线的旧后端由 Ext 管理 RGB48 修订");
        Check(File.ReadAllText(Path.Combine(backend, "src", "utils", "PixelFormat.py")).Contains("rgb48-v1")
            && File.ReadAllText(Path.Combine(backend, "rve-segmented-backend.py")).Contains("rgb48le")
            && File.Exists(Path.Combine(backend, "rve-frame-backend.py")),
            "RGB48 核心和 Ext 分段入口完整安装");
        Check(File.ReadAllText(Path.Combine(backend, "src", "pytorch", "UpscaleTorch.py")).Contains("torch.jit.load(engine_file"),
            "同步核心保留 Ext 的中文 Engine 文件流加载");
        foreach (var file in new[] { "pytorch/FlowFormer.py", "pytorch/InterpolateGimmVideo.py", "pytorch/InterpolateGMFSS.py",
            "pytorch/InterpolateTorch.py", "utils/TiledInference.py" })
            Check(File.Exists(Path.Combine(backend,"src",file)), "1.4.3 模块已同步："+file);
        var first = Snapshot();
        Sync();
        Check(first.All(pair => Snapshot().TryGetValue(pair.Key, out var item) && item == pair.Value),
            "重复同步不改写相同 Python 文件及修改时间");

        File.AppendAllText(Path.Combine(backend, "rve-ordered-backend.py"), "# 独立包自有修订\n");
        File.WriteAllText(Path.Combine(backend, "rve-image-backend.py"), "# 独立包配套入口\n");
        File.WriteAllText(Path.Combine(backend, ".videoenhancer-rgb48-owner"), "external\n");
        var external = Snapshot();
        Sync();
        Check(external.All(pair => Snapshot().TryGetValue(pair.Key, out var item) && item == pair.Value),
            "独立高位深后端的全部 Python 源码保持不变");
        foreach (string file in new[] { "rve-ordered-backend.py", "rve-segmented-backend.py" })
            Check((string)services.GetMethod("ExtToolPath", Rgb48Flags)!.Invoke(null, [file])! == Path.Combine(backend, file),
                "顺序和分段使用独立后端自己的入口：" + file);
        File.WriteAllText(Path.Combine(backend, "src", "utils", "PixelFormat.py"), "FRAME_PROTOCOL = 'unsupported'\n");
        var invalid = Snapshot();
        rejected = false;
        try { Sync(); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { rejected = true; }
        Check(rejected && invalid.All(pair => Snapshot().TryGetValue(pair.Key, out var item) && item == pair.Value),
            "未知帧协议在写入前拒绝，保留全部外部文件");

        string unknown = Path.Combine(_root, "rgb48-unknown", "python", "backend");
        Directory.CreateDirectory(Path.Combine(unknown, "src"));
        File.WriteAllText(Path.Combine(unknown, "rve-backend.py"), "# 不支持的基线\n");
        File.WriteAllText(Path.Combine(unknown, "src", "version.py"), "version = 'other'\n");
        BackendServices.ConfigureRuntime(Path.Combine(_root, "rgb48-unknown"));
        rejected = false;
        try { Sync(); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { rejected = true; }
        Check(rejected && !File.Exists(Path.Combine(unknown, ".videoenhancer-rgb48-owner"))
            && File.ReadAllText(Path.Combine(unknown, "rve-backend.py")) == "# 不支持的基线\n",
            "未知 RVE 版本不强行覆盖核心");
        services.GetMethod("PrepareExtSupport", Rgb48Flags)!.Invoke(null,
            [new EnhancementSettings { UpscaleEnabled = true, Backend = "rtxvsr" }, "input.mkv"]);
        Check(true, "纯 RTX 任务不因无关 RVE 版本无法同步而失败");
        BackendServices.ConfigureRuntime(Path.Combine(_root, "runtime"));

        using var page = new videoenhancer.PluginPanel(TestUi.Factory, config, previewOnly: true, parameterMode: true);
        var panelType = typeof(videoenhancer.PluginPanel);
        Check(((IExtChoiceBox)PreviewField(page, "_cmbInterpBackend")!).SelectedValue == "cuda",
            "默认补帧后端回显 CUDA");
        foreach (var field in new[] { "_lblUpscaleHalf", "_lblInterpHalf" })
        {
            var hint = (IExtLabel)PreviewField(page, field)!;
            Check(hint.Text == "半精度推理" && hint.ToolTip?.Contains("FP32") == true && hint.ToolTip.Contains("宿主预设"),
                "半精度标签说明精度和宿主预设的作用：" + field);
        }
        using var tools = new videoenhancer.PluginPanel(TestUi.Factory, new() { AutoCheckUpdates = false }, previewOnly: true);
        var list = (IExtTable)PreviewField(tools, "_downloadList")!;
        var render = panelType.GetMethod("RenderDownloadModels", Rgb48Flags)!;
        string state = JsonSerializer.Serialize(new { state = "not-installed", installedVersion = "",
            latestVersion = "2026.11.09.2", mode = "full", downloadSize = 12L, fullSize = 12L });
        foreach (string json in new[] { "[]",
            """[{"name":"后端旧包","path":"Backend/python_20261108.7z","size":1},{"name":"后端新包","path":"Backend/python_20261109.7z","size":2}]""" })
        {
            render.Invoke(tools, [json, "", 0, state, 0]);
            var rows = list.Rows.Where(row => row.Key.StartsWith("Backend/", StringComparison.Ordinal)).ToArray();
            Check(rows.Length == 1 && rows[0].Key == "Backend/update" && rows[0].Cells[0].Contains("2026.11.09.2"),
                "没有归档或存在多个历史后端包时均只显示一条真实更新状态");
        }
        render.Invoke(tools, ["""[{"name":"超分模型","path":"ONNX/test.onnx","size":128}]""", "", 0, state, 0]);
        TestDownloadListClicks(tools, list);
        string source = Path.Combine(_root, "测试权重 (2x).onnx");
        File.WriteAllBytes(source, []);
        var input = (IExtTextBox)PreviewField(tools, "_convertInput")!;
        var output = (IExtTextBox)PreviewField(tools, "_convertOutput")!;
        Check(input.Control.AllowDrop && output.Control.AllowDrop && input.ReadOnly && output.ReadOnly,
            "模型转换的输入和输出路径都允许拖入文件并保留只读显示");
        panelType.GetMethod("SelectConverterInput", Rgb48Flags)!.Invoke(tools, [source]);
        Check(input.Text == source && output.Text.EndsWith(Path.Combine("models", "Engine-Cache", "TensorRT-Personalized"))
              && ((IExtButton)PreviewField(tools, "_btnConvert")!).Enabled,
            "选择 ONNX 权重后显示完整路径和手动转换目录，不启动实际转换");
        SynchronizationContext.SetSynchronizationContext(null);
    }

    private static void TestDownloadListClicks(videoenhancer.PluginPanel tools, IExtTable list)
    {
        const string path = "ONNX/test.onnx";
        const string header = "header:ONNX";
        const string batch = "group:ONNX";
        object? Invoke(string method, params object[] args) =>
            tools.GetType().GetMethod(method, Rgb48Flags)!.Invoke(tools, args);
        ExtTableRow Row(string key) => list.Rows.Single(row => row.Key == key);
        void Click(string key, int column, int count = 1, MouseButtons button = MouseButtons.Left)
        {
            var row = Row(key);
            var item = new UltraDetailListView.ListItem(row.Cells.Select(text => new UltraDetailListView.ListSubItem(text)).ToArray()) { Tag = row };
            Invoke("OnDownloadListMouseDown", list.Control, new MouseEventArgs(button, count, 0, 0, 0));
            if (button == MouseButtons.Left && count == 1) list.SelectedKeys = [key];
            Invoke("OnDownloadListItemClick", list.Control, new UltraDetailListView.ListItemEventArgs(item, list.Rows.ToList().IndexOf(row), column));
        }

        if (list.Control is UltraDetailListView native)
            Check(native.AllowSmoothScroll && native.AllowColumnResize && !native.AllowDragReorder && native.Groups.Count == 0,
                "下载表格支持平滑滚动和列宽调整，分类标题与普通项共用 SDK 行索引");
        Check(list.Rows.Select(row => row.Key).SequenceEqual(["header:Backend", "Backend/update", header, batch, path])
              && Row(header).Cells[0].Contains("ONNX 模型") && Row(batch).Cells[0] == "本组资源"
              && Row(batch).Cells[3] == "下载本组", "下载页分类标题与批量操作独立，后端只有一条更新项");
        list.SelectedKeys = [path];
        Click("header:Backend", 2);
        Check(!list.Rows.Any(row => row.Key == "Backend/update") && list.SelectedKeys.SequenceEqual([path]),
            "单击后端标题折叠更新项，其他组的选择按路径保留");
        Click("header:Backend", 2);
        Check(list.SelectedKeys.SequenceEqual([path]), "展开前面的组后选中模型不会随行号偏移");
        Click(header, 0);
        Click(header, 0, count: 2);
        Check(list.SelectedKeys.Count == 0 && list.Rows.Any(row => row.Key == "Backend/update") && !list.Rows.Any(row => row.Key is batch or path),
            "双击组头只折叠一次，批量行及资源行一同隐藏");
        Invoke("SetDownloadRowState", path, "下载中", "42% · 取消", ExtControlTone.Primary, ExtControlTone.Primary);
        Invoke("SetDownloadGroupState", "ONNX", "1 项下载中", "下载中", ExtControlTone.Primary);
        Click(header, 3);
        Check(Row(path).Cells[3] == "42% · 取消" && Row(batch).Cells[2] == "1 项下载中",
            "单击组头重新展开后仍显示折叠期间的下载进度");

        // 模拟首次点击已启动的下载，不触发网络请求或文件写入。
        var requests = (System.Collections.IDictionary)PreviewField(tools, "_downloadCancellations")!;
        var requestType = requests.GetType().GenericTypeArguments[1];
        var request = Activator.CreateInstance(requestType, nonPublic: true)!;
        requests.Add(path, request);
        bool Cancelled() => (bool)requestType.GetProperty("Requested", Rgb48Flags)!.GetValue(request)!;
        try
        {
            if (Invoke("TryBeginDownload", path) is not true) throw new InvalidOperationException("测试下载未进入活动状态");
            Click(path, 3, count: 2);
            Click(path, 3, button: MouseButtons.Right);
            Click(path, 0);
            Check(!Cancelled(), "操作列双击的第二次按下、右键和名称列不能误取消下载");
            requestType.GetProperty("Installing", Rgb48Flags)!.SetValue(request, true);
            Click(path, 3);
            Check(!Cancelled(), "安装事务进行中仍拒绝取消");
            requestType.GetProperty("Installing", Rgb48Flags)!.SetValue(request, false);
            Click(path, 3);
            Check(Cancelled() && Row(path).Cells[2] == "正在取消", "新的单击可立即取消所选任务");
        }
        finally
        {
            requests.Remove(path);
            Invoke("EndDownload", path);
            requestType.GetMethod("Clean", Rgb48Flags)!.Invoke(request, null);
        }
    }
}
