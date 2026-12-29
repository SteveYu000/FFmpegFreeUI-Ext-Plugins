Imports System.Drawing
Imports System.Globalization
Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk

''' <summary>以独立的 SDK 编辑器保存目标分数和搜索选项，宿主负责参数行的主题和换行。</summary>
Friend NotInheritable Class QualitySettingsPanel
    Implements IDisposable

    Private Const RefreshDelayMilliseconds As Integer = 120
    Private Const AutomaticVmafModelText As String = "Auto"

    Private ReadOnly _context As IExtPluginUiContext
    Private ReadOnly _nativeFields As Control()
    Private ReadOnly _hiddenFields As New HashSet(Of Control)()
    Private ReadOnly _stateChanged As Action(Of String)
    Private ReadOnly _scanModelsAsync As Func(Of CancellationToken, Task(Of VmafModelScanResult))
    Private ReadOnly _lifetimeCancellation As New CancellationTokenSource()
    Private ReadOnly _refreshTimer As New System.Windows.Forms.Timer With {.Interval = RefreshDelayMilliseconds}
    Private ReadOnly _layout As IExtBoxLayout
    Private ReadOnly _modelRow As IExtBoxLayout
    Private ReadOnly _qualityMetric As IExtComboBox
    Private ReadOnly _qualityValue As IExtTextBox
    Private ReadOnly _minCrf As IExtTextBox
    Private ReadOnly _maxCrf As IExtTextBox
    Private ReadOnly _samples As IExtTextBox
    Private ReadOnly _sampleDuration As IExtTextBox
    Private ReadOnly _scoreTolerance As IExtTextBox
    Private ReadOnly _thorough As IExtCheckBox
    Private ReadOnly _vmafModel As IExtComboBox
    Private ReadOnly _scanModelsButton As IExtButton
    Private ReadOnly _modelStatus As IExtLabel
    Private ReadOnly _validationStatus As IExtLabel
    Private ReadOnly _environmentStatus As IExtLabel
    Private _resourcesDisposed As Boolean
    Private _modelScanAttempted As Boolean
    Private _modelScanInProgress As Boolean
    Private _scoreValidationMessage As String = String.Empty
    Private _settingsValidationMessage As String = String.Empty

    Public Sub New(context As IExtPluginUiContext, ui As IExtPluginControlFactory,
                   Optional stateChanged As Action(Of String) = Nothing,
                   Optional scanModelsAsync As Func(Of CancellationToken, Task(Of VmafModelScanResult)) = Nothing)
        ArgumentNullException.ThrowIfNull(context)
        ArgumentNullException.ThrowIfNull(ui)
        _context = context
        _nativeFields = FindNativeFields(context)
        _stateChanged = stateChanged
        _scanModelsAsync = If(scanModelsAsync, AddressOf VmafModelScanner.ScanAsync)
        _layout = ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(0, 10, 0, 0)})

        Dim scoreRow = ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
        _qualityMetric = ScoreEditors.CreateMetric(ui)
        _qualityMetric.Control.Name = "AbAv1QualityMetric"
        _qualityValue = ScoreEditors.CreateInput(ui, "目标分数", "如 95")
        _qualityValue.Control.Name = "AbAv1TargetScore"
        _environmentStatus = ui.CreateLabel(String.Empty)
        _environmentStatus.Control.Name = "AbAv1QualityValueStatus"
        scoreRow.Add(_qualityMetric)
        scoreRow.Add(_qualityValue)
        scoreRow.Add(_environmentStatus, 1, New ExtLayoutItemOptions With {.MinimumWidth = 220})
        _layout.Add(scoreRow)

        Dim searchRow = ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
        _minCrf = ScoreEditors.CreateInput(ui, "最小 CRF", "如 5")
        _maxCrf = ScoreEditors.CreateInput(ui, "最大 CRF", "如 55")
        _samples = ScoreEditors.CreateInput(ui, "采样数量", "留空自动")
        _sampleDuration = ScoreEditors.CreateInput(ui, "单段时长", "例如 20s")
        For Each editor In {_minCrf, _maxCrf, _samples, _sampleDuration}
            searchRow.Add(editor, 1, New ExtLayoutItemOptions With {.MinimumWidth = 164})
            AddHandler editor.TextChanged, AddressOf SettingsChanged
        Next
        _layout.Add(searchRow)

        Dim modeRow = ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
        _scoreTolerance = ScoreEditors.CreateInput(ui, "分数容差", "留空默认")
        _scoreTolerance.Control.Name = "AbAv1ScoreTolerance"
        _thorough = ui.CreateCheckBox("彻底搜索")
        modeRow.Add(WithHelp(ui, _scoreTolerance,
            "控制提前结束搜索时，测得分数可以比目标高多少。留空使用默认容差。填 0 时关闭按容差提前结束。与彻底搜索二选一，需 ab-av1 0.12.0 或更新版本。"))
        modeRow.Add(WithHelp(ui, _thorough, "搜索到更贴近目标值"))
        _layout.Add(modeRow)

        _modelRow = ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
        _vmafModel = ScoreEditors.CreateModel(ui)
        _scanModelsButton = ui.CreateButton("扫描模型")
        Dim browseButton = ui.CreateButton("本地 JSON")
        _modelStatus = ui.CreateLabel("Auto = ab-av1 自动模型", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
        _modelStatus.Control.Name = "AbAv1ModelStatus"
        _modelRow.Add(WithHelp(ui, _vmafModel, VmafModelScanner.AutomaticModelHelp), 2,
                      New ExtLayoutItemOptions With {.MinimumWidth = 250})
        _modelRow.Add(_scanModelsButton)
        _modelRow.Add(browseButton)
        _modelRow.Add(_modelStatus, 1, New ExtLayoutItemOptions With {.MinimumWidth = 190})
        _layout.Add(_modelRow)

        _validationStatus = ui.CreateLabel(String.Empty, New ExtLabelOptions With {.Tone = ExtControlTone.Danger})
        _validationStatus.Control.Name = "AbAv1ValidationStatus"
        _layout.Add(_validationStatus)

        AddHandler _qualityMetric.TextChanged, AddressOf QualityMetricChanged
        AddHandler _qualityValue.TextChanged, AddressOf QualityScoreChanged
        AddHandler _scoreTolerance.TextChanged, AddressOf SettingsChanged
        AddHandler _thorough.CheckedChanged, AddressOf SettingsChanged
        AddHandler _vmafModel.TextChanged, AddressOf SettingsChanged
        AddHandler _scanModelsButton.Click, AddressOf ScanModels
        AddHandler browseButton.Click, AddressOf BrowseModel
        AddHandler _refreshTimer.Tick, AddressOf RefreshTimerTick
        AddHandler _context.StateRestored, AddressOf OnStateRestored
        AddHandler View.HandleCreated, Sub() RequestAutomaticModelScan()
        AddHandler View.Disposed, Sub() ReleaseResources()
        RestoreState()
    End Sub

    Public ReadOnly Property View As Control
        Get
            Return _layout.Control
        End Get
    End Property

    Public ReadOnly Property IsDisposed As Boolean
        Get
            Return _resourcesDisposed OrElse View.IsDisposed
        End Get
    End Property

    Private Shared Function FindNativeFields(context As IExtPluginUiContext) As Control()
        Dim metric = context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityParameterName)
        Dim value = context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityValue)
        Dim row = metric?.Parent
        ' 两个原生字段共用独立停靠行时，一起收起间隔和帮助图标。
        ' 宿主为相对插入创建的 PluginSlot_ 随目标隐藏，不能把它误判成独立的编辑区。
        If row IsNot Nothing AndAlso row Is value?.Parent AndAlso row.Dock = DockStyle.Top AndAlso
           row IsNot context.AnchorControl AndAlso row.Parent Is context.AnchorControl.Parent AndAlso
           Not row.Contains(context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode)) AndAlso
           Not row.Controls.Cast(Of Control)().Any(
               Function(child) child IsNot metric AndAlso child IsNot value AndAlso child.HasChildren AndAlso
                               Not child.Name.StartsWith("PluginSlot_", StringComparison.Ordinal)) Then
            Return {row}
        End If
        Return {metric, value}.Where(Function(field) field IsNot Nothing).ToArray()
    End Function

    Private Sub ShowTargetSettings(active As Boolean)
        If Not View.IsDisposed AndAlso Not View.Disposing Then _layout.Visible = active
        For Each field In _nativeFields
            RemoveHandler field.VisibleChanged, AddressOf HideNativeField
            If field.IsDisposed OrElse field.Disposing Then Continue For
            If active Then
                ' 未选中质量页时 Visible 也为 False，等行实际显示后再隐藏，避免覆盖原本隐藏的状态。
                AddHandler field.VisibleChanged, AddressOf HideNativeField
                HideNativeField(field, EventArgs.Empty)
            ElseIf _hiddenFields.Remove(field) Then
                field.Visible = True
            End If
        Next
    End Sub

    Private Sub HideNativeField(sender As Object, e As EventArgs)
        Dim field = DirectCast(sender, Control)
        If Not field.Visible OrElse _resourcesDisposed Then Return
        _hiddenFields.Add(field)
        field.Visible = False
    End Sub

    ' 编辑器与提示图标作为完整的一项参与自动换行。
    Private Shared Function WithHelp(ui As IExtPluginControlFactory, editor As IExtEditor, text As String) As IExtBoxLayout
        Dim group = ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Spacing = 4})
        group.Add(editor, 1)
        group.Add(ui.CreateLabel(String.Empty, New ExtLabelOptions With {.ToolTip = text}),
                  options:=New ExtLayoutItemOptions With {.Width = 22, .Height = 32})
        Return group
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        ReleaseResources()
        If Not View.IsDisposed Then View.Dispose()
    End Sub

    Private Sub ReleaseResources()
        If _resourcesDisposed Then Return
        _resourcesDisposed = True
        ShowTargetSettings(False)
        RemoveHandler _context.StateRestored, AddressOf OnStateRestored
        _lifetimeCancellation.Cancel()
        _lifetimeCancellation.Dispose()
        _refreshTimer.Dispose()
    End Sub

    Public Sub SetActive(active As Boolean)
        If IsDisposed Then Return
        If View.InvokeRequired Then
            View.BeginInvoke(New Action(Of Boolean)(AddressOf SetActive), active)
            Return
        End If
        If active Then
            RestoreState(active)
        Else
            _refreshTimer.Stop()
            ShowTargetSettings(False)
        End If
    End Sub

    Private Sub OnStateRestored(sender As Object, e As EventArgs)
        If IsDisposed Then Return
        If View.InvokeRequired Then
            View.BeginInvoke(New Action(Sub() RestoreState()))
            Return
        End If
        RestoreState()
    End Sub

    Private Sub RestoreState(Optional active As Boolean? = Nothing)
        _refreshTimer.Stop()
        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        Using _layout.SuppressValueNotifications()
            _qualityMetric.Text = SearchSettings.GetMetricDisplayName(state.Metric)
            _qualityValue.Text = SearchSettings.FormatNumber(state.TargetScore)
            _minCrf.Text = SearchSettings.FormatNumber(state.MinCrf)
            _maxCrf.Text = SearchSettings.FormatNumber(state.MaxCrf)
            _samples.Text = If(state.Samples.HasValue, state.Samples.Value.ToString(CultureInfo.InvariantCulture), String.Empty)
            _sampleDuration.Text = state.SampleDuration
            _scoreTolerance.Text = If(state.ScoreTolerance.HasValue,
                SearchSettings.FormatScoreTolerance(state.ScoreTolerance.GetValueOrDefault()), String.Empty)
            _thorough.Checked = state.Thorough
            _vmafModel.Text = If(String.IsNullOrWhiteSpace(state.VmafModel), AutomaticVmafModelText, state.VmafModel)
            _modelRow.Visible = state.Metric = QualityScoreMetric.Vmaf
            UpdateSearchModeControls()
            For Each editor In {_qualityValue, _minCrf, _maxCrf, _samples, _sampleDuration, _scoreTolerance}
                SetTextBoxError(editor, False)
            Next
            _scoreValidationMessage = String.Empty
            _settingsValidationMessage = String.Empty
            UpdateValidationPresentation()
            UpdateEnvironmentStatus()
            ShowTargetSettings(active.GetValueOrDefault(state.Enabled))
        End Using
        RequestAutomaticModelScan()
    End Sub

    Private Sub SettingsChanged(sender As Object, e As EventArgs)
        If IsDisposed OrElse Not _layout.Visible Then Return
        UpdateSearchModeControls()

        Dim minCrf As Double
        Dim maxCrf As Double
        Dim minValid = TryParseNumber(_minCrf.Text, minCrf) AndAlso minCrf >= 0
        Dim maxValid = TryParseNumber(_maxCrf.Text, maxCrf) AndAlso maxCrf >= 0
        Dim rangeValid = minValid AndAlso maxValid AndAlso minCrf < maxCrf
        SetTextBoxError(_minCrf, Not rangeValid)
        SetTextBoxError(_maxCrf, Not rangeValid)

        If Not rangeValid Then
            ShowValidationError("CRF 范围无效：最小值必须小于最大值")
            Return
        End If

        Dim samplesValue As Integer? = Nothing
        Dim samplesText = If(_samples.Text, String.Empty).Trim()
        If samplesText <> String.Empty Then
            Dim parsedSamples As Integer
            If Not Integer.TryParse(samplesText, NumberStyles.Integer, CultureInfo.InvariantCulture, parsedSamples) OrElse
               parsedSamples <= 0 Then
                SetTextBoxError(_samples, True)
                ShowValidationError("采样数量必须留空或填写正整数")
                Return
            End If
            samplesValue = parsedSamples
        End If
        SetTextBoxError(_samples, False)

        Dim duration = If(_sampleDuration.Text, String.Empty).Trim()
        If duration = String.Empty Then
            SetTextBoxError(_sampleDuration, True)
            ShowValidationError("单段时长不能为空")
            Return
        End If
        SetTextBoxError(_sampleDuration, False)

        Dim scoreToleranceValue As Double? = Nothing
        If Not String.IsNullOrWhiteSpace(_scoreTolerance.Text) Then
            Dim parsedTolerance As Double
            If Not TryParseNumber(_scoreTolerance.Text, parsedTolerance) OrElse Not SearchSettings.IsValidScoreTolerance(parsedTolerance) Then
                SetTextBoxError(_scoreTolerance, True)
                ShowValidationError("分数容差必须是可用的非负数字")
                Return
            End If
            If _thorough.Checked Then
                SetTextBoxError(_scoreTolerance, True)
                ShowValidationError("分数容差和彻底搜索只能选用一项")
                Return
            End If
            scoreToleranceValue = parsedTolerance
        End If
        SetTextBoxError(_scoreTolerance, False)
        ShowValidationError(String.Empty)

        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        state.MinCrf = minCrf
        state.MaxCrf = maxCrf
        state.Samples = samplesValue
        state.SampleDuration = duration
        state.Thorough = _thorough.Checked
        state.ScoreTolerance = scoreToleranceValue
        Dim modelText = If(_vmafModel.Text, String.Empty).Trim()
        ' Auto 只用于显示；保持预设中原有的空值语义，不把它传给 ab-av1 当作模型名。
        state.VmafModel = If(
            String.Equals(modelText, AutomaticVmafModelText, StringComparison.OrdinalIgnoreCase),
            String.Empty,
            modelText)
        SaveState(state)
    End Sub

    Private Sub UpdateSearchModeControls()
        Dim hasTolerance = Not String.IsNullOrWhiteSpace(_scoreTolerance.Text)
        _scoreTolerance.Enabled = hasTolerance OrElse Not _thorough.Checked
        _thorough.Enabled = _thorough.Checked OrElse Not hasTolerance
    End Sub

    Private Sub QualityMetricChanged(sender As Object, e As EventArgs)
        If IsDisposed OrElse Not _layout.Visible Then Return

        Dim metric As QualityScoreMetric
        If Not SearchSettings.TryParseMetric(_qualityMetric.Text, metric) Then Return
        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        If state.Metric = metric Then Return

        state.Metric = metric
        Using _qualityValue.SuppressValueNotifications()
            _qualityValue.Text = SearchSettings.FormatNumber(state.TargetScore)
        End Using
        SetTextBoxError(_qualityValue, False)
        _scoreValidationMessage = String.Empty
        _modelRow.Visible = metric = QualityScoreMetric.Vmaf
        UpdateValidationPresentation()
        SaveState(state)
        If metric = QualityScoreMetric.Vmaf Then RequestAutomaticModelScan()
    End Sub

    Private Sub QualityScoreChanged(sender As Object, e As EventArgs)
        If IsDisposed OrElse Not _layout.Visible Then Return

        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        Dim score As Double
        Dim scoreValid = TryParseNumber(_qualityValue.Text, score) AndAlso
                         (state.Metric = QualityScoreMetric.Xpsnr OrElse (score > 0 AndAlso score <= 100))
        SetTextBoxError(_qualityValue, Not scoreValid)
        If Not scoreValid Then
            _scoreValidationMessage = If(
                state.Metric = QualityScoreMetric.Vmaf,
                "目标 VMAF 必须大于 0 且不超过 100",
                "目标 XPSNR 必须是有限数字")
            UpdateValidationPresentation()
            Return
        End If

        _scoreValidationMessage = String.Empty
        state.TargetScore = score
        SaveState(state)
        UpdateValidationPresentation()
    End Sub

    Private Sub SaveState(state As AbAv1PluginState)
        Dim stateJson = state.Serialize()
        _context.StateJson = stateJson
        If _stateChanged IsNot Nothing Then _stateChanged.Invoke(stateJson)
        _refreshTimer.Stop()
        _refreshTimer.Start()
    End Sub

    Private Async Sub ScanModels(sender As Object, e As EventArgs)
        Await ScanModelsAsync(force:=True)
    End Sub

    Private Async Sub RequestAutomaticModelScan()
        If View.IsHandleCreated Then Await ScanModelsAsync(force:=False)
    End Sub

    Private Async Function ScanModelsAsync(force As Boolean) As Task
        If IsDisposed OrElse Not _layout.Visible OrElse Not _modelRow.Visible OrElse
           _modelScanInProgress OrElse (Not force AndAlso _modelScanAttempted) Then Return

        _modelScanAttempted = True
        _modelScanInProgress = True
        _scanModelsButton.Enabled = False
        _modelStatus.Tone = ExtControlTone.Secondary
        _modelStatus.Text = "正在扫描当前 ffmpeg/libvmaf……"

        Try
            Dim result = Await _scanModelsAsync(_lifetimeCancellation.Token)
            If IsDisposed Then Return

            Dim items = _vmafModel.Items.Concat(result.Models).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            Using _vmafModel.SuppressValueNotifications()
                _vmafModel.SetItems(items)
            End Using

            If result.ErrorMessage <> String.Empty Then
                _modelStatus.Tone = ExtControlTone.Danger
                _modelStatus.Text = result.ErrorMessage
            Else
                _modelStatus.Tone = ExtControlTone.Success
                _modelStatus.Text = $"发现 {result.Models.Count} 个模型 · {Path.GetFileName(result.FfmpegPath)}"
            End If
        Catch ex As OperationCanceledException
            ' 参数页关闭时正常取消。
        Catch ex As Exception
            If Not IsDisposed Then
                _modelStatus.Tone = ExtControlTone.Danger
                _modelStatus.Text = "扫描失败：" & ex.Message
            End If
        Finally
            _modelScanInProgress = False
            If Not IsDisposed Then _scanModelsButton.Enabled = True
        End Try
    End Function

    Private Sub BrowseModel(sender As Object, e As EventArgs)
        Using dialog As New OpenFileDialog With {
            .AddExtension = True,
            .CheckFileExists = True,
            .Filter = "VMAF 模型 JSON (*.json)|*.json|所有文件 (*.*)|*.*",
            .Title = "选择本地 VMAF 模型"
        }
            If dialog.ShowDialog(View.FindForm()) = DialogResult.OK Then _vmafModel.Text = dialog.FileName
        End Using
    End Sub

    Private Sub UpdateEnvironmentStatus()
        If File.Exists(PluginEnvironment.AbAv1Path) Then
            _environmentStatus.Tone = ExtControlTone.Success
            _environmentStatus.Text = "ab-av1 已就绪"
        Else
            _environmentStatus.Tone = ExtControlTone.Danger
            _environmentStatus.Text = "缺少 ab-av1.exe · 请放到插件目录"
        End If
    End Sub

    Private Sub RefreshTimerTick(sender As Object, e As EventArgs)
        _refreshTimer.Stop()
        If Not IsDisposed Then _context.RequestParameterRefresh()
    End Sub

    Private Sub ShowValidationError(message As String)
        _settingsValidationMessage = If(message, String.Empty)
        UpdateValidationPresentation()
    End Sub

    Private Sub UpdateValidationPresentation()
        Dim message = If(_scoreValidationMessage.Length > 0, _scoreValidationMessage, _settingsValidationMessage)
        _validationStatus.Text = message
        _validationStatus.Visible = message.Length > 0
    End Sub

    Private Shared Sub SetTextBoxError(editor As IExtTextBox, hasError As Boolean)
        editor.PrefixForeColor = If(hasError, Color.IndianRed, ScoreEditors.PrefixColor)
    End Sub

    Private Shared Function TryParseNumber(text As String, ByRef value As Double) As Boolean
        Dim candidate = If(text, String.Empty).Trim()
        Return (Double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, value) OrElse
                Double.TryParse(candidate, NumberStyles.Float, CultureInfo.CurrentCulture, value)) AndAlso
               Double.IsFinite(value)
    End Function
End Class
