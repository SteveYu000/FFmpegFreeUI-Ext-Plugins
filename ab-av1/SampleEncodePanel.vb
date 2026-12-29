Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk

''' <summary>使用当前 3FUI 参数评估指定 CRF，只管理样本任务，不修改原生预设或正式编码队列。</summary>
Friend NotInheritable Class SampleEncodePanel
    Implements IDisposable

    Private ReadOnly _ui As IExtPluginControlFactory
    Private ReadOnly _presetProvider As Func(Of String)
    Private ReadOnly _refreshParametersButton As IExtButton
    Private ReadOnly _preview As IExtTextViewer
    Private ReadOnly _scoreMetric As IExtComboBox
    Private ReadOnly _crf As IExtTextBox
    Private ReadOnly _samples As IExtTextBox
    Private ReadOnly _sampleDuration As IExtTextBox
    Private ReadOnly _vmafModel As IExtComboBox
    Private ReadOnly _modelOptions As IExtBoxLayout
    Private ReadOnly _fileList As IExtTable
    Private ReadOnly _vmafModelStatus As IExtLabel
    Private ReadOnly _status As IExtLabel
    Private ReadOnly _progressRing As IExtProgressRing
    Private ReadOnly _footer As IExtBoxLayout
    Private ReadOnly _startButton As IExtButton
    Private ReadOnly _stopButton As IExtButton
    Private ReadOnly _pauseResumeButton As IExtButton
    Private ReadOnly _removeButton As IExtButton
    Private ReadOnly _resetButton As IExtButton
    Private ReadOnly _refreshModelsButton As IExtButton
    Private ReadOnly _browseModelButton As IExtButton
    Private _taskContextMenu As IExtPopupMenu
    Private ReadOnly _progressRenderTimer As System.Windows.Forms.Timer
    Private ReadOnly _lifetimeCancellation As New CancellationTokenSource()
    Private ReadOnly _items As New List(Of SampleQueueFileItem)()

    Private _presetJson As String
    Private _currentProfile As PresetProfile
    Private _queueProfile As PresetProfile
    Private _queueSettings As SampleEncodeSettings
    Private _activeItem As SampleQueueFileItem
    Private _contextMenuTarget As SampleQueueFileItem
    Private _schedulerTask As Task
    Private _running As Boolean
    Private _scanningModels As Boolean
    Private _initialModelScanStarted As Boolean
    Private _resourcesDisposed As Boolean
    Private _pendingProgressItem As SampleQueueFileItem
    Private _pendingProgressStatus As String
    Private _pendingProgressScore As String

    Public Sub New(ui As IExtPluginControlFactory,
                   capture As Func(Of String),
                   back As Action,
                   initialState As AbAv1PluginState,
                   nativeCrf As String)
        If ui Is Nothing Then Throw New ArgumentNullException(NameOf(ui))
        If capture Is Nothing Then Throw New ArgumentNullException(NameOf(capture))
        _ui = ui
        _presetProvider = capture
        Dim page = ui.CreatePage(New ExtPageOptions With {.AccessibleName = "样本编码"})
        View = page.Control
        Dim layout = ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(20)})

        Dim header = ui.CreateGridLayout()
        Dim heading = ui.CreateLabel("样本编码", New ExtLabelOptions With {
            .FontSizeInPoints = 13.0F, .TextAlign = HorizontalAlignment.Center
        })
        heading.Control.Name = "AbAv1SampleHeading"
        _refreshParametersButton = CreateButton("读取当前参数", Sub() RefreshFromHost())
        header.Add(CreateButton("← 返回", Sub() back?.Invoke()), 0, 0,
                   options:=New ExtLayoutItemOptions With {
                       .MinimumWidth = 84, .HorizontalAlignment = ExtLayoutAlignment.Start, .VerticalAlignment = ExtLayoutAlignment.Center
                   })
        header.Add(heading, 0, 1, options:=New ExtLayoutItemOptions With {.MinimumHeight = 36})
        header.Add(_refreshParametersButton, 0, 2,
                   options:=New ExtLayoutItemOptions With {
                       .MinimumWidth = 130, .HorizontalAlignment = ExtLayoutAlignment.End, .VerticalAlignment = ExtLayoutAlignment.Center
                   })
        layout.Add(header)
        layout.AddSpacing(4)

        _preview = ui.CreateTextViewer(New ExtTextViewerOptions With {.PreferredLineCount = 4})
        _preview.Control.Name = "AbAv1SampleParameterPreview"
        _scoreMetric = ScoreEditors.CreateMetric(ui)
        _crf = ScoreEditors.CreateInput(ui, "CRF", "要评估的 CRF")
        _samples = ScoreEditors.CreateInput(ui, "采样数量", "留空自动采样")
        _sampleDuration = ScoreEditors.CreateInput(ui, "单段时长", "例如 20s")
        _vmafModel = ScoreEditors.CreateModel(ui)
        Dim state = If(initialState, New AbAv1PluginState())
        _scoreMetric.SelectedIndex = If(state.Metric = QualityScoreMetric.Xpsnr, 1, 0)
        Dim crfValue As Double
        _crf.Text = If(TryParseNumber(If(nativeCrf, ""), crfValue) AndAlso Double.IsFinite(crfValue) AndAlso crfValue >= 0,
                       SearchSettings.FormatNumber(crfValue), "30")
        _samples.Text = If(state.Samples.HasValue, state.Samples.GetValueOrDefault().ToString(CultureInfo.InvariantCulture), "")
        _sampleDuration.Text = state.SampleDuration
        _vmafModel.Text = If(String.IsNullOrWhiteSpace(state.VmafModel), "Auto", state.VmafModel)
        _vmafModelStatus = ui.CreateLabel("Auto = ab-av1 自动模型", New ExtLabelOptions With {
            .Tone = ExtControlTone.Secondary, .FontSizeInPoints = 8.5F
        })
        _refreshModelsButton = CreateButton("扫描模型", AddressOf RefreshModels)
        _browseModelButton = CreateButton("本地 JSON", AddressOf BrowseVmafModel)
        _modelOptions = ui.CreateVerticalLayout()
        UpdateScoreMetricUi()
        layout.Add(CreateParameterLayout())
        layout.AddSpacing(6)

        _stopButton = CreateButton("停止", AddressOf StopTasks, ExtControlTone.Danger)
        _pauseResumeButton = CreateButton("暂停 / 恢复", AddressOf PauseOrResumeTasks)
        _removeButton = CreateButton("移除", AddressOf RemoveTasks)
        _resetButton = CreateButton("重置状态", AddressOf ResetTasks)
        _startButton = CreateButton("开始", AddressOf StartQueue, ExtControlTone.Success)
        layout.Add(CreateTaskToolbar())
        layout.AddSpacing(2)
        ' 640 宽时给表格内边距和滚动条留出空间，其余宽度全部留给文件名。
        _fileList = ui.CreateTable({
            New ExtTableColumn("文件", 80, Fill:=True), New ExtTableColumn("状态", 80),
            New ExtTableColumn("CRF", 56), New ExtTableColumn("分数", 88),
            New ExtTableColumn("预测大小（视频流）", 160), New ExtTableColumn("预测耗时", 100)
        }, New ExtTableOptions With {.MultiSelect = True})
        _fileList.Control.Name = "AbAv1SampleFiles"
        layout.Add(_fileList, 1, New ExtLayoutItemOptions With {.MinimumHeight = 140})

        _status = ui.CreateLabel(String.Empty, New ExtLabelOptions With {
            .Tone = ExtControlTone.Secondary, .FontSizeInPoints = 9.0F
        })
        _progressRing = ui.CreateProgressRing()
        _progressRing.Visible = False
        _footer = ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Spacing = 8})
        _footer.Add(_progressRing)
        _footer.Add(_status, 1)
        _footer.Visible = False
        ' 进度消息频繁变化时固定状态栏高度，避免任务列表反复伸缩。
        layout.Add(_footer, options:=New ExtLayoutItemOptions With {.Height = 26})
        page.SetLayout(layout)

        _progressRenderTimer = New System.Windows.Forms.Timer With {.Interval = 80}
        AddHandler _progressRenderTimer.Tick, AddressOf ProgressRenderTimerTick
        AddHandler _scoreMetric.TextChanged, AddressOf ScoreMetricChanged
        For Each editor In {_crf, _samples, _sampleDuration}
            AddHandler editor.TextChanged, AddressOf SampleSettingsChanged
        Next
        AddHandler _vmafModel.TextChanged, AddressOf SampleSettingsChanged
        AddHandler _fileList.SelectionChanged, AddressOf QueueSelectionChanged
        AddHandler _fileList.Control.KeyDown, AddressOf QueueKeyDown
        AddHandler _fileList.Control.MouseUp, AddressOf QueueMouseUp
        For Each target In {View, layout.Control, _fileList.Control}
            target.AllowDrop = True
            AddHandler target.DragEnter, AddressOf FilesDragEnter
            AddHandler target.DragOver, AddressOf FilesDragOver
            AddHandler target.DragDrop, AddressOf FilesDragDrop
        Next
        AddHandler View.HandleCreated, AddressOf SampleEncodePanelLoad
        AddHandler View.Disposed, Sub() Dispose()
        RefreshFromHost()
        RefreshActionButtons()
        If View.IsHandleCreated Then SampleEncodePanelLoad(View, EventArgs.Empty)
    End Sub

    Private Function CreateButton(text As String, handler As EventHandler,
                                  Optional tone As ExtControlTone = ExtControlTone.Default) As IExtButton
        Dim button = _ui.CreateButton(text, New ExtButtonOptions With {.Tone = tone})
        AddHandler button.Click, handler
        Return button
    End Function

    Private Function CreateCaption(title As String, description As String) As IExtLayout
        Dim caption = _ui.CreateHorizontalLayout()
        caption.Add(_ui.CreateLabel(title, New ExtLabelOptions With {.FontSizeInPoints = 11.0F}))
        caption.Add(_ui.CreateLabel(description, New ExtLabelOptions With {
            .Tone = ExtControlTone.Secondary, .FontSizeInPoints = 9.0F
        }), 1)
        Return caption
    End Function

    Private Function CreateParameterLayout() As IExtLayout
        ' 左侧预览占满同排高度，窄窗时按完整分组换行。宿主统一处理 DPI 和界面倍率。
        Dim captionSize As New ExtLayoutItemOptions With {.MinimumHeight = 24}
        Dim preview = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Spacing = 6})
        preview.Add(CreateCaption("参数预览", "只读快照"), options:=captionSize)
        preview.Add(_preview, 1, New ExtLayoutItemOptions With {.MinimumHeight = 96})

        Dim settings = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Spacing = 6})
        settings.Add(CreateCaption("样本参数", "不影响正式队列"), options:=captionSize)
        Dim fields = _ui.CreateGridLayout()
        fields.Add(_scoreMetric, 0, 0)
        fields.Add(_crf, 0, 1)
        fields.Add(_samples, 1, 0)
        fields.Add(_sampleDuration, 1, 1)
        settings.Add(fields)
        _modelOptions.Padding = New Padding(0, 4, 0, 0)
        Dim model = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Spacing = 4})
        model.Add(_vmafModel, 1)
        model.Add(_ui.CreateLabel("", New ExtLabelOptions With {.ToolTip = VmafModelScanner.AutomaticModelHelp}),
                  options:=New ExtLayoutItemOptions With {.Width = 22})
        _modelOptions.Add(model)
        Dim actions = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
        actions.Add(_refreshModelsButton, options:=New ExtLayoutItemOptions With {
            .MinimumWidth = 96, .VerticalAlignment = ExtLayoutAlignment.Center
        })
        actions.Add(_browseModelButton, options:=New ExtLayoutItemOptions With {
            .MinimumWidth = 104, .VerticalAlignment = ExtLayoutAlignment.Center
        })
        actions.Add(_vmafModelStatus, 1, New ExtLayoutItemOptions With {.MinimumWidth = 160})
        _modelOptions.Add(actions)
        settings.Add(_modelOptions)

        Dim columns = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True, .Spacing = 20})
        columns.Add(preview, 44, New ExtLayoutItemOptions With {.MinimumWidth = 208})
        columns.Add(settings, 56, New ExtLayoutItemOptions With {.MinimumWidth = 350})
        Return columns
    End Function

    Private Function CreateTaskToolbar() As IExtLayout
        Dim files = _ui.CreateHorizontalLayout()
        files.Add(CreateButton("添加媒体", AddressOf AddFiles), options:=New ExtLayoutItemOptions With {.MinimumWidth = 112})
        files.Add(_removeButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 80})
        Dim execution = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
        execution.Add(_startButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 90})
        execution.Add(_pauseResumeButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 110})
        execution.Add(_stopButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 80})
        execution.Add(_resetButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 96})
        Dim actions = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True, .Spacing = 20})
        actions.Add(files)
        actions.Add(execution)
        Return actions
    End Function

    Friend ReadOnly Property View As Control

    Friend ReadOnly Property IsDisposed As Boolean
        Get
            Return _resourcesDisposed OrElse View.IsDisposed OrElse View.Disposing
        End Get
    End Property

    Friend ReadOnly Property PreviewText As String
        Get
            Return _preview.Text
        End Get
    End Property

    Friend ReadOnly Property IsRunning As Boolean
        Get
            Return _running
        End Get
    End Property

    Public Sub Dispose() Implements IDisposable.Dispose
        If _resourcesDisposed Then Return
        _resourcesDisposed = True
        _lifetimeCancellation.Cancel()
        _progressRenderTimer.Stop()
        _progressRenderTimer.Dispose()
        _taskContextMenu?.Dispose()
        If _schedulerTask Is Nothing OrElse _schedulerTask.IsCompleted Then
            _lifetimeCancellation.Dispose()
        Else
            Dim cleanup = _schedulerTask.ContinueWith(Sub(completed) _lifetimeCancellation.Dispose(), TaskScheduler.Default)
        End If
        If Not View.IsDisposed AndAlso Not View.Disposing Then View.Dispose()
    End Sub

    Friend Sub RefreshFromHost()
        If _running OrElse _resourcesDisposed Then Return
        Try
            _presetJson = _presetProvider()
            _currentProfile = PresetProfile.LoadJsonForPreview(_presetJson)
            RefreshPreview()
        Catch ex As Exception
            _currentProfile = Nothing
            _preview.Text = "无法读取当前参数：" & ex.Message
            _startButton.Enabled = False
        End Try
    End Sub

    Private Sub RefreshPreview()
        If _resourcesDisposed OrElse _currentProfile Is Nothing Then Return
        Try
            Dim profile = If(_running, _queueProfile, _currentProfile)
            Dim settings = If(_running, _queueSettings, ReadSettings())
            _preview.Text = profile.BuildSampleParameterPreview(settings)
            _startButton.Enabled = Not _running
        Catch ex As Exception
            _preview.Text = ex.Message
            _startButton.Enabled = False
        End Try
    End Sub

    Private Function GetProfileForCommands() As PresetProfile
        If _running Then Return _queueProfile
        RefreshFromHost()
        If _currentProfile Is Nothing Then Throw New InvalidOperationException("无法读取当前 3FUI 参数。")
        Return _currentProfile
    End Function

    Private Sub SampleSettingsChanged(sender As Object, e As EventArgs)
        RefreshPreview()
    End Sub

    Private Async Sub SampleEncodePanelLoad(sender As Object, e As EventArgs)
        If Not _initialModelScanStarted AndAlso GetSelectedMetric() = QualityScoreMetric.Vmaf Then
            Await RefreshVmafModelsAsync()
        End If
    End Sub

    Private Async Sub ScoreMetricChanged(sender As Object, e As EventArgs)
        UpdateScoreMetricUi()
        RefreshPreview()
        If Not _initialModelScanStarted AndAlso View.IsHandleCreated AndAlso GetSelectedMetric() = QualityScoreMetric.Vmaf Then
            Await RefreshVmafModelsAsync()
        End If
    End Sub

    Private Function GetSelectedMetric() As QualityScoreMetric
        Return If(String.Equals(_scoreMetric.Text, "XPSNR", StringComparison.OrdinalIgnoreCase),
                  QualityScoreMetric.Xpsnr, QualityScoreMetric.Vmaf)
    End Function

    Private Sub UpdateScoreMetricUi()
        _modelOptions.Visible = GetSelectedMetric() = QualityScoreMetric.Vmaf
    End Sub

    Private Async Sub RefreshModels(sender As Object, e As EventArgs)
        If Not _running Then Await RefreshVmafModelsAsync()
    End Sub

    Private Async Function RefreshVmafModelsAsync() As Task
        If _scanningModels OrElse _resourcesDisposed OrElse GetSelectedMetric() <> QualityScoreMetric.Vmaf Then Return
        _scanningModels = True
        _initialModelScanStarted = True
        _refreshModelsButton.Enabled = False
        _vmafModelStatus.Text = "正在扫描当前 ffmpeg…"
        Try
            Dim result = Await VmafModelScanner.ScanAsync(_lifetimeCancellation.Token)
            If _resourcesDisposed Then Return
            Dim selected = _vmafModel.Text
            Using _vmafModel.SuppressValueNotifications()
                _vmafModel.SetItems(result.Models.Prepend("Auto").Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
                _vmafModel.Text = If(String.IsNullOrWhiteSpace(selected), "Auto", selected)
            End Using
            _vmafModelStatus.Tone = If(result.ErrorMessage = "", ExtControlTone.Success, ExtControlTone.Warning)
            _vmafModelStatus.Text = If(result.ErrorMessage = "", $"发现 {result.Models.Count} 个模型 · {Path.GetFileName(result.FfmpegPath)}", result.ErrorMessage)
            RefreshPreview()
        Catch ex As OperationCanceledException
        Catch ex As Exception
            If Not _resourcesDisposed Then _vmafModelStatus.Text = "扫描失败：" & ex.Message
        Finally
            _scanningModels = False
            If Not _resourcesDisposed Then _refreshModelsButton.Enabled = Not _running
        End Try
    End Function

    Private Sub BrowseVmafModel(sender As Object, e As EventArgs)
        Using dialog As New OpenFileDialog With {
            .Title = "选择本地 VMAF 模型", .Filter = "VMAF 模型 JSON (*.json)|*.json|所有文件 (*.*)|*.*", .CheckFileExists = True
        }
            If dialog.ShowDialog(View.FindForm()) = DialogResult.OK Then _vmafModel.Text = dialog.FileName
        End Using
    End Sub

    Private Sub AddFiles(sender As Object, e As EventArgs)
        Using dialog As New OpenFileDialog With {
            .Title = "选择要进行样本编码的媒体文件",
            .Filter = "媒体文件|*.mkv;*.mp4;*.mov;*.m4v;*.webm;*.avi;*.ts;*.m2ts;*.flv;*.wmv|所有文件 (*.*)|*.*",
            .CheckFileExists = True,
            .Multiselect = True
        }
            If dialog.ShowDialog(View.FindForm()) <> DialogResult.OK Then Return
            Dim added = AddFilePaths(dialog.FileNames)
            UpdateAddFilesStatus(added, dialog.FileNames.Length, dragged:=False)
        End Using
    End Sub

    Private Sub FilesDragEnter(sender As Object, e As DragEventArgs)
        SetFileDropEffect(e)
    End Sub

    Private Sub FilesDragOver(sender As Object, e As DragEventArgs)
        SetFileDropEffect(e)
    End Sub

    Private Sub FilesDragDrop(sender As Object, e As DragEventArgs)
        If e.Data Is Nothing OrElse Not e.Data.GetDataPresent(DataFormats.FileDrop) Then Return
        Dim dropped = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
        If dropped Is Nothing Then Return
        Dim added = AddFilePaths(dropped)
        UpdateAddFilesStatus(added, dropped.Length, dragged:=True)
    End Sub

    Private Shared Sub SetFileDropEffect(e As DragEventArgs)
        If e.Data IsNot Nothing AndAlso
           e.Data.GetDataPresent(DataFormats.FileDrop) AndAlso
           (e.AllowedEffect And DragDropEffects.Copy) = DragDropEffects.Copy Then
            e.Effect = DragDropEffects.Copy
        Else
            e.Effect = DragDropEffects.None
        End If
    End Sub

    Friend Function AddFilePaths(filePaths As IEnumerable(Of String)) As Integer
        Dim knownPaths = _items.Select(Function(item) item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
        Dim added = 0
        For Each candidate In filePaths
            If String.IsNullOrWhiteSpace(candidate) OrElse Not File.Exists(candidate) Then Continue For
            Dim filePath = Path.GetFullPath(candidate)
            If Not knownPaths.Add(filePath) Then Continue For
            _items.Add(New SampleQueueFileItem(filePath))
            added += 1
        Next
        If added > 0 Then RebuildRows()
        Return added
    End Function

    Private Sub RebuildRows()
        _fileList.SetRows(_items.Select(Function(item) item.ToRow()).ToArray())
        RefreshActionButtons()
    End Sub

    Private Sub UpdateAddFilesStatus(added As Integer, supplied As Integer, dragged As Boolean)
        Dim action = If(dragged, "拖入", "选择")
        If added > 0 Then
            Dim skipped = supplied - added
            Dim suffix = If(skipped > 0, $"，忽略 {skipped} 个重复项或非文件项", String.Empty)
            If _running Then
                UpdateStatus($"已{action} {added} 个文件并加入等待队列{suffix}")
            Else
                UpdateStatus($"已{action}并添加 {added} 个文件，列表共 {_items.Count} 个{suffix}")
            End If
        ElseIf supplied > 0 Then
            UpdateStatus($"未添加文件：{action}内容均为重复项或非文件项")
        End If
    End Sub

    Private Async Sub StartQueue(sender As Object, e As EventArgs)
        Try
            Await RunPendingAsync()
        Catch ex As OperationCanceledException
        Catch ex As Exception
            If Not _resourcesDisposed Then UpdateStatus("无法开始：" & ex.Message)
        End Try
    End Sub

    Friend Async Function RunPendingAsync() As Task
        If _running OrElse _resourcesDisposed Then Return
        If Not _items.Any(Function(item) item.State = SampleTaskState.Pending) Then
            Throw New InvalidOperationException("没有等待中的任务；请添加文件或重置任务状态。")
        End If
        ' 每批任务开始时捕获一次最新参数，批内所有文件和运行中的预览共用这一份不可变快照。
        _presetJson = _presetProvider()
        Dim profile = PresetProfile.LoadJson(_presetJson)
        Dim settings = ReadSettings()
        _currentProfile = profile
        _queueProfile = profile
        _queueSettings = settings
        SetRunning(True)
        RefreshPreview()
        Try
            _schedulerTask = RunQueueAsync(profile, settings)
            Await _schedulerTask
        Finally
            _schedulerTask = Nothing
            If Not _resourcesDisposed Then
                SetRunning(False)
                RefreshPreview()
            End If
        End Try
    End Function

    Private Async Function RunQueueAsync(profile As PresetProfile,
                                         settings As SampleEncodeSettings) As Task
        While Not _lifetimeCancellation.IsCancellationRequested
            Dim item = _items.FirstOrDefault(Function(value) value.State = SampleTaskState.Pending)
            If item Is Nothing Then
                Await Task.Yield()
                If IsDisposed Then Exit While
                item = _items.FirstOrDefault(Function(value) value.State = SampleTaskState.Pending)
                If item Is Nothing Then Exit While
            End If
            Await RunQueueItemAsync(item, profile, settings)
        End While

        If Not IsDisposed Then
            Dim completed = _items.Where(Function(value) value.State = SampleTaskState.Completed).Count()
            Dim failed = _items.Where(Function(value) value.State = SampleTaskState.Failed).Count()
            Dim stopped = _items.Where(Function(value) value.State = SampleTaskState.Stopped).Count()
            UpdateStatus($"样本队列结束：{completed} 个完成，{failed} 个失败，{stopped} 个已停止")
        End If
    End Function

    Private Async Function RunQueueItemAsync(item As SampleQueueFileItem,
                                             profile As PresetProfile,
                                             settings As SampleEncodeSettings) As Task
        _activeItem = item
        item.Runner = New AbAv1Runner()
        item.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token)
        item.Crf = SearchSettings.FormatNumber(settings.Crf)
        item.State = SampleTaskState.Running
        item.Detail = New ExtTableDetail(item.Path, ExtControlTone.Secondary)
        UpdateStatus($"{Path.GetFileName(item.Path)} · 正在启动 ab-av1 sample-encode")
        RefreshRows({item})
        RefreshActionButtons()

        Dim localItem = item
        Dim progress As New Progress(Of SearchProgress)(
            Sub(update)
                If IsDisposed Then Return
                QueueProgressRender(localItem, update)
            End Sub)
        Try
            Dim result = Await item.Runner.SampleEncodeAsync(
                profile,
                item.Path,
                settings,
                progress,
                item.Cancellation.Token)
            If _resourcesDisposed Then Return
            item.Result = result
            item.Crf = SearchSettings.FormatNumber(result.Crf)
            item.Score = FormatMetricScore(result.Metric, result.Score)
            item.State = SampleTaskState.Completed

            Dim detail = $"预测完整编码：{FormatBytes(result.PredictedEncodeSize)}"
            If result.PredictedEncodeSeconds > 0 Then detail &= $" · {FormatDuration(result.PredictedEncodeSeconds)}"
            If result.PredictedEncodePercent > 0 Then detail &= $" · 输入大小的 {result.PredictedEncodePercent.ToString("0.##", CultureInfo.InvariantCulture)}%"
            item.Detail = New ExtTableDetail(detail, ExtControlTone.Secondary)
        Catch ex As OperationCanceledException
            item.State = SampleTaskState.Stopped
            item.Detail = New ExtTableDetail("任务已停止；可重置后重新评估", ExtControlTone.Warning)
        Catch ex As Exception
            If item.Cancellation IsNot Nothing AndAlso item.Cancellation.IsCancellationRequested Then
                item.State = SampleTaskState.Stopped
                item.Detail = New ExtTableDetail("任务已停止；可重置后重新评估", ExtControlTone.Warning)
            Else
                item.ErrorMessage = ex.Message
                item.State = SampleTaskState.Failed
                item.Detail = New ExtTableDetail(CompactMessage(ex.Message), ExtControlTone.Danger)
            End If
        Finally
            ClearPendingProgress(item)
            If item.Runner IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(item.Runner.CurrentCommandLine) Then
                item.CommandLine = item.Runner.CurrentCommandLine
            End If
            item.Cancellation?.Dispose()
            item.Cancellation = Nothing
            item.Runner = Nothing
            If Object.ReferenceEquals(_activeItem, item) Then _activeItem = Nothing
            If Not IsDisposed Then
                RefreshRows({item})
                RefreshActionButtons()
            End If
        End Try
    End Function

    Private Sub StopTasks(sender As Object, e As EventArgs)
        Dim targets = GetOperationTargets(fallbackToActive:=True)
        If targets.Count = 0 Then
            UpdateStatus("请选择要停止的任务，或等待任务开始运行。")
            Return
        End If
        Dim changed = 0
        For Each item In targets
            Select Case item.State
                Case SampleTaskState.Pending
                    item.State = SampleTaskState.Stopped
                    item.Detail = New ExtTableDetail("任务未启动即被停止；可重置后重新评估", ExtControlTone.Warning)
                    changed += 1
                Case SampleTaskState.Running, SampleTaskState.Paused
                    item.State = SampleTaskState.Stopping
                    item.Cancellation?.Cancel()
                    changed += 1
            End Select
        Next
        If changed > 0 Then
            UpdateStatus($"正在停止 {changed} 个任务…")
            RefreshRows(targets)
        End If
        RefreshActionButtons()
    End Sub

    Private Sub PauseOrResumeTasks(sender As Object, e As EventArgs)
        Dim targets = GetOperationTargets(fallbackToActive:=True)
        Dim activeTargets = targets.Where(
            Function(item) item.State = SampleTaskState.Running OrElse
                           item.State = SampleTaskState.Paused).ToList()
        If activeTargets.Count = 0 Then
            UpdateStatus("请选择正在运行或已暂停的任务。")
            Return
        End If
        Dim shouldPause = activeTargets.Any(Function(item) item.State = SampleTaskState.Running)
        Dim changed = 0
        Dim lastError = String.Empty
        For Each item In activeTargets
            If item.Runner Is Nothing Then Continue For
            Dim errorMessage As String = Nothing
            If shouldPause AndAlso item.State = SampleTaskState.Running Then
                If item.Runner.TryPause(errorMessage) Then
                    item.State = SampleTaskState.Paused
                    changed += 1
                Else
                    lastError = errorMessage
                End If
            ElseIf Not shouldPause AndAlso item.State = SampleTaskState.Paused Then
                If item.Runner.TryResume(errorMessage) Then
                    item.State = SampleTaskState.Running
                    changed += 1
                Else
                    lastError = errorMessage
                End If
            End If
        Next
        If changed > 0 Then
            UpdateStatus(If(shouldPause,
                            $"已暂停 {changed} 个运行任务；其他状态的任务未受影响。",
                            $"已恢复 {changed} 个暂停任务；其他状态的任务未受影响。"))
            RefreshRows(activeTargets)
        ElseIf lastError <> "" Then
            UpdateStatus("无法切换状态：" & CompactMessage(lastError))
        Else
            UpdateStatus("所选任务中没有可执行此操作的活动任务。")
        End If
        RefreshActionButtons()
    End Sub

    Private Sub RemoveTasks(sender As Object, e As EventArgs)
        Dim targets = GetSelectedQueueItems()
        If targets.Count = 0 Then
            UpdateStatus("请先选择要移除的任务。")
            Return
        End If
        If targets.Any(Function(item) item.State = SampleTaskState.Running OrElse
                                       item.State = SampleTaskState.Paused OrElse
                                       item.State = SampleTaskState.Stopping) Then
            UpdateStatus("运行中、已暂停或正在停止的任务不能直接移除；请先停止。")
            Return
        End If
        Dim removed = targets.ToHashSet()
        _items.RemoveAll(Function(item) removed.Contains(item))
        RebuildRows()
        UpdateStatus($"已移除 {targets.Count} 个任务。")
    End Sub

    Private Sub ResetTasks(sender As Object, e As EventArgs)
        Dim targets = GetSelectedQueueItems()
        If targets.Count = 0 Then
            UpdateStatus("请先选择要重置状态的任务。")
            Return
        End If
        Dim changed = 0
        For Each item In targets
            If item.State = SampleTaskState.Running OrElse
               item.State = SampleTaskState.Paused OrElse
               item.State = SampleTaskState.Stopping Then Continue For
            item.Result = Nothing
            item.ErrorMessage = String.Empty
            item.CommandLine = String.Empty
            item.Crf = "—"
            item.Score = "—"
            item.State = SampleTaskState.Pending
            item.Detail = New ExtTableDetail(item.Path, ExtControlTone.Secondary)
            changed += 1
        Next
        If changed > 0 Then
            RefreshRows(targets)
            UpdateStatus($"已重置 {changed} 个任务；运行中的队列会自动继续处理。")
        Else
            UpdateStatus("所选任务正在运行，无法重置。")
        End If
        RefreshActionButtons()
    End Sub

    Private Sub QueueKeyDown(sender As Object, e As KeyEventArgs)
        If e.KeyCode = Keys.Delete Then
            RemoveTasks(sender, EventArgs.Empty)
            e.Handled = True
        End If
    End Sub

    Private Sub QueueMouseUp(sender As Object, e As MouseEventArgs)
        If e.Button <> MouseButtons.Right Then Return
        _taskContextMenu?.Dispose()
        _taskContextMenu = Nothing
        Dim row = _fileList.HitTest(e.Location)
        _contextMenuTarget = Nothing
        If row IsNot Nothing Then
            _contextMenuTarget = _items.FirstOrDefault(Function(item) item.Path = row.Key)
            If Not _fileList.SelectedKeys.Contains(row.Key) Then _fileList.SelectedKeys = {row.Key}
        End If
        Dim actions = BuildTaskContextMenu()
        If actions.Count = 0 Then Return
        _taskContextMenu = _ui.CreatePopupMenu(actions)
        _taskContextMenu.ShowAt(_fileList, e.Location)
    End Sub

    Private Function BuildTaskContextMenu() As List(Of ExtPopupMenuItem)
        Dim actions As New List(Of ExtPopupMenuItem)
        Dim separator As New ExtPopupMenuItem("") With {.IsSeparator = True}
        Dim selected = GetSelectedQueueItems()
        Dim targets = GetOperationTargets(fallbackToActive:=True)
        Dim activeTargets = targets.Where(
            Function(item) item.State = SampleTaskState.Running OrElse
                           item.State = SampleTaskState.Paused).ToList()

        If _contextMenuTarget IsNot Nothing Then
            actions.Add(New ExtPopupMenuItem("复制此任务的完整命令行", Sub() CopyTaskCommandLine(Me, EventArgs.Empty)))
        End If
        Dim hasLifecycleAction = (Not _running AndAlso _items.Any(Function(item) item.State = SampleTaskState.Pending)) OrElse
                                 activeTargets.Count > 0 OrElse
                                 targets.Any(Function(item) item.State = SampleTaskState.Pending OrElse
                                                           item.State = SampleTaskState.Running OrElse
                                                           item.State = SampleTaskState.Paused)
        If hasLifecycleAction AndAlso actions.Count > 0 Then actions.Add(separator)
        If Not _running AndAlso _items.Any(Function(item) item.State = SampleTaskState.Pending) Then
            actions.Add(New ExtPopupMenuItem("开始样本编码", Sub() StartQueue(Me, EventArgs.Empty)))
        End If
        If activeTargets.Any(Function(item) item.State = SampleTaskState.Running) Then
            actions.Add(New ExtPopupMenuItem("暂停", Sub() PauseOrResumeTasks(Me, EventArgs.Empty)))
        ElseIf activeTargets.Count > 0 Then
            actions.Add(New ExtPopupMenuItem("恢复", Sub() PauseOrResumeTasks(Me, EventArgs.Empty)))
        End If
        If targets.Any(Function(item) item.State = SampleTaskState.Pending OrElse
                                      item.State = SampleTaskState.Running OrElse
                                      item.State = SampleTaskState.Paused) Then
            actions.Add(New ExtPopupMenuItem("停止", Sub() StopTasks(Me, EventArgs.Empty)))
        End If
        Dim canReset = selected.Any(
            Function(item) item.State <> SampleTaskState.Running AndAlso
                           item.State <> SampleTaskState.Paused AndAlso
                           item.State <> SampleTaskState.Stopping)
        Dim canRemove = selected.Count > 0 AndAlso
                        Not selected.Any(
                            Function(item) item.State = SampleTaskState.Running OrElse
                                           item.State = SampleTaskState.Paused OrElse
                                           item.State = SampleTaskState.Stopping)
        If canReset OrElse canRemove Then
            If actions.Count > 0 Then actions.Add(separator)
            If canReset Then actions.Add(New ExtPopupMenuItem("重置所选任务状态", Sub() ResetTasks(Me, EventArgs.Empty)))
            If canRemove Then actions.Add(New ExtPopupMenuItem("移除所选任务", Sub() RemoveTasks(Me, EventArgs.Empty)))
        End If
        Return actions
    End Function

    Private Async Sub CopyTaskCommandLine(sender As Object, e As EventArgs)
        Dim item = _contextMenuTarget
        If item Is Nothing OrElse Not _items.Contains(item) Then
            UpdateStatus("未找到要复制命令行的任务。")
            Return
        End If
        Try
            Dim commandLine = item.CommandLine
            If String.IsNullOrWhiteSpace(commandLine) AndAlso item.Runner IsNot Nothing Then
                commandLine = item.Runner.CurrentCommandLine
            End If
            If String.IsNullOrWhiteSpace(commandLine) Then
                Dim profile = GetProfileForCommands()
                Dim settings = ReadSettings()
                commandLine = Await AbAv1Runner.BuildSampleCommandLineAsync(
                    profile,
                    item.Path,
                    settings,
                    _lifetimeCancellation.Token)
            End If
            CopyCommandLineToClipboard(
                commandLine,
                $"已复制 {Path.GetFileName(item.Path)} 的完整 sample-encode 命令行。")
        Catch ex As OperationCanceledException When _lifetimeCancellation.IsCancellationRequested
        Catch ex As Exception
            ShowCopyCommandLineError(ex)
        End Try
    End Sub

    Private Sub CopyCommandLineToClipboard(commandLine As String, successMessage As String)
        If _resourcesDisposed Then Return
        If String.IsNullOrWhiteSpace(commandLine) Then Throw New InvalidOperationException("生成的命令行为空。")
        Clipboard.SetText(commandLine)
        UpdateStatus(successMessage)
    End Sub

    Private Sub ShowCopyCommandLineError(exception As Exception)
        If _resourcesDisposed Then Return
        Dim message = "无法复制命令行：" & CompactMessage(exception.Message)
        UpdateStatus(message)
        MessageBox.Show(View.FindForm(), exception.Message, "复制 ab-av1 命令行", MessageBoxButtons.OK, MessageBoxIcon.Warning)
    End Sub

    Private Sub QueueSelectionChanged(sender As Object, e As EventArgs)
        RefreshActionButtons()
    End Sub

    Private Function GetSelectedQueueItems() As List(Of SampleQueueFileItem)
        Dim selected = _fileList.SelectedKeys.ToHashSet(StringComparer.Ordinal)
        Return _items.Where(Function(item) selected.Contains(item.Path)).ToList()
    End Function

    Private Function GetOperationTargets(fallbackToActive As Boolean) As List(Of SampleQueueFileItem)
        Dim selected = GetSelectedQueueItems()
        If selected.Count = 0 AndAlso fallbackToActive AndAlso _activeItem IsNot Nothing Then selected.Add(_activeItem)
        Return selected
    End Function

    Friend Function ReadSettings() As SampleEncodeSettings
        Dim crf As Double
        If Not TryParseNumber(_crf.Text, crf) Then Throw New FormatException("CRF 不是有效数字。")
        Dim samples As Integer? = Nothing
        If Not String.IsNullOrWhiteSpace(_samples.Text) Then
            Dim value As Integer
            If Not Integer.TryParse(_samples.Text.Trim(), value) Then Throw New FormatException("采样数量不是有效整数。")
            samples = value
        End If
        Dim model = _vmafModel.Text.Trim()
        Dim settings As New SampleEncodeSettings With {
            .Metric = GetSelectedMetric(), .Crf = crf, .Samples = samples,
            .SampleDuration = _sampleDuration.Text.Trim(),
            .VmafModel = If(String.Equals(model, "Auto", StringComparison.OrdinalIgnoreCase), String.Empty, model)
        }
        settings.Validate()
        Return settings
    End Function

    Private Sub SetRunning(value As Boolean)
        _running = value
        _startButton.Enabled = Not value
        _refreshParametersButton.Enabled = Not value
        For Each editor As IExtControl In New IExtControl() {_scoreMetric, _crf, _samples, _sampleDuration, _vmafModel, _browseModelButton}
            editor.Enabled = Not value
        Next
        _refreshModelsButton.Enabled = Not value AndAlso Not _scanningModels
        _progressRing.Visible = value
        _progressRing.IsRunning = value
        _footer.Visible = value OrElse Not String.IsNullOrWhiteSpace(_status.Text)
        RefreshActionButtons()
    End Sub

    Private Shared Function FormatBytes(bytes As Long) As String
        If bytes <= 0 Then Return "—"
        Dim value As Double = bytes
        Dim units = {"B", "KiB", "MiB", "GiB", "TiB"}
        Dim index = 0
        While value >= 1024 AndAlso index < units.Length - 1
            value /= 1024
            index += 1
        End While
        Return value.ToString("0.##", CultureInfo.InvariantCulture) & " " & units(index)
    End Function

    Private Sub RefreshActionButtons()
        If IsDisposed Then Return
        Dim selected = GetSelectedQueueItems()
        Dim targets = If(selected.Count > 0,
                         selected,
                         If(_activeItem Is Nothing,
                            New List(Of SampleQueueFileItem)(),
                            New List(Of SampleQueueFileItem) From {_activeItem}))
        _stopButton.Enabled = targets.Any(Function(item) item.State = SampleTaskState.Pending OrElse
                                                         item.State = SampleTaskState.Running OrElse
                                                         item.State = SampleTaskState.Paused)
        Dim activeTargets = targets.Where(
            Function(item) item.State = SampleTaskState.Running OrElse
                           item.State = SampleTaskState.Paused).ToList()
        _pauseResumeButton.Enabled = activeTargets.Count > 0
        If activeTargets.Any(Function(item) item.State = SampleTaskState.Running) Then
            _pauseResumeButton.Text = "暂停"
        ElseIf activeTargets.Count > 0 Then
            _pauseResumeButton.Text = "恢复"
        Else
            _pauseResumeButton.Text = "暂停 / 恢复"
        End If
        _removeButton.Enabled = selected.Count > 0 AndAlso
                                Not selected.Any(Function(item) item.State = SampleTaskState.Running OrElse
                                                               item.State = SampleTaskState.Paused OrElse
                                                               item.State = SampleTaskState.Stopping)
        _resetButton.Enabled = selected.Any(Function(item) item.State <> SampleTaskState.Running AndAlso
                                                           item.State <> SampleTaskState.Paused AndAlso
                                                           item.State <> SampleTaskState.Stopping)
    End Sub

    Private Sub QueueProgressRender(item As SampleQueueFileItem, update As SearchProgress)
        If IsDisposed OrElse item Is Nothing OrElse Not _items.Contains(item) Then Return
        If item.State <> SampleTaskState.Running AndAlso item.State <> SampleTaskState.Paused Then Return
        _pendingProgressItem = item
        _pendingProgressStatus = $"{Path.GetFileName(item.Path)} · {CompactMessage(update.Message)}"
        If update.TestedScore.HasValue Then
            Dim metric = update.Metric
            _pendingProgressScore = FormatMetricScore(metric, update.TestedScore.Value)
        End If
        If Not _progressRenderTimer.Enabled Then _progressRenderTimer.Start()
    End Sub

    Private Sub ProgressRenderTimerTick(sender As Object, e As EventArgs)
        _progressRenderTimer.Stop()
        FlushPendingProgressRender()
    End Sub

    Private Sub FlushPendingProgressRender()
        If IsDisposed Then Return
        Dim item = _pendingProgressItem
        Dim statusText = _pendingProgressStatus
        Dim scoreText = _pendingProgressScore
        _pendingProgressItem = Nothing
        _pendingProgressStatus = Nothing
        _pendingProgressScore = Nothing
        If statusText IsNot Nothing Then UpdateStatus(statusText)
        If item Is Nothing OrElse Not _items.Contains(item) Then Return
        If item.State <> SampleTaskState.Running AndAlso item.State <> SampleTaskState.Paused Then Return
        If scoreText IsNot Nothing AndAlso item.Score <> scoreText Then
            item.Score = scoreText
            RefreshRows({item})
        End If
    End Sub

    Private Sub ClearPendingProgress(item As SampleQueueFileItem)
        If Not Object.ReferenceEquals(_pendingProgressItem, item) Then Return
        If Not IsDisposed Then _progressRenderTimer.Stop()
        _pendingProgressItem = Nothing
        _pendingProgressStatus = Nothing
        _pendingProgressScore = Nothing
    End Sub

    Private Sub RefreshRows(items As IEnumerable(Of SampleQueueFileItem))
        If IsDisposed Then Return
        For Each item In items
            _fileList.UpdateRow(item.ToRow())
        Next
    End Sub

    Private Sub UpdateStatus(message As String)
        If IsDisposed Then Return
        Dim text = CompactMessage(message)
        If Not String.Equals(_status.Text, text, StringComparison.Ordinal) Then _status.Text = text
        _footer.Visible = _running OrElse Not String.IsNullOrWhiteSpace(text)
    End Sub

    Private Shared Function CompactMessage(message As String) As String
        If String.IsNullOrWhiteSpace(message) Then Return String.Empty
        Dim compact = String.Join(" ", message.Split({ControlChars.Cr, ControlChars.Lf}, StringSplitOptions.RemoveEmptyEntries)).Trim()
        If compact.Length > 260 Then compact = compact.Substring(0, 257) & "…"
        Return compact
    End Function

    Private Shared Function TryParseNumber(text As String, ByRef value As Double) As Boolean
        Return Double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, value) OrElse
               Double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, value)
    End Function

    Private Shared Function FormatMetricScore(metric As QualityScoreMetric, score As Double) As String
        Return $"{SearchSettings.GetMetricDisplayName(metric)} {score.ToString("0.###", CultureInfo.InvariantCulture)}"
    End Function

    Private Shared Function FormatDuration(seconds As Double) As String
        If Double.IsNaN(seconds) OrElse Double.IsInfinity(seconds) OrElse seconds <= 0 Then Return "—"
        Dim duration = TimeSpan.FromSeconds(seconds)
        If duration.TotalDays >= 1 Then Return $"{CInt(Math.Floor(duration.TotalDays))}天 {duration:hh\:mm\:ss}"
        If duration.TotalHours >= 1 Then Return duration.ToString("h\:mm\:ss", CultureInfo.InvariantCulture)
        Return duration.ToString("m\:ss", CultureInfo.InvariantCulture)
    End Function

    Private Enum SampleTaskState
        Pending
        Running
        Paused
        Stopping
        Completed
        Failed
        Stopped
    End Enum

    Private NotInheritable Class SampleQueueFileItem
        Public Sub New(path As String)
            Me.Path = path
            Detail = New ExtTableDetail(path, ExtControlTone.Secondary)
        End Sub

        Public ReadOnly Property Path As String
        Public Property State As SampleTaskState = SampleTaskState.Pending
        Public Property Runner As AbAv1Runner
        Public Property Cancellation As CancellationTokenSource
        Public Property Result As SampleEncodeResult
        Public Property ErrorMessage As String = String.Empty
        Public Property CommandLine As String = String.Empty
        Public Property Crf As String = "—"
        Public Property Score As String = "—"
        Public Property Detail As ExtTableDetail

        ' 使用路径作为稳定行键，刷新进度和增删队列项时由宿主按键保留选择。
        Public Function ToRow() As ExtTableRow
            Dim text As String
            Dim tone As ExtControlTone
            Select Case State
                Case SampleTaskState.Pending
                    text = "等待"
                    tone = ExtControlTone.Secondary
                Case SampleTaskState.Running
                    text = "样本编码中"
                    tone = ExtControlTone.Primary
                Case SampleTaskState.Paused
                    text = "已暂停"
                    tone = ExtControlTone.Warning
                Case SampleTaskState.Stopping
                    text = "正在停止"
                    tone = ExtControlTone.Warning
                Case SampleTaskState.Completed
                    text = "已完成"
                    tone = ExtControlTone.Success
                Case SampleTaskState.Failed
                    text = "失败"
                    tone = ExtControlTone.Danger
                Case SampleTaskState.Stopped
                    text = "已停止"
                    tone = ExtControlTone.Warning
                Case Else
                    text = State.ToString()
                    tone = ExtControlTone.Secondary
            End Select
            Dim size = If(Result Is Nothing, "—", FormatBytes(Result.PredictedEncodeSize))
            Dim duration = If(Result Is Nothing, "—", FormatDuration(Result.PredictedEncodeSeconds))
            Return New ExtTableRow(Path, {IO.Path.GetFileName(Path), text, Crf, Score, size, duration}) With {
                .CellTones = New Dictionary(Of Integer, ExtControlTone) From {
                    {1, tone}, {2, ExtControlTone.Secondary}, {3, ExtControlTone.Secondary},
                    {4, ExtControlTone.Secondary}, {5, ExtControlTone.Secondary}
                },
                .Details = {Detail}
            }
        End Function
    End Class
End Class
