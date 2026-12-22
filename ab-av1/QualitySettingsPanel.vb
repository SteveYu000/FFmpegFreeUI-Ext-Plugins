Imports System.Drawing
Imports System.Globalization
Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI

''' <summary>
''' 紧贴 3FUI 质量页的 LakeUI 参数区。所有可见输入控件都复用宿主同版本
''' ModernTextBox / ModernComboBox / ModernButton / ModernCheckBox 的尺寸、圆角和颜色。
''' </summary>
Friend NotInheritable Class QualitySettingsPanel
    Inherits ModernPanel

    Private Shared ReadOnly ColorControl As Color = Color.FromArgb(40, 220, 220, 220)
    Private Shared ReadOnly ColorControlHover As Color = Color.FromArgb(60, 220, 220, 220)
    Private Shared ReadOnly ColorControlPressed As Color = Color.FromArgb(80, 220, 220, 220)
    Private Shared ReadOnly ColorText As Color = Color.Silver
    Private Shared ReadOnly ColorCaret As Color = Color.FromArgb(220, 220, 220)
    Private Shared ReadOnly ColorPrefix As Color = Color.Orange
    Private Shared ReadOnly ColorMuted As Color = Color.FromArgb(120, 255, 255, 255)
    Private Shared ReadOnly ColorSuccess As Color = Color.YellowGreen
    Private Shared ReadOnly ColorDanger As Color = Color.FromArgb(224, 112, 112)
    Private Const RefreshDelayMilliseconds As Integer = 120
    Private Const AutomaticVmafModelText As String = "Auto"
    Private Const RowGap As Integer = 10
    Private Const HostControlHeight As Integer = 32
    Private Const ModelRowHeight As Integer = RowGap + HostControlHeight
    Private Const ScoreSettingsHeight As Integer = ModelRowHeight * 2
    Private Const VmafSettingsHeight As Integer = ModelRowHeight * 3

    Private ReadOnly _context As IExtPluginUiContext
    Private ReadOnly _stateChanged As Action(Of String)
    Private ReadOnly _scanModelsAsync As Func(Of CancellationToken, Task(Of VmafModelScanResult))
    Private ReadOnly _qualityValueStatus As QualityValueStatusAdornment
    Private ReadOnly _sampleEncodeButton As ModernButton
    Private ReadOnly _sampleButtonTemplate As ModernButton
    Private ReadOnly _sampleButtonFallbackFont As Font
    Private ReadOnly _sampleEncodeToolTip As HoverToolTipBinding
    Private ReadOnly _samplePageHost As SampleEncodePageHost
    Private ReadOnly _lifetimeCancellation As New CancellationTokenSource()
    Private ReadOnly _normalTextBoxBorders As New Dictionary(Of ModernTextBox, TextBoxBorderStyle)()
    Private ReadOnly _refreshTimer As System.Windows.Forms.Timer
    Private ReadOnly _qualityMetric As ModernComboBox
    Private ReadOnly _qualityValue As ModernTextBox
    Private ReadOnly _originalQualityMetricItems As New List(Of String)()
    Private ReadOnly _originalQualityMetricText As String
    Private ReadOnly _originalQualityMetricEditable As Boolean
    Private ReadOnly _originalQualityMetricEnabled As Boolean
    Private ReadOnly _originalQualityMetricWaterText As String
    Private ReadOnly _originalQualityMetricPrefixText As String
    Private ReadOnly _originalQualityMetricPrefixForeColor As Color
    Private ReadOnly _originalQualityMetricPrefixGap As Integer
    Private ReadOnly _originalQualityValueText As String
    Private ReadOnly _originalQualityValueEnabled As Boolean
    Private ReadOnly _originalQualityValueWaterText As String
    Private ReadOnly _originalQualityValuePrefixText As String
    Private ReadOnly _originalQualityValuePrefixForeColor As Color
    Private ReadOnly _originalQualityValuePrefixGap As Integer
    Private ReadOnly _minCrf As ModernTextBox
    Private ReadOnly _maxCrf As ModernTextBox
    Private ReadOnly _samples As ModernTextBox
    Private ReadOnly _sampleDuration As ModernTextBox
    Private ReadOnly _scoreTolerance As ModernTextBox
    Private ReadOnly _scoreToleranceHelp As HtmlColorLabel
    Private ReadOnly _thorough As ModernCheckBox
    Private ReadOnly _thoroughHelp As HtmlColorLabel
    Private ReadOnly _vmafModel As ModernComboBox
    Private ReadOnly _modelHelp As HtmlColorLabel
    Private ReadOnly _scanModelsButton As ModernButton
    Private ReadOnly _browseModelButton As ModernButton
    Private ReadOnly _modelStatus As HtmlColorLabel
    Private ReadOnly _validationStatus As HtmlColorLabel
    Private ReadOnly _environmentStatus As HtmlColorLabel
    Private ReadOnly _stateRestoredHandler As EventHandler
    Private ReadOnly _uiScaleChangedHandler As EventHandler
    Private _resourcesDisposed As Boolean
    Private _restoring As Boolean
    Private _layoutInProgress As Boolean
    Private _qualityFieldsActive As Boolean
    Private _automaticModelScanPending As Boolean
    Private _modelScanAttempted As Boolean
    Private _modelScanInProgress As Boolean
    Private _currentMetric As QualityScoreMetric = QualityScoreMetric.Vmaf
    Private _scoreValidationMessage As String = String.Empty
    Private _settingsValidationMessage As String = String.Empty

    Public Sub New(context As IExtPluginUiContext,
                   Optional stateChanged As Action(Of String) = Nothing,
                   Optional scanModelsAsync As Func(Of CancellationToken, Task(Of VmafModelScanResult)) = Nothing,
                   Optional sampleButtonTemplate As ModernButton = Nothing)
        If context Is Nothing Then Throw New ArgumentNullException(NameOf(context))
        _context = context
        _stateChanged = stateChanged
        If scanModelsAsync Is Nothing Then
            _scanModelsAsync = AddressOf VmafModelScanner.ScanAsync
        Else
            _scanModelsAsync = scanModelsAsync
        End If

        SuspendLayout()
        DoubleBuffered = True
        SetStyle(
            ControlStyles.AllPaintingInWmPaint Or
            ControlStyles.OptimizedDoubleBuffer Or
            ControlStyles.SupportsTransparentBackColor,
            True)
        AutoSize = False
        BackColor = Color.Transparent
        BackColor1 = Color.Transparent
        BorderSize = 0
        Dock = DockStyle.Top
        Font = context.AnchorControl.Font
        ForeColor = ColorText
        Height = VmafSettingsHeight
        Margin = Padding.Empty
        MinimumSize = New Size(0, VmafSettingsHeight)
        Padding = Padding.Empty

        _qualityValue = TryCast(
            context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityValue),
            ModernTextBox)
        _qualityMetric = TryCast(
            context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityParameterName),
            ModernComboBox)
        Dim nativeComboBox = TryCast(
            context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode),
            ModernComboBox)
        Dim outerBackgroundSource = ResolveBackgroundSource(context.AnchorControl, _qualityValue, nativeComboBox)
        Me.BackgroundSource = outerBackgroundSource
        Dim backgroundSource As Control = Me

        If _qualityMetric IsNot Nothing Then
            For index = 0 To _qualityMetric.Items.Count - 1
                _originalQualityMetricItems.Add(If(_qualityMetric.Items(index), String.Empty).ToString())
            Next
            _originalQualityMetricText = If(_qualityMetric.Text, String.Empty)
            _originalQualityMetricEditable = _qualityMetric.Editable
            _originalQualityMetricEnabled = _qualityMetric.Enabled
            _originalQualityMetricWaterText = If(_qualityMetric.WaterText, String.Empty)
            _originalQualityMetricPrefixText = If(_qualityMetric.PrefixText, String.Empty)
            _originalQualityMetricPrefixForeColor = _qualityMetric.PrefixForeColor
            _originalQualityMetricPrefixGap = _qualityMetric.PrefixGap
        End If
        If _qualityValue IsNot Nothing Then
            _originalQualityValueText = If(_qualityValue.Text, String.Empty)
            _originalQualityValueEnabled = _qualityValue.Enabled
            _originalQualityValueWaterText = If(_qualityValue.WaterText, String.Empty)
            _originalQualityValuePrefixText = If(_qualityValue.PrefixText, String.Empty)
            _originalQualityValuePrefixForeColor = _qualityValue.PrefixForeColor
            _originalQualityValuePrefixGap = _qualityValue.PrefixGap
        End If

        _minCrf = CreateTextBox("如 5", "最小 CRF", backgroundSource, _qualityValue)
        _maxCrf = CreateTextBox("如 55", "最大 CRF", backgroundSource, _qualityValue)
        _samples = CreateTextBox("留空自动", "采样数量", backgroundSource, _qualityValue)
        _sampleDuration = CreateTextBox("例如 20s", "单段时长", backgroundSource, _qualityValue)
        _scoreTolerance = CreateTextBox("留空默认", "分数容差", backgroundSource, _qualityValue)
        _scoreTolerance.Name = "AbAv1ScoreTolerance"
        _scoreTolerance.AccessibleName = "分数容差"
        RememberNormalBorders(_minCrf, _maxCrf, _samples, _sampleDuration, _scoreTolerance)
        If _qualityValue IsNot Nothing Then RememberNormalBorders(_qualityValue)
        _vmafModel = CreateComboBox(
            AutomaticVmafModelText,
            "VMAF 模型",
            backgroundSource,
            nativeComboBox)
        _vmafModel.Items.Add(AutomaticVmafModelText)
        Dim animationFps = If(nativeComboBox Is Nothing, 60, nativeComboBox.AnimationFPS)
        _thorough = CreateCheckBox(backgroundSource, animationFps)
        _thoroughHelp = CreateInfoIconLabel(
            "搜索到更贴近目标值",
            backgroundSource)
        _scoreToleranceHelp = CreateInfoIconLabel(
            "控制提前结束搜索时，测得分数可以比目标高多少。留空使用默认容差。填 0 时关闭按容差提前结束。与彻底搜索二选一，需 ab-av1 0.12.0 或更新版本。",
            backgroundSource)
        _modelHelp = CreateInfoIconLabel(
            VmafModelScanner.AutomaticModelHelp,
            backgroundSource)
        _scanModelsButton = CreateButton("扫描模型", backgroundSource, animationFps)
        _browseModelButton = CreateButton("本地 JSON", backgroundSource, animationFps)
        _sampleEncodeButton = CreateButton("样本编码", outerBackgroundSource, animationFps)
        _sampleEncodeButton.Name = "AbAv1SampleEncodeButton"
        _sampleButtonTemplate = sampleButtonTemplate
        If _sampleButtonTemplate Is Nothing Then
            _sampleButtonFallbackFont = New Font(Font.FontFamily, 10.0F, FontStyle.Regular)
            _sampleEncodeButton.Font = _sampleButtonFallbackFont
        Else
            SynchronizeSampleButtonStyle(Me, EventArgs.Empty)
            AddHandler _sampleButtonTemplate.FontChanged, AddressOf SynchronizeSampleButtonStyle
            AddHandler _sampleButtonTemplate.ForeColorChanged, AddressOf SynchronizeSampleButtonStyle
        End If
        _sampleEncodeToolTip = New HoverToolTipBinding(
            _sampleEncodeButton,
            "不知道crf填多少合适？试试使用少量视频样本片段快速预测最终视频质量和大小、编码所需时间")
        _samplePageHost = New SampleEncodePageHost(context, outerBackgroundSource)
        AddHandler _sampleEncodeButton.Click, AddressOf OpenSampleEncodePage

        _modelStatus = CreateLabel("Auto = ab-av1 自动模型", ColorMuted, 8.5F, backgroundSource)
        _validationStatus = CreateLabel(String.Empty, ColorDanger, 8.5F, backgroundSource)
        _environmentStatus = CreateLabel(String.Empty, ColorMuted, 8.5F, outerBackgroundSource)
        _environmentStatus.Name = QualityValueStatusAdornment.StatusControlName

        BuildFlatLayout()
        _qualityValueStatus = New QualityValueStatusAdornment(_qualityValue, _environmentStatus, _sampleEncodeButton)

        If _qualityMetric IsNot Nothing Then
            AddHandler _qualityMetric.TextChanged, AddressOf QualityMetricChanged
        End If
        If _qualityValue IsNot Nothing Then
            AddHandler _qualityValue.TextChanged, AddressOf QualityScoreChanged
            AddHandler _qualityValue.SizeChanged, AddressOf NativeQualityControlSizeChanged
        End If
        If _qualityMetric IsNot Nothing Then
            AddHandler _qualityMetric.SizeChanged, AddressOf NativeQualityControlSizeChanged
        End If
        AddHandler _minCrf.TextChanged, AddressOf SettingsChanged
        AddHandler _maxCrf.TextChanged, AddressOf SettingsChanged
        AddHandler _samples.TextChanged, AddressOf SettingsChanged
        AddHandler _sampleDuration.TextChanged, AddressOf SettingsChanged
        AddHandler _scoreTolerance.TextChanged, AddressOf SettingsChanged
        AddHandler _thorough.CheckedChanged, AddressOf SettingsChanged
        AddHandler _vmafModel.TextChanged, AddressOf SettingsChanged
        AddHandler _scanModelsButton.Click, AddressOf ScanModels
        AddHandler _browseModelButton.Click, AddressOf BrowseModel

        _refreshTimer = New System.Windows.Forms.Timer With {
            .Interval = RefreshDelayMilliseconds
        }
        AddHandler _refreshTimer.Tick, AddressOf RefreshTimerTick

        _stateRestoredHandler = Sub(sender, args) RestoreState()
        AddHandler _context.StateRestored, _stateRestoredHandler
        _uiScaleChangedHandler = Sub(sender, args)
                                     If Not _resourcesDisposed AndAlso Not IsDisposed Then
                                         UpdateMetricLayout(_currentMetric)
                                     End If
                                 End Sub
        AddHandler GlobalOptions.UIScaleChanged, _uiScaleChangedHandler

        RestoreState()
        UpdateEnvironmentStatus()
        ResumeLayout(False)
    End Sub

    Public Sub SetActive(active As Boolean)
        If IsDisposed Then Return
        If InvokeRequired Then
            BeginInvoke(New Action(Of Boolean)(AddressOf SetActive), active)
            Return
        End If
        ' 宿主先执行原生质量模式联动，再通知安全下拉项插件。切到 CBR/TPE 时，
        ' 原生联动会暂时清空质量值并触发 TextChanged；该瞬时错误不能带回下一次启用。
        _scoreValidationMessage = String.Empty
        If active Then
            ConfigureNativeQualityFields(AbAv1PluginState.Deserialize(_context.StateJson))
        Else
            RestoreNativeQualityFields(preserveCurrentText:=True)
        End If
        If Visible <> active Then Visible = active
        _qualityValueStatus.SetActive(active)
        UpdateValidationPresentation()
        If active Then RequestAutomaticModelScan()
    End Sub

    Private Sub OpenSampleEncodePage(sender As Object, e As EventArgs)
        Try
            _samplePageHost.Open()
        Catch ex As Exception
            MessageBox.Show(_context.AnchorControl.FindForm(), ex.Message, "样本编码", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
    End Sub

    Private Sub SynchronizeSampleButtonStyle(sender As Object, e As EventArgs)
        If _resourcesDisposed OrElse _sampleButtonTemplate Is Nothing OrElse _sampleButtonTemplate.IsDisposed Then Return
        _sampleEncodeButton.Font = _sampleButtonTemplate.Font
        _sampleEncodeButton.ForeColor = _sampleButtonTemplate.ForeColor
        _sampleEncodeButton.TextAlign = _sampleButtonTemplate.TextAlign
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing AndAlso Not _resourcesDisposed Then
            _resourcesDisposed = True
            _sampleEncodeToolTip.Dispose()
            _samplePageHost.Dispose()
            If _sampleButtonTemplate IsNot Nothing Then
                RemoveHandler _sampleButtonTemplate.FontChanged, AddressOf SynchronizeSampleButtonStyle
                RemoveHandler _sampleButtonTemplate.ForeColorChanged, AddressOf SynchronizeSampleButtonStyle
            End If
            RemoveHandler _context.StateRestored, _stateRestoredHandler
            RemoveHandler GlobalOptions.UIScaleChanged, _uiScaleChangedHandler
            If _qualityMetric IsNot Nothing AndAlso Not _qualityMetric.IsDisposed Then
                RemoveHandler _qualityMetric.TextChanged, AddressOf QualityMetricChanged
            End If
            If _qualityValue IsNot Nothing AndAlso Not _qualityValue.IsDisposed Then
                RemoveHandler _qualityValue.TextChanged, AddressOf QualityScoreChanged
                RemoveHandler _qualityValue.SizeChanged, AddressOf NativeQualityControlSizeChanged
            End If
            If _qualityMetric IsNot Nothing AndAlso Not _qualityMetric.IsDisposed Then
                RemoveHandler _qualityMetric.SizeChanged, AddressOf NativeQualityControlSizeChanged
            End If
            RestoreNativeQualityFields(preserveCurrentText:=False)
            _lifetimeCancellation.Cancel()
            _refreshTimer.Stop()
            RemoveHandler _refreshTimer.Tick, AddressOf RefreshTimerTick
            _refreshTimer.Dispose()
            _lifetimeCancellation.Dispose()
            _qualityValueStatus.Dispose()
            _sampleButtonFallbackFont?.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub

    Protected Overrides Sub OnDpiChangedAfterParent(e As EventArgs)
        MyBase.OnDpiChangedAfterParent(e)
        UpdateMetricLayout(_currentMetric)
    End Sub

    Protected Overrides Sub OnLayout(e As LayoutEventArgs)
        MyBase.OnLayout(e)
        LayoutPluginControls()
    End Sub

    Protected Overrides Sub OnHandleCreated(e As EventArgs)
        MyBase.OnHandleCreated(e)
        TryStartAutomaticModelScan()
    End Sub

    Private Sub ConfigureNativeQualityFields(state As AbAv1PluginState)
        If _qualityMetric Is Nothing OrElse _qualityValue Is Nothing Then Return

        Dim wasRestoring = _restoring
        _restoring = True
        Try
            _qualityMetric.Items.Clear()
            _qualityMetric.Items.AddRange(New String() {"VMAF", "XPSNR"})
            _qualityMetric.Editable = False
            _qualityMetric.Enabled = True
            _qualityMetric.WaterText = "目标指标"
            _qualityMetric.PrefixText = "评分指标"
            _qualityMetric.PrefixForeColor = If(_originalQualityMetricPrefixForeColor.IsEmpty, ColorPrefix, _originalQualityMetricPrefixForeColor)
            _qualityMetric.PrefixGap = 10
            _qualityValue.Enabled = True
            _qualityValue.WaterText = "目标分数"
            _qualityMetric.Text = SearchSettings.GetMetricDisplayName(state.Metric)
            SetTextIfChanged(_qualityValue, SearchSettings.FormatNumber(state.TargetScore))
            SetTextBoxError(_qualityValue, False)
            _qualityFieldsActive = True
            UpdateMetricLayout(state.Metric)
        Finally
            _restoring = wasRestoring
        End Try
    End Sub

    Private Sub RestoreNativeQualityFields(preserveCurrentText As Boolean)
        If Not _qualityFieldsActive OrElse _qualityMetric Is Nothing OrElse _qualityValue Is Nothing Then Return

        Dim metricText = If(preserveCurrentText, _qualityMetric.Text, _originalQualityMetricText)
        Dim scoreText = If(preserveCurrentText, _qualityValue.Text, _originalQualityValueText)
        Dim wasRestoring = _restoring
        _restoring = True
        Try
            _qualityMetric.Items.Clear()
            _qualityMetric.Items.AddRange(_originalQualityMetricItems)
            _qualityMetric.Editable = _originalQualityMetricEditable
            _qualityMetric.Enabled = _originalQualityMetricEnabled
            _qualityMetric.WaterText = _originalQualityMetricWaterText
            _qualityMetric.PrefixText = _originalQualityMetricPrefixText
            _qualityMetric.PrefixForeColor = _originalQualityMetricPrefixForeColor
            _qualityMetric.PrefixGap = _originalQualityMetricPrefixGap
            _qualityValue.Enabled = _originalQualityValueEnabled
            _qualityValue.WaterText = _originalQualityValueWaterText
            _qualityValue.PrefixText = _originalQualityValuePrefixText
            _qualityValue.PrefixForeColor = _originalQualityValuePrefixForeColor
            _qualityValue.PrefixGap = _originalQualityValuePrefixGap
            _qualityMetric.Text = metricText
            _qualityValue.Text = scoreText
            SetTextBoxError(_qualityValue, False)
            _qualityFieldsActive = False
        Finally
            _restoring = wasRestoring
        End Try
    End Sub

    Private Sub BuildFlatLayout()
        _modelStatus.Padding = Padding.Empty
        _validationStatus.Padding = Padding.Empty
        _validationStatus.Visible = False

        Dim childControls = New Control() {
            _minCrf,
            _maxCrf,
            _samples,
            _sampleDuration,
            _scoreTolerance,
            _scoreToleranceHelp,
            _thorough,
            _thoroughHelp,
            _vmafModel,
            _modelHelp,
            _scanModelsButton,
            _browseModelButton,
            _modelStatus,
            _validationStatus
        }
        For Each control In childControls
            control.Dock = DockStyle.None
            Me.Controls.Add(control)
        Next
        LayoutPluginControls()
    End Sub

    Private Sub LayoutPluginControls()
        If _layoutInProgress OrElse _minCrf Is Nothing OrElse ClientSize.Width <= 0 Then Return
        _layoutInProgress = True
        Try
            Dim width = ClientSize.Width
            Dim gap = RowGap
            Dim controlHeight = ResolveHostControlHeight()
            Dim rowHeight = gap + controlHeight
            Dim helpGap = 4
            Dim helpWidth = 22

            ' 第 1 行：4 个核心搜索参数均分全宽，使用内嵌橙色 PrefixText。
            Dim row1Top = gap
            Dim row1Editors = New Control() {_minCrf, _maxCrf, _samples, _sampleDuration}
            Dim row1Edges = New Integer() {
                0,
                CInt(Math.Round((width + gap) * 0.23R, MidpointRounding.AwayFromZero)),
                CInt(Math.Round((width + gap) * 0.46R, MidpointRounding.AwayFromZero)),
                CInt(Math.Round((width + gap) * 0.73R, MidpointRounding.AwayFromZero)),
                width + gap
            }
            For index = 0 To row1Editors.Length - 1
                Dim editorWidth = Math.Max(0, row1Edges(index + 1) - row1Edges(index) - gap)
                SetLogicalBounds(row1Editors(index), row1Edges(index), row1Top, editorWidth, controlHeight)
            Next

            ' 第 2 行：分数容差 + 信息图标 + 彻底搜索 + 信息图标。
            Dim row2Top = rowHeight + gap
            Dim toleranceWidth = Math.Min(220, Math.Max(0, width - helpGap - helpWidth))
            SetLogicalBounds(_scoreTolerance, 0, row2Top, toleranceWidth, controlHeight)
            SetLogicalBounds(_scoreToleranceHelp, _scoreTolerance.Right + helpGap, row2Top, helpWidth, controlHeight)

            Dim thoroughTextPixels = TextRenderer.MeasureText(
                _thorough.Text,
                _thorough.Font,
                Size.Empty,
                TextFormatFlags.NoPadding Or TextFormatFlags.SingleLine).Width
            Dim dpiScale = Math.Max(0.25R, DeviceDpi / 96.0R)
            Dim thoroughTextLogical = CInt(Math.Ceiling(thoroughTextPixels / dpiScale))
            Dim preferredThoroughWidth = _thorough.BoxSize + _thorough.BoxTextSpacing + thoroughTextLogical + 4
            Dim thoroughLeft = Math.Min(width, _scoreToleranceHelp.Right + 16)
            Dim thoroughAvailable = Math.Max(0, width - thoroughLeft)
            Dim thoroughHelpWidth = Math.Min(helpWidth, thoroughAvailable)
            Dim thoroughWidth = Math.Min(
                preferredThoroughWidth,
                Math.Max(0, thoroughAvailable - thoroughHelpWidth - helpGap))
            _thorough.Padding = New Padding(0, 5, 0, 5)
            SetLogicalBounds(_thorough, thoroughLeft, row2Top, thoroughWidth, controlHeight)
            SetLogicalBounds(
                _thoroughHelp,
                Math.Min(width - thoroughHelpWidth, _thorough.Right + helpGap),
                row2Top,
                thoroughHelpWidth,
                controlHeight)

            ' 第 3 行（仅 VMAF）：VMAF 模型 + 信息图标 + 扫描/本地按钮 + 状态。
            Dim modelTop = rowHeight * 2 + gap
            Dim scanWidth = 96
            Dim browseWidth = 104
            Dim statusWidth = 210
            Dim fixedRight = helpGap + helpWidth + gap + scanWidth + gap + browseWidth + gap + statusWidth
            Dim comboWidth = Math.Max(Math.Min(180, width), width - fixedRight)
            SetLogicalBounds(_vmafModel, 0, modelTop, Math.Max(0, comboWidth), controlHeight)
            SetLogicalBounds(_modelHelp, _vmafModel.Right + helpGap, modelTop, helpWidth, controlHeight)
            SetLogicalBounds(_scanModelsButton, _modelHelp.Right + gap, modelTop, scanWidth, controlHeight)
            SetLogicalBounds(_browseModelButton, _scanModelsButton.Right + gap, modelTop, browseWidth, controlHeight)
            Dim statusLeft = _browseModelButton.Right + gap
            SetLogicalBounds(_modelStatus, statusLeft, modelTop, Math.Max(0, width - statusLeft), controlHeight)
            SetLogicalBounds(_validationStatus, statusLeft, modelTop, Math.Max(0, width - statusLeft), controlHeight)
        Finally
            _layoutInProgress = False
        End Try
    End Sub

    Private Function ResolveHostControlHeight() As Integer
        If _qualityValue IsNot Nothing AndAlso
           Not _qualityValue.IsDisposed AndAlso
           _qualityValue.Height > 0 Then Return _qualityValue.Height
        If _qualityMetric IsNot Nothing AndAlso
           Not _qualityMetric.IsDisposed AndAlso
           _qualityMetric.Height > 0 Then Return _qualityMetric.Height
        Return HostControlHeight
    End Function

    Private Shared Sub SetLogicalBounds(control As Control,
                                        left As Integer,
                                        top As Integer,
                                        width As Integer,
                                        height As Integer)
        Dim layout = GlobalOptions.LayoutOf(control)
        Dim bounds = New Rectangle(left, top, width, height)
        If layout.Bounds <> bounds Then layout.Bounds = bounds
    End Sub

    Private Sub UpdateMetricLayout(metric As QualityScoreMetric)
        _currentMetric = metric
        If _vmafModel Is Nothing Then Return

        Dim showVmafModel = metric = QualityScoreMetric.Vmaf
        Dim rowHeight = RowGap + ResolveHostControlHeight()
        For Each control In New Control() {
            _vmafModel,
            _modelHelp,
            _scanModelsButton,
            _browseModelButton,
            _modelStatus,
            _validationStatus
        }
            control.Visible = showVmafModel
        Next
        Dim desiredHeight = rowHeight * If(showVmafModel, 3, 2)
        If MinimumSize.Height <> desiredHeight Then MinimumSize = New Size(0, desiredHeight)
        If Height <> desiredHeight Then Height = desiredHeight
        LayoutPluginControls()
        Parent?.PerformLayout()
        Parent?.Parent?.PerformLayout()
        UpdateValidationPresentation()
    End Sub

    Private Sub NativeQualityControlSizeChanged(sender As Object, e As EventArgs)
        If _resourcesDisposed OrElse IsDisposed Then Return
        UpdateMetricLayout(_currentMetric)
    End Sub

    Friend Shared Function ScaleModelRowHeight(scoreRowHeight As Integer) As Integer
        If scoreRowHeight <= 0 Then scoreRowHeight = ScoreSettingsHeight
        Return Math.Max(
            1,
            CInt(Math.Round(
                scoreRowHeight * CDbl(ModelRowHeight) / ScoreSettingsHeight,
                MidpointRounding.AwayFromZero)))
    End Function

    Private Sub RestoreState()
        If IsDisposed Then Return
        If InvokeRequired Then
            BeginInvoke(New Action(AddressOf RestoreState))
            Return
        End If

        _restoring = True
        SuspendLayout()
        Try
            Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
            SetTextIfChanged(_minCrf, SearchSettings.FormatNumber(state.MinCrf))
            SetTextIfChanged(_maxCrf, SearchSettings.FormatNumber(state.MaxCrf))
            SetTextIfChanged(
                _samples,
                If(state.Samples.HasValue,
                   state.Samples.Value.ToString(CultureInfo.InvariantCulture),
                   String.Empty))
            SetTextIfChanged(_sampleDuration, state.SampleDuration)
            SetTextIfChanged(_scoreTolerance, If(state.ScoreTolerance.HasValue,
                                                  SearchSettings.FormatScoreTolerance(state.ScoreTolerance.GetValueOrDefault()),
                                                  String.Empty))
            If _thorough.Checked <> state.Thorough Then _thorough.Checked = state.Thorough
            UpdateSearchModeControls()
            Dim modelText = If(String.IsNullOrWhiteSpace(state.VmafModel), AutomaticVmafModelText, state.VmafModel)
            If Not String.Equals(_vmafModel.Text, modelText, StringComparison.Ordinal) Then
                _vmafModel.Text = modelText
            End If
            ClearValidationState()
            UpdateMetricLayout(state.Metric)
            SetActive(state.Enabled)
        Finally
            ResumeLayout(False)
            _restoring = False
        End Try
    End Sub

    Private Sub SettingsChanged(sender As Object, e As EventArgs)
        If _restoring OrElse IsDisposed Then Return
        UpdateSearchModeControls()

        Dim minCrf As Double
        Dim maxCrf As Double
        Dim minValid = TryParseNumber(_minCrf.Text, minCrf) AndAlso minCrf >= 0
        Dim maxValid = TryParseNumber(_maxCrf.Text, maxCrf) AndAlso maxCrf >= 0
        Dim rangeValid = minValid AndAlso maxValid AndAlso minCrf < maxCrf
        SetTextBoxError(_minCrf, Not minValid OrElse Not rangeValid)
        SetTextBoxError(_maxCrf, Not maxValid OrElse Not rangeValid)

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
        ClearValidationMessage()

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
        Dim stateJson = state.Serialize()
        _context.StateJson = stateJson
        If _stateChanged IsNot Nothing Then _stateChanged.Invoke(stateJson)
        QueueParameterRefresh()
    End Sub

    Private Sub UpdateSearchModeControls()
        Dim hasTolerance = Not String.IsNullOrWhiteSpace(_scoreTolerance.Text)
        _scoreTolerance.Enabled = hasTolerance OrElse Not _thorough.Checked
        _thorough.Enabled = _thorough.Checked OrElse Not hasTolerance
    End Sub

    Private Sub QualityMetricChanged(sender As Object, e As EventArgs)
        If _restoring OrElse IsDisposed OrElse Not _qualityFieldsActive Then Return

        Dim metric As QualityScoreMetric
        If Not SearchSettings.TryParseMetric(_qualityMetric.Text, metric) Then Return
        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        If state.Metric = metric Then Return

        state.Metric = metric
        Dim wasRestoring = _restoring
        _restoring = True
        Try
            SetTextIfChanged(_qualityValue, SearchSettings.FormatNumber(state.TargetScore))
            SetTextBoxError(_qualityValue, False)
            _scoreValidationMessage = String.Empty
            UpdateMetricLayout(metric)
        Finally
            _restoring = wasRestoring
        End Try
        SaveState(state)
        If metric = QualityScoreMetric.Vmaf Then RequestAutomaticModelScan()
    End Sub

    Private Sub QualityScoreChanged(sender As Object, e As EventArgs)
        If _restoring OrElse IsDisposed OrElse Not _qualityFieldsActive Then Return

        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        Dim score As Double
        Dim scoreValid = TryParseNumber(_qualityValue.Text, score) AndAlso
                         Not Double.IsNaN(score) AndAlso
                         Not Double.IsInfinity(score) AndAlso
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
        QueueParameterRefresh()
    End Sub

    Private Async Sub ScanModels(sender As Object, e As EventArgs)
        Await ScanModelsAsync(force:=True)
    End Sub

    Private Sub RequestAutomaticModelScan()
        If _resourcesDisposed OrElse IsDisposed OrElse
           _modelScanAttempted OrElse _modelScanInProgress OrElse
           Not _qualityFieldsActive OrElse _currentMetric <> QualityScoreMetric.Vmaf Then Return

        _automaticModelScanPending = True
        TryStartAutomaticModelScan()
    End Sub

    Private Sub TryStartAutomaticModelScan()
        If Not _automaticModelScanPending OrElse
           _resourcesDisposed OrElse IsDisposed OrElse
           _modelScanAttempted OrElse _modelScanInProgress OrElse
           Not _qualityFieldsActive OrElse _currentMetric <> QualityScoreMetric.Vmaf OrElse
           Not IsHandleCreated Then Return

        _automaticModelScanPending = False
        StartAutomaticModelScan()
    End Sub

    Private Async Sub StartAutomaticModelScan()
        Await ScanModelsAsync(force:=False)
    End Sub

    Private Async Function ScanModelsAsync(force As Boolean) As Task
        If _resourcesDisposed OrElse IsDisposed OrElse
           _currentMetric <> QualityScoreMetric.Vmaf OrElse
           _modelScanInProgress OrElse (Not force AndAlso _modelScanAttempted) Then Return

        _automaticModelScanPending = False
        _modelScanAttempted = True
        _modelScanInProgress = True
        _scanModelsButton.Enabled = False
        _modelStatus.ForeColor = ColorMuted
        _modelStatus.Text = "正在扫描当前 ffmpeg/libvmaf……"

        Try
            Dim result = Await _scanModelsAsync(_lifetimeCancellation.Token)
            If _resourcesDisposed OrElse IsDisposed OrElse
               _lifetimeCancellation.IsCancellationRequested Then Return

            Dim missing As New List(Of String)()
            For Each model In result.Models
                If Not ComboBoxContains(_vmafModel, model) Then missing.Add(model)
            Next
            If missing.Count > 0 Then
                Dim wasRestoring = _restoring
                _restoring = True
                Try
                    _vmafModel.Items.AddRange(missing)
                Finally
                    _restoring = wasRestoring
                End Try
            End If

            If result.ErrorMessage <> String.Empty Then
                _modelStatus.ForeColor = ColorDanger
                _modelStatus.Text = result.ErrorMessage
            Else
                _modelStatus.ForeColor = ColorSuccess
                _modelStatus.Text = $"发现 {result.Models.Count} 个模型 · {Path.GetFileName(result.FfmpegPath)}"
            End If
        Catch ex As OperationCanceledException
            ' 参数页关闭时正常取消。
        Catch ex As Exception
            If Not _resourcesDisposed AndAlso Not IsDisposed Then
                _modelStatus.ForeColor = ColorDanger
                _modelStatus.Text = "扫描失败：" & ex.Message
            End If
        Finally
            _modelScanInProgress = False
            If Not _resourcesDisposed AndAlso Not IsDisposed Then _scanModelsButton.Enabled = True
        End Try
    End Function

    Private Sub BrowseModel(sender As Object, e As EventArgs)
        Using dialog As New OpenFileDialog With {
            .AddExtension = True,
            .CheckFileExists = True,
            .Filter = "VMAF 模型 JSON (*.json)|*.json|所有文件 (*.*)|*.*",
            .Title = "选择本地 VMAF 模型"
        }
            If dialog.ShowDialog(FindForm()) = DialogResult.OK Then _vmafModel.Text = dialog.FileName
        End Using
    End Sub

    Private Sub UpdateEnvironmentStatus()
        Dim inlineError = _scoreValidationMessage
        If inlineError = String.Empty AndAlso
           _currentMetric = QualityScoreMetric.Xpsnr Then
            inlineError = _settingsValidationMessage
        End If
        If inlineError <> String.Empty Then
            _environmentStatus.ForeColor = ColorDanger
            _environmentStatus.Text = inlineError
            Return
        End If

        If File.Exists(PluginEnvironment.AbAv1Path) Then
            _environmentStatus.ForeColor = ColorSuccess
            _environmentStatus.Text = "ab-av1 已就绪"
        Else
            _environmentStatus.ForeColor = ColorDanger
            _environmentStatus.Text = "缺少 ab-av1.exe · 请放到插件目录"
        End If
    End Sub

    Private Sub QueueParameterRefresh()
        _refreshTimer.Stop()
        _refreshTimer.Start()
    End Sub

    Private Sub RefreshTimerTick(sender As Object, e As EventArgs)
        _refreshTimer.Stop()
        If Not IsDisposed Then _context.RequestParameterRefresh()
    End Sub

    Private Sub ShowValidationError(message As String)
        _settingsValidationMessage = If(message, String.Empty)
        UpdateValidationPresentation()
    End Sub

    Private Sub ClearValidationMessage()
        _settingsValidationMessage = String.Empty
        UpdateValidationPresentation()
    End Sub

    Private Sub UpdateValidationPresentation()
        Dim showModelError = _currentMetric = QualityScoreMetric.Vmaf AndAlso
                             _settingsValidationMessage <> String.Empty
        If Not String.Equals(_validationStatus.Text, _settingsValidationMessage, StringComparison.Ordinal) Then
            _validationStatus.ForeColor = ColorDanger
            _validationStatus.Text = _settingsValidationMessage
        End If
        _validationStatus.Visible = showModelError
        If showModelError Then _validationStatus.BringToFront()
        UpdateEnvironmentStatus()
    End Sub

    Private Sub ClearValidationState()
        If _qualityValue IsNot Nothing Then SetTextBoxError(_qualityValue, False)
        SetTextBoxError(_minCrf, False)
        SetTextBoxError(_maxCrf, False)
        SetTextBoxError(_samples, False)
        SetTextBoxError(_sampleDuration, False)
        SetTextBoxError(_scoreTolerance, False)
        _scoreValidationMessage = String.Empty
        ClearValidationMessage()
    End Sub

    Private Sub RememberNormalBorders(ParamArray editors As ModernTextBox())
        For Each editor In editors
            _normalTextBoxBorders(editor) = New TextBoxBorderStyle(editor)
        Next
    End Sub

    Private Sub SetTextBoxError(editor As ModernTextBox, hasError As Boolean)
        Dim normalStyle As TextBoxBorderStyle
        If Not _normalTextBoxBorders.TryGetValue(editor, normalStyle) Then
            normalStyle = New TextBoxBorderStyle(0, Color.Transparent, ColorControlPressed)
        End If

        Dim borderSize = If(hasError, Math.Max(normalStyle.BorderSize, 1), normalStyle.BorderSize)
        Dim borderColor = If(hasError, ColorDanger, normalStyle.BorderColor)
        Dim focusColor = If(hasError, ColorDanger, normalStyle.BorderColorFocus)
        If editor.BorderSize <> borderSize Then editor.BorderSize = borderSize
        If editor.BorderColor <> borderColor Then editor.BorderColor = borderColor
        If editor.BorderColorFocus <> focusColor Then editor.BorderColorFocus = focusColor
    End Sub

    Private Shared Sub SetTextIfChanged(editor As ModernTextBox, value As String)
        Dim normalized = If(value, String.Empty)
        If Not String.Equals(editor.Text, normalized, StringComparison.Ordinal) Then editor.Text = normalized
    End Sub

    Private Shared Function TryParseNumber(text As String, ByRef value As Double) As Boolean
        Dim candidate = If(text, String.Empty).Trim()
        Return Double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, value) OrElse
               Double.TryParse(candidate, NumberStyles.Float, CultureInfo.CurrentCulture, value)
    End Function

    Private Shared Function ComboBoxContains(comboBox As ModernComboBox, value As String) As Boolean
        For index = 0 To comboBox.Items.Count - 1
            If String.Equals(comboBox.Items(index), value, StringComparison.OrdinalIgnoreCase) Then Return True
        Next
        Return False
    End Function

    Private Shared Function ResolveBackgroundSource(anchorControl As Control,
                                                     nativeTextBox As ModernTextBox,
                                                     nativeComboBox As ModernComboBox) As Control
        If nativeTextBox IsNot Nothing AndAlso nativeTextBox.BackgroundSource IsNot Nothing Then
            Return nativeTextBox.BackgroundSource
        End If
        If nativeComboBox IsNot Nothing AndAlso nativeComboBox.BackgroundSource IsNot Nothing Then
            Return nativeComboBox.BackgroundSource
        End If
        If anchorControl.Parent IsNot Nothing Then Return anchorControl.Parent
        Return anchorControl
    End Function

    Private Shared Function CreateTextBox(waterText As String,
                                          prefixText As String,
                                          backgroundSource As Control,
                                          template As ModernTextBox) As ModernTextBox
        Dim editor As New ModernTextBox With {
            .AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
            .BackColor = Color.Transparent,
            .BackColor1 = ColorControl,
            .BackgroundSource = backgroundSource,
            .BorderColor = Color.Transparent,
            .BorderColorFocus = ColorControlPressed,
            .BorderRadius = 10,
            .BorderSize = 0,
            .CaretColor = ColorCaret,
            .Dock = DockStyle.Fill,
            .ForeColor = ColorText,
            .Margin = New Padding(0, 10, 0, 0),
            .MaximumSize = Size.Empty,
            .MinimumSize = Size.Empty,
            .MultiLine = False,
            .Padding = New Padding(10, 0, 10, 0),
            .PrefixForeColor = ColorPrefix,
            .PrefixGap = 10,
            .PrefixText = prefixText,
            .SelectionColor = ColorControl,
            .WaterText = waterText,
            .WaterTextForeColor = ColorMuted
        }

        If template IsNot Nothing Then
            editor.AnimationDuration = template.AnimationDuration
            editor.AnimationFPS = template.AnimationFPS
            editor.BackColor1 = template.BackColor1
            editor.BorderColor = template.BorderColor
            editor.BorderColorFocus = template.BorderColorFocus
            editor.BorderRadius = template.BorderRadius
            editor.BorderSize = template.BorderSize
            editor.CaretColor = template.CaretColor
            editor.CaretWidth = template.CaretWidth
            editor.Font = template.Font
            editor.ForeColor = template.ForeColor
            editor.SelectionColor = template.SelectionColor
            editor.SuperSamplingScale = template.SuperSamplingScale
            editor.WaterTextForeColor = template.WaterTextForeColor
            If Not String.IsNullOrEmpty(template.PrefixText) Then
                editor.PrefixForeColor = template.PrefixForeColor
                editor.PrefixGap = template.PrefixGap
            End If
        End If

        Return editor
    End Function

    Private Shared Function CreateComboBox(waterText As String,
                                            prefixText As String,
                                            backgroundSource As Control,
                                            template As ModernComboBox) As ModernComboBox
        Dim comboBox As New ModernComboBox With {
            .ArrowColor = ColorMuted,
            .AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
            .BackColor = Color.Transparent,
            .BackColor1 = ColorControl,
            .BackgroundSource = backgroundSource,
            .BorderColor = Color.Transparent,
            .BorderColorFocus = ColorControlPressed,
            .BorderRadius = 10,
            .BorderSize = 0,
            .CaretColor = ColorCaret,
            .Dock = DockStyle.Fill,
            .DropDownBackdropBlurPasses = 2,
            .DropDownBackdropBlurRadius = 30,
            .DropDownBackdropMode = PopupBackdropMode.Auto,
            .DropDownHoverColor = Color.FromArgb(20, 220, 220, 220),
            .DropDownMode = ModernComboBox.DropDownDisplayMode.Overlay,
            .DropDownPadding = New Padding(10),
            .DropDownScrollBarColor = ColorControl,
            .DropDownScrollBarHoverColor = Color.FromArgb(120, 220, 220, 220),
            .DropDownScrollBarTrackColor = Color.FromArgb(20, 220, 220, 220),
            .DropDownSelectedColor = ColorControl,
            .DropDownSelectedForeColor = Color.White,
            .Editable = True,
            .ForeColor = ColorText,
            .HoverBackColor1 = ColorControlHover,
            .Margin = New Padding(0, 10, 0, 0),
            .MaxDropDownItems = 12,
            .MaximumSize = Size.Empty,
            .MinimumSize = Size.Empty,
            .Padding = New Padding(10, 0, 10, 0),
            .PrefixForeColor = ColorPrefix,
            .PrefixGap = 10,
            .PrefixText = prefixText,
            .PressedBackColor1 = ColorControlPressed,
            .SelectionColor = ColorControl,
            .ToolTipGap = -1,
            .ToolTipMaxWidth = 350,
            .ToolTipPadding = New Padding(15),
            .WaterText = waterText,
            .WaterTextForeColor = ColorMuted
        }

        If template IsNot Nothing Then
            comboBox.AnimationFPS = template.AnimationFPS
            comboBox.ArrowColor = template.ArrowColor
            comboBox.BackColor1 = template.BackColor1
            comboBox.BackColor2 = template.BackColor2
            comboBox.BackColorOrientation = template.BackColorOrientation
            comboBox.BorderColor = template.BorderColor
            comboBox.BorderColorFocus = template.BorderColorFocus
            comboBox.BorderRadius = template.BorderRadius
            comboBox.BorderSize = template.BorderSize
            comboBox.CaretColor = template.CaretColor
            comboBox.CaretWidth = template.CaretWidth
            comboBox.DropDownAnimationDuration = template.DropDownAnimationDuration
            comboBox.DropDownBackColor = template.DropDownBackColor
            comboBox.DropDownBackdropBlurPasses = template.DropDownBackdropBlurPasses
            comboBox.DropDownBackdropBlurRadius = template.DropDownBackdropBlurRadius
            comboBox.DropDownBackdropDownsampleFactor = template.DropDownBackdropDownsampleFactor
            comboBox.DropDownBackdropMode = template.DropDownBackdropMode
            comboBox.DropDownBackdropNoiseOpacity = template.DropDownBackdropNoiseOpacity
            comboBox.DropDownBackdropNoiseScale = template.DropDownBackdropNoiseScale
            comboBox.DropDownBackdropTintColor = template.DropDownBackdropTintColor
            comboBox.DropDownBorderColor = template.DropDownBorderColor
            comboBox.DropDownBorderSize = template.DropDownBorderSize
            comboBox.DropDownGap = template.DropDownGap
            comboBox.DropDownHighlightInsetLeft = template.DropDownHighlightInsetLeft
            comboBox.DropDownHighlightInsetRight = template.DropDownHighlightInsetRight
            comboBox.DropDownHighlightMatchPadding = template.DropDownHighlightMatchPadding
            comboBox.DropDownHoverAnimationDuration = template.DropDownHoverAnimationDuration
            comboBox.DropDownHoverColor = template.DropDownHoverColor
            comboBox.DropDownHoverRadius = template.DropDownHoverRadius
            comboBox.DropDownItemHeight = template.DropDownItemHeight
            comboBox.DropDownMode = template.DropDownMode
            comboBox.DropDownPadding = template.DropDownPadding
            comboBox.DropDownPressedColor = template.DropDownPressedColor
            comboBox.DropDownScrollBarColor = template.DropDownScrollBarColor
            comboBox.DropDownScrollBarHoverColor = template.DropDownScrollBarHoverColor
            comboBox.DropDownScrollBarTrackColor = template.DropDownScrollBarTrackColor
            comboBox.DropDownScrollBarWidth = template.DropDownScrollBarWidth
            comboBox.DropDownSelectedColor = template.DropDownSelectedColor
            comboBox.DropDownSelectedForeColor = template.DropDownSelectedForeColor
            comboBox.Font = template.Font
            comboBox.ForeColor = template.ForeColor
            comboBox.HoverArrowColor = template.HoverArrowColor
            comboBox.HoverBackColor1 = template.HoverBackColor1
            comboBox.HoverBackColor2 = template.HoverBackColor2
            comboBox.HoverBorderColor = template.HoverBorderColor
            comboBox.PressedArrowColor = template.PressedArrowColor
            comboBox.PressedBackColor1 = template.PressedBackColor1
            comboBox.PressedBackColor2 = template.PressedBackColor2
            comboBox.PressedBorderColor = template.PressedBorderColor
            comboBox.SelectionColor = template.SelectionColor
            comboBox.ShowSeparator = template.ShowSeparator
            comboBox.SuperSamplingScale = template.SuperSamplingScale
            comboBox.ToolTipBackColor = template.ToolTipBackColor
            comboBox.ToolTipBorderColor = template.ToolTipBorderColor
            comboBox.ToolTipForeColor = template.ToolTipForeColor
            comboBox.ToolTipGap = template.ToolTipGap
            comboBox.ToolTipMaxWidth = template.ToolTipMaxWidth
            comboBox.ToolTipPadding = template.ToolTipPadding
            comboBox.WaterTextForeColor = template.WaterTextForeColor
            If Not String.IsNullOrEmpty(template.PrefixText) Then
                comboBox.PrefixForeColor = template.PrefixForeColor
                comboBox.PrefixGap = template.PrefixGap
            End If
        End If

        Return comboBox
    End Function

    Private Shared Function CreateCheckBox(backgroundSource As Control,
                                           animationFps As Integer) As ModernCheckBox
        Return New ModernCheckBox With {
            .AnimationFPS = animationFps,
            .AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
            .BackColor = Color.Transparent,
            .BackgroundSource = backgroundSource,
            .BoxBorderRadius = 5,
            .BoxBorderSize = 0,
            .BoxCheckedBackColor = Color.OliveDrab,
            .BoxInnerPadding = 6,
            .BoxSize = 22,
            .BoxTextSpacing = 10,
            .BoxUncheckedBackColor = ColorControl,
            .Checked = False,
            .ClickAnywhere = True,
            .Dock = DockStyle.Fill,
            .ForeColor = ColorText,
            .Margin = New Padding(10, 0, 0, 0),
            .Padding = New Padding(0, 5, 0, 5),
            .Text = "彻底搜索"
        }
    End Function

    Private Shared Function CreateButton(text As String,
                                         backgroundSource As Control,
                                         animationFps As Integer) As ModernButton
        Return New ModernButton With {
            .AnimationFPS = animationFps,
            .AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
            .BackColor = Color.Transparent,
            .BackColor1 = ColorControl,
            .BackgroundSource = backgroundSource,
            .BorderColor = Color.Transparent,
            .BorderRadius = 10,
            .BorderSize = 0,
            .ForeColor = ColorText,
            .HoverBackColor1 = ColorControlHover,
            .HoverBorderColor = Color.Transparent,
            .MaximumSize = Size.Empty,
            .MinimumSize = Size.Empty,
            .PressedBackColor1 = ColorControlPressed,
            .PressedBorderColor = Color.Transparent,
            .Text = text
        }
    End Function

    Private Function CreateInfoIconLabel(toolTipText As String,
                                         backgroundSource As Control) As HtmlColorLabel
        Return New HtmlColorLabel With {
            .AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
            .AutoSize = False,
            .BackColor = Color.Transparent,
            .BackColor1 = Color.Transparent,
            .BackgroundSource = backgroundSource,
            .BorderSize = 0,
            .Font = Font,
            .ForeColor = ColorMuted,
            .Margin = Padding.Empty,
            .Padding = Padding.Empty,
            .Text = String.Empty,
            .TextAlign = HtmlColorLabel.TextAlignEnum.MiddleLeft,
            .ToolTipText = toolTipText
        }
    End Function

    Private Function CreateLabel(text As String,
                                 color As Color,
                                 size As Single,
                                 backgroundSource As Control) As HtmlColorLabel
        Return New HtmlColorLabel With {
            .AutoScaleMode = System.Windows.Forms.AutoScaleMode.None,
            .AutoSize = False,
            .BackColor = Color.Transparent,
            .BackColor1 = Color.Transparent,
            .BackgroundSource = backgroundSource,
            .BorderSize = 0,
            .Font = New Font(Font.FontFamily, size, FontStyle.Regular),
            .ForeColor = color,
            .Margin = Padding.Empty,
            .Text = text,
            .TextAlign = HtmlColorLabel.TextAlignEnum.MiddleLeft
        }
    End Function

    Private Structure TextBoxBorderStyle

        Public Sub New(editor As ModernTextBox)
            Me.New(editor.BorderSize, editor.BorderColor, editor.BorderColorFocus)
        End Sub

        Public Sub New(borderSize As Integer,
                       borderColor As Color,
                       borderColorFocus As Color)
            Me.BorderSize = borderSize
            Me.BorderColor = borderColor
            Me.BorderColorFocus = borderColorFocus
        End Sub

        Public ReadOnly Property BorderSize As Integer
        Public ReadOnly Property BorderColor As Color
        Public ReadOnly Property BorderColorFocus As Color

    End Structure

End Class
