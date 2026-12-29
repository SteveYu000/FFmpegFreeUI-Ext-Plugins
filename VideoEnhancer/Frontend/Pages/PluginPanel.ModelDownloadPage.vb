Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports VideoEnhancer
Imports UltraDetailListView = LakeUI.UltraDetailListView

Namespace videoenhancer

    Public Partial Class PluginPanel

        ' ── 模型下载页 ──
        Private Const DownloadActionColumn As Integer = 3
        Private Const DownloadHeaderPrefix As String = "header:"
        Private Const BackendDownloadPath As String = "Backend/update"
        Private _downloadList As IExtTable
        Private _downloadClickCount As Integer
        Private _downloadSelectionBeforeClick As String
        Private _btnRefreshDownloads As IExtButton
        Private _btnDownloadAll As IExtButton
        Private _btnCleanArchives As IExtButton
        Private _btnDownloadSelected As IExtButton
        Private _downloadMessage As IExtLabel
        Private _downloadsLoaded As Boolean = False
        Private _downloadsLoading As Boolean = False
        Private _downloadOnline As Boolean = True
        Private _downloadMaintenanceBusy As Boolean
        Private ReadOnly _downloadCoordinator As New ModelDownloadCoordinator()
        Private _downloadActionsEnabled As Boolean = True
        Private _downloadAllBusy As Boolean = False
        Private _activeDownloadGroups As Integer
        Private _downloadAllStopRequested As Boolean = False
        Private ReadOnly _downloadCancellations As New Dictionary(Of String, DownloadCancellationRequest)(StringComparer.OrdinalIgnoreCase)
        ' 以资源相对路径或分组键定位，进度不依赖当前的显示行号。
        Private ReadOnly _downloadRows As New OrderedDictionary(Of String, DownloadListRow)(StringComparer.OrdinalIgnoreCase)
        Private ReadOnly _collapsedDownloadGroups As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Private _downloadModelContextMenu As IExtPopupMenu

        Private NotInheritable Class DownloadModelEntry
            Public Property Name As String
            Public Property RelativePath As String
            Public Property Size As Long
            Public Property Sha256 As String = ""
            Public Property Installed As Boolean
            Public Property StatusText As String = ""
            Public Property ActionText As String = ""
            Public Property IsBackend As Boolean
            Public Property ForceBackendFull As Boolean
            Public Property BackendFullSize As Long
            Public Property BackendBusyProcess As BackendProcessIdentity
            Public Property BackendBusyName As String = ""
        End Class
        Private NotInheritable Class BackendDownloadStatus
            Public Property State As String = ""
            Public Property InstalledVersion As String = ""
            Public Property LatestVersion As String = ""
            Public Property Mode As String = ""
            Public Property DownloadSize As Long
            Public Property FullSize As Long
        End Class

        Private NotInheritable Class DownloadListRow
            Public Property Entry As DownloadModelEntry
            Public Property Category As String
            Public Property BatchPaths As List(Of String)
            Public Property Status As String
            Public Property ActionText As String
            Public Property StatusTone As ExtControlTone
            Public Property ActionTone As ExtControlTone

            Public ReadOnly Property Key As String
                Get
                    Return If(Entry?.RelativePath, "group:" & Category)
                End Get
            End Property

            Public Function ToTableRow(enabled As Boolean) As ExtTableRow
                Dim title = If(Entry Is Nothing, "本组资源", Entry.Name)
                Dim size = If(Entry Is Nothing, BatchPaths.Count & " 个文件", If(Entry.Size > 0, FormatDownloadSize(Entry.Size), "-"))
                Return New ExtTableRow(Key, {title, size, Status, ActionText}) With {
                    .CellTones = New Dictionary(Of Integer, ExtControlTone) From {
                        {0, If(Entry Is Nothing, ExtControlTone.Primary, ExtControlTone.Default)},
                        {2, StatusTone},
                        {DownloadActionColumn, If(enabled, ActionTone, ExtControlTone.Secondary)}
                    }
                }
            End Function
        End Class

        Private NotInheritable Class DownloadExecutionResult
            Public Property ExitCode As Integer = -1
            Public Property Errors As String = ""
            Public Property Cancelled As Boolean

            Public ReadOnly Property Outcome As ModelDownloadCoordinator.ItemOutcome
                Get
                    If ExitCode = 0 Then Return ModelDownloadCoordinator.ItemOutcome.Succeeded
                    If Cancelled Then Return ModelDownloadCoordinator.ItemOutcome.Cancelled
                    If Errors.Contains("NO_NETWORK|") Then Return ModelDownloadCoordinator.ItemOutcome.Offline
                    If Errors.Contains("AUTH_REQUIRED|") Then Return ModelDownloadCoordinator.ItemOutcome.AuthenticationRequired
                    Return ModelDownloadCoordinator.ItemOutcome.Failed
                End Get
            End Property
        End Class

        Private Sub BuildOfficialModelDownloadPage()
            Dim root = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(20)})
            Dim header = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            Dim title = _ui.CreateLabel("模型资源库", New ExtLabelOptions With {
                .FontSizeInPoints = 13, .ForeColor = System.Drawing.Color.Silver
            })
            header.Add(title, options:=New ExtLayoutItemOptions With {.MinimumWidth = 110})
            header.Add(_ui.CreateLabel("从 ModelScope 获取模型与后端组件", New ExtLabelOptions With {
                .Tone = ExtControlTone.Secondary
            }), 1, New ExtLayoutItemOptions With {.MinimumWidth = 230})
            _btnRefreshDownloads = _ui.CreateButton("刷新资源")
            _btnCleanArchives = _ui.CreateButton("清理压缩包")
            _btnDownloadAll = _ui.CreateButton("下载全部")
            _btnDownloadAll.Enabled = False
            AddHandler _btnDownloadAll.Click, AddressOf OnDownloadAllClick
            AddHandler _btnCleanArchives.Click, AddressOf OnCleanDownloadArchives
            AddHandler _btnRefreshDownloads.Click, Sub() LoadDownloadModels(True)
            header.Add(_btnRefreshDownloads)
            header.Add(_btnCleanArchives)
            header.Add(_btnDownloadAll)
            root.Add(header)

            _btnDownloadSelected = _ui.CreateButton("操作所选", New ExtButtonOptions With {.Tone = ExtControlTone.Primary})
            _btnDownloadSelected.Enabled = False
            AddHandler _btnDownloadSelected.Click, Sub() ExecuteDownloadAction(_downloadList.SelectedKeys.FirstOrDefault())
            _downloadList = _ui.CreateTable({
                New ExtTableColumn("资源名称", 260, Fill:=True),
                New ExtTableColumn("大小", 110),
                New ExtTableColumn("状态", 130),
                New ExtTableColumn("操作", 138)
            })
            _downloadMessage = _ui.CreateLabel(DownloadListHint())
            ' SDK 2.7 只在双击时提供列号。宿主表格还公开了单击事件，它会处理拖动列宽及横向滚动。
            Dim nativeList = TryCast(_downloadList.Control, UltraDetailListView)
            AddHandler _downloadList.Control.MouseDown, AddressOf OnDownloadListMouseDown
            If nativeList IsNot Nothing Then
                nativeList.AllowSmoothScroll = True
                nativeList.AllowColumnResize = True
                nativeList.AllowDragReorder = False
                nativeList.HeaderHeight = 36
                nativeList.ItemPadding = New Padding(10, 5, 8, 5)
                nativeList.ItemSpacing = 2
                nativeList.ContentPadding = New Padding(0, 4, 0, 4)
                nativeList.ScrollBarWidth = 8
                AddHandler nativeList.ItemClick, AddressOf OnDownloadListItemClick
            Else
                AddHandler _downloadList.RowDoubleClick, Sub(sender, e) HandleDownloadCell(e.Row, e.ColumnIndex)
            End If
            AddHandler _downloadList.SelectionChanged, Sub() UpdateSelectedDownloadAction()
            AddHandler _downloadList.Control.MouseUp, AddressOf OnDownloadListMouseUp
            AddHandler _downloadList.Control.KeyDown,
                Sub(sender, e)
                    If e.KeyCode <> Keys.Enter OrElse e.Modifiers <> Keys.None Then Return
                    e.SuppressKeyPress = True
                    If _btnDownloadSelected.Enabled Then ExecuteDownloadAction(_downloadList.SelectedKeys.FirstOrDefault())
                End Sub
            root.Add(_downloadList, 1, New ExtLayoutItemOptions With {.MinimumHeight = 140})

            Dim footer = _ui.CreateHorizontalLayout()
            footer.Add(_downloadMessage, 1)
            footer.Add(_btnDownloadSelected, options:=New ExtLayoutItemOptions With {.Width = 150})
            root.Add(footer)
            _pageDownloader.SetLayout(root)
        End Sub

        Private Function DownloadListHint() As String
            Dim gesture = If(TypeOf _downloadList.Control Is UltraDetailListView, "单击", "双击")
            Return gesture & "标题展开或折叠，" & gesture & "操作列执行。"
        End Function

        Private Sub ShowDownloadStatus(text As String, isError As Boolean)
            If IsDisposed OrElse Disposing Then Return
            _downloadMessage.Tone = If(isError, ExtControlTone.Danger, ExtControlTone.Secondary)
            _downloadMessage.Text = text
            _downloadMessage.ToolTip = text
            ShowStatus(text, isError)
        End Sub

        Private Shared Function CaptureBackendResult(request As BackendRequest, timeout As Integer) As Tuple(Of Integer, String, String)
            Using job = BackendServiceJob.Start(request)
                Dim output = job.Output.ReadToEndAsync()
                Dim errors = job.Error.ReadToEndAsync()
                If Not job.Wait(timeout) Then
                    job.Cancel()
                    Throw New TimeoutException("后台服务操作超时")
                End If
                Return Tuple.Create(job.ResultCode, output.GetAwaiter().GetResult(), errors.GetAwaiter().GetResult())
            End Using
        End Function

        Private Sub AddDownloadMessage(title As String, detail As String, tone As ExtControlTone)
            _downloadList.SetRows({New ExtTableRow("notice", {title, "", "", ""}) With {
                .CellTones = New Dictionary(Of Integer, ExtControlTone) From {{0, tone}},
                .Details = {New ExtTableDetail(detail, ExtControlTone.Secondary)}
            }})
        End Sub

        Private ReadOnly Property DownloadListBusy As Boolean
            Get
                Return _downloadsLoading OrElse _downloadMaintenanceBusy OrElse _downloadAllBusy OrElse
                    _downloadCoordinator.ActiveCount > 0 OrElse _activeDownloadGroups > 0
            End Get
        End Property

        Private Async Sub LoadDownloadModels(force As Boolean)
            If DownloadListBusy OrElse (_downloadsLoaded AndAlso Not force) Then Return
            _downloadsLoading = True
            _downloadActionsEnabled = False
            CloseDownloadModelContextMenu()
            _downloadRows.Clear()
            AddDownloadMessage("正在同步模型资源…", "请稍候", ExtControlTone.Secondary)
            UpdateDownloadUtilityButtons()
            Dim stdout = ""
            Dim stderr = ""
            Dim exitCode = -1
            Dim backendStdout = ""
            Dim backendExitCode = -1
            Try
                Await Task.Run(
                    Sub()
                        Dim catalog = CaptureBackendResult(New BackendRequest(BackendAction.ListDownloadModels), 45000)
                        exitCode = catalog.Item1
                        stdout = catalog.Item2
                        stderr = catalog.Item3
                        Dim status = CaptureBackendResult(New BackendRequest(BackendAction.BackendStatus), 45000)
                        backendExitCode = status.Item1
                        backendStdout = status.Item2
                        If backendExitCode <> 0 Then stderr &= Environment.NewLine & status.Item3
                    End Sub)
            Catch ex As Exception
                stderr = ex.Message
            End Try
            If Not IsDisposed AndAlso Not Disposing Then RenderDownloadModels(stdout, stderr, exitCode, backendStdout, backendExitCode)
        End Sub

        Private Sub RenderDownloadModels(stdout As String, stderr As String, exitCode As Integer,
                                         backendStdout As String, backendExitCode As Integer)
            _downloadsLoading = False
            _downloadActionsEnabled = True
            _downloadRows.Clear()
            Try
                If exitCode <> 0 OrElse String.IsNullOrWhiteSpace(stdout) Then
                    _downloadsLoaded = False
                    If stderr.Contains("NO_NETWORK|", StringComparison.Ordinal) Then
                        _downloadOnline = False
                        ShowOfflineDownloadStatus()
                    ElseIf stderr.Contains("AUTH_REQUIRED|", StringComparison.Ordinal) Then
                        _downloadOnline = True
                        AddDownloadMessage("模型仓库需要认证", "设置 ModelScope 令牌后重启 3FUI", ExtControlTone.Danger)
                        ShowDownloadStatus("私有模型仓库需要有效令牌，请设置 VIDEOENHANCER_MODELSCOPE_TOKEN 或 MODELSCOPE_API_TOKEN 后重启 3FUI。", True)
                    Else
                        _downloadOnline = True
                        AddDownloadMessage("模型列表读取失败", "点击右上角刷新资源重试", ExtControlTone.Danger)
                        ShowDownloadStatus(BackendErrorMessage(stderr, "模型列表读取失败"), True)
                    End If
                    Return
                End If

                Try
                    Dim entries As New List(Of DownloadModelEntry)()
                    Dim backendStatus As BackendDownloadStatus = Nothing
                    If backendExitCode = 0 AndAlso Not String.IsNullOrWhiteSpace(backendStdout) Then
                        Using backendDocument = JsonDocument.Parse(backendStdout.Trim())
                            Dim root = backendDocument.RootElement
                            backendStatus = New BackendDownloadStatus With {
                                .State = root.GetProperty("state").GetString(),
                                .InstalledVersion = root.GetProperty("installedVersion").GetString(),
                                .LatestVersion = root.GetProperty("latestVersion").GetString(),
                                .Mode = root.GetProperty("mode").GetString(),
                                .DownloadSize = root.GetProperty("downloadSize").GetInt64(),
                                .FullSize = root.GetProperty("fullSize").GetInt64()
                            }
                        End Using
                    End If
                    Using document = JsonDocument.Parse(stdout.Trim())
                        For Each item In document.RootElement.EnumerateArray()
                            Dim name = item.GetProperty("name").GetString()
                            Dim relativePath = item.GetProperty("path").GetString()
                            If String.IsNullOrWhiteSpace(relativePath) Then Throw New FormatException("资源缺少相对路径")
                            If DownloadCategory(relativePath).Equals("Backend", StringComparison.OrdinalIgnoreCase) Then Continue For
                            Dim size = item.GetProperty("size").GetInt64()
                            Dim hashElement As JsonElement
                            Dim remoteHash = If(item.TryGetProperty("sha256", hashElement), hashElement.GetString(), "")
                            Dim entry = New DownloadModelEntry With {
                                .Name = If(name, relativePath), .RelativePath = If(relativePath, ""), .Size = size, .Sha256 = If(remoteHash, ""),
                                .Installed = DownloadInstallStatus.IsDownloadInstalled(If(relativePath, ""), ResolveCoreRoot(), If(remoteHash, ""))
                            }
                            Dim componentFile = DownloadInstallStatus.ComponentCoreFile(ResolveCoreRoot(), entry.RelativePath)
                            If Not entry.Installed AndAlso Not String.IsNullOrEmpty(componentFile) AndAlso File.Exists(componentFile) Then
                                Dim marker = DownloadInstallStatus.ComponentArchiveMarkerPath(ResolveCoreRoot(), entry.RelativePath)
                                entry.StatusText = If(File.Exists(marker), "可更新", "版本待核验")
                                entry.ActionText = "更新组件"
                            End If
                            entries.Add(entry)
                        Next
                    End Using
                    Dim backendEntry = New DownloadModelEntry With {
                        .Name = "Backend 后端", .RelativePath = BackendDownloadPath, .IsBackend = True
                    }
                    ApplyBackendDownloadStatus(backendEntry, backendStatus)
                    entries.Add(backendEntry)
                    Dim categoryOrder = New String() {"Plugin", "Backend", "BasicVSR++", "Bin", "ONNX", "Param-Bin", "FlashVSR", "Frame-Interpolation", "RIFE", "PTH", "TensorRT-Default"}
                    For Each group In entries.GroupBy(Function(entry) DownloadCategory(entry.RelativePath), StringComparer.OrdinalIgnoreCase).
                            OrderBy(Function(value)
                                        Dim index = Array.FindIndex(categoryOrder, Function(name) name.Equals(value.Key, StringComparison.OrdinalIgnoreCase))
                                        Return If(index < 0, Integer.MaxValue, index)
                                    End Function)
                        AddDownloadGroup(group.Key, group.ToList())
                    Next
                    _downloadsLoaded = True
                    _downloadOnline = True
                    RenderDownloadRows()
                    ShowDownloadStatus("资源列表已更新，共 " & entries.Count & " 个文件。" & DownloadListHint(), False)
                Catch ex As Exception
                    _downloadsLoaded = False
                    _downloadOnline = True
                    _downloadRows.Clear()
                    AddDownloadMessage("模型列表格式错误", "刷新资源后重试", ExtControlTone.Danger)
                    ShowDownloadStatus("模型列表格式错误：" & ex.Message, True)
                End Try
            Finally
                UpdateDownloadUtilityButtons()
            End Try
        End Sub

        Private Shared Sub ApplyBackendDownloadStatus(entry As DownloadModelEntry, status As BackendDownloadStatus)
            entry.Name = "Backend 后端"
            If status Is Nothing Then
                entry.Installed = True
                entry.StatusText = "更新信息不可用"
                entry.ActionText = "刷新后重试"
                Return
            End If
            entry.Size = status.DownloadSize
            entry.BackendFullSize = status.FullSize
            entry.ForceBackendFull = status.Mode.Equals("full", StringComparison.OrdinalIgnoreCase)
            Select Case status.State
                Case "current"
                    entry.Installed = True
                    entry.Name &= " " & status.LatestVersion
                    ' 状态列较窄，长文本会被列表控件按两行高度布局而显得上浮。
                    entry.StatusText = "已是最新"
                    entry.ActionText = "无需操作"
                Case "update-available"
                    entry.Installed = False
                    entry.Name &= " " & status.InstalledVersion & " → " & status.LatestVersion
                    entry.StatusText = If(status.Mode = "patch", "可增量更新", "需要完整修复")
                    entry.ActionText = If(status.Mode = "patch", "增量更新", "完整修复")
                Case "not-installed"
                    entry.Installed = False
                    entry.Name &= " " & status.LatestVersion
                    entry.StatusText = "尚未安装"
                    entry.ActionText = "完整安装"
                Case Else
                    entry.Installed = False
                    entry.Name &= " → " & status.LatestVersion
                    entry.StatusText = "版本无法识别"
                    entry.ActionText = "完整修复"
            End Select
        End Sub

        Private Shared Function DownloadCategory(relativePath As String) As String
            If String.IsNullOrWhiteSpace(relativePath) Then Return "其他"
            Dim normalized = relativePath.Replace("\"c, "/"c)
            Dim slash = normalized.IndexOf("/"c)
            Return If(slash > 0, normalized.Substring(0, slash), normalized)
        End Function

        Private Shared Function DownloadCategoryTitle(category As String) As String
            Select Case category.ToUpperInvariant()
                Case "PLUGIN" : Return "插件文件"
                Case "ONNX" : Return "ONNX 模型"
                Case "PARAM-BIN" : Return "Param-Bin 模型"
                Case "FRAME-INTERPOLATION" : Return "Frame-Interpolation 补帧模型"
                Case "PTH" : Return "PTH 模型"
                Case "BASICVSR++" : Return "BasicVSR++ 模型"
                Case "BACKEND" : Return "Backend 后端"
                Case Else : Return category
            End Select
        End Function

        Private Sub AddDownloadGroup(category As String, entries As List(Of DownloadModelEntry))
            If Not category.Equals("Backend", StringComparison.OrdinalIgnoreCase) Then
                Dim installed = entries.Where(Function(entry) entry.Installed).Count()
                Dim group As New DownloadListRow With {
                    .Category = category,
                    .BatchPaths = entries.Select(Function(entry) entry.RelativePath).ToList(),
                    .Status = installed & "/" & entries.Count & " 已存在",
                    .ActionText = If(installed = entries.Count, "已全部存在", "下载本组"),
                    .ActionTone = If(installed = entries.Count, ExtControlTone.Secondary, ExtControlTone.Primary)
                }
                _downloadRows.Add(group.Key, group)
            End If

            For Each entry In entries
                Dim row As New DownloadListRow With {
                    .Entry = entry, .Category = category,
                    .Status = If(String.IsNullOrWhiteSpace(entry.StatusText), If(entry.Installed, "本地已安装", "未安装"), entry.StatusText),
                    .ActionText = If(String.IsNullOrWhiteSpace(entry.ActionText), If(entry.Installed, "已存在", "下载"), entry.ActionText),
                    .StatusTone = If(entry.Installed, ExtControlTone.Success, If(entry.IsBackend, ExtControlTone.Primary, ExtControlTone.Secondary)),
                    .ActionTone = If(entry.Installed, ExtControlTone.Secondary, ExtControlTone.Primary)
                }
                _downloadRows.Add(row.Key, row)
            Next
        End Sub

        Private Sub RenderDownloadRows(Optional headerKey As String = Nothing)
            If IsDisposed OrElse Disposing Then Return
            Dim rows As New List(Of ExtTableRow)()
            Dim previousCategory As String = Nothing
            For Each row In _downloadRows.Values
                Dim collapsed = _collapsedDownloadGroups.Contains(row.Category)
                If row.Category <> previousCategory Then
                    ' 各分类的第一行是批量操作；后端只有一个独立的更新项。
                    Dim count = If(row.BatchPaths?.Count, 1)
                    Dim title = If(collapsed, "▶ ", "▼ ") & DownloadCategoryTitle(row.Category) & "  ·  " & count & " 个文件"
                    rows.Add(New ExtTableRow(DownloadHeaderPrefix & row.Category, {title, "", "", ""}) With {
                        .CellTones = New Dictionary(Of Integer, ExtControlTone) From {
                            {0, If(row.Entry Is Nothing, ExtControlTone.Primary, ExtControlTone.Success)}
                        }
                    })
                    previousCategory = row.Category
                End If
                If Not collapsed Then rows.Add(row.ToTableRow(_downloadActionsEnabled AndAlso _downloadOnline))
            Next
            _downloadList.SetRows(rows)
            If headerKey IsNot Nothing Then
                ' 标题不代表可下载资源。恢复折叠前仍可见的选择，不能按原来的显示行号选中另一个文件。
                Dim selected = _downloadSelectionBeforeClick
                _downloadSelectionBeforeClick = Nothing
                _downloadList.SelectedKeys = If(selected IsNot Nothing AndAlso _downloadRows.ContainsKey(selected) AndAlso
                                                rows.Any(Function(item) item.Key = selected),
                                                New String() {selected}, Array.Empty(Of String)())
                Dim nativeList = TryCast(_downloadList.Control, UltraDetailListView)
                If nativeList IsNot Nothing AndAlso nativeList.IsHandleCreated Then
                    ' 标题也是 SDK 数据行，窗口滚动后只需保证本次操作的标题仍在视口内。
                    Dim index = rows.FindIndex(Function(item) item.Key = headerKey)
                    If index >= 0 Then nativeList.EnsureVisible(index)
                End If
            End If
            UpdateSelectedDownloadAction()
        End Sub

        Private Shared Function FormatDownloadSize(bytes As Long) As String
            If bytes >= 1024L * 1024L * 1024L Then Return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.00") & " GB"
            If bytes >= 1024L * 1024L Then Return (bytes / (1024.0 * 1024.0)).ToString("0.0") & " MB"
            If bytes >= 1024L Then Return (bytes / 1024.0).ToString("0.0") & " KB"
            Return bytes & " B"
        End Function

        Private Sub OnDownloadListMouseDown(sender As Object, e As MouseEventArgs)
            ' 以系统认定的连击次数为准，新的单击即使紧接上一次也可以取消下载。
            _downloadClickCount = If(e.Button = MouseButtons.Left, e.Clicks, 0)
            _downloadSelectionBeforeClick = _downloadList.SelectedKeys.FirstOrDefault()
        End Sub

        Private Sub OnDownloadListItemClick(sender As Object, e As UltraDetailListView.ListItemEventArgs)
            If _downloadClickCount <> 1 Then Return
            _downloadClickCount = 0
            Dim row = TryCast(e.Item?.Tag, ExtTableRow)
            If row IsNot Nothing Then HandleDownloadCell(row, e.ColumnIndex)
        End Sub

        Private Sub HandleDownloadCell(row As ExtTableRow, column As Integer)
            If row.Key.StartsWith(DownloadHeaderPrefix, StringComparison.Ordinal) Then
                Dim category = row.Key.Substring(DownloadHeaderPrefix.Length)
                If Not _collapsedDownloadGroups.Add(category) Then _collapsedDownloadGroups.Remove(category)
                RenderDownloadRows(row.Key)
            ElseIf column = DownloadActionColumn Then
                ExecuteDownloadAction(row.Key)
            End If
        End Sub

        Private Sub UpdateSelectedDownloadAction()
            If IsDisposed OrElse Disposing Then Return
            Dim key = _downloadList.SelectedKeys.FirstOrDefault()
            Dim row As DownloadListRow = Nothing
            If key Is Nothing OrElse Not _downloadRows.TryGetValue(key, row) Then
                _btnDownloadSelected.Text = "操作所选"
                _btnDownloadSelected.Enabled = False
                Return
            End If
            Dim active = row.Entry IsNot Nothing AndAlso _downloadCoordinator.IsPathActive(key)
            If active Then
                Dim cancellation As DownloadCancellationRequest = Nothing
                Dim canCancel = _downloadCancellations.TryGetValue(key, cancellation) AndAlso
                    Not cancellation.Installing AndAlso Not cancellation.Requested
                _btnDownloadSelected.Text = If(canCancel, "取消下载", "请稍候…")
                _btnDownloadSelected.Enabled = canCancel
                Return
            End If
            _btnDownloadSelected.Text = row.ActionText
            _btnDownloadSelected.Enabled = _downloadActionsEnabled AndAlso _downloadOnline AndAlso
                If(row.Entry Is Nothing, Not _downloadAllBusy AndAlso Not _downloadCoordinator.IsGroupActive(row.Category) AndAlso
                    row.BatchPaths.Any(Function(path) Not _downloadRows(path).Entry.Installed),
                    Not row.Entry.Installed AndAlso Not _downloadCoordinator.IsPathQueued(key) AndAlso
                    (Not _downloadAllBusy OrElse _downloadCoordinator.IsGroupActive("全部资源")))
        End Sub

        Private Async Sub ExecuteDownloadAction(key As String)
            Dim row As DownloadListRow = Nothing
            If key Is Nothing OrElse Not _downloadRows.TryGetValue(key, row) Then Return
            If row.Entry IsNot Nothing AndAlso _downloadCoordinator.IsPathActive(row.Entry.RelativePath) Then
                Dim cancellation As DownloadCancellationRequest = Nothing
                If _downloadCancellations.TryGetValue(row.Entry.RelativePath, cancellation) Then
                    If cancellation.Installing Then
                        ShowDownloadStatus("正在安装后端，请等待事务完成。", False)
                        Return
                    End If
                    Try
                        cancellation.Cancel()
                        SetDownloadRowState(row.Entry.RelativePath, "正在取消", "请稍候...", ExtControlTone.Secondary, ExtControlTone.Secondary)
                    Catch ex As Exception
                        ShowDownloadStatus(ex.Message, True)
                    End Try
                End If
                Return
            End If
            If Not _downloadActionsEnabled OrElse Not _downloadOnline OrElse _downloadsLoading OrElse _downloadMaintenanceBusy Then Return
            If row.Entry IsNot Nothing AndAlso Not row.Entry.Installed AndAlso Not row.Entry.IsBackend Then
                Dim queued = _downloadCoordinator.Enqueue(DownloadCategory(row.Entry.RelativePath), row.Entry.RelativePath)
                Select Case queued
                    Case ModelDownloadCoordinator.EnqueueResult.Enqueued, ModelDownloadCoordinator.EnqueueResult.AlreadyQueued
                        ' 调度可能立即开始，不用排队文案覆盖正在下载的百分比。
                        If Not _downloadCoordinator.IsPathActive(row.Entry.RelativePath) Then
                            SetDownloadRowState(row.Entry.RelativePath, "待下载", "排队中", ExtControlTone.Secondary, ExtControlTone.Secondary)
                        End If
                        Return
                    Case ModelDownloadCoordinator.EnqueueResult.Stopping
                        ShowDownloadStatus("队列正在停止，请结束后再重试。", False)
                        Return
                End Select
            End If
            If _downloadAllBusy Then Return
            If row.Entry IsNot Nothing Then
                Dim confirmedProcess As BackendProcessIdentity = Nothing
                Dim blocker = row.Entry.BackendBusyProcess
                If blocker IsNot Nothing Then
                    Dim label = row.Entry.BackendBusyName & "（PID " & blocker.ProcessId.ToString() & "）"
                    Dim choice = AskBackendAction(label)
                    If choice = 1 Then
                        If Not ShowConfirm(View, "确定要强制结束 " & label & " 并重试原更新吗？",
                                           "确认结束进程", defaultYes:=False) Then Return
                        confirmedProcess = blocker
                    ElseIf choice <> 0 Then
                        Return
                    End If
                End If
                Await DownloadSingleItemAsync(row.Entry, confirmedProcess)
            ElseIf row.BatchPaths IsNot Nothing Then
                Await DownloadGroupItemsAsync(row.Category, row.BatchPaths)
            End If
        End Sub

        Private Shared Function CanDeleteDownloadedModel(entry As DownloadModelEntry) As Boolean
            If VideoEnhancer.EnhancementTaskRegistry.HasActiveTasks Then Return False
            If entry Is Nothing OrElse Not entry.Installed Then Return False
            If DownloadInstallStatus.IsRtxVideoRuntimeDownload(entry.RelativePath) Then Return True
            If DownloadInstallStatus.IsDownloadArchive(entry.RelativePath) Then Return False
            Dim category = DownloadCategory(entry.RelativePath)
            Return Not category.Equals("Backend", StringComparison.OrdinalIgnoreCase) AndAlso
                Not category.Equals("Bin", StringComparison.OrdinalIgnoreCase) AndAlso
                Not category.Equals("Plugin", StringComparison.OrdinalIgnoreCase)
        End Function

        Private Sub OnDownloadListMouseUp(sender As Object, e As MouseEventArgs)
            If e.Button <> MouseButtons.Right Then Return
            CloseDownloadModelContextMenu()
            If DownloadListBusy Then Return
            Dim hit = _downloadList.HitTest(e.Location)
            Dim row As DownloadListRow = Nothing
            If hit Is Nothing OrElse Not _downloadRows.TryGetValue(hit.Key, row) OrElse Not CanDeleteDownloadedModel(row.Entry) Then Return
            _downloadList.SelectedKeys = {hit.Key}
            Dim actionText = If(DownloadInstallStatus.IsRtxVideoRuntimeDownload(row.Entry.RelativePath),
                "卸载 RTX 运行组件", "删除本地模型")
            _downloadModelContextMenu = _ui.CreatePopupMenu({
                New ExtPopupMenuItem(actionText, Sub() DeleteDownloadedModelWithConfirmation(row.Entry))
            })
            _downloadModelContextMenu.ShowAt(_downloadList, e.Location)
        End Sub

        Private Sub CloseDownloadModelContextMenu()
            Dim menu = _downloadModelContextMenu
            _downloadModelContextMenu = Nothing
            menu?.Dispose()
        End Sub

        Private Async Sub DeleteDownloadedModelWithConfirmation(entry As DownloadModelEntry)
            If DownloadListBusy OrElse Not CanDeleteDownloadedModel(entry) Then Return
            Dim isRtxRuntime = DownloadInstallStatus.IsRtxVideoRuntimeDownload(entry.RelativePath)
            Dim dialogTitle = If(isRtxRuntime, "卸载 RTX 运行组件", "删除本地模型")
            Dim question = If(isRtxRuntime,
                "确定卸载本机 RTX 运行组件？" & Environment.NewLine &
                    "将删除 bin\rtx-video 中的 sidecar、运行库和所有历史日期归档；" &
                    "不影响 ModelScope 远端资源，可随时重新下载。",
                "确定删除本地模型“" & entry.Name & "”？" & Environment.NewLine &
                    "只删除本机 models 目录中的这个模型文件，不影响 ModelScope 远端资源。") &
                Environment.NewLine & Environment.NewLine & "路径：" & entry.RelativePath
            If Not ShowConfirm(View, question, dialogTitle, defaultYes:=False) Then Return

            _downloadMaintenanceBusy = True
            SetDownloadActionsEnabled(False)
            Try
                Dim errorText = Await Task.Run(Function() RunDownloadedModelDelete(entry.RelativePath))
                If IsDisposed OrElse Disposing Then Return
                If errorText.Length > 0 Then
                    ShowDownloadStatus("本地模型删除失败：" & errorText, True)
                    Return
                End If
                entry.Installed = DownloadInstallStatus.IsDownloadInstalled(entry.RelativePath, ResolveCoreRoot(), entry.Sha256)
                SetDownloadRowState(entry.RelativePath, "未安装", "下载", ExtControlTone.Secondary, ExtControlTone.Primary)
                RefreshDownloadGroupSummary(DownloadCategory(entry.RelativePath))
                RefreshModels()
                ShowDownloadStatus(If(isRtxRuntime,
                    "已卸载 RTX 运行组件", "已删除本地模型：" & entry.Name), False)
            Finally
                _downloadMaintenanceBusy = False
                SetDownloadActionsEnabled(True)
            End Try
        End Sub

        Private Shared Function RunDownloadedModelDelete(relativePath As String) As String
            Try
                Dim result = CaptureBackendResult(New BackendRequest(BackendAction.DeleteDownloadModel) With {.Path = relativePath}, 45000)
                If result.Item1 <> 0 Then Return LastNonEmptyLine(If(String.IsNullOrWhiteSpace(result.Item3), result.Item2, result.Item3))
                Return ""
            Catch ex As Exception
                Return ex.Message
            End Try
        End Function

        Private Async Sub OnDownloadAllClick(sender As Object, e As EventArgs)
            If _downloadAllBusy Then
                _downloadAllStopRequested = True
                For Each cancellation In _downloadCancellations.Values.ToList()
                    Try
                        cancellation.Cancel()
                    Catch ex As Exception
                        Trace.WriteLine(ex)
                    End Try
                Next
                UpdateDownloadUtilityButtons()
                ShowDownloadStatus("正在停止全部下载，等待当前任务安全结束。", False)
                Return
            End If
            If Not _downloadActionsEnabled OrElse Not _downloadOnline OrElse DownloadListBusy Then Return
            ' 后端先按状态选择增量或完整安装，其余模型进入并行下载队列。
            Dim paths = _downloadRows.Values.Where(Function(row) row.Entry IsNot Nothing AndAlso
                    Not row.Entry.IsBackend AndAlso Not row.Entry.Installed).
                Select(Function(row) row.Entry.RelativePath).ToList()
            Dim backendRow As DownloadListRow = Nothing
            Dim backendEntry As DownloadModelEntry = Nothing
            If _downloadRows.TryGetValue(BackendDownloadPath, backendRow) AndAlso Not backendRow.Entry.Installed Then
                backendEntry = backendRow.Entry
            End If
            If paths.Count = 0 AndAlso backendEntry Is Nothing Then
                ShowDownloadStatus("全部资源已安装。", False)
                Return
            End If
            _downloadAllStopRequested = False
            _downloadAllBusy = True
            Dim modelQueueStarted = False
            UpdateDownloadUtilityButtons()
            Try
                If backendEntry IsNot Nothing Then
                    Dim attemptedPatch = Not backendEntry.ForceBackendFull
                    Await DownloadSingleItemAsync(backendEntry)
                    If IsDisposed OrElse Disposing OrElse _downloadAllStopRequested Then Return
                    If attemptedPatch AndAlso backendEntry.ForceBackendFull AndAlso Not backendEntry.Installed Then
                        ' 增量补丁校验失败时，沿用单项下载的确认与事务回滚流程尝试完整包。
                        Await DownloadSingleItemAsync(backendEntry)
                    End If
                    If IsDisposed OrElse Disposing OrElse _downloadAllStopRequested OrElse Not backendEntry.Installed Then Return
                End If
                If paths.Count > 0 Then
                    modelQueueStarted = True
                    Await DownloadGroupItemsAsync("全部资源", paths)
                End If
            Finally
                If _downloadAllStopRequested AndAlso Not modelQueueStarted Then
                    ShowDownloadStatus("已停止全部下载，后续资源尚未启动。", False)
                End If
                _downloadAllBusy = False
                _downloadAllStopRequested = False
                UpdateDownloadUtilityButtons()
            End Try
        End Sub

        Private Async Function DownloadSingleItemAsync(entry As DownloadModelEntry,
                                                       Optional confirmedProcess As BackendProcessIdentity = Nothing) As Task
            If entry Is Nothing OrElse entry.Installed Then Return
            If _downloadCoordinator.ActiveCount >= 3 Then
                ShowDownloadStatus("当前已有 3 个并行下载，请等待任一文件完成。", True)
                Return
            End If
            If entry.IsBackend AndAlso entry.ForceBackendFull Then
                Dim sizeText = If(entry.BackendFullSize > 0, FormatDownloadSize(entry.BackendFullSize), "未知大小")
                Dim message = "完整修复包约 " & sizeText & "，将用干净后端整体替换现有 Backend。" &
                    Environment.NewLine & "旧后端会先移入事务备份；成功后清理，失败时自动恢复。" &
                    Environment.NewLine & Environment.NewLine & "现在下载完整修复包吗？"
                If Not ShowConfirm(View, message, "完整修复 Backend", defaultYes:=False) Then Return
            End If
            Dim relativePath = entry.RelativePath
            If Not TryBeginDownload(relativePath) Then
                ShowDownloadStatus("该资源正在下载，请等待当前任务完成。", True)
                Return
            End If
            entry.BackendBusyProcess = Nothing
            entry.BackendBusyName = ""
            SetDownloadRowState(relativePath, "下载中", "准备中...", ExtControlTone.Primary, ExtControlTone.Primary)
            Dim result = Await ExecuteDownloadAsync(relativePath, entry.ForceBackendFull, confirmedProcess)
            If IsDisposed OrElse Disposing Then Return
            If result.ExitCode = 0 Then
                entry.Installed = True
                SetDownloadRowState(relativePath, If(entry.IsBackend, "已更新", "本地已安装"), "已完成", ExtControlTone.Success, ExtControlTone.Secondary)
                RefreshModels()
                ShowDownloadStatus(If(entry.IsBackend, "后端更新完成", "模型下载完成：" & relativePath), False)
            ElseIf result.Cancelled Then
                SetDownloadRowState(relativePath, "已取消", "重试", ExtControlTone.Secondary, ExtControlTone.Primary)
                ShowDownloadStatus("下载已取消，可以重试。", False)
            ElseIf result.Errors.Contains("NO_NETWORK|") Then
                SetDownloadRowState(relativePath, "网络中断", "重试", ExtControlTone.Danger, ExtControlTone.Primary)
                _downloadOnline = False
                ShowOfflineDownloadStatus()
            ElseIf result.Errors.Contains("AUTH_REQUIRED|") Then
                SetDownloadRowState(relativePath, "需要认证", "重试", ExtControlTone.Danger, ExtControlTone.Primary)
                ShowDownloadStatus("私有模型仓库需要有效令牌，请设置 VIDEOENHANCER_MODELSCOPE_TOKEN 或 MODELSCOPE_API_TOKEN 后重启 3FUI。", True)
            ElseIf entry.IsBackend AndAlso result.Errors.Contains("BACKEND_BUSY|") Then
                Dim blocker = Regex.Match(result.Errors, "^BACKEND_BUSY_PROCESS\|([0-9]+):([0-9]+)\|(pythonw?\.exe)\r?$",
                                          RegexOptions.Multiline Or RegexOptions.IgnoreCase Or RegexOptions.CultureInvariant)
                Dim processId As Integer
                Dim startedAt As Long
                If blocker.Success AndAlso Integer.TryParse(blocker.Groups(1).Value, processId) AndAlso
                                         Long.TryParse(blocker.Groups(2).Value, startedAt) Then
                    entry.BackendBusyProcess = New BackendProcessIdentity(processId, startedAt)
                    entry.BackendBusyName = blocker.Groups(3).Value
                End If
                SetDownloadRowState(relativePath, "后端正在使用", If(entry.BackendBusyProcess Is Nothing, "重试", "处理"), ExtControlTone.Danger, ExtControlTone.Primary)
                ShowDownloadStatus(BackendErrorMessage(result.Errors, "后端正在使用，请关闭占用程序后重试。"), True)
            ElseIf entry.IsBackend AndAlso result.Errors.Contains("BACKEND_FULL_REQUIRED|") Then
                entry.ForceBackendFull = True
                entry.Size = entry.BackendFullSize
                SetDownloadRowState(relativePath, "增量补丁不适用", "下载完整修复包", ExtControlTone.Danger, ExtControlTone.Primary)
                ShowDownloadStatus("增量补丁与本地后端文件不一致，已安全回滚。请点击「下载完整修复包」。", True)
            Else
                SetDownloadRowState(relativePath, "下载失败", "重试", ExtControlTone.Danger, ExtControlTone.Primary)
                ShowDownloadStatus(BackendErrorMessage(result.Errors, "模型下载失败"), True)
            End If
            RefreshDownloadGroupSummary(DownloadCategory(relativePath))
        End Function

        Private Async Function DownloadGroupItemsAsync(category As String, allPaths As List(Of String)) As Task
            If allPaths Is Nothing OrElse allPaths.Count = 0 OrElse _downloadCoordinator.IsGroupActive(category) Then Return
            If _downloadCoordinator.ActiveCount >= 3 Then
                ShowDownloadStatus("当前已有 3 个并行下载，请等待任一文件完成。", True)
                Return
            End If
            Dim paths = allPaths.Where(Function(path) Not _downloadRows(path).Entry.Installed AndAlso
                Not _downloadCoordinator.IsPathActive(path)).ToList()
            If paths.Count = 0 Then
                RefreshDownloadGroupSummary(category)
                Return
            End If
            ' 两次下载之间仍由该队列持有列表，避免刷新资源后进度写入错误的条目。
            _activeDownloadGroups += 1
            Try
                Await RunDownloadGroupAsync(category, paths)
            Finally
                _activeDownloadGroups -= 1
                UpdateDownloadUtilityButtons()
            End Try
        End Function

        Private Async Function RunDownloadGroupAsync(category As String, paths As List(Of String)) As Task
            SetDownloadGroupState(category, "待下载 " & paths.Count, "下载中", ExtControlTone.Primary)
            For Each path In paths
                SetDownloadRowState(path, "待下载", "排队中", ExtControlTone.Secondary, ExtControlTone.Secondary)
            Next
            Dim batch = Await _downloadCoordinator.RunGroupAsync(Of DownloadExecutionResult)(
                category, paths,
                Function(relativePath)
                    UpdateDownloadUtilityButtons()
                    SetDownloadRowState(relativePath, "下载中", "准备中...", ExtControlTone.Primary, ExtControlTone.Primary)
                    Return ExecuteDownloadAsync(relativePath)
                End Function,
                Function(result) result.Outcome,
                Sub(finishedPath, result)
                    If result.ExitCode <> 0 Then
                        SetDownloadRowState(finishedPath,
                            If(result.Cancelled, "已取消", If(result.Errors.Contains("AUTH_REQUIRED|"), "需要认证", "下载失败")),
                            "重试", If(result.Cancelled, ExtControlTone.Secondary, ExtControlTone.Danger), ExtControlTone.Primary)
                        If result.Errors.Contains("NO_NETWORK|") Then _downloadOnline = False
                    Else
                        MarkDownloadInstalled(finishedPath)
                    End If
                End Sub,
                Sub(state)
                    Dim stopping = state.StopReason <> ModelDownloadCoordinator.QueueStopReason.None
                    SetDownloadGroupState(category, state.Summary,
                        If(stopping, "等待当前任务", "下载中"), If(stopping, ExtControlTone.Secondary, ExtControlTone.Primary))
                    ShowDownloadStatus(state.Summary, False)
                End Sub,
                Function() IsDisposed OrElse Disposing OrElse (_downloadAllBusy AndAlso _downloadAllStopRequested))

            If IsDisposed OrElse Disposing Then Return
            If batch.Succeeded > 0 Then RefreshModels()
            For Each row In _downloadRows.Values
                If row.Entry IsNot Nothing AndAlso row.ActionText = "排队中" AndAlso
                    Not _downloadCoordinator.IsPathActive(row.Entry.RelativePath) AndAlso
                    Not _downloadCoordinator.IsPathQueued(row.Entry.RelativePath) Then
                    SetDownloadRowState(row.Entry.RelativePath, "未安装", "下载", ExtControlTone.Secondary, ExtControlTone.Primary)
                End If
            Next
            For Each affectedCategory In paths.Select(Function(path) DownloadCategory(path)).Distinct(StringComparer.OrdinalIgnoreCase)
                RefreshDownloadGroupSummary(affectedCategory)
            Next
            SetDownloadGroupState(category, batch.Summary,
                If(batch.Pending > 0 OrElse batch.Cancelled > 0 OrElse batch.Failed > 0, "下载本组", "已全部存在"), ExtControlTone.Primary)
            Dim summary = "下载结束：" & batch.Summary
            If batch.StopReason = ModelDownloadCoordinator.QueueStopReason.Offline Then
                ShowOfflineDownloadStatus()
                ShowDownloadStatus(summary & "；网络中断，检查网络后刷新并继续。", True)
            ElseIf batch.StopReason = ModelDownloadCoordinator.QueueStopReason.AuthenticationRequired Then
                ShowDownloadStatus(summary & "；需要认证，设置令牌后继续。", True)
            ElseIf batch.StopReason = ModelDownloadCoordinator.QueueStopReason.UserStopped Then
                ShowDownloadStatus(summary & "；已停止全部下载。", False)
            ElseIf batch.Failed > 0 OrElse batch.Cancelled > 0 Then
                ShowDownloadStatus(summary, batch.Failed > 0)
            Else
                ShowDownloadStatus("该分类 " & batch.Succeeded & " 个文件已全部下载完成", False)
            End If
        End Function

        Private Sub ReportDownloadProgress(relativePath As String, request As DownloadCancellationRequest, text As String)
            If request.Requested OrElse IsDisposed OrElse Disposing Then Return
            Try
                BeginInvoke(Sub()
                                Dim current As DownloadCancellationRequest = Nothing
                                If _downloadCancellations.TryGetValue(relativePath, current) AndAlso current Is request AndAlso Not current.Requested Then
                                    SetDownloadRowState(relativePath, "下载中", text, ExtControlTone.Primary, ExtControlTone.Primary)
                                End If
                            End Sub)
            Catch ex As InvalidOperationException
                ' 关闭页面时句柄可能已经销毁。
            End Try
        End Sub

        Private Async Function ExecuteDownloadAsync(relativePath As String,
                                                     Optional forceBackendFull As Boolean = False,
                                                     Optional confirmedProcess As BackendProcessIdentity = Nothing) As Task(Of DownloadExecutionResult)
            Dim cancellation As New DownloadCancellationRequest()
            _downloadCancellations(relativePath) = cancellation
            UpdateSelectedDownloadAction()
            Dim watch = Stopwatch.StartNew()
            Try
                Dim isBackendUpdate = DownloadCategory(relativePath).Equals("Backend", StringComparison.OrdinalIgnoreCase)
                If isBackendUpdate Then RaiseEvent BackendUpdating()
                Dim result = Await Task.Run(Function() ExecuteModelDownload(relativePath,
                    Sub(text) ReportDownloadProgress(relativePath, cancellation, text),
                    cancellation, isBackendUpdate, forceBackendFull, confirmedProcess))
                result.Cancelled = result.ExitCode <> 0 AndAlso
                    (cancellation.Requested OrElse result.Errors.Contains("DOWNLOAD_CANCELLED|"))
                If result.ExitCode <> 0 Then
                    WriteDownloadLog("[" & DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") & "] " & relativePath &
                                     " exit=" & result.ExitCode & " cancelled=" & result.Cancelled &
                                     " elapsed=" & watch.Elapsed.ToString() & Environment.NewLine &
                                     result.Errors & Environment.NewLine)
                End If
                Return result
            Finally
                _downloadCancellations.Remove(relativePath)
                Try
                    cancellation.Clean()
                Catch ex As Exception
                    Trace.WriteLine(ex)
                End Try
                EndDownload(relativePath)
            End Try
        End Function

        Private Shared Sub WriteDownloadLog(entry As String)
            Try
                ' 与后端 DownloadCancellation.Log 共享 2 MiB 上限。
                Const limit As Integer = 2 * 1024 * 1024
                Dim folder = Path.Combine(PortableRuntime.ApplicationRoot, "logs")
                Directory.CreateDirectory(folder)
                If Encoding.UTF8.GetByteCount(entry) > limit Then
                    entry = entry.Substring(0, limit \ 3 - 32) & "…[日志已截断]" & Environment.NewLine
                End If
                Dim bytes = Encoding.UTF8.GetBytes(entry)
                Using stream As New FileStream(Path.Combine(folder, "downloads.log"),
                                               FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)
                    If stream.Length + bytes.Length > limit Then stream.SetLength(0)
                    stream.Seek(0, SeekOrigin.End)
                    stream.Write(bytes, 0, bytes.Length)
                End Using
            Catch ex As Exception
                Trace.WriteLine(ex)
            End Try
        End Sub

        Private Function ExecuteModelDownload(relativePath As String, progress As Action(Of String),
                                              cancellation As DownloadCancellationRequest, isBackendUpdate As Boolean, forceBackendFull As Boolean,
                                              confirmedProcess As BackendProcessIdentity) As DownloadExecutionResult
            Dim result As New DownloadExecutionResult()
            Dim errors As New StringBuilder()
            Try
                Dim request = New BackendRequest(If(isBackendUpdate, BackendAction.UpdateBackend, BackendAction.DownloadModel)) With {
                    .Path = relativePath, .ForceFullPackage = forceBackendFull, .ConfirmedBackendProcess = confirmedProcess
                }
                Using process As New BackendServiceJob(request, cancellation.Token)
                    AddHandler process.OutputLine,
                        Sub(s, ev)
                            If ev.Data Is Nothing Then Return
                            If ev.Data.StartsWith("DOWNLOAD_PROGRESS|", StringComparison.Ordinal) Then
                                Dim parts = ev.Data.Split("|"c)
                                If parts.Length > 1 Then progress(parts(1) & "% · 取消")
                            ElseIf ev.Data.StartsWith("EXTRACT_START|", StringComparison.Ordinal) Then
                                progress("准备解压 · 取消")
                            ElseIf ev.Data.StartsWith("EXTRACT_PROGRESS|", StringComparison.Ordinal) Then
                                Dim parts = ev.Data.Split("|"c)
                                If parts.Length > 1 Then progress("解压 " & parts(1) & "% · 取消")
                            ElseIf ev.Data.StartsWith("DOWNLOAD_STAGE|", StringComparison.Ordinal) Then
                                progress(ev.Data.Substring("DOWNLOAD_STAGE|".Length) & " · 取消")
                            ElseIf ev.Data.StartsWith("BACKEND_INSTALL_START|", StringComparison.Ordinal) Then
                                cancellation.Installing = True
                                progress(ev.Data.Substring("BACKEND_INSTALL_START|".Length))
                            ElseIf ev.Data.StartsWith("EXTRACT_COMPLETE|", StringComparison.Ordinal) Then
                                progress("解压完成")
                            ElseIf ev.Data.StartsWith("BACKEND_PATCH_START|", StringComparison.Ordinal) Then
                                progress("连接增量下载 · 取消")
                            ElseIf ev.Data.StartsWith("BACKEND_FULL_START|", StringComparison.Ordinal) Then
                                progress("连接完整包下载 · 取消")
                            ElseIf ev.Data.StartsWith("BACKEND_PATCH_COMPLETE|", StringComparison.Ordinal) Then
                                progress("补丁已应用")
                            End If
                        End Sub
                    AddHandler process.ErrorLine, Sub(s, ev) If ev.Data IsNot Nothing Then errors.AppendLine(ev.Data)
                    process.Start()
                    process.BeginOutputRead()
                    process.BeginErrorRead()
                    process.Wait()
                    result.ExitCode = process.ResultCode
                End Using
            Catch ex As Exception
                errors.AppendLine(ex.Message)
            End Try
            result.Errors = errors.ToString()
            Return result
        End Function

        Private Sub SetDownloadRowState(key As String, status As String, action As String,
                                        statusTone As ExtControlTone, actionTone As ExtControlTone)
            If IsDisposed OrElse Disposing Then Return
            Dim row As DownloadListRow = Nothing
            If Not _downloadRows.TryGetValue(key, row) Then Return
            If row.Status = status AndAlso row.ActionText = action AndAlso
                row.StatusTone = statusTone AndAlso row.ActionTone = actionTone Then Return
            row.Status = status
            row.ActionText = action
            row.StatusTone = statusTone
            row.ActionTone = actionTone
            If _collapsedDownloadGroups.Contains(row.Category) Then Return
            _downloadList.UpdateRow(row.ToTableRow(_downloadActionsEnabled AndAlso _downloadOnline))
            If _downloadList.SelectedKeys.FirstOrDefault() = key Then UpdateSelectedDownloadAction()
        End Sub

        Private Sub SetDownloadGroupState(category As String, status As String, action As String, actionTone As ExtControlTone)
            SetDownloadRowState("group:" & category, status, action, ExtControlTone.Default, actionTone)
        End Sub

        Private Sub MarkDownloadInstalled(relativePath As String)
            Dim row As DownloadListRow = Nothing
            If Not _downloadRows.TryGetValue(relativePath, row) Then Return
            row.Entry.Installed = True
            SetDownloadRowState(relativePath, "本地已安装", "已完成", ExtControlTone.Success, ExtControlTone.Secondary)
            RefreshDownloadGroupSummary(row.Category)
        End Sub

        Private Sub RefreshDownloadGroupSummary(category As String)
            Dim row As DownloadListRow = Nothing
            If Not _downloadRows.TryGetValue("group:" & category, row) Then Return
            Dim installed = row.BatchPaths.Where(Function(path) _downloadRows(path).Entry.Installed).Count()
            Dim allInstalled = installed = row.BatchPaths.Count
            SetDownloadGroupState(category, installed & "/" & row.BatchPaths.Count & " 已存在",
                If(allInstalled, "已全部存在", "下载本组"), If(allInstalled, ExtControlTone.Secondary, ExtControlTone.Primary))
        End Sub

        Private Sub SetDownloadActionsEnabled(enabled As Boolean)
            _downloadActionsEnabled = enabled
            If _downloadRows.Count > 0 Then RenderDownloadRows()
            UpdateDownloadUtilityButtons()
        End Sub

        Private Function TryBeginDownload(relativePath As String) As Boolean
            Dim started = _downloadCoordinator.TryBegin(relativePath)
            If started Then UpdateDownloadUtilityButtons()
            Return started
        End Function

        Private Sub EndDownload(relativePath As String)
            _downloadCoordinator.EndPath(relativePath)
            UpdateDownloadUtilityButtons()
        End Sub

        Private Sub UpdateDownloadUtilityButtons()
            If IsDisposed OrElse Disposing Then Return
            _btnRefreshDownloads.Enabled = Not DownloadListBusy
            _btnDownloadAll.Text = If(_downloadAllBusy, If(_downloadAllStopRequested, "正在停止", "停止全部"), "下载全部")
            _btnDownloadAll.Enabled = If(_downloadAllBusy, Not _downloadAllStopRequested,
                _downloadsLoaded AndAlso _downloadActionsEnabled AndAlso _downloadOnline AndAlso Not DownloadListBusy)
            _btnCleanArchives.Enabled = Not DownloadListBusy
            UpdateSelectedDownloadAction()
        End Sub

        Private Sub ShowOfflineDownloadStatus()
            If IsDisposed OrElse Disposing Then Return
            If _downloadRows.Count = 0 Then
                AddDownloadMessage("暂时无法连接模型镜像", "检查网络后刷新资源", ExtControlTone.Danger)
            End If
            ShowDownloadStatus("无法连接 ModelScope，请检查网络或代理设置", True)
            SetDownloadActionsEnabled(False)
        End Sub

        Private Async Sub OnCleanDownloadArchives(sender As Object, e As EventArgs)
            If DownloadListBusy Then
                ShowDownloadStatus("请等待当前模型下载完成后再清理压缩包。", True)
                Return
            End If
            If Not ShowConfirm(View, "将删除下载缓存、更新包、models 目录和运行组件目录中的压缩包。" &
                               Environment.NewLine & "请确认已备份需要保留的归档。继续清理吗？", "清理压缩包") Then Return
            _downloadMaintenanceBusy = True
            SetDownloadActionsEnabled(False)
            ShowDownloadStatus("正在清理下载压缩包…", False)
            Dim output = New StringBuilder()
            Dim errors = New StringBuilder()
            Dim exitCode = Await Task.Run(
                Function()
                    Try
                        Dim result = CaptureBackendResult(New BackendRequest(BackendAction.CleanDownloadArchives), 120000)
                        output.Append(result.Item2)
                        errors.Append(result.Item3)
                        Return result.Item1
                    Catch ex As Exception
                        errors.Append(ex.Message)
                        Return -1
                    End Try
                End Function)
            _downloadMaintenanceBusy = False
            SetDownloadActionsEnabled(True)
            Dim complete = output.ToString().Split(New Char() {Convert.ToChar(13), Convert.ToChar(10)}, StringSplitOptions.RemoveEmptyEntries).
                FirstOrDefault(Function(line) line.StartsWith("CLEAN_COMPLETE|", StringComparison.Ordinal))
            If exitCode = 0 AndAlso complete IsNot Nothing Then
                Dim parts = complete.Split("|"c)
                Dim count = If(parts.Length > 1, parts(1), "0")
                ShowDownloadStatus("已清理 " & count & " 个下载压缩包", False)
            Else
                ShowDownloadStatus("清理失败：" & LastNonEmptyLine(errors.ToString()), True)
            End If
        End Sub
    End Class

End Namespace
