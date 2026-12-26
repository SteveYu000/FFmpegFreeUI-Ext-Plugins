using System.Drawing;
using System.Reflection;
using System.IO;
using System.Windows.Forms;
using LakeUI;

internal static partial class Program
{
    private static void TestSegmentedEditor()
    {
        string video = Path.Combine(_root, "分段编辑.mkv");
        Task.Run(() => Run(Ffmpeg, ["-v", "error", "-f", "lavfi", "-i",
            "testsrc2=size=96x64:rate=8:duration=1", "-c:v", "ffv1", video])).GetAwaiter().GetResult();
        var runtime = typeof(videoenhancer.Entry).Assembly.GetType("videoenhancer.HostRuntime", true)!;
        var host = runtime.GetProperty("TestAssembly", PreviewFlags)!;
        var previous = host.GetValue(null);
        float scale = GlobalOptions.UIScale;
        string? path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            GlobalOptions.UIScale = 1.25f;
            host.SetValue(null, typeof(FFmpegFreeUI.My.MyProject).Assembly);
            FFmpegFreeUI.My.MyProject.Input = video;
            if (Path.IsPathFullyQualified(Ffprobe))
                Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(Ffprobe) + Path.PathSeparator + path);
            var config = new videoenhancer.PluginConfig { SegmentedEnabled = true };
            using var panel = new videoenhancer.PluginPanel(config, previewOnly: true, parameterMode: true);
            var page = (ModernPanel)PreviewField(panel, "_pageSegmented")!;
            var mode = (ModernComboBox)PreviewField(panel, "_cmbSegmentMode")!;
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
                        throw new TimeoutException(((HtmlColorLabel)PreviewField(panel, "_lblSegmentStatus")!).Text);
                    if ((bool)PreviewField(panel, "_segmentVideosLoading")! ||
                        (bool)PreviewField(panel, "_segmentModelsLoading")!) return;
                    if (!requested)
                    {
                        if (config.SegmentedVideos.Count == 0) return;
                        requested = true;
                        ((ModernCheckBox)PreviewField(panel, "_switchSegmented")!).Checked = true;
                        mode.SelectedIndex = 1;
                        return;
                    }
                    if (!mode.Enabled) return;
                    var item = config.SegmentedVideos.Single();
                    Check(item.Path == video && item.BoundaryMode == "frames" && item.FrameCount == 8,
                        "分段编辑器从准备列表读取视频并切换精确帧");
                    PreviewCall(panel, "OnAddSegment", null, EventArgs.Empty);
                    var rows = (ModernPanel)PreviewField(panel, "_segmentRowsPanel")!;
                    Check(rows.Controls.Count == 2 && rows.BackgroundSource == page.Parent &&
                        mode.BackgroundSource == page.Parent, "分段编辑器动态行使用独立窗口背景");
                    int expected = (int)Math.Round(32 * editor.DeviceDpi / 96d * GlobalOptions.UIScale);
                    foreach (string name in new[] { "_cmbSegmentVideo", "_cmbSegmentMode", "_btnSegmentRefresh", "_btnSegmentAdd" })
                    {
                        var control = (Control)PreviewField(panel, name)!;
                        Check(control.Height == expected && control.Bottom <= control.Parent!.ClientSize.Height,
                            "分段编辑器首屏控件高度：" + name);
                    }
                    foreach (Control row in rows.Controls)
                        Check(row.Height == expected && row.Controls.Cast<Control>().All(c => c.Height == expected &&
                            c.Bottom <= row.Height && c.Width > 0), $"分段编辑器的动态行和删除按钮保持完整高度 {row.Bounds}");
                    completed = true;
                }
                catch (Exception error) { failure = error; }
                timer.Stop();
                editor.Close();
            };
            timer.Start();
            PreviewCall(panel, "OpenSegmentedEditor");
            if (failure is not null) throw failure;
            Check(completed && page.Parent is null && mode.BackgroundSource == PreviewField(panel, "ModernPanel1"),
                "关闭分段编辑器后恢复参数页背景");
        }
        finally
        {
            host.SetValue(null, previous);
            FFmpegFreeUI.My.MyProject.Input = "";
            GlobalOptions.UIScale = scale;
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    private static void TestUiLayouts()
    {
        System.Console.WriteLine("运行：首页、分段布局与教程结构");
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var type=typeof(videoenhancer.PluginPanel);
        T Field<T>(videoenhancer.PluginPanel panel, string name) => (T)type.GetField(name, flags)!.GetValue(panel)!;
        TestSegmentedEditor();
        // 挂载并创建句柄后，LakeUI 才会将逻辑尺寸应用到 WinForms 设备像素。
        var originalScale = GlobalOptions.UIScale;
        float[] factors = [1, 1.25f, 1.5f, 1.75f, 2];
        try
        {
            foreach (float dpi in factors)
            {
                GlobalOptions.UIScale = dpi;
                using var scaled = new videoenhancer.PluginPanel(new(), previewOnly: true);
                scaled.Scale(new SizeF(dpi, dpi));
                using var window = new Form { AutoScaleMode = AutoScaleMode.None };
                window.ClientSize = new Size((int)(920 * dpi), (int)(640 * dpi));
                _ = window.Handle;
                foreach (string name in new[] { "_pagePreview", "_pageImporter", "_pageConverter",
                    "_pageHome", "_pageModelManagement", "_pageDownloader" })
                {
                    var page = Field<Control>(scaled, name);
                    window.Controls.Add(page);
                    _ = page.Handle;
                    foreach (var child in Walk(page)) _ = child.Handle;
                }
                foreach (float ui in factors.OrderBy(value => Math.Abs(value - dpi)))
                {
                    float scale = dpi * ui;
                    // 首次挂载时直接检查，避免窗口缩放掩盖首次布局问题。
                    if (ui != dpi)
                    {
                        GlobalOptions.UIScale = ui;
                        window.ClientSize = new Size((int)(920 * scale), (int)(640 * scale));
                        window.PerformLayout();
                    }
                    string context = $"DPI={dpi}, UIScale={ui}";
                    int height = (int)Math.Round(32 * scale);
                    foreach (string name in new[] { "_cmbTask", "_cmbRate", "_btnPickImportFile",
                        "_btnPickImportFolder", "_btnImportModel", "_btnPickPth", "_btnConvert",
                        "_btnRefreshInstalledModels", "_btnRemoveInstalledModel", "_btnRefreshDownloads",
                        "_btnDownloadAll", "_btnCheckUpdates", "_btnZipUpdate" })
                    {
                        var control = Field<Control>(scaled, name);
                        var row = control.Parent!;
                        int bottom = row.ClientSize.Height - control.Bottom;
                        Check(control.Height == height && control.Top >= 0 && bottom >= 0 &&
                            Math.Abs(control.Top - bottom) <= 1 && row.Bottom <= row.Parent!.ClientSize.Height,
                            $"{name} 高度及上下留白 {context} 控件={control.Bounds} 行={row.Bounds}");
                        if (control is ModernComboBox combo)
                        {
                            var label = row.Controls.OfType<HtmlColorLabel>().Single();
                            var caption = ((Control)label).Bounds;
                            Check(!combo.AutoSize && control.Top > 0 && bottom > 0 &&
                                label.TextAlign == HtmlColorLabel.TextAlignEnum.MiddleLeft &&
                                Math.Abs(caption.Top + caption.Bottom - control.Top - control.Bottom) <= 1,
                                $"{name} 圆角留白且说明垂直居中 {context} {control.Bounds} {caption}");
                        }
                    }
                    var import = Field<Control>(scaled, "_btnImportModel");
                    Check(import.Width >= Math.Round(148 * scale) && import.Right == import.Parent!.ClientSize.Width &&
                        import.Height == Field<Control>(scaled, "_btnPickImportFile").Height &&
                        import.Height == Field<Control>(scaled, "_btnPickImportFolder").Height,
                        $"导入按钮与选择按钮等高且靠右 {context}");
                }
            }
        }
        finally { GlobalOptions.UIScale = originalScale; }
        foreach(float scale in factors)
        {
            using var panel=new videoenhancer.PluginPanel(new(),previewOnly:true,parameterMode:true);
            panel.Scale(new SizeF(scale,scale));
            var page=(Control)type.GetField("_pageSegmented",flags)!.GetValue(panel)!;
            page.Size=new Size((int)(1000*scale),(int)(760*scale));
            page.PerformLayout();
            var root=(Control)type.GetField("_segmentRoot",flags)!.GetValue(panel)!;
            var actual=(SizeF)root.GetType().GetProperty("LayoutScale",flags)!.GetValue(root)!;
            Check(Math.Abs(actual.Height-scale)<0.001,"参数模式未挂载的分段页参与 DPI 缩放："+scale);
            for(int index=1;index<root.Controls.Count;index++)
                Check(root.Controls[index].Top>=root.Controls[index-1].Bottom,"分段行布局无重叠："+scale+" / "+index);
            Check(((ModernPanel)page).AutoScroll==false&&((ModernPanel)page).ScrollBarMode==ModernPanel.ScrollMode.Vertical,
                "分段页使用 LakeUI 滚动条，避免原生白色滚动条");
        }
        using var tools=new videoenhancer.PluginPanel(new(),previewOnly:true);
        var rootPanel = Field<ModernPanel>(tools, "ModernPanel1");
        var tabs = Field<ModernTabListControl>(tools, "_tabs");
        Check(tools.BackColor.A == 0 && rootPanel.BackgroundSource is null &&
            rootPanel.TransparentRenderMode == ModernPanel.TransparentRenderModeEnum.Normal,
            "工具根面板不自引用，保留 GPU 背景供子控件采样");
        Check(tabs.TabStripBackColor.A == 0 && tabs.ContentBackColor.A == 0 && tabs.BackgroundSource == rootPanel,
            "工具导航和内容区透出根面板背景");
        foreach (var name in new[] { "_homeTasks", "_installedModels", "_downloadList", "_importModelList" })
        {
            var list = Field<UltraDetailListView>(tools, name);
            Check(list.GroupBackColor.A < 255 && list.BackgroundSource == rootPanel, "列表分组半透明并绑定背景：" + name);
        }
        var picture = Field<PixelPictureBox>(tools, "_picPreview");
        Check(picture.BackColor.A == 0 && picture.BackColor1.A == 0 &&
            picture.Parent is ModernPanel surface && surface.BackColor.A == 0 && surface.BackColor1.A < 255 &&
            picture.BackgroundSource == surface && surface.BackgroundSource == rootPanel,
            "未打开的预览页也能通过半透明预览区采样宿主背景");
        Check(Field<ModernComboBox>(tools, "_cmbRate").BackgroundSource == rootPanel,
            "不在当前控件树中的预览页下拉框也绑定背景");
        Check(!Field<ModernButton>(tools, "_btnConvert").Enabled && Field<ModernButton>(tools, "_btnPickPth").Enabled,
            "模型转换独立于增强开关，选择权重前不能开始转换");
        var modelPage=(ModernPanel)type.GetField("_pageModelManagement",flags)!.GetValue(tools)!;
        var modelList=(UltraDetailListView)type.GetField("_installedModels",flags)!.GetValue(tools)!;
        Check(type.GetField("_homeTasks",flags)!.GetValue(tools) is UltraDetailListView&&modelPage.Contains(modelList)&&
            !((Control)type.GetField("_pageHome",flags)!.GetValue(tools)!).Contains(modelList),"模型列表移到独立管理页，首页保留任务列表");
        foreach(float scale in factors)
        {
            using var scaled=new videoenhancer.PluginPanel(new(),previewOnly:true);
            scaled.Scale(new SizeF(scale,scale));
            var page=(ModernPanel)type.GetField("_pageModelManagement",flags)!.GetValue(scaled)!;
            page.Size=new Size((int)(520*scale),(int)(360*scale));
            page.PerformLayout();
            var grid=page.Controls[0];
            for(int index=1;index<grid.Controls.Count;index++)
                Check(grid.Controls[index].Top>=grid.Controls[index-1].Bottom,"模型管理在窄窗口和 DPI 缩放下无重叠："+scale+" / "+index);
            Check(page.BackColor.A==0&&page.BackColor1.A==0&&page.BackgroundSource is not null,
                "模型管理页保留宿主透明背景："+scale);
        }
        var home=(ModernPanel)type.GetField("_pageHome",flags)!.GetValue(tools)!;
        home.Size=new Size(520,440);
        home.PerformLayout();
        var layout=home.Controls[0];
        for(int index=1;index<layout.Controls.Count;index++)
            Check(layout.Controls[index].Top>=layout.Controls[index-1].Bottom,"窄窗口首页各区块无重叠："+index);
        var compose=type.GetMethod("ComposeTutorialMarkdown",BindingFlags.NonPublic|BindingFlags.Static)!;
        string tutorial=(string)compose.Invoke(null,["## 原作者测试章节\n原文内容","离线缓存提示"])!;
        Check(tutorial.Contains("ARXChem")&&tutorial.IndexOf("原作者测试章节",StringComparison.Ordinal)<tutorial.IndexOf("## Ext 版补充",StringComparison.Ordinal),
            "教程保留原作者署名和原文，并在原文后追加 Ext 差异");
        Check(tutorial.Contains("视频参数 | AI增强")&&tutorial.Contains("videoenhancer.ext.3fui.dll")&&tutorial.Contains("FFV1/MKV"),"Ext 教程包含入口、安装名称和处理链区别");

        // 3FUI 6.6.12 + LakeUI 5.603 UI 回归：使用 ModernCheckBox、PrefixText、无旧 <font>、支持 UIScale。
        IEnumerable<Control> Walk(Control rootControl)
        {
            foreach(Control child in rootControl.Controls)
            {
                yield return child;
                foreach(var descendant in Walk(child))yield return descendant;
            }
        }
        var config = new videoenhancer.PluginConfig();
        using(var paramPanel=new videoenhancer.PluginPanel(config,previewOnly:true,parameterMode:true))
        {
            var all=Walk(paramPanel).ToArray();
            var relay = Field<ModernPanel>(paramPanel, "ModernPanel1");
            Check(paramPanel.BackColor.A == 0 && relay.BackgroundSource is null, "参数面板透明且根面板不自引用");
            foreach (var name in new[] { "_cmbBackend", "_cmbModel", "_cmbTileSize", "_cmbOutputScale",
                "_cmbRtxTarget", "_cmbRtxQuality", "_cmbInterpBackend", "_cmbInterp", "_cmbFactor",
                "_cmbSceneThreshold", "_cmbDynamicOpticalFlow", "_cmbProcessOrder", "_cmbRtxHdrMode" })
            {
                var combo = Field<ModernComboBox>(paramPanel, name);
                Check(!combo.Enabled && combo.BackColor.A == 0 && combo.BackColor1.A < 255 &&
                    combo.BackgroundSource == relay, "增强全关时下拉框禁用且保留透明背景：" + name);
            }
            Check(all.OfType<ModernNumericUpDown>().Count(n => !n.Enabled && n.BackColor.A == 0 &&
                n.BackColor1.A < 255 && n.BackgroundSource == relay) == 4, "HDR 数字框禁用且保留背景");
            Check(all.OfType<ModernCheckBox>().All(c => c.BackColor.A == 0 && c.BoxUncheckedBackColor.A < 255 &&
                c.BackgroundSource == relay), "所有参数开关采样根面板背景");
            foreach (var name in new[] { "_switchUpscale", "_switchInterp", "_switchRtxHdr", "_switchSegmentedMode" })
                Check(Field<ModernCheckBox>(paramPanel, name).Enabled, "增强全关时仍可独立开启：" + name);
            foreach (var name in new[] { "_switchUpscaleHalf", "_switchInterpHalf" })
            {
                var half = Field<ModernCheckBox>(paramPanel, name);
                Check(!half.Enabled && half.DisabledOverlayColor.A < 120, "半精度开关禁用时减轻黑色遮罩：" + name);
            }
            var segmented = Field<ModernCheckBox>(paramPanel, "_switchSegmentedMode");
            var edit = Field<ModernButton>(paramPanel, "_btnEditSegmented");
            Check(!edit.Enabled, "关闭分段超分时禁用编辑入口");
            segmented.Checked = true;
            Check(edit.Enabled && !Field<ModernComboBox>(paramPanel, "_cmbInterpBackend").Enabled,
                "仅开启分段超分时可编辑方案，补帧后端仍禁用");
            const string video = "分段测试.mkv";
            config.SegmentedVideos.Add(new() { Path = video, DurationSeconds = 5, BoundaryMode = "seconds",
                Segments = [new() { EndSeconds = 5, Backend = "ffmpeg", Model = "lanczos", TargetWidth = 640, TargetHeight = 480 }] });
            Field<List<string>>(paramPanel, "_segmentVideoPaths").Add(video);
            var videoList = Field<ModernComboBox>(paramPanel, "_cmbSegmentVideo");
            videoList.Items.Add(video);
            videoList.SelectedIndex = 0;
            var fileSwitch = Field<ModernCheckBox>(paramPanel, "_switchSegmented");
            var rows = Field<ModernPanel>(paramPanel, "_segmentRowsPanel");
            var rowModel = Walk(rows).OfType<ModernComboBox>().Single();
            Check(fileSwitch.Enabled && !rowModel.Enabled && rowModel.BackgroundSource == relay,
                "文件分段关闭时保留动态行背景并禁用模型选择");
            fileSwitch.Checked = true;
            Check(rowModel.Enabled && Field<ModernComboBox>(paramPanel, "_cmbSegmentMode").Enabled &&
                Field<ModernButton>(paramPanel, "_btnSegmentAdd").Enabled, "文件分段开启后可调整计数模式、断点和模型");
            fileSwitch.Checked = false;
            Check(!rowModel.Enabled && !Field<ModernCheckBox>(paramPanel, "_switchMixedSegmentBackends").Enabled &&
                videoList.Enabled, "关闭文件分段后禁用参数，仍可切换文件");
            segmented.Checked = false;
            Field<ModernCheckBox>(paramPanel, "_switchInterp").Checked = true;
            Check(!edit.Enabled && Field<ModernComboBox>(paramPanel, "_cmbInterpBackend").Enabled &&
                !Field<ModernComboBox>(paramPanel, "_cmbProcessOrder").Enabled, "仅开启补帧时可选后端，组合顺序仍禁用");
            Check(!all.OfType<BooleanSwitch>().Any(),"AI 增强页已全面替换 BooleanSwitch");
            Check(all.OfType<ModernCheckBox>().Count()>=6,"AI 增强页使用 ModernCheckBox");
            Check(all.OfType<ModernComboBox>().Any(combo=>!string.IsNullOrEmpty(combo.PrefixText)&&combo.PrefixForeColor==Color.Orange),
                "AI 增强页下拉框使用橙色内嵌 PrefixText");
            Check(!all.OfType<HtmlColorLabel>().Any(label=>label.Text.Contains("<font",StringComparison.OrdinalIgnoreCase)),
                "AI 增强页不含旧 <font> 标签");
            var previousScale=GlobalOptions.UIScale;
            try
            {
                GlobalOptions.UIScale=1.25f;
                var segPage=(Control)type.GetField("_pageSegmented",flags)!.GetValue(paramPanel)!;
                segPage.Size=new Size(1250,950);
                segPage.PerformLayout();
                var segRoot=(Control)type.GetField("_segmentRoot",flags)!.GetValue(paramPanel)!;
                for(int index=1;index<segRoot.Controls.Count;index++)
                    Check(segRoot.Controls[index].Top>=segRoot.Controls[index-1].Bottom,"UIScale=1.25 分段行布局无重叠："+index);
            }
            finally{GlobalOptions.UIScale=previousScale;}
        }
        Check(!Walk(tools).OfType<HtmlColorLabel>().Any(label=>label.Text.Contains("<font",StringComparison.OrdinalIgnoreCase)),
            "工具页面不含旧 <font> 标签");

        using (var host = new Form())
        using (var other = new Form())
        using (var container = new ModernPanel { BackgroundSource = host })
        using (var panel = new videoenhancer.PluginPanel(new() { Backend = "basicvsrpp", InterpEnabled = true },
            previewOnly: true, parameterMode: true))
        {
            Check(Field<ModernCheckBox>(panel, "_switchInterp").Enabled &&
                Field<ModernComboBox>(panel, "_cmbInterpBackend").Enabled, "未开启 BasicVSR++ 时可单独补帧");
            var relay = Field<ModernPanel>(panel, "ModernPanel1");
            container.Controls.Add(panel);
            Check(relay.BackgroundSource == host, "未指定背景时继承宿主祖先的背景源");
            container.Controls.Remove(panel);
            Check(relay.BackgroundSource is null, "脱离容器时释放自动继承的背景源");
            relay.BackgroundSource = other;
            container.Controls.Add(panel);
            Check(relay.BackgroundSource == other, "重新挂载时保留宿主显式指定的背景源");
        }

        // 教程外链协议白名单与首页自动检查更新开关回归。
        var linkTarget=type.GetMethod("TutorialLinkTarget",BindingFlags.NonPublic|BindingFlags.Static)!;
        Check(string.Equals((string?)linkTarget.Invoke(null,["https://www1.arxchem.top/docs/6-videoenhancer"]),"https://www1.arxchem.top/docs/6-videoenhancer",StringComparison.Ordinal),
            "教程允许打开 HTTPS 链接");
        Check(string.Equals((string?)linkTarget.Invoke(null,["http://example.com/a"]),"http://example.com/a",StringComparison.Ordinal),
            "教程允许打开 HTTP 链接");
        foreach(string unsafeLink in new[]{"","file:///C:/Windows/System32/cmd.exe","cmd.exe",@"\\server\share\run.bat","ms-msdt:/id PCWDiagnostic","javascript:alert(1)"})
            Check(linkTarget.Invoke(null,[unsafeLink]) is null,"教程拒绝非 HTTP/HTTPS 链接："+unsafeLink);
        Check(typeof(IDisposable).IsAssignableFrom(typeof(videoenhancer.Entry)),"插件入口 Entry 实现 IDisposable");
        var autoCheckSwitch=type.GetField("_switchAutoCheckUpdates",flags)!.GetValue(tools) as ModernCheckBox;
        Check(autoCheckSwitch is not null&&home.Contains(autoCheckSwitch),"首页提供自动检查更新勾选框");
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
