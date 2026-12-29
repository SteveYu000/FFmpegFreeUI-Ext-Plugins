Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Drawing
Imports System.IO
Imports System.Windows.Media.Imaging
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI
Imports System.Net.Http
Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private Const TutorialUrl As String = "https://www1.arxchem.top/docs/6-videoenhancer"
        Private Const TutorialApiUrl As String = "https://www1.arxchem.top/api/articles/doc-6-videoenhancer"
        Private Const TutorialImageBaseUrl As String = "https://www1.arxchem.top"

        Private Shared Function ExtTutorialMarkdown() As String
            Using resource = GetType(PluginPanel).Assembly.GetManifestResourceStream("VideoEnhancer.ExtTutorial")
                If resource Is Nothing Then Return "## Ext 版补充" & Environment.NewLine & "请阅读安装包内的 README.md。"
                Using reader As New StreamReader(resource, Encoding.UTF8)
                    Return reader.ReadToEnd()
                End Using
            End Using
        End Function

        Private Shared Function ComposeTutorialMarkdown(original As String, notice As String) As String
            Return "# 使用教程" & Environment.NewLine & Environment.NewLine &
                "原教程作者：ARXChem。[在浏览器打开原教程](" & TutorialUrl & ")。" & Environment.NewLine &
                "原文中的入口和任务方式可能与 Ext 版不同；本页末尾列出对应修改。" & Environment.NewLine & Environment.NewLine &
                notice & Environment.NewLine & Environment.NewLine & original & Environment.NewLine & Environment.NewLine &
                "---" & Environment.NewLine & Environment.NewLine & ExtTutorialMarkdown()
        End Function

        Private _tutorialViewer As MarkDownViewer

        Private Sub EnsureMarkdownPage(page As IExtPage)
            If page Is Nothing OrElse _tutorialViewer IsNot Nothing Then Return
            ' SDK 2.7 暂无 Markdown 查看器。首次选中时挂载，背景跟随该 SDK 页面。
            _tutorialViewer = CreateMarkdownViewer(page.Control)
            page.Control.Controls.Add(_tutorialViewer)
            _tutorialViewer.SetMarkdownImmediate(ComposeTutorialMarkdown("", "正在加载原作者教程；Ext 版补充可先阅读。"))
            LoadOnlineTutorialAsync(_tutorialViewer)
        End Sub

        Private Const MaxTutorialImageBytes As Integer = 20 * 1024 * 1024
        Private Shared ReadOnly TutorialImages As New Regex(
            "!\[(?<alt>[^\]\r\n]*)\]\((?<url>(?:[^()\r\n]|\([^()\r\n]*\))+)\)")
        Private Shared ReadOnly CachedImageName As New Regex("^[0-9a-fA-F]{64}-fit960\.png$")

        Private Async Sub LoadOnlineTutorialAsync(viewer As MarkDownViewer)
            Using handler As New HttpClientHandler With {.AllowAutoRedirect = True, .MaxAutomaticRedirections = 8, .UseCookies = False},
                  client As New HttpClient(handler) With {.Timeout = TimeSpan.FromSeconds(20)}
                client.DefaultRequestVersion = Net.HttpVersion.Version11
                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
                client.DefaultRequestHeaders.UserAgent.ParseAdd("VideoEnhancer/1.0")
                Await LoadTutorialAsync(viewer, client, PortableRuntime.CacheRoot)
            End Using
        End Sub

        Private Shared Async Function LoadTutorialAsync(viewer As MarkDownViewer, client As HttpClient, cacheRoot As String) As Task
            Dim cachePath = Path.Combine(cacheRoot, "Tutorial", "original.md")
            Dim images = Path.Combine(cacheRoot, "TutorialImages")
            ' LakeUI 按文件系统路径读取本地图片。正文只放文件名，安装目录中的空格、中文和括号不参与 Markdown 解析。
            viewer.BasePath = images
            Dim cached = ""
            Try
                If File.Exists(cachePath) Then cached = Await File.ReadAllTextAsync(cachePath, Encoding.UTF8)
                If cached.Length > 0 Then
                    ' 先用已有文件展示缓存，缺图暂时显示链接，不让查看器自行下载原图。
                    Dim local = Await CacheTutorialImagesAsync(Nothing, cached, images)
                    If viewer.IsDisposed Then Return
                    viewer.SetMarkdownImmediate(ComposeTutorialMarkdown(local, "已显示缓存的原教程，正在检查在线内容。"))
                End If
            Catch ex As IOException
                ' 缓存不可读时仍尝试在线读取。
            Catch ex As UnauthorizedAccessException
            End Try
            If viewer.IsDisposed Then Return

            Dim original As String = Nothing
            Try
                Dim response = Await client.GetStringAsync(TutorialApiUrl)
                Using document = JsonDocument.Parse(response)
                    original = document.RootElement.GetProperty("article").GetProperty("content").GetString()
                End Using
            Catch ex As Exception
                ' 接口不可用时，旧缓存中的远程图片仍可独立补齐。
            End Try
            If viewer.IsDisposed Then Return
            Dim online = Not String.IsNullOrWhiteSpace(original)
            If Not online Then original = cached
            Dim markdown = Await CacheTutorialImagesAsync(client, original, images)
            If viewer.IsDisposed Then Return
            Dim notice = If(online, "以下为原作者教程，随后是 Ext 版补充。",
                            If(cached.Length > 0, "在线教程暂时不可用，以下为已缓存的原文。", "在线教程暂时无法加载，可通过上方链接阅读原文。"))
            viewer.SetMarkdownImmediate(ComposeTutorialMarkdown(markdown, notice))
            If Not online Then Return
            Try
                ' 保存原始地址，便于迁移安装目录或在下次打开时重试失败的图片。
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath))
                Await File.WriteAllTextAsync(cachePath, original, New UTF8Encoding(False))
            Catch ex As IOException
            Catch ex As UnauthorizedAccessException
            End Try
        End Function

        Private Shared Async Function CacheTutorialImagesAsync(client As HttpClient, markdown As String,
                                                                cacheDirectory As String) As Task(Of String)
            Dim downloads As New Dictionary(Of String, Task(Of String))(StringComparer.Ordinal)
            Dim urls As New Dictionary(Of String, String)(StringComparer.Ordinal)
            Using limiter As New Threading.SemaphoreSlim(4)
                For Each imageMatch As Match In TutorialImages.Matches(markdown)
                    Dim raw = imageMatch.Groups("url").Value.Trim()
                    Dim url = TutorialLinkTarget(If(raw.StartsWith("/"c), TutorialImageBaseUrl & raw, raw))
                    If url Is Nothing Then Continue For
                    urls(raw) = url
                    If Not downloads.ContainsKey(url) Then
                        downloads(url) = DownloadTutorialImageAsync(client, url, cacheDirectory, limiter)
                    End If
                Next
                Await Task.WhenAll(downloads.Values).ConfigureAwait(False)
                Return TutorialImages.Replace(markdown,
                    Function(m)
                        Dim raw = m.Groups("url").Value.Trim()
                        Dim url As String = Nothing
                        Dim fileName As String
                        If urls.TryGetValue(raw, url) Then
                            fileName = downloads(url).Result
                            If fileName Is Nothing Then
                                Return "[图片暂时无法加载，点击查看原图](" & url.Replace("(", "%28").Replace(")", "%29") & ")"
                            End If
                        Else
                            ' 旧版保存的是绝对路径。只在本插件图片目录内查找原缓存文件，禁止读取作者的 Typora 路径。
                            fileName = Path.GetFileName(raw)
                            If Not CachedImageName.IsMatch(fileName) OrElse Not File.Exists(Path.Combine(cacheDirectory, fileName)) Then
                                Return "*原教程中的这张图片未上传，暂时无法显示。*"
                            End If
                        End If
                        Return "![" & m.Groups("alt").Value & "](" & fileName & ")"
                    End Function)
            End Using
        End Function

        Private Shared Async Function DownloadTutorialImageAsync(client As HttpClient, imageUrl As String,
                                                                  cacheDirectory As String,
                                                                  limiter As Threading.SemaphoreSlim) As Task(Of String)
            Await limiter.WaitAsync().ConfigureAwait(False)
            Try
                Dim fileName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl))) & "-fit960.png"
                Dim imagePath = Path.Combine(cacheDirectory, fileName)
                If File.Exists(imagePath) AndAlso New FileInfo(imagePath).Length > 0 Then Return fileName
                If client Is Nothing Then Return Nothing
                Using deadline As New Threading.CancellationTokenSource(TimeSpan.FromSeconds(20)),
                      response = Await client.GetAsync(imageUrl, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(False)
                    response.EnsureSuccessStatusCode()
                    Dim mediaType = If(response.Content.Headers.ContentType?.MediaType, "")
                    ' 部分文件托管服务返回通用二进制类型，仍需实际解码后才允许写入缓存。
                    If Not mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) AndAlso
                       Not mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase) Then Return Nothing
                    If response.Content.Headers.ContentLength.GetValueOrDefault() > MaxTutorialImageBytes Then Return Nothing
                    Await response.Content.LoadIntoBufferAsync(MaxTutorialImageBytes, deadline.Token).ConfigureAwait(False)
                    Using stream = Await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(False)
                        SaveTutorialImage(stream, imagePath)
                    End Using
                End Using
                Return fileName
            Catch ex As Exception
                Return Nothing
            Finally
                limiter.Release()
            End Try
        End Function

        Private Shared Sub SaveTutorialImage(stream As Stream, imagePath As String)
            ' WIC 读取首帧（含系统已安装的 WebP 解码器），统一输出 LakeUI 可加载的 PNG。
            Dim decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None)
            Dim frame As BitmapSource = decoder.Frames(0)
            If CLng(frame.PixelWidth) * frame.PixelHeight > 40000000 Then Throw New InvalidDataException("图片尺寸过大")
            Dim scale = Math.Min(1.0R, Math.Min(960.0R / frame.PixelWidth, 4096.0R / frame.PixelHeight))
            If scale < 1 Then frame = New TransformedBitmap(frame, New System.Windows.Media.ScaleTransform(scale, scale))
            Dim encoder As New PngBitmapEncoder()
            encoder.Frames.Add(BitmapFrame.Create(frame))
            Directory.CreateDirectory(Path.GetDirectoryName(imagePath))
            Dim temporary = imagePath & "." & Guid.NewGuid().ToString("N") & ".tmp"
            Try
                Using output = File.Create(temporary)
                    encoder.Save(output)
                End Using
                File.Move(temporary, imagePath, True)
            Finally
                File.Delete(temporary)
            End Try
        End Sub

        Private Shared Function TutorialLinkTarget(text As String) As String
            Dim target As Uri = Nothing
            If Not Uri.TryCreate(text, UriKind.Absolute, target) OrElse
               (target.Scheme <> Uri.UriSchemeHttps AndAlso target.Scheme <> Uri.UriSchemeHttp) OrElse
               String.IsNullOrEmpty(target.Host) Then Return Nothing
            Return target.AbsoluteUri
        End Function

        Private Shared Function CreateMarkdownViewer(background As Control) As MarkDownViewer
            Dim surface = Color.FromArgb(40, 220, 220, 220)
            Dim separator = Color.FromArgb(80, 220, 220, 220)
            Dim viewer As New MarkDownViewer With {
                .Dock = DockStyle.Fill, .Margin = Padding.Empty, .Padding = New Padding(12, 10, 12, 12),
                .BackColor = Color.Transparent, .BackColor1 = Color.FromArgb(40, 0, 0, 0), .BackgroundSource = background,
                .BorderSize = 0, .BorderRadius = 10}
            viewer.ScrollBarWidth = 8
            viewer.ScrollBarTrackColor = Color.FromArgb(20, 220, 220, 220)
            viewer.ScrollBarColor = surface
            viewer.ScrollBarHoverColor = Color.FromArgb(120, 220, 220, 220)
            viewer.ForeColor = Color.Silver
            viewer.HeadingColor = Color.Silver
            viewer.HeadingSeparatorColor = separator
            viewer.BoldColor = Color.Silver
            viewer.LinkColor = Color.CornflowerBlue
            viewer.SelectionColor = surface
            viewer.CodeBackColor = MarkdownViewerCore.DefaultMarkdownCodeBackColor
            viewer.CodeBlockForeColor = Color.Silver
            viewer.TableHeaderBackColor = surface
            viewer.TableBorderColor = separator
            viewer.HorizontalRuleColor = separator
            viewer.HorizontalRuleThickness = 2
            AddHandler viewer.LinkClicked,
                Sub(sender, args)
                    Try
                        Dim target = TutorialLinkTarget(args?.LinkText)
                        If target Is Nothing Then Return
                        Process.Start(New ProcessStartInfo With {.FileName = target, .UseShellExecute = True})
                    Catch
                        ' 外部链接无法打开时不影响教程内容。
                    End Try
                End Sub
            Return viewer
        End Function
    End Class
End Namespace
