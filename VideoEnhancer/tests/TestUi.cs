using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using FFmpegFreeUI.Ext.PluginSdk;

// 未指定宿主时只验证页面组合和交互。指定宿主后必须从其作用域取得工厂，加载失败不能回退。
internal static class TestUi
{
    internal static IExtPluginControlFactory Factory { get; }
    internal static Type? HostSettings { get; }
    internal static bool IsActualHost => HostSettings is not null;

    static TestUi()
    {
        var path = Environment.GetEnvironmentVariable("VIDEOENHANCER_TEST_HOST");
        if (string.IsNullOrWhiteSpace(path))
        {
            Factory = new FakeControlFactory();
            return;
        }

        var directory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
        var context = AssemblyLoadContext.Default;
        context.Resolving += (load, name) =>
        {
            string candidate = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(candidate) ? load.LoadFromAssemblyPath(candidate) : null;
        };
        var core = context.LoadFromAssemblyPath(Path.Combine(directory, "FFmpegFreeUI.dll"));
        HostSettings = core.GetType("FFmpegFreeUI.设置_v6", true)!;
        var assembly = context.LoadFromAssemblyPath(Path.Combine(directory, "FFmpegFreeUI.Ext.PluginHost.dll"));
        var bridge = assembly.GetType("FFmpegFreeUI.Ext插件扩展宿主", true)!;
        var createScope = bridge.GetMethod("创建插件作用域", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        var host = (IExtFFmpegFreeUIHost)createScope.Invoke(null, ["videoenhancer-ui-test", "界面测试"])!;
        using var scope = (IDisposable)host;
        if (host.ApiVersion < new Version(2, 7) || host.ControlFactory is not { } factory)
            throw new NotSupportedException("界面测试需要 Ext 2.7 或更高版本的主题控件服务。");
        Factory = factory;
    }
}
