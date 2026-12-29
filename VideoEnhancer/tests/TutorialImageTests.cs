using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using LakeUI;

internal static partial class Program
{
    private sealed class TutorialHandler : HttpMessageHandler
    {
        public string? Article;
        public readonly List<string> Requests = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri.AbsoluteUri);
            if (uri.AbsolutePath.StartsWith("/api/"))
                return Task.FromResult(Article is null ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) :
                    new HttpResponseMessage { Content = new StringContent(JsonSerializer.Serialize(new { article = new { content = Article } })) });
            if (uri.AbsolutePath == "/missing") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            string ext = Path.GetExtension(uri.AbsolutePath);
            using var buffer = new MemoryStream();
            using var image = new Bitmap(24, 16);
            using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.Red);
            image.Save(buffer, ext switch { ".jpg" => ImageFormat.Jpeg, ".gif" => ImageFormat.Gif,
                ".bmp" => ImageFormat.Bmp, _ => ImageFormat.Png });
            var response = new HttpResponseMessage();
            response.Content = ext switch
            {
                ".bad" => new ByteArrayContent([1, 2, 3]),
                ".webp" => new ByteArrayContent(Convert.FromBase64String("UklGRjAAAABXRUJQVlA4ICQAAABwAQCdASoQAAwAD8D+JaACdAFAAAD+y7XJ+sg/FDzW9gyoAAA=")),
                ".chunked" => new StreamContent(new MemoryStream(new byte[20 * 1024 * 1024 + 1])),
                _ => new ByteArrayContent(buffer.ToArray())
            };
            if (ext == ".large") response.Content.Headers.ContentLength = 21 * 1024 * 1024;
            if (ext == ".chunked") response.Content.Headers.ContentLength = null;
            response.Content.Headers.ContentType = new(ext switch
            {
                ".html" => "text/html", ".jpg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp",
                ".webp" => "image/webp", _ when uri.Host == "modelscope.cn" => "application/octet-stream", _ => "image/png"
            });
            return Task.FromResult(response);
        }
    }

    private static void TestTutorialImages()
    {
        // LakeUI 解码完成后会投递到 WinForms 消息循环，普通线程池上下文不会刷新布局。
        using var loop = new ApplicationContext();
        using var control = new Control();
        _ = control.Handle;
        Task? test = null;
        control.BeginInvoke(async () =>
        {
            test = TestTutorialViewerAsync();
            try { await test; }
            catch { /* 在消息循环结束后由测试入口报告异常。 */ }
            finally { loop.ExitThread(); }
        });
        Application.Run(loop);
        test!.GetAwaiter().GetResult();
    }

    private static async Task TestTutorialViewerAsync()
    {
        string root = Path.Combine(_root, "FFmpegFreeUI API Extended 测试");
        string folder = Path.Combine(root, "TutorialImages");
        string cache = Path.Combine(root, "Tutorial", "original.md");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        const string model = "https://modelscope.cn/datasets/ARXChem/Pictures-Share/resolve/master/Blog/articles/doc-6-videoenhancer/external/7e9609d4955544158185d4d90eb4614a.png";
        const string source = "![示例](/media/test.png)\n\n![模型](" + model + ")";
        var handler = new TutorialHandler();
        using var client = new HttpClient(handler);
        using var window = new Form { ClientSize = new Size(800, 600) };
        using var viewer = new MarkDownViewer { Dock = DockStyle.Fill };
        window.Controls.Add(viewer);
        _ = window.Handle;
        _ = viewer.Handle;

        Task Load() => (Task)CallFrontend("PluginPanel", "LoadTutorialAsync", viewer, client, root)!;

        // 检查布局实际使用的 ImageObj，文件存在、Markdown 已改写或已排队加载均不足以证明没有占位符。
        IEnumerable<Bitmap> RenderedImages()
        {
            var lines = (IEnumerable)typeof(MarkdownViewerCore).GetField("_visualLines", PreviewFlags)!.GetValue(viewer)!;
            foreach (object line in lines)
                foreach (object fragment in (IEnumerable)PreviewField(line, "Fragments")!)
                    if (PreviewField(fragment, "ImageObj") is Bitmap image) yield return image;
        }

        async Task WaitForImages(int count)
        {
            for (int i = 0; i < 200 && RenderedImages().Count() != count; i++) await Task.Delay(20);
            Check(RenderedImages().Count() == count, $"教程已绘制 {RenderedImages().Count()} 张，预期 {count} 张");
        }

        File.WriteAllText(cache, source);
        await Load();
        Check(viewer.BasePath == folder && handler.Requests.Contains(model) &&
            handler.Requests.Contains("https://www1.arxchem.top/media/test.png"), "原文接口不可用时也补齐旧缓存和 ModelScope 图片");
        var files = Directory.GetFiles(folder, "*.png");
        Check(files.Length == 2 && files.All(f => viewer.Text.Contains("](" + Path.GetFileName(f) + ")")), "教程使用相对图片文件名");
        await WaitForImages(2);
        Check(RenderedImages().All(b => b.Size == new Size(24, 16) && b.GetPixel(4, 4).R > 240),
            "LakeUI 实际解码并布局了含空格及中文目录中的位图");
        File.WriteAllText(cache, $"![旧缓存]({files[0].Replace('\\', '/')})");
        await Load();
        Check(viewer.Text.Contains($"![旧缓存]({Path.GetFileName(files[0])})") && !viewer.Text.Contains(root),
            "兼容旧版含空格和中文的绝对路径");
        await WaitForImages(1);

        handler.Article = source + "\n\n![重复](" + model + ")\n\n![不同](" + model + "?v=2)\n\n[原图](" + model + ")\n\n" +
            "![JPG](/other/test.jpg)\n\n![BMP](http://example.org/a.bmp)\n\n![GIF](https://example.org/a.gif)\n\n" +
            @"![本地](C:\Users\作者\Typora 图片.png)" + "\n\n![失败](/missing)";
        await Load();
        Check(File.ReadAllText(cache) == handler.Article && !viewer.Text.Contains("C:\\Users") &&
            viewer.Text.Contains("这张图片未上传") && viewer.Text.Contains("](https://www1.arxchem.top/missing)"),
            "保存可重试原文，屏蔽作者路径并保留失败图片链接");
        Check(handler.Requests.Count(x => x == model) == 1 && handler.Requests.Contains(model + "?v=2") &&
            handler.Requests.Contains("http://example.org/a.bmp") && viewer.Text.Contains("[原图](" + model + ")") &&
            Regex.Matches(viewer.Text, @"!\[.*?\]\([0-9A-F]{64}-fit960\.png\)").Count == 7, "复用缓存，完整匹配图片，不替换普通链接");
        await WaitForImages(7);
        Check(RenderedImages().All(b => b.Width == 24 && b.Height == 16), "PNG/JPEG/GIF/BMP 均由查看器加载");

        string Rewrite(string markdown) => ((Task<string>)CallFrontend("PluginPanel", "CacheTutorialImagesAsync",
            client, markdown, folder)!).GetAwaiter().GetResult();
        foreach (string ext in new[] { "html", "bad", "large", "chunked" })
            Check(Rewrite($"![错误](/bad.{ext})") == $"[图片暂时无法加载，点击查看原图](https://www1.arxchem.top/bad.{ext})",
                "拒绝非图片、无法解码和过大的响应 " + ext);
        string webp = Rewrite("![WebP](/test.webp)");
        Check(webp.Contains("-fit960.png)") || webp == "[图片暂时无法加载，点击查看原图](https://www1.arxchem.top/test.webp)",
            "根据系统解码器将 WebP 转为 PNG 或提供原图链接");
        string twice = Rewrite("![甲](/same.png) ![乙](https://www1.arxchem.top/same.png)");
        Check(handler.Requests.Count(x => x.EndsWith("/same.png")) == 1 && twice.Contains("![甲]") && twice.Contains("![乙]"),
            "同一批相对和绝对地址去重，分别保留图片说明");
    }
}
