using System.Drawing;
using System.Drawing.Drawing2D;
using FFmpegFreeUI.Ext.PluginSdk;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Forms;

internal static partial class Program
{
    private static int RunUiProbe()
    {
        string fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".test-tools", "ui-probe-data"));
        Directory.CreateDirectory(fixture);
        CreateInstalledModelFixtures(Path.Combine(fixture, "models"));
        string trtModel=Path.Combine(fixture,"models","PTH","realesr-animevideov3.pth");
        Directory.CreateDirectory(Path.GetDirectoryName(trtModel)!);File.WriteAllBytes(trtModel,[1]);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => File.WriteAllText(Path.Combine(fixture, "ui-probe-error.txt"), e.ExceptionObject.ToString());
        Environment.SetEnvironmentVariable("VIDEOENHANCER_ROOT", fixture);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (!TestUi.IsActualHost)
            throw new InvalidOperationException("请将 VIDEOENHANCER_TEST_HOST 指向 Ext v2.7 宿主输出目录。");
        var context = new AssemblyLoadContext("ui-probe-merged", true);
        context.Resolving += (load, name) => AssemblyLoadContext.Default.Assemblies.FirstOrDefault(assembly => assembly.GetName().Name == name.Name) ??
            (File.Exists(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll")) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll")) : null);
        var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(fixture, "..", "..", "dist", "videoenhancer.ext.3fui.dll")));
        assembly.GetType("VideoEnhancer.BackendServices", true)!.GetMethod("ConfigureRuntime")!.Invoke(null, [fixture]);
        var configType = assembly.GetType("videoenhancer.PluginConfig", true)!;
        var panelType = assembly.GetType("videoenhancer.PluginPanel", true)!;
        object Config()
        {
            var config = Activator.CreateInstance(configType)!;
            configType.GetProperty("AutoCheckUpdates")!.SetValue(config, false);
            return config;
        }
        using var tools = (IDisposable)Activator.CreateInstance(panelType, TestUi.Factory, Config(), true, false)!;
        using var parameters = (IDisposable)Activator.CreateInstance(panelType, TestUi.Factory, Config(), true, true)!;
        Control GetView(object panel) => (Control)panelType.GetProperty("View")!.GetValue(panel)!;
        var toolsView = GetView(tools);
        var parameterView = GetView(parameters);
        var tabs = (IExtTabList)PreviewField(tools, "_tabs")!;
        // 向合并后的 DLL 提交测试帧，不启动队列或读取用户视频。
        var preview = new Bitmap(320,180);
        using(var graphics=Graphics.FromImage(preview))
        using(var brush=new LinearGradientBrush(new Rectangle(0,0,320,180),Color.SteelBlue,Color.Goldenrod,35f))
        {
            graphics.FillRectangle(brush,0,0,320,180);
            graphics.DrawString("Ext 2.7 · Preview",SystemFonts.MessageBoxFont!,Brushes.White,40,70);
        }
        panelType.GetMethod("OnPreviewFrameReady",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(tools,[null,preview]);
        using var form = new Form { Text = "VideoEnhancer UI Probe", AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(1400, 860), MinimumSize = new Size(840, 620),
            BackColor = Color.FromArgb(24, 26, 30), Font = new Font("Microsoft YaHei UI", 10) };
        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(toolsView);
        parameterView.Visible = false;
        content.Controls.Add(parameterView);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, BackColor = Color.FromArgb(45, 48, 54) };
        // 预览模式不访问模型仓库。用已安装的本地测试权重演示分组展开，避免触发真实下载。
        PreviewCall(tools, "RenderDownloadModels",
            """[{"name":"测试权重","path":"ONNX/AniSD-DC-SPAN-92500-fp32-2x.onnx","size":128}]""", "", 0,
            """{"state":"current","installedVersion":"1","latestVersion":"1","mode":"","downloadSize":0,"fullSize":0}""", 0);
        void Button(string text, Action callback)
        {
            var button = new Button { Text = text, Width = 160, Height = 34, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            button.Click += (_, _) => callback();
            actions.Controls.Add(button);
        }
        void SelectPanel(bool parametersSelected)
        {
            toolsView.Visible = !parametersSelected;
            parameterView.Visible = parametersSelected;
            (parametersSelected ? parameterView : toolsView).BringToFront();
        }
        Button("首页", () => { SelectPanel(false); tabs.SelectedIndex = 0; });
        Button("AI 参数", () => SelectPanel(true));
        Button("分段编辑", () =>
        {
            // 用生成的 4 秒视频和独立的准备列表检查行内编辑，不接触用户的文件和队列。
            string video = Path.Combine(fixture, "分段示例.mkv");
            if (!File.Exists(video))
                Task.Run(() => Run(Ffmpeg, ["-v", "error", "-f", "lavfi", "-i",
                    "testsrc2=size=320x180:rate=12:duration=4", "-c:v", "ffv1", "-g", "6", video])).GetAwaiter().GetResult();
            FFmpegFreeUI.My.MyProject.Input = video;
            assembly.GetType("videoenhancer.HostRuntime", true)!.GetProperty("TestAssembly", PreviewFlags)!
                .SetValue(null, typeof(FFmpegFreeUI.My.MyProject).Assembly);
            ((IExtCheckBox)PreviewField(parameters, "_switchSegmentedMode")!).Checked = true;
            PreviewCall(parameters, "OpenSegmentedEditor");
        });
        Button("使用教程", () =>
        {
            SelectPanel(false);
            tabs.SelectedIndex = 6;
            PreviewCall(tools, "EnsureMarkdownPage", PreviewField(tools, "_pageTutorial"));
        });
        form.Controls.Add(content);
        form.Controls.Add(actions);
        Application.Run(form);
        context.Unload();
        return 0;
    }
}
