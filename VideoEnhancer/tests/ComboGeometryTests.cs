using FFmpegFreeUI.Ext.PluginSdk;
using videoenhancer;

internal static partial class Program
{
    // 通过宿主公开的缩放设置检查设备像素。离线控件只模拟值和事件，不拿模拟尺寸作布局证据。
    private static void TestComboGeometry()
    {
        if (TestUi.HostSettings is not { } settings)
        {
            System.Console.WriteLine("跳过：未设置 VIDEOENHANCER_TEST_HOST，未检查真实控件的缩放和布局");
            return;
        }

        var instance = settings.GetProperty("实例对象")!.GetValue(null);
        int previousScale = (int)settings.GetProperty("界面放大倍率")!.GetValue(instance)!;
        var scale = settings.GetMethod("设置界面放大倍率")!;
        using var tools = new PluginPanel(TestUi.Factory, new(), previewOnly: true);
        var config = new PluginConfig { SegmentedEnabled = true, RtxHdrEnabled = true };
        using var parameters = new PluginPanel(TestUi.Factory, config, previewOnly: true, parameterMode: true);
        var tabs = UiField<IExtTabList>(tools, "_tabs");
        var editor = UiField<IExtPage>(parameters, "_pageSegmented").Control;
        const string path = "测试分段.mkv";
        config.SegmentedVideos.Add(new() { Path = path, Enabled = true, DurationSeconds = 10,
            Segments = [new() { EndSeconds = 5, Backend = "ffmpeg", Model = "lanczos" },
                        new() { StartSeconds = 5, EndSeconds = 10, Backend = "ffmpeg", Model = "bicubic" }] });
        UiField<List<string>>(parameters, "_segmentVideoPaths").Add(path);
        var videos = UiField<IExtComboBox>(parameters, "_cmbSegmentVideo");
        videos.SetItems([path]);
        videos.SelectedIndex = 0;
        using var main = MountPage(tools.View);
        using var settingsPanel = MountPage(parameters.View);
        using var dialog = MountPage(editor);
        try
        {
            int dpi = main.DeviceDpi;
            System.Console.WriteLine($"运行：真实 Ext 控件布局，设备 DPI {dpi}，应用缩放 100% 至 200%");
            foreach (int index in new[] { 0, 1, 2, 3, 4, 0 })
            {
                scale.Invoke(null, [index]);
                double factor = (1 + 0.25 * index) * dpi / 96;
                foreach (int width in new[] { 1100, 760 })
                {
                    string context = $"宽度={width} DPI={dpi} 应用缩放={100 + 25 * index}%";
                    main.ClientSize = settingsPanel.ClientSize = dialog.ClientSize =
                        new Size((int)Math.Round(width * factor), (int)Math.Round(730 * factor));

                    void Verify(PluginPanel owner, Control page, params string[] names)
                    {
                        page.PerformLayout();
                        var previous = new List<(string Name, Rectangle Rect)>();
                        foreach (string name in names)
                        {
                            var item = PreviewField(owner, name);
                            Control view = item is IExtControl sdk ? sdk.Control : (Control)item!;
                            Check(page.Contains(view) && view.Visible && view.IsHandleCreated, $"{context} {name} 已挂载");
                            var bounds = view.Bounds;
                            Check(bounds.Width > 0 && bounds.Height > 0 && view.Parent!.ClientRectangle.Contains(bounds),
                                $"{context} {name} 超出父容器，控件 {bounds}，父容器 {view.Parent!.ClientSize}");
                            if (item is IExtComboBox or IExtTextBox)
                                Check(bounds.Height >= Math.Round(32 * factor) - 1 && bounds.Width >= Math.Round(80 * factor),
                                    $"{context} {name} 保留输入和下拉箭头空间 {bounds}");
                            for (var ancestor = view.Parent; ancestor != page; ancestor = ancestor!.Parent)
                                bounds.Offset(ancestor!.Location);
                            var overlap = previous.Find(other => other.Rect.IntersectsWith(bounds));
                            Check(overlap.Name == null, $"{context} {name} {bounds} 与 {overlap.Name} {overlap.Rect} 重叠");
                            previous.Add((name, bounds));
                        }
                    }

                    Verify(parameters, parameters.View, "_cmbBackend", "_cmbModel", "_cmbOutputScale", "_cmbTileSize",
                        "_cmbFactor", "_cmbDynamicOpticalFlow", "_cmbSceneThreshold", "_cmbInterpBackend", "_cmbInterp",
                        "_cmbProcessOrder", "_cmbRtxHdrMode", "_btnEditSegmented", "_numRtxHdrContrast",
                        "_numRtxHdrSaturation", "_numRtxHdrMiddleGray", "_numRtxHdrMaxLuminance");
                    config.Backend = "rtxvsr";
                    PreviewCall(parameters, "RefreshUi");
                    Verify(parameters, parameters.View, "_cmbBackend", "_cmbRtxTarget", "_cmbRtxQuality", "_btnEditSegmented");
                    config.Backend = "ncnn";
                    PreviewCall(parameters, "RefreshUi");
                    Verify(parameters, editor, "_cmbSegmentVideo", "_cmbSegmentMode", "_btnSegmentRefresh", "_btnSegmentAdd",
                        "_segmentRowsPanel");
                    var region = UiField<Control>(parameters, "_segmentRowsPanel");
                    Check(SegmentRows(parameters).Count == 2, $"{context} 两段可同时编辑");
                    for (int i = 0; i < 2; i++)
                    {
                        var boxes = new[] { "StartBox", "EndBox", "ModelBox", "WidthBox", "HeightBox", "DeleteButton" }
                            .Select(name => SegmentField<IExtControl>(parameters, i, name).Control).ToArray();
                        var screenBounds = boxes.Select(box => box.RectangleToScreen(box.ClientRectangle)).ToArray();
                        for (int j = 0; j < boxes.Length; j++)
                        {
                            var box = boxes[j];
                            Check(region.Contains(box) && box.Visible && box.Width > 0 && box.Height >= Math.Round(30 * factor) - 1 &&
                                box.Parent!.ClientRectangle.Contains(box.Bounds),
                                $"{context} 第 {i + 1} 行第 {j + 1} 个控件可见并保留编辑区 {box.Bounds}");
                            Check(!screenBounds.Take(j).Any(rect => rect.IntersectsWith(screenBounds[j])),
                                $"{context} 分段编辑行内无重叠");
                        }
                    }

                    if (width == 760)
                    {
                        var scroll = (LakeUI.ModernPanel)region;
                        var header = UiField<IExtBoxLayout>(parameters, "_segmentHeader").Control;
                        var row = SegmentField<IExtBoxLayout>(parameters, 0, "Layout").Control;
                        dialog.ClientSize = new Size((int)Math.Round(520 * factor), dialog.ClientSize.Height);
                        editor.PerformLayout();
                        int before = row.Left;
                        scroll.ScrollTo(100, 0);
                        Check(row.Left < before && row.Left == header.Left && row.Width == header.Width,
                            $"{context} 分段窄窗口横向滚动后表头和首行同步，原位置 {before}，当前位置 {row.Left}，表头 {header.Left}");
                        scroll.ScrollTo(0, 0);
                        Check(row.Left == before && row.Left == header.Left, $"{context} 分段滚回原点后列对齐");
                    }

                    void Tool(int tab, string pageName, params string[] names)
                    {
                        tabs.SelectedIndex = tab;
                        var page = UiField<IExtPage>(tools, pageName).Control;
                        Check(tabs.Control.Contains(page), $"{context} 选中导航后挂载 {pageName}");
                        Verify(tools, page, names);
                    }

                    Tool(0, "_pageHome", "_homeTasks", "_btnCheckUpdates", "_btnZipUpdate", "_switchAutoCheckUpdates");
                    var checkUpdates = UiField<IExtButton>(tools, "_btnCheckUpdates").Control;
                    var zipUpdate = UiField<IExtButton>(tools, "_btnZipUpdate").Control;
                    Check(Math.Abs(checkUpdates.Width - zipUpdate.Width) <= 1 && checkUpdates.Width >= checkUpdates.Parent!.Width * 0.29,
                        $"{context} 首页更新按钮等宽并随页面伸缩");
                    Tool(1, "_pagePreview", "_cmbTask", "_cmbRate", "_picPreview");
                    var surface = UiField<LakeUI.PixelPictureBox>(tools, "_picPreview");
                    var viewport = UiField<IExtPage>(tools, "_pagePreview").Control;
                    var task = UiField<IExtComboBox>(tools, "_cmbTask").Control;
                    var rate = UiField<IExtComboBox>(tools, "_cmbRate").Control;
                    var frame = ((Control)surface).RectangleToScreen(surface.ClientRectangle);
                    Check(task.RectangleToScreen(task.ClientRectangle).Bottom <= frame.Top &&
                        rate.RectangleToScreen(rate.ClientRectangle).Top >= frame.Bottom, $"{context} 任务在画面上方，刷新频率在画面下方");
                    var content = viewport.ClientRectangle;
                    content.Inflate(-viewport.Padding.Left, -viewport.Padding.Top);
                    Check(content.Contains(((Control)surface).Bounds) && ((Control)surface).Height > viewport.ClientSize.Height / 2,
                        $"{context} 预览画面填充剩余可用空间且不超出页面");
                    Tool(2, "_pageModelManagement", "_installedModels", "_btnRefreshInstalledModels", "_btnRemoveInstalledModel");
                    Tool(3, "_pageDownloader", "_downloadList", "_btnRefreshDownloads", "_btnDownloadAll", "_btnCleanArchives");
                    Tool(4, "_pageConverter", "_btnPickPth", "_btnConvert", "_lblConvertStatus", "_convertInput", "_convertOutput");
                    var convert = UiField<IExtButton>(tools, "_btnConvert").Control;
                    var convertPage = UiField<IExtPage>(tools, "_pageConverter").Control;
                    var origin = convertPage.PointToClient(convert.PointToScreen(Point.Empty));
                    Check(origin.X < convertPage.Width / 4 && origin.Y > convertPage.Height / 2,
                        $"{context} 离线转换按钮保持在左下方");
                    Tool(5, "_pageImporter", "_importModelList", "_btnPickImportFile", "_btnPickImportFolder", "_btnImportModel");
                }
            }
            CheckThemeChanges(tools, parameters, tabs, settings, instance!);
        }
        finally
        {
            scale.Invoke(null, [previousScale]);
            dialog.Controls.Remove(editor);
        }
    }

    private static void CheckThemeChanges(PluginPanel tools, PluginPanel parameters, IExtTabList tabs, Type settings, object instance)
    {
        var theme = settings.GetProperty("界面主题")!;
        var previous = theme.GetValue(instance);
        var refresh = settings.Assembly.GetType("FFmpegFreeUI.界面主题_v6", true)!.GetMethod("刷新主题")!;
        var list = UiField<LakeUI.UltraDetailListView>(tools, "_installedModels");
        var home = (LakeUI.UltraDetailListView)UiField<IExtTable>(tools, "_homeTasks").Control;
        var downloads = (LakeUI.UltraDetailListView)UiField<IExtTable>(tools, "_downloadList").Control;
        try
        {
            tabs.SelectedIndex = 2;
            foreach (int value in new[] { 2, 1, 2, 1 })
            {
                if (value == 1) tabs.SelectedIndex = 0;
                theme.SetValue(instance, value);
                refresh.Invoke(null, [true]);
                tabs.SelectedIndex = 2;
                Application.DoEvents();
                Check(list.BackgroundColor == home.BackgroundColor && downloads.BackgroundColor == home.BackgroundColor,
                    $"主题 {value} 下管理和下载列表与首页底色一致");
                var editor = UiField<LakeUI.ModernNumericUpDown>(parameters, "_numRtxHdrContrast");
                var prefix = editor.Parent!.Controls[0].ForeColor;
                var mode = (LakeUI.ModernComboBox)UiField<IExtChoiceBox>(parameters, "_cmbRtxHdrMode").Control;
                Check(editor.BackColor1 == mode.BackColor1, $"主题 {value} 下 HDR 数值框和方式下拉框底色一致");
                bool dark = value == 2;
                Check(prefix.R > prefix.G && prefix.G > prefix.B && editor.ForeColor.R == editor.ForeColor.B &&
                    (editor.ForeColor.GetBrightness() > 0.5f) == dark, $"主题 {value} 下 HDR 前缀和数值使用不同的主题色");
                Check((list.GroupForeColor.GetBrightness() > 0.5f) == dark &&
                    (list.ItemForeColor.GetBrightness() > 0.5f) == dark &&
                    (list.GroupBackColor.GetBrightness() > 0.5f) != dark,
                    $"模型分组与正文跟随宿主主题 {value}，切回页面后仍有对比度");
            }
        }
        finally
        {
            theme.SetValue(instance, previous);
            refresh.Invoke(null, [true]);
            Application.DoEvents();
        }
    }

    private static Panel MountPage(Control root)
    {
        var container = new Panel { ClientSize = new Size(1100, 730) };
        root.Dock = DockStyle.Fill;
        container.Controls.Add(root);
        container.CreateControl();
        return container;
    }
}
