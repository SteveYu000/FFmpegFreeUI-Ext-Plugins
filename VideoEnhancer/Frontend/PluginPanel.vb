Imports System
Imports System.Diagnostics
Imports System.Linq
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports VideoEnhancer

Namespace videoenhancer

    ' 直接将 SDK 生成的底板交给宿主。控制器与根控件同寿命，避免原生容器阻隔主题及背景映射。
    Public Partial Class PluginPanel
        Implements IDisposable

        Private ReadOnly _ui As IExtPluginControlFactory
        Private _config As PluginConfig
        Private _uiReady As Boolean
        Private _updateCheckBusy As Boolean
        Private _disposed As Boolean
        Private ReadOnly _tabs As IExtTabList
        Private ReadOnly _pageUpscale As IExtPage
        Private ReadOnly _pageSegmented As IExtPage
        Private ReadOnly _pageHome As IExtPage
        Private ReadOnly _pagePreview As IExtPage
        Private ReadOnly _pageModelManagement As IExtPage
        Private ReadOnly _pageDownloader As IExtPage
        Private ReadOnly _pageConverter As IExtPage
        Private ReadOnly _pageImporter As IExtPage
        Private ReadOnly _pageTutorial As IExtPage
        ' 工具窗口与各参数窗口共享模型目录，不持有特定窗口的控件或预设。
        Private Shared Event ModelCatalogChanged()
        Private Shared Event BackendUpdating()

        Public ReadOnly Property View As Control

        Private NotInheritable Class ModelImportResponse
            Public Property Success As Boolean
            Public Property Source As String = ""
            Public Property Id As String = ""
            Public Property InstalledPath As String = ""
            Public Property Task As String = ""
            Public Property Architecture As String = ""
            Public Property Purpose As String = ""
            Public Property Scale As Integer
            Public Property Backends As String() = Array.Empty(Of String)()
            Public Property [Error] As String = ""
        End Class

        Public Sub New(ui As IExtPluginControlFactory, config As PluginConfig,
                       Optional previewOnly As Boolean = False, Optional parameterMode As Boolean = False)
            ArgumentNullException.ThrowIfNull(ui)
            _ui = ui
            _config = If(config, New PluginConfig())
            _parameterMode = parameterMode
            Try
                If parameterMode Then
                    _pageUpscale = CreatePage("视频参数 | AI增强")
                    View = _pageUpscale.Control
                    _pageSegmented = CreatePage("分段超分")
                    BuildOfficialUpscalePage()
                    BuildOfficialSegmentedPage()
                    _uiReady = True
                    RefreshUi()
                    AddHandler ModelCatalogChanged, AddressOf RefreshModels
                    AddHandler TensorRtEngineBuilt, AddressOf OnTensorRtEngineBuilt
                    AddHandler BackendUpdating, AddressOf CancelModelQueries
                    AddHandler _config.Saved, AddressOf OnConfigurationSaved
                Else
                    _tabs = _ui.CreateTabList()
                    View = _tabs.Control
                    _pageHome = CreatePage("首页")
                    _pagePreview = CreatePage("实时预览")
                    _pageModelManagement = CreatePage("模型管理")
                    _pageDownloader = CreatePage("模型下载")
                    _pageConverter = CreatePage("模型转换")
                    _pageImporter = CreatePage("模型导入")
                    _pageTutorial = CreatePage("使用教程")
                    BuildHomePage()
                    BuildOfficialPreviewPage()
                    BuildModelManagementPage()
                    BuildOfficialModelDownloadPage()
                    BuildOfficialConverterPage()
                    BuildOfficialImporterPage()
                    For Each page In ToolPages()
                        _tabs.AddPage(page.Control.AccessibleName, page)
                    Next
                    _tabs.SelectedIndex = 0
                    _uiReady = True
                    If Not previewOnly Then
                        AddHandler _tabs.SelectedIndexChanged, AddressOf OnTabChanged
                        If View.IsHandleCreated Then
                            StartToolServices(View, EventArgs.Empty)
                        Else
                            AddHandler View.HandleCreated, AddressOf StartToolServices
                        End If
                    End If
                End If
                AddHandler View.Disposed, Sub() Dispose()
            Catch
                Dispose()
                Throw
            End Try
        End Sub

        Private Function CreatePage(title As String) As IExtPage
            Return _ui.CreatePage(New ExtPageOptions With {.AccessibleName = title})
        End Function

        Private Function ToolPages() As IExtPage()
            Return {_pageHome, _pagePreview, _pageModelManagement, _pageDownloader,
                    _pageConverter, _pageImporter, _pageTutorial}
        End Function

        Private Function SelectedToolPage() As IExtPage
            Dim pages = ToolPages()
            Dim index = _tabs.SelectedIndex
            Return If(index >= 0 AndAlso index < pages.Length, pages(index), Nothing)
        End Function

        Private Sub StartToolServices(sender As Object, e As EventArgs)
            RemoveHandler View.HandleCreated, AddressOf StartToolServices
            If _config.AutoCheckUpdates Then StartAutomaticUpdateCheck()
            StartPreviewEngine()
        End Sub

        Public ReadOnly Property IsEnabled As Boolean
            Get
                Return _config.Enabled
            End Get
        End Property

        Private ReadOnly Property IsDisposed As Boolean
            Get
                Return _disposed OrElse View Is Nothing OrElse View.IsDisposed
            End Get
        End Property

        Private ReadOnly Property Disposing As Boolean
            Get
                Return View IsNot Nothing AndAlso View.Disposing
            End Get
        End Property

        Private ReadOnly Property IsHandleCreated As Boolean
            Get
                Return View.IsHandleCreated
            End Get
        End Property

        Private Sub BeginInvoke(callback As Action)
            View.BeginInvoke(callback)
        End Sub

        Private Async Sub StartAutomaticUpdateCheck()
            Await Task.Delay(1500)
            If IsDisposed Then Return
            Await CheckForUpdatesAsync(True)
        End Sub

        Private Async Sub OnCheckUpdates(sender As Object, e As EventArgs)
            Await CheckForUpdatesAsync(False)
        End Sub

        Private Async Function CheckForUpdatesAsync(silent As Boolean) As Task
            If _updateCheckBusy Then Return
            _updateCheckBusy = True
            _btnCheckUpdates.Enabled = False
            Try
                _availableUpdate = Await PluginUpdater.FetchLatestManifestAsync()
                If IsDisposed Then Return
                _btnZipUpdate.Enabled = PluginUpdater.HasUpdate(_availableUpdate)
                If _availableUpdate Is Nothing Then
                    ShowStatus("尚未发布 Ext 版本的 ZIP 安装包。当前版本 v" & PluginUpdater.CurrentVersion, False)
                ElseIf PluginUpdater.HasUpdate(_availableUpdate) Then
                    ShowStatus("可更新至 v" & _availableUpdate.Version & "；ZIP 大小 " & FormatDownloadSize(_availableUpdate.Package.Size), False)
                ElseIf Not silent Then
                    ShowStatus("当前已是最新 Ext 版本 v" & PluginUpdater.CurrentVersion, False)
                End If
            Catch ex As Exception
                If Not silent Then ShowStatus("检查更新失败：" & ex.Message, True)
            Finally
                _updateCheckBusy = False
                If Not IsDisposed Then _btnCheckUpdates.Enabled = True
            End Try
        End Function

        Private Async Sub OnDownloadPluginUpdate(sender As Object, e As EventArgs)
            If _availableUpdate Is Nothing Then Await CheckForUpdatesAsync(False)
            If IsDisposed OrElse _availableUpdate Is Nothing Then Return
            _btnZipUpdate.Enabled = False
            Try
                Dim package = Await PluginUpdater.DownloadPackageAsync(_availableUpdate, Sub(percent) ShowStatus("正在下载 ZIP：" & percent & "%", False))
                If IsDisposed Then Return
                ShowStatus("已校验 ZIP：" & package & "。关闭宿主后解压到 Plugin 目录即可更新。", False)
                System.Diagnostics.Process.Start(New ProcessStartInfo("explorer.exe", "/select," & Microsoft.VisualBasic.ChrW(34) & package & Microsoft.VisualBasic.ChrW(34)) With {.UseShellExecute = True})
            Catch ex As Exception
                ShowStatus("下载更新失败：" & ex.Message, True)
            Finally
                If Not IsDisposed Then _btnZipUpdate.Enabled = True
            End Try
        End Sub

        Private Sub ShowStatus(text As String, error_ As Boolean)
            If error_ Then Trace.WriteLine("[VideoEnhancer] " & text)
            If Not _uiReady OrElse IsDisposed OrElse Disposing Then Return
            If View.InvokeRequired Then
                Try
                    View.BeginInvoke(New Action(Sub() ShowStatus(text, error_)))
                Catch ex As InvalidOperationException
                    ' 窗口可能在后台任务结束时已经关闭。
                End Try
                Return
            End If
            If _parameterMode Then
                If error_ Then ShowInfo(View, text, "AI 参数")
                Return
            End If
            _homeMessage.Tone = If(error_, ExtControlTone.Danger, ExtControlTone.Secondary)
            _homeMessage.Text = text
        End Sub

        Private Sub CancelModelQueries()
            _pendingModelMenu = Nothing
            CloseModelMenu()
            _upscaleQuery?.Cancel()
            _interpQuery?.Cancel()
            _segmentQuery?.Cancel()
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If _disposed Then Return
            _disposed = True
            RemoveHandler ModelCatalogChanged, AddressOf RefreshModels
            RemoveHandler TensorRtEngineBuilt, AddressOf OnTensorRtEngineBuilt
            RemoveHandler BackendUpdating, AddressOf CancelModelQueries
            RemoveHandler _config.Saved, AddressOf OnConfigurationSaved
            RemoveHandler EnhancementTaskRegistry.Changed, AddressOf OnManagedTaskChanged
            If _parameterContext IsNot Nothing Then RemoveHandler _parameterContext.StateRestored, AddressOf OnPresetStateRestored
            _modelLifetime.Cancel()
            CancelModelQueries()
            _modelLifetime.Dispose()
            If _tabs IsNot Nothing Then
                RemoveHandler _tabs.SelectedIndexChanged, AddressOf OnTabChanged
                CloseUserModelContextMenu()
                CloseDownloadModelContextMenu()
                CancelModelConversion()
                For Each cancellation In _downloadCancellations.Values.ToArray()
                    cancellation.Cancel()
                Next
                _engine?.Dispose()
                If _picPreview IsNot Nothing AndAlso Not _picPreview.IsDisposed Then _picPreview.Source = Nothing
                PreviewPictureSource.Release(_lastPreviewImage)
                _lastPreviewImage = Nothing
            End If
            If View IsNot Nothing AndAlso Not View.IsDisposed AndAlso Not View.Disposing Then View.Dispose()
            _pageSegmented?.Control.Dispose()
            ' 导航会释放已注册的子页。构造中途失败时也需释放尚未挂载的页面。
            For Each page In ToolPages()
                If page IsNot Nothing AndAlso Not page.Control.IsDisposed Then page.Control.Dispose()
            Next
        End Sub
    End Class
End Namespace
