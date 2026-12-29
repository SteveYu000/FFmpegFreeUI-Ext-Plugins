using System.IO;
using System.Windows.Forms;
using FFmpegFreeUI.Ext.PluginSdk;
using videoenhancer;

internal static partial class Program
{
    private static T UiField<T>(PluginPanel panel, string name) =>
        PreviewField(panel, name) is T item ? item : throw new InvalidOperationException($"找不到 {name} ({typeof(T).Name})");

    private static System.Collections.IList SegmentRows(PluginPanel panel) =>
        UiField<System.Collections.IList>(panel, "_segmentRows");

    private static T SegmentField<T>(PluginPanel panel, int index, string name)
    {
        var row = SegmentRows(panel)[index]!;
        return (T)row.GetType().GetProperty(name)!.GetValue(row)!;
    }

    private static void TestSegmentedEditor()
    {
        string video = Path.Combine(_root, "分段编辑.mkv");
        Task.Run(() => Run(Ffmpeg, ["-v", "error", "-f", "lavfi", "-i",
            "testsrc2=size=96x64:rate=8:duration=1", "-c:v", "ffv1", video])).GetAwaiter().GetResult();
        var runtime = typeof(videoenhancer.Entry).Assembly.GetType("videoenhancer.HostRuntime", true)!;
        var host = runtime.GetProperty("TestAssembly", PreviewFlags)!;
        var previous = host.GetValue(null);
        string? path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            host.SetValue(null, typeof(FFmpegFreeUI.My.MyProject).Assembly);
            FFmpegFreeUI.My.MyProject.Input = video;
            if (Path.IsPathFullyQualified(Ffprobe))
                Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(Ffprobe) + Path.PathSeparator + path);
            var config = new videoenhancer.PluginConfig { SegmentedEnabled = true };
            using var panel = new PluginPanel(TestUi.Factory, config, previewOnly: true, parameterMode: true);
            var page = UiField<IExtPage>(panel, "_pageSegmented").Control;
            var mode = UiField<IExtComboBox>(panel, "_cmbSegmentMode");
            using var timer = new System.Windows.Forms.Timer { Interval = 50 };
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            Exception? failure = null;
            bool requested = false, completed = false;
            timer.Tick += (_, _) =>
            {
                var editor = page.FindForm();
                if (editor is null) return;
                try
                {
                    if (elapsed.Elapsed.TotalSeconds > 15)
                        throw new TimeoutException(UiField<IExtLabel>(panel, "_lblSegmentStatus").Text);
                    if ((bool)PreviewField(panel, "_segmentVideosLoading")! ||
                        PreviewField(panel, "_segmentQuery") is not null) return;
                    if (!requested)
                    {
                        if (config.SegmentedVideos.Count == 0) return;
                        requested = true;
                        UiField<IExtCheckBox>(panel, "_switchSegmented").Checked = true;
                        mode.SelectedIndex = 1;
                        return;
                    }
                    if (!mode.Enabled) return;
                    var item = config.SegmentedVideos.Single();
                    Check(item.Path == video && item.BoundaryMode == "frames" && item.FrameCount == 8,
                        "分段编辑器从准备列表读取视频并切换精确帧");
                    PreviewCall(panel, "OnAddSegment", null, EventArgs.Empty);
                    var rows = SegmentRows(panel);
                    Check(rows.Count == 2 && item.Segments.Count == 2 &&
                        item.Segments[0].End + 1 == item.Segments[1].Start, "添加断点后两行编辑器和预设中的两段连续");
                    bool Editable(int i, string box) => SegmentField<IExtTextBox>(panel, i, box).Enabled;
                    Check(!Editable(0, "StartBox") && Editable(0, "EndBox") && Editable(1, "StartBox") && !Editable(1, "EndBox"),
                        "固定首段入点和末段出点，相邻断点均可编辑");
                    IExtChoiceBox Model(int i) => SegmentField<IExtChoiceBox>(panel, i, "ModelBox");
                    Check(Model(0).Control.Visible && Model(1).Control.Visible && Model(0) != Model(1),
                        "每段直接显示一个独立的模型选择框");
                    Model(0).SelectedValue = "ffmpeg:lanczos";
                    Model(1).SelectedValue = "raw:passthrough";
                    Check(item.Segments[0].Model == "lanczos" && item.Segments[1].Backend == "raw" &&
                        Model(0).SelectedValue == "ffmpeg:lanczos", "编辑第 2 行时保留第 1 行的选择和预设");
                    bool CanSetSize(int i) => Editable(i, "WidthBox") && Editable(i, "HeightBox");
                    Check(!CanSetSize(0) && !CanSetSize(1), "任意段选择原画时所有段跟随源尺寸");
                    Model(1).SelectedValue = "ffmpeg:bicubic";
                    Check(CanSetSize(0) && CanSetSize(1), "全为 FFmpeg 硬拉时恢复尺寸编辑");
                    Model(1).SelectedValue = "raw:passthrough";
                    IExtTextBox EndBox() => SegmentField<IExtTextBox>(panel, 0, "EndBox");
                    EndBox().Text = "3";
                    PreviewCall(panel, "ApplySegmentBoundary", rows[0], false);
                    Check(item.Segments[0].End == 3 && item.Segments[1].Start == 4 &&
                        SegmentField<IExtTextBox>(panel, 1, "StartBox").Text == "4", "修改出点时同步下一段入点");
                    EndBox().Text = "8";
                    PreviewCall(panel, "ApplySegmentBoundary", rows[0], false);
                    Check(EndBox().Text == "3" && item.Segments[1].Start == 4, "拒绝令后段为空的断点并恢复显示");
                    PreviewCall(panel, "OnDeleteSegment", rows[0]);
                    Check(rows.Count == 1 && item.Segments.Single() is { Start: 1, End: 8, Backend: "raw" } &&
                        !SegmentField<IExtButton>(panel, 0, "DeleteButton").Enabled, "删除首段后重新覆盖整个视频并保护最后一段");
                    completed = true;
                }
                catch (Exception error) { failure = error; }
                timer.Stop();
                editor.Close();
            };
            timer.Start();
            PreviewCall(panel, "OpenSegmentedEditor");
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            Check(completed && page.Parent is null && !page.IsDisposed && page.Contains(mode.Control),
                "关闭分段编辑器后保留可再次挂载的分段页");
        }
        finally
        {
            host.SetValue(null, previous);
            FFmpegFreeUI.My.MyProject.Input = "";
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    private static void TestUiLayouts()
    {
        System.Console.WriteLine("运行：首页、分段编辑、参数联动与教程结构");
        TestSegmentedEditor();
        TestParameterEditors();
        TestToolPages();
        TestPreviewPageLifecycle();
        TestComboGeometry();

        string tutorial = (string)CallFrontend("PluginPanel", "ComposeTutorialMarkdown",
            "## 原作者测试章节\n原文内容", "离线缓存提示")!;
        Check(tutorial.Contains("ARXChem") && tutorial.Contains("原作者测试章节") &&
            tutorial.IndexOf("原作者测试章节", StringComparison.Ordinal) < tutorial.IndexOf("## Ext 版补充", StringComparison.Ordinal),
            "教程保留原作者署名和原文，并在原文后追加 Ext 差异");
        Check(tutorial.Contains("视频参数 | AI增强") && tutorial.Contains("videoenhancer.ext.3fui.dll") &&
            tutorial.Contains("FFV1/MKV"), "Ext 教程包含入口、安装名称和处理链区别");
        string? Link(string url) => (string?)CallFrontend("PluginPanel", "TutorialLinkTarget", url);
        foreach (string url in new[] { "https://www1.arxchem.top/docs/6-videoenhancer", "http://example.com/a" })
            Check(Link(url) == url, "教程允许打开 HTTP/HTTPS 链接");
        foreach (string url in new[] { "", "file:///C:/Windows/System32/cmd.exe", "cmd.exe",
                     @"\\server\share\run.bat", "ms-msdt:/id PCWDiagnostic", "javascript:alert(1)" })
            Check(Link(url) is null, "教程拒绝非 HTTP/HTTPS 链接：" + url);
        Check(typeof(IDisposable).IsAssignableFrom(typeof(Entry)), "插件入口支持卸载");
        TestTutorialImages();
    }

    private static void TestPreviewPageLifecycle()
    {
        using var tools = new PluginPanel(TestUi.Factory, new() { AutoCheckUpdates = false });
        using var root = MountPage(tools.View);
        var engine = UiField<object>(tools, "_engine");
        bool Active() => (bool)engine.GetType().GetProperty("PreviewVisible")!.GetValue(engine)!;
        var tabs = UiField<IExtTabList>(tools, "_tabs");
        Check(!Active(), "挂载工具页后首页不轮询预览");
        tabs.SelectedIndex = 1;
        Check(Active(), "选中预览时启动轮询");
        var rate = UiField<IExtComboBox>(tools, "_cmbRate");
        Check(rate.SelectedIndex == 1, "默认每秒刷新");
        var task = UiField<IExtComboBox>(tools, "_cmbTask");
        var first = new PreviewTaskInfo { Id = "a", Name = "同名视频.mp4" };
        var second = new PreviewTaskInfo { Id = "b", Name = first.Name };
        void UpdateTasks(params PreviewTaskInfo[] items) => PreviewCall(tools, "OnPreviewTasksChanged", null, items.ToList());
        string Selected() => (string)engine.GetType().GetProperty("SelectedTaskId")!.GetValue(engine)!;
        UpdateTasks(first, second);
        task.SelectedIndex = 1;
        Check(Selected() == second.Id, "同名预览任务按 ID 切换");
        UpdateTasks(second, first);
        Check(task.SelectedIndex == 0 && Selected() == second.Id, "队列重排后保留选中的任务");
        UpdateTasks(first);
        Check(Selected() == first.Id, "当前任务移出后跟随队首");
        UpdateTasks();
        Check(task.SelectedIndex == -1, "队列清空后预览任务无选中项");
        var status = UiField<IExtLabel>(tools, "_lblPreviewStatus");
        PreviewCall(tools, "OnPreviewStatusChanged", null, "模拟错误", true);
        Check(status.Tone == ExtControlTone.Danger, "预览错误用警示色");
        PreviewCall(tools, "OnPreviewStatusChanged", null, "正常", false);
        Check(status.Tone == ExtControlTone.Success, "预览恢复后状态变回成功色");
        rate.SelectedIndex = 4;
        Check((bool)engine.GetType().GetProperty("IsKeyframeMode")!.GetValue(engine)!, "SDK 选项启用关键帧模式");
        rate.SelectedIndex = 0;
        Check(!(bool)engine.GetType().GetProperty("IsKeyframeMode")!.GetValue(engine)! &&
            (double)engine.GetType().GetProperty("IntervalSeconds")!.GetValue(engine)! == 0.5, "切回间隔模式时恢复刷新频率");
        tools.View.Visible = false;
        Check(!Active(), "切到其他宿主页面时暂停预览");
        tools.View.Visible = true;
        Check(Active(), "重新显示工具页时恢复预览");
        tabs.SelectedIndex = 0;
        Check(!Active(), "切回首页暂停预览");
    }

    private static void TestToolPages()
    {
        var config = new PluginConfig { AutoCheckUpdates = false };
        using var tools = new PluginPanel(TestUi.Factory, config, previewOnly: true);
        var tabs = UiField<IExtTabList>(tools, "_tabs");
        Check(tabs.Mode == ExtBackdropMode.Inherit && tabs.SelectedIndex == 0,
            "工具入口直接挂载 SDK 二级导航并默认继承宿主背景");
        var home = UiField<IExtPage>(tools, "_pageHome");
        foreach (var (name, page) in new[] { ("_homeTasks", "_pageHome"),
                     ("_downloadList", "_pageDownloader"), ("_importModelList", "_pageImporter") })
        {
            var list = UiField<IExtTable>(tools, name);
            var owner = UiField<IExtPage>(tools, page);
            Check(owner.Control.Contains(list.Control) && list.Columns.Count > 0, $"表格 {name} 位于 {page}");
        }
        var installed = UiField<LakeUI.UltraDetailListView>(tools, "_installedModels");
        Check(UiField<IExtPage>(tools, "_pageModelManagement").Control.Contains(installed) && installed.Columns.Count == 3,
            "SDK 管理页面承载可单击展开的原生分组列表");
        var picture = UiField<LakeUI.PixelPictureBox>(tools, "_picPreview");
        PreviewCall(tools, "OnPreviewFrameReady", null, new Bitmap(96, 64));
        Check(UiField<IExtPage>(tools, "_pagePreview").Control.Contains(picture) &&
            picture.ImageWidth == 96 && picture.ImageHeight == 64, "实时预览把完整图像交给页面内的像素查看器");
        Check(!UiField<IExtButton>(tools, "_btnConvert").Enabled && UiField<IExtButton>(tools, "_btnPickPth").Enabled,
            "模型转换独立于增强开关，选择权重前不能开始转换");
        var update = UiField<IExtCheckBox>(tools, "_switchAutoCheckUpdates");
        Check(home.Control.Contains(update.Control) && !update.Checked, "首页恢复自动检查更新选项");
        update.Checked = true;
        Check(config.AutoCheckUpdates, "首页自动检查更新勾选框写回设置");
        var tutorial = UiField<IExtPage>(tools, "_pageTutorial");
        tools.View.Dispose();
        Check(home.Control.IsDisposed && picture.IsDisposed && tutorial.Control.IsDisposed,
            "释放工具入口时一并释放未访问的页面和预览控件");
    }

    private static void TestParameterEditors()
    {
        var config = new PluginConfig();
        using var panel = new PluginPanel(TestUi.Factory, config, previewOnly: true, parameterMode: true);
        var page = UiField<IExtPage>(panel, "_pageUpscale");
        Check(page.Mode == ExtBackdropMode.Inherit,
            "参数入口直接挂载 SDK 页面并默认继承宿主背景");
        IExtComboBox Combo(string name) => UiField<IExtComboBox>(panel, name);
        IExtCheckBox Toggle(string name) => UiField<IExtCheckBox>(panel, name);
        foreach (var name in new[] { "_cmbBackend", "_cmbModel", "_cmbTileSize", "_cmbOutputScale",
                     "_cmbRtxTarget", "_cmbRtxQuality", "_cmbInterpBackend", "_cmbInterp", "_cmbFactor",
                     "_cmbSceneThreshold", "_cmbDynamicOpticalFlow", "_cmbProcessOrder", "_cmbRtxHdrMode" })
        {
            var combo = Combo(name);
            Check(!combo.Enabled && page.Control.Contains(combo.Control), "增强全关时下拉框禁用：" + name);
        }
        foreach (var name in new[] { "_numRtxHdrContrast", "_numRtxHdrSaturation", "_numRtxHdrMiddleGray", "_numRtxHdrMaxLuminance" })
        {
            var box = UiField<LakeUI.ModernNumericUpDown>(panel, name);
            Check(!box.Enabled && box.Value >= box.Minimum && box.Value <= box.Maximum && page.Control.Contains(box),
                "HDR 数字框禁用且显示初始值：" + name);
        }
        Check(Combo("_cmbBackend") is IExtChoiceBox { SelectedValue: "ncnn" } &&
            !string.IsNullOrWhiteSpace(Combo("_cmbBackend").PrefixText), "后端选择保留框内提示，按稳定值恢复");
        foreach (var name in new[] { "_switchUpscale", "_switchInterp", "_switchRtxHdr", "_switchSegmentedMode" })
            Check(Toggle(name).Enabled && !Toggle(name).Checked, "增强全关时仍可独立开启：" + name);
        foreach (var name in new[] { "_switchUpscaleHalf", "_switchInterpHalf" })
            Check(!Toggle(name).Enabled, "增强全关时禁用半精度：" + name);

        var segmented = Toggle("_switchSegmentedMode");
        var edit = UiField<IExtButton>(panel, "_btnEditSegmented");
        Check(!edit.Enabled, "关闭分段超分时禁用编辑入口");
        segmented.Checked = true;
        Check(edit.Enabled && !Combo("_cmbInterpBackend").Enabled, "仅开启分段超分时可编辑方案，补帧后端仍禁用");
        const string video = "分段测试.mkv";
        config.SegmentedVideos.Add(new() { Path = video, DurationSeconds = 5, BoundaryMode = "seconds",
            Segments = [new() { EndSeconds = 5, Backend = "ffmpeg", Model = "lanczos", TargetWidth = 640, TargetHeight = 480 }] });
        UiField<List<string>>(panel, "_segmentVideoPaths").Add(video);
        var videoList = Combo("_cmbSegmentVideo");
        videoList.SetItems([video]);
        videoList.SelectedIndex = 0;
        var fileSwitch = Toggle("_switchSegmented");
        IExtChoiceBox RowModel() => SegmentField<IExtChoiceBox>(panel, 0, "ModelBox");
        Check(fileSwitch.Enabled && !RowModel().Enabled, "文件分段关闭时禁用模型选择");
        fileSwitch.Checked = true;
        Check(RowModel().Enabled && Combo("_cmbSegmentMode").Enabled && UiField<IExtButton>(panel, "_btnSegmentAdd").Enabled,
            "文件分段开启后可调整计数模式、断点和模型");
        fileSwitch.Checked = false;
        Check(!RowModel().Enabled && !Toggle("_switchMixedSegmentBackends").Enabled && videoList.Enabled,
            "关闭文件分段后禁用参数，仍可切换文件");
        segmented.Checked = false;
        Toggle("_switchInterp").Checked = true;
        Check(!edit.Enabled && Combo("_cmbInterpBackend").Enabled && !Combo("_cmbProcessOrder").Enabled,
            "仅开启补帧时可选后端，组合顺序仍禁用");

        using var basic = new PluginPanel(TestUi.Factory, new() { Backend = "basicvsrpp", InterpEnabled = true },
            previewOnly: true, parameterMode: true);
        Check(UiField<IExtCheckBox>(basic, "_switchInterp").Enabled && UiField<IExtComboBox>(basic, "_cmbInterpBackend").Enabled,
            "未开启 BasicVSR++ 时可单独补帧");
    }
}

namespace FFmpegFreeUI.My
{
    internal static class MyProject
    {
        internal static string Input = "";
        public static MyForms Forms { get; } = new();
        internal sealed class MyForms
        {
            public PrepareForm Form_v6_准备文件 { get; } = new();
        }
        internal sealed class PrepareForm
        {
            public List<string> Agent获取文件列表() => [Input, Input];
        }
    }
}
