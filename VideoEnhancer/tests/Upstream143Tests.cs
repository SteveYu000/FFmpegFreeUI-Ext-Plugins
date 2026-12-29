using System.Collections;
using System.IO;
using System.Text.Json;
using FFmpegFreeUI.Ext.PluginSdk;
using VideoEnhancer;

internal static partial class Program
{
    private static void TestUpstream143()
    {
        System.Console.WriteLine("运行：1.4.3 模型内容识别、异步目录与分块窗口");
        var plugin = typeof(videoenhancer.PluginPanel).Assembly;
        var provider = plugin.GetType("videoenhancer.ModelDescriptionProvider", true)!;
        var modelType = plugin.GetType("videoenhancer.ModelCatalogItem", true)!;
        using var stream = plugin.GetManifestResourceStream("VideoEnhancer.ModelIntroductions")!;
        var texts = JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
        Check(texts.Count == 135 && texts.Keys.Count(k => k.StartsWith("sha256:")) == 20, "135 条短评含 20 个内容指纹");
        string Tooltip(string id, string source, string hash)
        {
            object item = Activator.CreateInstance(modelType)!;
            void Set(string name, string value) => modelType.GetProperty(name)!.SetValue(item,value);
            Set("Id",id);
            Set("DisplayName","测试权重");
            Set("Source",source);
            Set("ContentSha256",hash);
            return (string)provider.GetMethod("ModelTooltipText",Rgb48Flags)!.Invoke(null,[item,false])!;
        }
        foreach (var (key,text) in texts)
        {
            var tooltip = key.StartsWith("sha256:") ? Tooltip("已改名","user",key[7..].ToUpperInvariant())
                : Tooltip(key.Replace('/','\\'),"builtin","");
            Check(text.Length > 0 && tooltip.Contains(text), "悬停说明匹配 "+key);
        }
        const string ditn = "PTH/AniScale2-DITN-i16-75K-2x";
        Check(!Tooltip(ditn,"user","").Contains(texts[ditn]), "用户同名权重不套用内置短评");
        Check(Tooltip("renamed","user","f91f29c70d46a85ea886d97f2e504867845f25f556d2e544bd2dceae1411db08").Contains("暗部"),
            "内容匹配 StarSample Lite NS");
        var service = typeof(BackendServices);
        var backend = service.Assembly;
        var manager = backend.GetType("VideoEnhancer.ModelImportManager",true)!;
        string Digest(string path) => (string)manager.GetMethod("ComputeContentHash",Rgb48Flags)!.Invoke(null,[path])!;
        var runtime = Path.Combine(_root,"upstream143");
        var flash = Path.Combine(runtime,"models","FlashVSR");
        Directory.CreateDirectory(flash);
        foreach(var name in new[]{"diffusion_pytorch_model_streaming_dmd.safetensors","LQ_proj_in.ckpt","TCDecoder.ckpt","Wan2.1_VAE.pth"})
            File.WriteAllText(Path.Combine(flash,name),name);
        var hash = Digest(flash);
        File.WriteAllText(Path.Combine(flash,"README.md"),"说明");
        Check(hash == Digest(flash), "FlashVSR 说明文件不改变权重指纹");
        File.AppendAllText(Path.Combine(flash,"TCDecoder.ckpt"),"11");
        Check(hash != Digest(flash), "FlashVSR 权重变化使指纹失效");
        var capability = Activator.CreateInstance(backend.GetType("VideoEnhancer.ModelCapability",true)!)!;
        capability.GetType().GetProperty("InputMultiple")!.SetValue(capability,8);
        (int,int) Window(int w,int h) => ((int,int))service.GetMethod("TensorRtWindow",Rgb48Flags)!.Invoke(null,[w,h,32,capability])!;
        Check(Window(1920,1080)==(56,56) && Window(1080,1920)==Window(1920,1080),"DITN 先限制窗口再对齐，横竖画幅复用");
        var scale = backend.GetType("VideoEnhancer.OutputScale",true)!;
        var args = new List<string>{"-metadata","title=原画 -s 5x4 -vf null","-vf","null","-s:v","32x32","-filter:v:0","hflip, vflip"};
        scale.GetMethod("Apply",Rgb48Flags)!.Invoke(null,[args,96,64,1.5]);
        Check(args.SequenceEqual(["-metadata","title=原画 -s 5x4 -vf null","-vf","null","-filter:v:0","hflip, vflip,scale=144:96:flags=lanczos"]),
            "分数倍率只更新最后一个视频滤镜，元数据内容不变");
        BackendServices.ConfigureRuntime(runtime);
        try
        {
            TestAiPresetChoices(modelType);
            if (TestUi.IsActualHost) TestAiParameterRows();
            var config = videoenhancer.PluginConfig.FromStateJson(
                """{"InterpBackend":"cuda","InterpEnabled":true,"InterpModel":"GIMM-VFI/GIMM-VFI-F","InterpDynamicScaledOpticalFlow":true,"OutputScale":1.5,"AutoCheckUpdates":false}""");
            using var panel = new videoenhancer.PluginPanel(TestUi.Factory, config,previewOnly:true,parameterMode:true);
            var type = panel.GetType();
            var flow = (IExtChoiceBox)PreviewField(panel,"_cmbDynamicOpticalFlow")!;
            Check(!flow.Enabled && flow.SelectedIndex==0 && config.InterpDynamicScaledOpticalFlow,"GIMM 禁用动态光流，保留用户选择");
            config.InterpModel = "GMFSS/Union";
            type.GetMethod("SyncDynamicOpticalFlowCombo",Rgb48Flags)!.Invoke(panel,null);
            Check(flow.Enabled && flow.SelectedIndex==1 && config.OutputScale==1.5,"GMFSS 恢复动态光流，预设保留小数倍率");
            var links = new List<string>();
            var menu = (IReadOnlyList<ExtPopupMenuItem>)type.GetMethod("BuildTestedModelMenu",Rgb48Flags)!
                .Invoke(null,[new Action<string>(links.Add)])!;
            var items = menu.SelectMany(item => item.Children ?? [item]).ToArray();
            Check(links.Count == 0 && items.Length == 13 && items.All(item => item.Enabled && item.Execute != null),
                "实测模型来源共 13 项，创建菜单时不打开链接");
            foreach (var item in items) item.Execute!();
            Check(links.Distinct().Count() == 13 && links.All(link =>
                Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps),
                "实测模型来源的每一项都打开对应的独立 HTTPS 地址");
            // 同名权重来自不同目录。显示文本必须唯一，重排后仍按预设的模型 ID 回选。
            var choices = (IExtChoiceBox)PreviewField(panel,"_cmbModel")!;
            var modelList = typeof(List<>).MakeGenericType(modelType);
            var data = new[] {
                new { Id = "PTH/a", RelativePath = "PTH/a.pth", DisplayName = "同名", ArchitectureGroup = "DITN" },
                new { Id = "PTH/b", RelativePath = "PTH/b.pth", DisplayName = "同名", ArchitectureGroup = "DITN" },
                new { Id = "PTH/c", RelativePath = "PTH/c.pth", DisplayName = "另一组", ArchitectureGroup = "RRDB" }
            };
            void ApplyModels() => type.GetMethod("ApplyModelCatalog",Rgb48Flags)!.Invoke(panel,
                [JsonSerializer.Deserialize(JsonSerializer.Serialize(data),modelList)!,false]);
            config.Model = "PTH/b";
            ApplyModels();
            Check(choices.SelectedValue == "PTH/b", "同名模型按预设 ID 选中");
            if (choices.Control is LakeUI.ModernComboBox native)
            {
                Check(native.DropDownAnimationDuration == 0 && choices.Items.SequenceEqual(["同名"]),
                    "模型框只显示所选名称，避免展开时闪出平铺列表");
                var tips = new Dictionary<LakeUI.ModernContextMenu.ModernMenuItem, string>();
                using var popup = (LakeUI.ModernContextMenu)PreviewCall(panel, "BuildModelMenu", native,
                    PreviewField(panel, "_modelCatalog"), false, tips)!;
                var groups = popup.Items.ToArray();
                Check(groups.Length == 2 && groups[0].Text == "DITN" && groups[1].Text == "RRDB" &&
                    groups.All(group => group.SubMenu is not null), "按架构显示两级模型菜单");
                var entries = groups[0].SubMenu.Items.ToArray();
                Check(entries.Length == 2 && !entries[0].Checked && entries[1].Checked &&
                    tips.Count == data.Length && tips.Values.All(tip => !string.IsNullOrWhiteSpace(tip)),
                    "同名模型按 ID 标记选中并保留各自的悬停说明");
                entries[0].GetType().GetMethod("PerformClick", Rgb48Flags)!.Invoke(entries[0], null);
                Check(choices.SelectedValue == "PTH/a" && config.Model == "PTH/a", "单击子菜单同步模型名称、ID 和预设");
                ApplyModels();
                entries[1].GetType().GetMethod("PerformClick", Rgb48Flags)!.Invoke(entries[1], null);
                Check(config.Model == "PTH/a", "重新载入目录后不接受过期菜单的选择");
                foreach(var group in groups) group.SubMenu.Dispose();

                var largeGroup = Enumerable.Range(1, 512).Select(i =>
                    new { Id = $"PTH/{i}", DisplayName = $"权重 {i}", ArchitectureGroup = "DITN" });
                tips.Clear();
                var paged = (LakeUI.ModernContextMenu)PreviewCall(panel, "BuildModelMenu", native,
                    JsonSerializer.Deserialize(JsonSerializer.Serialize(largeGroup), modelList), false, tips)!;
                try
                {
                    Check(paged.Items.Count > 1 && paged.Items.All(group => group.Text.StartsWith("DITN  ") &&
                            group.SubMenu.Items.Count > 0) && paged.Items.Sum(group => group.SubMenu.Items.Count) == 512 &&
                            tips.Count == 512, "长模型组按工作区拆为同级入口，保留所有模型和提示");
                }
                finally { PreviewCall(panel, "DisposeModelMenu", paged); }
            }
            else
            {
                Check(choices.Choices.Any(item => item.IsHeader && item.Text.Contains("DITN")) &&
                    choices.Choices.Count(item => !item.IsHeader && !string.IsNullOrEmpty(item.ToolTip)) == data.Length &&
                    choices.Items.Distinct().Count() == choices.Items.Count, "SDK 备用列表保留同名选项、分组与悬停说明");
                choices.SelectedValue = "PTH/a";
            }
            Array.Reverse(data);
            ApplyModels();
            Check(choices.SelectedValue == "PTH/a" && config.Model == "PTH/a", "模型重排后按用户选择的 ID 回选");
            var load = type.GetMethod("StartModelLoad",Rgb48Flags)!;
            config.Backend="flashvsr";
            load.Invoke(panel,[false,true]);
            config.Backend="onnx";
            load.Invoke(panel,[false,true]);
            config.Backend="rtxvsr";
            load.Invoke(panel,[false,true]);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while(PreviewField(panel,"_upscaleQuery") is not null && DateTime.UtcNow<deadline)
            {
                System.Windows.Forms.Application.DoEvents();
                Thread.Sleep(5);
            }
            Check(PreviewField(panel,"_upscaleQuery") is null && ((IList)PreviewField(panel,"_modelCatalog")!).Count==0,
                "快速切到 RTX 后旧查询不能回填目录");
        }
        finally
        {
            BackendServices.ConfigureRuntime(Path.Combine(_root,"runtime"));
            SynchronizationContext.SetSynchronizationContext(null);
        }
    }

    private static void TestAiPresetChoices(Type modelType)
    {
        var config = new videoenhancer.PluginConfig
        {
            UpscaleEnabled = true, Backend = "cuda", Model = "PTH/暂缺", OutputScale = 1.2, UpscaleTileSize = 192,
            InterpEnabled = true, InterpBackend = "cuda", InterpModel = "RIFE/暂缺", InterpFactor = 2.5, SceneDetectThreshold = 5.5
        };
        using var panel = new videoenhancer.PluginPanel(TestUi.Factory, config, previewOnly: true, parameterMode: true);
        IExtChoiceBox Choice(string field) => UiField<IExtChoiceBox>(panel, field);
        IExtCheckBox Toggle(string field) => UiField<IExtCheckBox>(panel, field);
        var saved = 0;
        config.Saved += (_, _) => saved++;
        Check(Choice("_cmbOutputScale").SelectedValue == "1.2" && Choice("_cmbTileSize").SelectedValue == "192" &&
              Choice("_cmbFactor").SelectedValue == "2.5" && Choice("_cmbSceneThreshold").SelectedValue == "5.5",
            "预设中的非内置倍率、分块和阈值按实际值回显");
        var list = typeof(List<>).MakeGenericType(modelType);
        void Apply(string id, bool interpolation) => PreviewCall(panel, "ApplyModelCatalog",
            JsonSerializer.Deserialize(JsonSerializer.Serialize(new[] { new { Id = id, DisplayName = "现有模型" } }), list),
            interpolation);
        Apply("PTH/另一个", false);
        Apply("RIFE/另一个", true);
        Check(config.Model == "PTH/暂缺" && config.InterpModel == "RIFE/暂缺" && config.OutputScale == 1.2 && saved == 0 &&
              Choice("_cmbModel").SelectedIndex == -1 && Choice("_cmbInterp").SelectedIndex == -1 &&
              Choice("_cmbModel").Placeholder.Contains("PTH/暂缺") && Choice("_cmbInterp").Placeholder.Contains("RIFE/暂缺"),
            "异步刷新时模型暂缺，不用目录首项覆盖预设");
        Apply(config.Model, false);
        Apply(config.InterpModel, true);
        Check(Choice("_cmbModel").SelectedValue == config.Model && Choice("_cmbInterp").SelectedValue == config.InterpModel &&
              config.OutputScale == 1.2 && saved == 0, "模型恢复后按预设回选，不重置倍率");

        TestModelMenuBackdrop(panel);

        config.OutputScale = 1.25;
        config.InterpFactor = 3;
        config.SceneDetectThreshold = 3.5;
        config.UpscaleTileSize = 384;
        foreach (var backend in new[] { "rtxvsr", "ncnn", "cuda", "tensorrt", "onnx", "flashvsr", "basicvsrpp" })
        {
            config.Backend = backend;
            config.ProcessOrder = "upscale-first";
            PreviewCall(panel, "RefreshUi");
            bool rtx = backend == "rtxvsr";
            Check(Choice("_cmbBackend").SelectedValue == backend &&
                  UiField<IExtBoxLayout>(panel, "_scaleOptionsRow").Visible == !rtx &&
                  UiField<IExtBoxLayout>(panel, "_rtxQualityRow").Visible == rtx &&
                  Choice("_cmbRtxTarget").Visible == rtx && Choice("_cmbRtxQuality").Enabled == rtx &&
                  Choice("_cmbModel").Visible == !rtx && Choice("_cmbOutputScale").Enabled == !rtx,
                "模型和 RTX 参数行按后端互斥显示 " + backend);
            Check(Choice("_cmbTileSize").Enabled == (backend is "ncnn" or "cuda" or "tensorrt" or "onnx") &&
                  Toggle("_switchUpscaleHalf").Enabled == (backend is "cuda" or "tensorrt") &&
                  Choice("_cmbProcessOrder").Enabled == (backend is not ("basicvsrpp" or "rtxvsr")) &&
                  Choice("_cmbProcessOrder").SelectedValue == (rtx ? "interp-first" : "upscale-first"),
                "分块、半精度和处理顺序按后端能力联动 " + backend);
        }
        Check(!Toggle("_switchInterp").Checked && !Toggle("_switchInterp").Enabled && config.InterpModel == "" &&
              Choice("_cmbInterp").SelectedIndex == -1, "BasicVSR++ 禁用补帧时，清空显示与预设的旧模型");
        Check(saved == 0 && Choice("_cmbOutputScale").Choices.Count == 14 && Choice("_cmbFactor").Choices.Count == 4 &&
              Choice("_cmbTileSize").Choices.Count == 7 && Choice("_cmbSceneThreshold").Choices.Count == 7,
            "静默恢复内置选项后不残留上一预设的临时值");
    }

    private static void TestModelMenuBackdrop(videoenhancer.PluginPanel panel)
    {
        void Verify(LakeUI.ModernComboBox anchor, bool interpolation, LakeUI.ModernContextMenu.BackdropModeEnum expected)
        {
            var catalog = PreviewField(panel, interpolation ? "_interpModelCatalog" : "_modelCatalog");
            var tips = new Dictionary<LakeUI.ModernContextMenu.ModernMenuItem, string>();
            var root = (LakeUI.ModernContextMenu)PreviewCall(panel, "BuildModelMenu", anchor, catalog, interpolation, tips)!;
            try
            {
                string name = interpolation ? "补帧" : "超分";
                Check(root.Items.Count > 0, $"{name}模型菜单可展开");
                foreach (var menu in root.Items.Select(item => item.SubMenu).Prepend(root))
                {
                    string level = menu == root ? "一级" : "二级";
                    Check(menu.BackColor1.A == 0 && menu.BackColor == Color.FromArgb(255, anchor.DropDownBackColor) &&
                        menu.BackdropMode == expected && menu.BackdropTintColor == anchor.DropDownBackdropTintColor,
                        $"{name}{level}菜单保留宿主底色，毛玻璃不被实色覆盖");
                    if (menu != root)
                        Check(menu.CheckMarkColor == anchor.ForeColor, $"{name}模型勾选随主题文字色变化");
                    if (expected == LakeUI.ModernContextMenu.BackdropModeEnum.Image)
                        Check(menu.BackdropImage == anchor.DropDownBackdropImage, $"{name}{level}菜单使用下拉框背景图");
                    Check(menu.BackdropBlurRadius == anchor.DropDownBackdropBlurRadius &&
                        menu.BackdropBlurPasses == anchor.DropDownBackdropBlurPasses &&
                        menu.BackdropDownsampleFactor == anchor.DropDownBackdropDownsampleFactor &&
                        menu.BackdropNoiseOpacity == anchor.DropDownBackdropNoiseOpacity &&
                        menu.BackdropNoiseScale == anchor.DropDownBackdropNoiseScale,
                        $"{name}{level}菜单沿用宿主模糊与噪点设置");
                }
            }
            finally { PreviewCall(panel, "DisposeModelMenu", root); }
        }

        var page = UiField<IExtPage>(panel, "_pageUpscale");
        Check(page.Mode == ExtBackdropMode.Inherit && page.EffectiveMode == ExtBackdropMode.Solid,
            "未挂载时页面请求继承，实际仍为实色");
        if (UiField<IExtChoiceBox>(panel, "_cmbModel").Control is LakeUI.ModernComboBox upscale &&
            UiField<IExtChoiceBox>(panel, "_cmbInterp").Control is LakeUI.ModernComboBox interp)
        {
            Check(upscale.DropDownBackdropMode == LakeUI.PopupBackdropMode.Auto &&
                interp.DropDownBackdropMode == LakeUI.PopupBackdropMode.Auto, "未挂载时宿主下拉框本身仍为 Auto");
            Verify(upscale, false, LakeUI.ModernContextMenu.BackdropModeEnum.None);
            Verify(interp, true, LakeUI.ModernContextMenu.BackdropModeEnum.None);
            return;
        }
        // 使用不同于默认值的设置，确保菜单重新打开时读取当前下拉框，没有固化主题参数。
        using var source = new LakeUI.ModernComboBox
        {
            DropDownBackdropMode = LakeUI.PopupBackdropMode.Auto,
            DropDownBackdropBlurRadius = 16, DropDownBackdropBlurPasses = 1, DropDownBackdropDownsampleFactor = 2,
            DropDownBackdropNoiseOpacity = 8, DropDownBackdropNoiseScale = 1.5f,
            DropDownBackdropTintColor = Color.FromArgb(135, Color.White), DropDownBackColor = Color.AliceBlue,
            ForeColor = Color.FromArgb(55, 55, 55)
        };
        Verify(source, false, LakeUI.ModernContextMenu.BackdropModeEnum.None);
        FakeControlFactory.SetPageBackdrop(page, ExtBackdropMode.Inherit);
        Verify(source, false, LakeUI.ModernContextMenu.BackdropModeEnum.Auto);
        Verify(source, true, LakeUI.ModernContextMenu.BackdropModeEnum.Auto);
        using var image = new Bitmap(8, 8);
        source.DropDownBackdropImage = image;
        source.DropDownBackdropMode = LakeUI.PopupBackdropMode.Image;
        Verify(source, false, LakeUI.ModernContextMenu.BackdropModeEnum.Image);
        Check(image.Width == 8, "关闭模型菜单不会释放下拉框的背景图");
        source.DropDownBackdropImage = null;
        source.DropDownBackdropMode = LakeUI.PopupBackdropMode.None;
        Verify(source, true, LakeUI.ModernContextMenu.BackdropModeEnum.None);
        source.DropDownBackdropMode = LakeUI.PopupBackdropMode.Auto;
        FakeControlFactory.SetPageBackdrop(page, ExtBackdropMode.Solid);
        Verify(source, true, LakeUI.ModernContextMenu.BackdropModeEnum.None);
        Verify(source, false, LakeUI.ModernContextMenu.BackdropModeEnum.None);
    }

    private static void TestAiParameterRows()
    {
        var config = new videoenhancer.PluginConfig();
        using var panel = new videoenhancer.PluginPanel(TestUi.Factory, config, previewOnly: true, parameterMode: true);
        using var host = MountPage(panel.View);
        double scale = LakeUI.GlobalOptions.LayoutOf(panel.View).Scale;
        void Resize(int width)
        {
            host.ClientSize = new Size((int)Math.Round(width * scale), (int)Math.Round(800 * scale));
            panel.View.PerformLayout();
        }
        Control View(string name) => UiField<IExtControl>(panel, name).Control;
        int Middle(string name)
        {
            var view = View(name);
            var y = view.Top + view.Height / 2;
            for (var parent = view.Parent; parent != panel.View; parent = parent!.Parent) y += parent!.Top;
            return y;
        }
        bool SameRow(params string[] names) => names.Max(Middle) - names.Min(Middle) <= 1;

        Resize(728);
        Check(SameRow("_cmbTileSize", "_cmbOutputScale", "_outputScaleHint") &&
              SameRow("_cmbInterpBackend", "_cmbInterp", "_cmbFactor"), "728 宽度保留超分、补帧的三列排布");
        var order = View("_cmbProcessOrder");
        Check(order.Width / (double)order.Parent!.ClientSize.Width is > 0.52 and < 0.60,
            "禁用时处理顺序仍占原来的左侧区域");
        var segmentY = Middle("_btnEditSegmented");
        config.Backend = "rtxvsr";
        PreviewCall(panel, "RefreshUi");
        Check(SameRow("_cmbBackend", "_cmbRtxTarget") && Middle("_cmbRtxQuality") > Middle("_cmbBackend") &&
              Math.Abs(Middle("_btnEditSegmented") - segmentY) <= 1, "RTX 质量独占第二行，切换后端不留空行");
        config.Backend = "ncnn";
        PreviewCall(panel, "RefreshUi");
        Resize(492);
        Check(Middle("_outputScaleHint") > Middle("_cmbTileSize") &&
              Middle("_cmbFactor") > Middle("_cmbInterpBackend"), "极窄窗口中倍率说明和补帧倍率仍可换行");
    }

    private static async Task TestRotatedSegmentsAsync()
    {
        var work=Path.Combine(_root,"rotated");
        Directory.CreateDirectory(work);
        var source=Path.Combine(work,"source.mp4");
        var input=Path.Combine(work,"rotated.mp4");
        await Run(Ffmpeg,["-v","error","-f","lavfi","-i","testsrc2=size=96x64:rate=24","-vf","setsar=16/15","-frames:v","6","-c:v","libx264",source]);
        await Run(Ffmpeg,["-v","error","-display_rotation:v:0","90","-i",source,"-c","copy",input]);
        var media=await VideoMediaProbe.ProbeAsync(Ffprobe,input,true,CancellationToken.None);
        var video=media.Videos.Single();
        Check(video.DisplayWidth==64 && video.DisplayHeight==96 && video.SampleAspectRatio=="16:15","探测非方形像素竖拍源");
        var settings=new EnhancementSettings{SegmentedEnabled=true,SegmentedVideos=[new(){Path=input,Enabled=true,FrameCount=6,Segments=[
            new(){Start=1,End=3,Backend="raw",Model="passthrough"},
            new(){Start=4,End=6,Backend="ffmpeg",Model="neighbor",TargetWidth=64,TargetHeight=96}]}]};
        var plan=typeof(BackendServices).GetMethod("BuildEnhancementPlan",Rgb48Flags)!.Invoke(null,
            [settings,Preset(settings),input,work,"",Ffmpeg,Ffprobe,media,false])!;
        var steps=(List<ExtPluginCommandStep>)plan.GetType().GetField("Steps",Rgb48Flags)!.GetValue(plan)!;
        foreach(var step in steps)await Run(step.ProcessFileName,WindowsArguments.Parse(step.Arguments));
        var output=Path.Combine(work,"enhanced-0.mkv");
        var result=(await VideoMediaProbe.ProbeAsync(Ffprobe,output,true,CancellationToken.None)).Videos.Single();
        Check(result.Width==64 && result.Height==96 && result.Rotation==0 && result.SampleAspectRatio=="15:16" && result.Frames==6,
            "旋转一次，分段拼接保留倒置 SAR 和全部帧");
        Task<string> FrameHash(string path)=>Capture(Ffmpeg,["-v","error","-i",path,"-pix_fmt","gbrp16le","-f","hash","-"]);
        Check(await FrameHash(output)==await FrameHash(Path.Combine(work,"source-0.mkv")),"原画透传和同尺寸段逐像素相同");
        var before=File.ReadAllBytes(input);
        var host=new TestHost();
        using var pipeline=new ExtVideoPipeline(host,()=>Ffmpeg,()=>Ffprobe);
        var context=new ExtPluginPipelineContext{TaskId="protect-input",InputPath=input,OutputPath=Path.Combine(work,".","rotated.mp4"),PresetJson=Preset(settings)};
        var alias = Path.Combine(work,"alias.mp4");
        File.CreateHardLink(alias,input);
        foreach (var path in new[] { context.OutputPath, alias })
        {
            context.OutputPath = path;
            bool rejected=false;
            try { await host.PipelineImpl.Invoke(ExtFFmpegFreeUIPipelineStages.TaskBeforePrepare,context); }
            catch(InvalidOperationException ex) when(ex.Message.Contains("源文件")) { rejected=true; }
            Check(rejected && before.SequenceEqual(File.ReadAllBytes(input)),"拒绝同路径和硬链接覆盖源文件");
        }
    }
}
