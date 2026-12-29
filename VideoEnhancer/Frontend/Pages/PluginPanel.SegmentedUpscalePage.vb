Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Drawing
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI

Namespace videoenhancer

    Public Partial Class PluginPanel

        Private _cmbSegmentVideo As IExtComboBox
        Private _cmbSegmentMode As IExtComboBox
        Private _switchSegmented As IExtCheckBox
        Private _switchMixedSegmentBackends As IExtCheckBox
        Private _lblSegmentedSwitch As IExtLabel
        Private _lblMixedSegmentBackends As IExtLabel
        Private _btnSegmentRefresh As IExtButton
        Private _btnSegmentAdd As IExtButton
        Private _segmentHeader As IExtBoxLayout
        Private _segmentRowsPanel As ModernPanel
        Private ReadOnly _segmentRows As New List(Of SegmentRowControls)()
        Private _lblSegmentStatus As IExtLabel
        Private ReadOnly _segmentVideoPaths As New List(Of String)()
        Private ReadOnly _segmentModelChoices As New List(Of SegmentModelChoice)()
        Private ReadOnly _segmentVideoProbes As New Dictionary(Of String, SegmentVideoProbe)(StringComparer.OrdinalIgnoreCase)
        Private _segmentModelsLoaded As Boolean
        Private _segmentQuery As System.Threading.CancellationTokenSource
        Private _segmentVideosLoading As Boolean
        Private _segmentProbeVersion As Integer

        Private NotInheritable Class SegmentRowControls
            Public Property Index As Integer
            Public Property Segment As SegmentedUpscaleRange
            Public Property Layout As IExtBoxLayout
            Public Property StartBox As IExtTextBox
            Public Property EndBox As IExtTextBox
            Public Property ModelBox As IExtChoiceBox
            Public Property WidthBox As IExtTextBox
            Public Property HeightBox As IExtTextBox
            Public Property DeleteButton As IExtButton
            Public ReadOnly Choices As New Dictionary(Of String, SegmentModelChoice)(StringComparer.OrdinalIgnoreCase)
        End Class

        Private NotInheritable Class SegmentModelChoice
            Public Property Backend As String = ""
            Public Property Model As String = ""
            Public Property DisplayName As String = ""
            Public Property Scale As Integer
            Public Property ToolTip As String

            Public Overrides Function ToString() As String
                If Scale > 0 Then
                    Return SegmentBackendDisplayName(Backend) & " · " & DisplayName & " · " & Scale & "x"
                End If
                Return SegmentBackendDisplayName(Backend) & " · " & DisplayName & " · 自定义分辨率"
            End Function
        End Class

        Private Shared Function SegmentBackendDisplayName(backend As String) As String
            Select Case If(backend, "").ToLowerInvariant()
                Case "cuda" : Return "CUDA"
                Case "tensorrt" : Return "TensorRT"
                Case "onnx" : Return "ONNX"
                Case "raw" : Return "原画"
                Case "ffmpeg" : Return "FFmpeg 硬拉"
                Case "anime4k" : Return "Anime4K"
                Case Else : Return "NCNN"
            End Select
        End Function

        Private Shared Function IsSegmentModelBackend(backend As String) As Boolean
            Dim value = If(backend, "").Trim().ToLowerInvariant()
            Return value = "ncnn" OrElse value = "cuda" OrElse value = "tensorrt" OrElse value = "onnx"
        End Function

        Private Shared Function IsSegmentCustomBackend(backend As String) As Boolean
            Dim value = If(backend, "").Trim().ToLowerInvariant()
            Return value = "ffmpeg" OrElse value = "anime4k"
        End Function

        Private Sub BuildOfficialSegmentedPage()
            Dim section = _ui.CreateSection("分段超分设置", New ExtSectionOptions With {
                .Description = "按秒计数时断点自动吸附关键帧。模型倍率决定输出尺寸，FFmpeg 和 Anime4K 自动跟随。"
            })
            _cmbSegmentVideo = _ui.CreateComboBox(Array.Empty(Of String)(), New ExtComboBoxOptions With {
                .PrefixText = "视频文件", .Placeholder = "从准备文件列表中读取视频…"
            })
            _btnSegmentRefresh = _ui.CreateButton("刷新视频列表")
            Dim video = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            video.Add(_cmbSegmentVideo, 1, New ExtLayoutItemOptions With {.MinimumWidth = 220})
            video.Add(_btnSegmentRefresh, options:=New ExtLayoutItemOptions With {.Width = 132})
            section.AddLayout(video)
            AddHandler _cmbSegmentVideo.SelectedIndexChanged, AddressOf OnSegmentVideoSelected
            AddHandler _btnSegmentRefresh.Click, Sub() RefreshSegmentedVideos()

            _cmbSegmentMode = _ui.CreateComboBox({"按秒（默认，断点自动吸附关键帧）", "精确帧"}, New ExtComboBoxOptions With {.PrefixText = "计数模式"})
            section.AddEditor(_cmbSegmentMode)
            _switchSegmented = _ui.CreateCheckBox("此文件分段")
            _btnSegmentAdd = _ui.CreateButton("＋ 添加断点", New ExtButtonOptions With {
                .Tone = ExtControlTone.Primary, .ToolTip = "从最后一段的中间拆分"
            })
            _lblSegmentedSwitch = _ui.CreateLabel("")
            Dim enabledRow = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            enabledRow.Add(_switchSegmented, options:=New ExtLayoutItemOptions With {.MinimumWidth = 126})
            enabledRow.Add(_lblSegmentedSwitch, 1, New ExtLayoutItemOptions With {.MinimumWidth = 80})
            enabledRow.Add(_btnSegmentAdd, options:=New ExtLayoutItemOptions With {.Width = 132})
            section.AddLayout(enabledRow)
            AddHandler _switchSegmented.CheckedChanged, AddressOf OnSegmentedSwitchChanged
            AddHandler _cmbSegmentMode.SelectedIndexChanged, AddressOf OnSegmentModeChanged
            AddHandler _btnSegmentAdd.Click, AddressOf OnAddSegment

            _switchMixedSegmentBackends = _ui.CreateCheckBox("跨模型后端混用（实验）")
            _lblMixedSegmentBackends = _ui.CreateLabel("")
            Dim mixedRow = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            mixedRow.Add(_switchMixedSegmentBackends, options:=New ExtLayoutItemOptions With {.MinimumWidth = 196})
            mixedRow.Add(_lblMixedSegmentBackends, 1, New ExtLayoutItemOptions With {.MinimumWidth = 260})
            section.AddLayout(mixedRow)
            AddHandler _switchMixedSegmentBackends.CheckedChanged, AddressOf OnMixedSegmentBackendsChanged

            _segmentHeader = CreateSegmentColumns(_ui.CreateLabel("入点（秒/帧）"), _ui.CreateLabel("出点（秒/帧）"),
                _ui.CreateLabel("处理方式"), _ui.CreateLabel("目标宽"), _ui.CreateLabel("目标高"), _ui.CreateLabel("操作"))
            ' 表头固定在滚动区外。窄窗口下与首行共用横向偏移，滚动时仍能分清入点、出点与尺寸。
            Dim headerHost As New ModernPanel With {
                .BackgroundSource = section.Control, .BackColor = Color.Transparent, .BackColor1 = Color.Transparent,
                .BorderSize = 0, .BorderRadius = 0, .ScrollBarMode = ModernPanel.ScrollMode.None,
                .TransparentRenderMode = ModernPanel.TransparentRenderModeEnum.SkipWhenFullyTransparent
            }
            headerHost.Controls.Add(_segmentHeader.Control)
            section.AddCustomControl(headerHost, 26)

            ' SDK 布局只支持追加子项。独立滚动区负责增删整行，行内的所有控件、列宽和样式仍由 SDK 管理。
            _segmentRowsPanel = New ModernPanel With {
                .AccessibleName = "分段列表", .BackgroundSource = section.Control,
                .BackColor = Color.Transparent, .BackColor1 = Color.Transparent,
                .BorderColor = Color.FromArgb(40, 220, 220, 220), .BorderSize = 1, .BorderRadius = 10,
                .LayoutMode = ModernPanel.LayoutModeEnum.Absolute, .ScrollBarMode = ModernPanel.ScrollMode.Both,
                .ScrollBarWidth = 8, .ScrollBarTrackColor = Color.FromArgb(20, 220, 220, 220),
                .ScrollBarThumbColor = Color.FromArgb(40, 220, 220, 220), .ScrollBarThumbHoverColor = Color.FromArgb(120, 220, 220, 220)
            }
            AddHandler _segmentRowsPanel.ClientSizeChanged, Sub() ArrangeSegmentRows()
            AddHandler _segmentRowsPanel.DpiChangedAfterParent, Sub() ArrangeSegmentRows()
            AddHandler _segmentRowsPanel.VisibleChanged, Sub() ArrangeSegmentRows()
            section.AddCustomControl(_segmentRowsPanel, 300)
            _lblSegmentStatus = _ui.CreateLabel("正在读取视频时长、尺寸和关键帧…")
            section.AddLabel(_lblSegmentStatus)
            For Each combo As IExtComboBox In {_cmbSegmentVideo, _cmbSegmentMode}
                Dim wheel As New ParameterWheelRouter(combo.Control, _pageSegmented.Control)
            Next
            _pageSegmented.AddSection(section)
            EnsureBuiltinSegmentChoices()
            RefreshSegmentSelection()
        End Sub

        Private Sub SetSegmentStatus(message As String, Optional tone As ExtControlTone = ExtControlTone.Secondary)
            _lblSegmentStatus.Tone = tone
            _lblSegmentStatus.Text = message
        End Sub

        Private Sub ActivateSegmentedPage()
            LoadSegmentModelCatalogs()
            RefreshSegmentedVideos()
        End Sub

        Private Sub EnsureBuiltinSegmentChoices()
            If Not _segmentModelChoices.Any(Function(choice) choice.Backend = "ffmpeg") Then
                _segmentModelChoices.Add(New SegmentModelChoice With {
                    .Backend = "raw", .Model = "passthrough", .DisplayName = "原画透传", .Scale = 1
                })
                For Each pair In New (String, String)() {
                    ("lanczos", "Lanczos"),
                    ("bicubic", "Bicubic"),
                    ("bilinear", "Bilinear"),
                    ("neighbor", "Nearest Neighbour"),
                    ("area", "Area"),
                    ("spline", "Spline"),
                    ("fast_bilinear", "Fast Bilinear"),
                    ("bicublin", "Bicubic Luma / Bilinear Chroma")
                }
                    _segmentModelChoices.Add(New SegmentModelChoice With {
                        .Backend = "ffmpeg", .Model = pair.Item1, .DisplayName = pair.Item2, .Scale = 0
                    })
                Next
            End If
            If Not _segmentModelChoices.Any(Function(choice) choice.Backend = "anime4k") Then
                For Each pair In New (String, String)() {
                    ("anime4k-v4-a.glsl", "Anime4K v4 Mode A"),
                    ("anime4k-v4-a+a.glsl", "Anime4K v4 Mode A+A"),
                    ("anime4k-v4-b.glsl", "Anime4K v4 Mode B"),
                    ("anime4k-v4-b+b.glsl", "Anime4K v4 Mode B+B"),
                    ("anime4k-v4-c.glsl", "Anime4K v4 Mode C"),
                    ("anime4k-v4-c+a.glsl", "Anime4K v4 Mode C+A"),
                    ("anime4k-v4.1-gan.glsl", "Anime4K v4.1 GAN")
                }
                    _segmentModelChoices.Add(New SegmentModelChoice With {
                        .Backend = "anime4k", .Model = pair.Item1, .DisplayName = pair.Item2, .Scale = 0
                    })
                Next
            End If
        End Sub

        Private Sub InvalidateSegmentModels()
            _segmentQuery?.Cancel()
            _segmentQuery = Nothing
            _segmentModelsLoaded = False
            _segmentModelChoices.RemoveAll(Function(choice) IsSegmentModelBackend(choice.Backend))
            If _segmentRowsPanel Is Nothing Then Return
            PopulateSegmentModels(SelectedSegmentConfig())
            If _pageSegmented.Control.Visible AndAlso _pageSegmented.Control.IsHandleCreated Then LoadSegmentModelCatalogs()
        End Sub

        Private Async Sub LoadSegmentModelCatalogs()
            EnsureBuiltinSegmentChoices()
            If _segmentModelsLoaded OrElse _segmentQuery IsNot Nothing Then Return
            Dim request As New System.Threading.CancellationTokenSource()
            _segmentQuery = request
            Dim available = If(_modelsLoaded, CatalogBackend(False), "")
            Dim current = _modelCatalog.ToList()
            Try
                Dim choices = Await Task.Run(Async Function()
                    Dim result As New List(Of SegmentModelChoice)()
                    For Each backend In New String() {"ncnn", "cuda", "tensorrt", "onnx"}
                        request.Token.ThrowIfCancellationRequested()
                        Dim items = If(available = backend, current,
                            Await ModelCatalogClient.RunModelCatalogAsync(backend, False, request.Token))
                        For Each item In items
                            Dim scale = If(item.Scale > 0, item.Scale, InferSegmentScale(item.Id))
                            If scale <= 0 Then Continue For
                            result.Add(New SegmentModelChoice With {
                                .Backend = backend,
                                .Model = item.Id,
                                .DisplayName = If(String.IsNullOrWhiteSpace(item.DisplayName), item.Id, item.DisplayName),
                                .ToolTip = ModelDescriptionProvider.ModelTooltipText(item, False),
                                .Scale = scale
                            })
                        Next
                    Next
                    Return result
                End Function, request.Token)
                If request.IsCancellationRequested OrElse IsDisposed OrElse Disposing Then Return
                _segmentModelChoices.RemoveAll(Function(choice) IsSegmentModelBackend(choice.Backend))
                _segmentModelChoices.AddRange(choices)
                _segmentModelsLoaded = True
                PopulateSegmentModels(SelectedSegmentConfig())
            Catch ex As Exception
                If Not request.IsCancellationRequested AndAlso Not IsDisposed AndAlso Not Disposing Then SetSegmentStatus("分段模型列表读取失败：" & ex.Message, ExtControlTone.Danger)
            Finally
                If _segmentQuery Is request Then _segmentQuery = Nothing
                request.Dispose()
            End Try
        End Sub

        Private Shared Function InferSegmentScale(model As String) As Integer
            Dim match = Regex.Match(If(model, ""), "(?:^|[-_])(\d+)x(?:[-_]|$)|(?:^|[-_])x(\d+)(?:[-_]|$)", RegexOptions.IgnoreCase)
            If Not match.Success Then Return 0
            Dim text = If(match.Groups(1).Success, match.Groups(1).Value, match.Groups(2).Value)
            Dim value As Integer
            Return If(Integer.TryParse(text, value), value, 0)
        End Function

        Private Async Sub RefreshSegmentedVideos()
            If _segmentVideosLoading Then Return
            _segmentVideosLoading = True
            _btnSegmentRefresh.Enabled = False
            SetSegmentStatus("正在读取视频时长、尺寸和关键帧…")
            Dim originalConfig = _config
            Try
                Dim paths = HostInputFiles.GetCurrentPrepareFilePaths().
                    Where(Function(path) Not String.IsNullOrWhiteSpace(path) AndAlso File.Exists(path)).
                    Select(Function(filePath) IO.Path.GetFullPath(filePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                Dim ffprobe = FfmpegToolResolver.Resolve("ffprobe.exe")
                Dim probed = Await Task.Run(Function()
                    Dim result As New List(Of SegmentVideoProbe)()
                    For Each filePath As String In paths
                        Dim probe = SegmentVideoProbeService.ProbeSegmentVideo(ffprobe, filePath)
                        If probe IsNot Nothing Then result.Add(probe)
                    Next
                    Return result
                End Function)

                If IsDisposed OrElse Disposing OrElse originalConfig IsNot _config Then Return
                Dim previousPath = SelectedSegmentVideoPath()
                Dim descriptions As New List(Of String)()
                Dim repeatedNames = probed.GroupBy(Function(item) Path.GetFileName(item.Path), StringComparer.OrdinalIgnoreCase).
                    Where(Function(group) group.Count() > 1).Select(Function(group) group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
                _segmentVideoPaths.Clear()
                _segmentVideoProbes.Clear()
                For Each probe In probed
                    _segmentVideoPaths.Add(probe.Path)
                    _segmentVideoProbes(probe.Path) = probe
                    Dim fileName = Path.GetFileName(probe.Path)
                    descriptions.Add(
                        If(repeatedNames.Contains(fileName), probe.Path, fileName) & "　（" &
                        FormatSegmentSeconds(probe.DurationSeconds) & " 秒 · " &
                        probe.Width & "×" & probe.Height & " · 关键帧 " & probe.Keyframes.Count & "）")
                    EnsureSegmentVideoConfig(probe)
                Next
                Dim selectedIndex = If(previousPath.Length = 0, -1, _segmentVideoPaths.FindIndex(
                    Function(path) String.Equals(path, previousPath, StringComparison.OrdinalIgnoreCase)))
                If selectedIndex < 0 AndAlso _segmentVideoPaths.Count > 0 Then selectedIndex = 0
                Using _cmbSegmentVideo.SuppressValueNotifications()
                    _cmbSegmentVideo.SetItems(descriptions)
                    _cmbSegmentVideo.SelectedIndex = selectedIndex
                End Using
                SaveSegmentEdits(refreshSelection:=True)
                If probed.Count = 0 Then
                    SetSegmentStatus(If(String.IsNullOrWhiteSpace(ffprobe),
                        "未找到 ffprobe，无法读取分段视频信息。",
                        "添加文件列表中没有可读取的视频。"), ExtControlTone.Danger)
                End If
            Catch ex As Exception
                If IsDisposed OrElse Disposing Then Return
                SetSegmentStatus("视频检测失败：" & ex.Message, ExtControlTone.Danger)
            Finally
                _segmentVideosLoading = False
                If Not IsDisposed AndAlso Not Disposing Then _btnSegmentRefresh.Enabled = True
            End Try
        End Sub

        Private Function EnsureSegmentVideoConfig(probe As SegmentVideoProbe) As SegmentedVideoConfig
            If _config.SegmentedVideos Is Nothing Then _config.SegmentedVideos = New List(Of SegmentedVideoConfig)()
            Dim config = _config.SegmentedVideos.FirstOrDefault(
                Function(item) String.Equals(item.Path, probe.Path, StringComparison.OrdinalIgnoreCase))
            If config Is Nothing Then
                config = New SegmentedVideoConfig With {
                    .Path = probe.Path,
                    .FrameCount = probe.FrameCount,
                    .DurationSeconds = probe.DurationSeconds,
                    .SourceWidth = probe.Width,
                    .SourceHeight = probe.Height,
                    .BoundaryMode = "seconds"
                }
                config.Segments.Add(New SegmentedUpscaleRange With {
                    .StartSeconds = 0,
                    .EndSeconds = probe.DurationSeconds,
                    .TargetWidth = probe.Width * 2,
                    .TargetHeight = probe.Height * 2
                })
                _config.SegmentedVideos.Add(config)
                Return config
            End If

            config.Path = probe.Path
            config.DurationSeconds = probe.DurationSeconds
            config.SourceWidth = probe.Width
            config.SourceHeight = probe.Height
            If config.FrameCount <= 0 Then config.FrameCount = probe.FrameCount
            If config.Segments Is Nothing Then config.Segments = New List(Of SegmentedUpscaleRange)()
            If String.IsNullOrWhiteSpace(config.BoundaryMode) Then
                config.BoundaryMode = If(config.Segments.Any(
                    Function(segment) segment.Start > 0 OrElse segment.[End] > 0), "frames", "seconds")
            End If
            If config.Segments.Count = 0 Then
                If String.Equals(config.BoundaryMode, "frames", StringComparison.OrdinalIgnoreCase) Then
                    config.Segments.Add(New SegmentedUpscaleRange With {.Start = 1, .End = config.FrameCount})
                Else
                    config.Segments.Add(New SegmentedUpscaleRange With {
                        .StartSeconds = 0, .EndSeconds = probe.DurationSeconds,
                        .TargetWidth = probe.Width * 2, .TargetHeight = probe.Height * 2
                    })
                End If
            End If
            If String.Equals(config.BoundaryMode, "seconds", StringComparison.OrdinalIgnoreCase) Then
                config.Segments(0).StartSeconds = 0
                config.Segments(config.Segments.Count - 1).EndSeconds = probe.DurationSeconds
                SegmentEditingRules.SnapAllSegmentBoundaries(config, probe)
                SegmentEditingRules.ApplySegmentResolutionRule(config)
            Else
                config.Segments(0).Start = 1
                config.Segments(config.Segments.Count - 1).[End] = config.FrameCount
            End If
            Return config
        End Function

        Private Function SelectedSegmentVideoPath() As String
            If _cmbSegmentVideo.SelectedIndex < 0 OrElse _cmbSegmentVideo.SelectedIndex >= _segmentVideoPaths.Count Then Return ""
            Return _segmentVideoPaths(_cmbSegmentVideo.SelectedIndex)
        End Function

        Private Function SelectedSegmentProbe() As SegmentVideoProbe
            Dim path = SelectedSegmentVideoPath()
            Dim probe As SegmentVideoProbe = Nothing
            If path.Length > 0 Then _segmentVideoProbes.TryGetValue(path, probe)
            Return probe
        End Function

        Private Function SelectedSegmentConfig() As SegmentedVideoConfig
            Dim path = SelectedSegmentVideoPath()
            If path.Length = 0 OrElse _config.SegmentedVideos Is Nothing Then Return Nothing
            Return _config.SegmentedVideos.FirstOrDefault(
                Function(item) String.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
        End Function

        Private Sub OnSegmentVideoSelected(sender As Object, e As EventArgs)
            _segmentRowsPanel.ScrollTo(0, 0)
            RefreshSegmentSelection()
        End Sub

        Private Function CanEditSegments(config As SegmentedVideoConfig) As Boolean
            Return _config.SegmentedEnabled AndAlso config IsNot Nothing AndAlso config.Enabled
        End Function

        Private Sub RefreshSegmentSelection()
            If _cmbSegmentVideo Is Nothing Then Return
            _segmentProbeVersion += 1
            Dim config = SelectedSegmentConfig()
            Dim editable = CanEditSegments(config)
            Using _pageSegmented.SuppressValueNotifications()
                _switchSegmented.Enabled = _config.SegmentedEnabled AndAlso config IsNot Nothing
                _switchSegmented.Checked = config IsNot Nothing AndAlso config.Enabled
                _switchMixedSegmentBackends.Enabled = editable
                _switchMixedSegmentBackends.Checked = config IsNot Nothing AndAlso config.AllowMixedModelBackends
                _lblSegmentedSwitch.Text = If(_switchSegmented.Checked, "已开启", "关闭")
                _lblSegmentedSwitch.Tone = If(_switchSegmented.Checked, ExtControlTone.Primary, ExtControlTone.Secondary)
                RefreshMixedSegmentBackendText()
                _btnSegmentAdd.Enabled = editable AndAlso (config.DurationSeconds > 0 OrElse config.FrameCount > 1)
                _segmentRowsPanel.Enabled = editable
                _cmbSegmentMode.Enabled = editable
                _cmbSegmentMode.SelectedIndex = If(config Is Nothing, -1, If(UsesSegmentSeconds(config), 0, 1))
            End Using
            RenderSegmentRows()
            ValidateAndShowSegmentConfig()
        End Sub

        Private Shared Function UsesSegmentSeconds(config As SegmentedVideoConfig) As Boolean
            Return Not String.Equals(config.BoundaryMode, "frames", StringComparison.OrdinalIgnoreCase)
        End Function

        Private Async Sub OnSegmentModeChanged(sender As Object, e As EventArgs)
            Dim config = SelectedSegmentConfig()
            Dim probe = SelectedSegmentProbe()
            If Not CanEditSegments(config) OrElse probe Is Nothing OrElse _cmbSegmentMode.SelectedIndex < 0 Then Return
            Dim requestedMode = If(_cmbSegmentMode.SelectedIndex = 1, "frames", "seconds")
            If String.Equals(config.BoundaryMode, requestedMode, StringComparison.OrdinalIgnoreCase) Then Return

            If requestedMode = "frames" Then
                _cmbSegmentMode.Enabled = False
                Dim version = _segmentProbeVersion
                SetSegmentStatus("正在读取精确帧数…")
                Dim exactFrames As Long
                Try
                    Dim ffprobe = FfmpegToolResolver.Resolve("ffprobe.exe")
                    exactFrames = Await Task.Run(Function() SegmentVideoProbeService.ProbeSegmentFrameCount(ffprobe, config.Path))
                Catch ex As Exception
                    ' 工具被移走、启动失败或返回无效数据时，沿用下方的按秒回退。
                    Trace.WriteLine("[VideoEnhancer][分段] 精确帧数检测失败：" & ex.Message)
                End Try
                If IsDisposed OrElse Disposing OrElse version <> _segmentProbeVersion OrElse config IsNot SelectedSegmentConfig() Then Return
                If Not config.Enabled OrElse Not _config.SegmentedEnabled Then
                    RefreshSegmentSelection()
                    Return
                End If
                _cmbSegmentMode.Enabled = True
                If exactFrames <= 0 Then
                    Using _cmbSegmentMode.SuppressValueNotifications()
                        _cmbSegmentMode.SelectedIndex = 0
                    End Using
                    SetSegmentStatus("无法读取精确帧数，已保留按秒模式。", ExtControlTone.Danger)
                    Return
                End If
                config.FrameCount = exactFrames
                SegmentEditingRules.ConvertSegmentSecondsToFrames(config)
                config.BoundaryMode = "frames"
            Else
                config.BoundaryMode = "seconds"
                SegmentEditingRules.ConvertSegmentFramesToSeconds(config, probe)
            End If
            SaveSegmentEdits()
        End Sub

        Private Sub OnSegmentedSwitchChanged(sender As Object, e As EventArgs)
            Dim config = SelectedSegmentConfig()
            If config Is Nothing OrElse Not _config.SegmentedEnabled Then Return
            config.Enabled = _switchSegmented.Checked
            SaveSegmentEdits(refreshSelection:=True)
        End Sub

        Private Sub OnMixedSegmentBackendsChanged(sender As Object, e As EventArgs)
            Dim config = SelectedSegmentConfig()
            If Not CanEditSegments(config) Then Return
            config.AllowMixedModelBackends = _switchMixedSegmentBackends.Checked
            ' 混用开关只影响当前模型选择，不要重置计数模式或取消正在读取的精确帧数。
            RefreshMixedSegmentBackendText()
            SaveSegmentEdits()
        End Sub

        Private Sub RefreshMixedSegmentBackendText()
            Dim mixed = _switchMixedSegmentBackends.Checked
            _lblMixedSegmentBackends.Text = If(mixed, "已开启实验功能，仅建议熟悉各后端依赖的用户使用。",
                "默认关闭，NCNN / CUDA / TensorRT / ONNX 之间不允许跨后端混用。")
            _lblMixedSegmentBackends.Tone = If(mixed, ExtControlTone.Warning, ExtControlTone.Secondary)
        End Sub

        Private Sub OnAddSegment(sender As Object, e As EventArgs)
            Dim config = SelectedSegmentConfig()
            Dim probe = SelectedSegmentProbe()
            If Not CanEditSegments(config) OrElse config.Segments.Count = 0 Then Return
            Dim last = config.Segments(config.Segments.Count - 1)
            Dim newSegment As New SegmentedUpscaleRange With {
                .Backend = last.Backend,
                .Model = last.Model,
                .DisplayName = last.DisplayName,
                .Scale = last.Scale,
                .TargetWidth = last.TargetWidth,
                .TargetHeight = last.TargetHeight
            }
            If String.Equals(config.BoundaryMode, "seconds", StringComparison.OrdinalIgnoreCase) Then
                If probe Is Nothing OrElse last.EndSeconds - last.StartSeconds <= 0.002 Then
                    SetSegmentStatus("最后一段没有可用的秒级区间，不能继续添加断点", ExtControlTone.Danger)
                    Return
                End If
                Dim oldEnd = last.EndSeconds
                Dim desired = last.StartSeconds + (oldEnd - last.StartSeconds) / 2
                Dim split = SegmentEditingRules.SnapSegmentBoundary(probe, desired, last.StartSeconds, oldEnd)
                If split < 0 Then
                    SetSegmentStatus("最后一段附近没有可用的内部关键帧，不能继续拆分", ExtControlTone.Danger)
                    Return
                End If
                last.EndSeconds = split
                newSegment.StartSeconds = split
                newSegment.EndSeconds = oldEnd
            Else
                If last.[End] <= last.Start Then
                    SetSegmentStatus("最后一段只有一帧，不能继续拆分", ExtControlTone.Danger)
                    Return
                End If
                Dim oldEnd = last.[End]
                Dim split = last.Start + (oldEnd - last.Start) \ 2
                last.[End] = split
                newSegment.Start = split + 1
                newSegment.[End] = oldEnd
            End If
            config.Segments.Add(newSegment)
            SegmentEditingRules.ApplySegmentResolutionRule(config)
            SaveSegmentEdits()
        End Sub

        Private Sub SaveSegmentEdits(Optional refreshSelection As Boolean = False)
            Dim saved = _config.TrySave()
            If refreshSelection Then
                RefreshSegmentSelection()
            Else
                RenderSegmentRows()
                ValidateAndShowSegmentConfig()
            End If
            If Not saved Then
                SetSegmentStatus("无法保存分段方案，请检查配置目录的写入权限。", ExtControlTone.Danger)
            ElseIf _lblSegmentStatus.Tone = ExtControlTone.Success AndAlso SelectedSegmentConfig() IsNot Nothing Then
                _lblSegmentStatus.Text &= "配置已自动保存。"
            End If
        End Sub

        Private Shared Function SegmentBoundaryText(segment As SegmentedUpscaleRange, seconds As Boolean, start As Boolean) As String
            If seconds Then Return FormatSegmentSeconds(If(start, segment.StartSeconds, segment.EndSeconds))
            Return If(start, segment.Start, segment.[End]).ToString(CultureInfo.InvariantCulture)
        End Function

        Private Function CreateSegmentColumns(startBox As IExtControl, endBox As IExtControl, model As IExtControl,
                                              widthBox As IExtControl, heightBox As IExtControl, action As IExtControl) As IExtBoxLayout
            ' 表头和各行采用完全相同的逻辑列宽，长模型名占用剩余空间。
            Dim layout = _ui.CreateHorizontalLayout()
            Dim boundary As New ExtLayoutItemOptions With {.Width = 128}
            Dim dimension As New ExtLayoutItemOptions With {.Width = 96}
            layout.Add(startBox, options:=boundary)
            layout.Add(endBox, options:=boundary)
            layout.Add(model, 1, New ExtLayoutItemOptions With {.MinimumWidth = 150})
            layout.Add(widthBox, options:=dimension)
            layout.Add(heightBox, options:=dimension)
            layout.Add(action, options:=New ExtLayoutItemOptions With {.Width = 72})
            Return layout
        End Function

        Private Function CreateSegmentRow(index As Integer) As SegmentRowControls
            Dim row As New SegmentRowControls With {
                .Index = index,
                .StartBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.Placeholder = "入点"}),
                .EndBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.Placeholder = "出点"}),
                .ModelBox = _ui.CreateChoiceBox(Array.Empty(Of ExtChoice)(),
                    New ExtComboBoxOptions With {.Placeholder = "选择模型 / 原画 / FFmpeg / Anime4K…"}),
                .WidthBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.Placeholder = "宽"}),
                .HeightBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.Placeholder = "高"}),
                .DeleteButton = _ui.CreateButton("删除")
            }
            row.Layout = CreateSegmentColumns(row.StartBox, row.EndBox, row.ModelBox, row.WidthBox, row.HeightBox, row.DeleteButton)
            row.Layout.Control.Tag = row
            row.Layout.Control.TabIndex = index
            If index = 0 Then
                AddHandler row.Layout.Control.LocationChanged,
                    Sub()
                        If _segmentHeader.Control.IsDisposed Then Return
                        If _segmentHeader.Control.Left <> row.Layout.Control.Left Then _segmentHeader.Control.Left = row.Layout.Control.Left
                    End Sub
            End If
            AddHandler row.StartBox.Control.Leave, Sub() ApplySegmentBoundary(row, True)
            AddHandler row.EndBox.Control.Leave, Sub() ApplySegmentBoundary(row, False)
            AddHandler row.WidthBox.Control.Leave, Sub() ApplySegmentSize(row, True)
            AddHandler row.HeightBox.Control.Leave, Sub() ApplySegmentSize(row, False)
            AddHandler row.ModelBox.SelectedValueChanged, Sub() OnSegmentModelSelected(row)
            AddHandler row.DeleteButton.Click, Sub() OnDeleteSegment(row)
            Dim wheel As New ParameterWheelRouter(row.ModelBox.Control, _segmentRowsPanel)
            _segmentRowsPanel.Controls.Add(row.Layout.Control)
            Return row
        End Function

        Private Sub ArrangeSegmentRows()
            Dim panel = _segmentRowsPanel
            If panel Is Nothing OrElse panel.IsDisposed OrElse panel.Disposing OrElse _segmentHeader.Control.IsDisposed Then Return
            ' 挂载后再应用设备像素，保留滚动偏移，避免 DPI 和应用缩放被重复计算。
            Dim scale = D3D_D2DInterop.GetCurrentDpiScale(panel)
            Dim inset = CInt(8 * scale)
            Dim width = Math.Max(CInt(720 * scale), panel.DeviceLayout.ClientSize.Width - 3 * inset)
            Dim left = inset - panel.HorizontalScrollOffset
            _segmentHeader.Control.SetBounds(left, 0, width, CInt(26 * scale))
            For Each row In _segmentRows
                Dim top = CInt((8 + row.Index * 42) * scale) - panel.VerticalScrollOffset
                row.Layout.Control.SetBounds(left, top, width, CInt(32 * scale))
            Next
        End Sub

        Private Sub RenderSegmentRows()
            Dim config = SelectedSegmentConfig()
            Dim count = If(config Is Nothing, 0, config.Segments.Count)
            _segmentRowsPanel.SuspendLayout()
            Try
                ' 保留仍在使用的编辑器及光标，只释放缩减的行。切换文件时会重新绑定分段对象。
                While _segmentRows.Count > count
                    Dim last = _segmentRows(_segmentRows.Count - 1)
                    _segmentRows.RemoveAt(last.Index)
                    last.Segment = Nothing
                    last.Layout.Control.Dispose()
                End While
                While _segmentRows.Count < count
                    _segmentRows.Add(CreateSegmentRow(_segmentRows.Count))
                End While
                ArrangeSegmentRows()
                If config Is Nothing Then Return
                Dim editable = CanEditSegments(config)
                Dim seconds = UsesSegmentSeconds(config)
                Dim custom = editable AndAlso SegmentEditingRules.SegmentFixedScale(config) = 0
                For Each row In _segmentRows
                    Dim segment = config.Segments(row.Index)
                    row.Segment = Nothing
                    row.StartBox.Enabled = editable AndAlso row.Index > 0
                    row.EndBox.Enabled = editable AndAlso row.Index < count - 1
                    row.ModelBox.Enabled = editable
                    row.WidthBox.Enabled = custom AndAlso IsSegmentCustomBackend(segment.Backend)
                    row.HeightBox.Enabled = row.WidthBox.Enabled
                    row.DeleteButton.Enabled = editable AndAlso count > 1
                    row.StartBox.Text = SegmentBoundaryText(segment, seconds, True)
                    row.EndBox.Text = SegmentBoundaryText(segment, seconds, False)
                    row.WidthBox.Text = If(segment.TargetWidth > 0, segment.TargetWidth.ToString(CultureInfo.InvariantCulture), "")
                    row.HeightBox.Text = If(segment.TargetHeight > 0, segment.TargetHeight.ToString(CultureInfo.InvariantCulture), "")
                    row.Segment = segment
                Next
                PopulateSegmentModels(config)
            Finally
                _segmentRowsPanel.ResumeLayout(True)
            End Try
        End Sub

        Private Shared Function IsCurrentSegment(config As SegmentedVideoConfig, row As SegmentRowControls) As Boolean
            Return config IsNot Nothing AndAlso row.Segment IsNot Nothing AndAlso row.Index < config.Segments.Count AndAlso
                row.Segment Is config.Segments(row.Index)
        End Function

        Private Sub PopulateSegmentModels(config As SegmentedVideoConfig)
            For Each row In _segmentRows
                If Not IsCurrentSegment(config, row) Then Continue For
                Dim items As New List(Of ExtChoice)()
                Dim labels As New HashSet(Of String)(StringComparer.Ordinal)
                Dim selected As String = Nothing
                row.Choices.Clear()
                For Each choice In SegmentChoicesForRow(config, row.Index)
                    Dim key = choice.Backend & ":" & choice.Model
                    If Not row.Choices.TryAdd(key, choice) Then Continue For
                    ' SDK 要求显示名唯一。重名权重附带模型路径，持久化仍按后端和模型编号。
                    Dim label = choice.ToString()
                    If Not labels.Add(label) Then
                        label &= " · " & choice.Model
                        While Not labels.Add(label)
                            label &= " · " & (items.Count + 1)
                        End While
                    End If
                    items.Add(New ExtChoice(label, key) With {.ToolTip = choice.ToolTip})
                    If String.Equals(key, row.Segment.Backend & ":" & row.Segment.Model, StringComparison.OrdinalIgnoreCase) Then selected = key
                Next
                Using row.ModelBox.SuppressValueNotifications()
                    If Not row.ModelBox.Choices.SequenceEqual(items) Then row.ModelBox.SetChoices(items)
                    If Not String.Equals(row.ModelBox.SelectedValue, selected, StringComparison.Ordinal) Then row.ModelBox.SelectedValue = selected
                End Using
            Next
        End Sub

        Private Function SegmentChoicesForRow(config As SegmentedVideoConfig, index As Integer) As List(Of SegmentModelChoice)
            Dim current = config.Segments(index)
            Dim otherModels = config.Segments.
                Where(Function(segment, currentIndex) currentIndex <> index AndAlso IsSegmentModelBackend(segment.Backend) AndAlso segment.Scale > 0).
                ToList()
            Dim hasRaw = config.Segments.Where(Function(segment, currentIndex) currentIndex <> index).
                Any(Function(segment) segment.Backend = "raw")
            If otherModels.Count = 0 Then
                Return _segmentModelChoices.Where(Function(choice) Not hasRaw OrElse choice.Scale <= 1).ToList()
            End If
            Dim lockedScale = otherModels(0).Scale
            Dim lockedBackend = otherModels(0).Backend
            Return _segmentModelChoices.Where(
                Function(choice)
                    If choice.Scale = 0 Then Return True
                    If choice.Scale <> lockedScale Then Return False
                    If choice.Backend = "raw" Then Return True
                    If config.AllowMixedModelBackends Then Return True
                    If String.Equals(choice.Backend, lockedBackend, StringComparison.OrdinalIgnoreCase) Then Return True
                    Return String.Equals(choice.Backend, current.Backend, StringComparison.OrdinalIgnoreCase) AndAlso
                        String.Equals(choice.Model, current.Model, StringComparison.OrdinalIgnoreCase)
                End Function).ToList()
        End Function

        Private Sub OnSegmentModelSelected(row As SegmentRowControls)
            Dim config = SelectedSegmentConfig()
            Dim segment = row.Segment
            Dim choice As SegmentModelChoice = Nothing
            If Not CanEditSegments(config) OrElse Not IsCurrentSegment(config, row) OrElse
               Not row.Choices.TryGetValue(If(row.ModelBox.SelectedValue, ""), choice) Then Return
            segment.Backend = choice.Backend
            segment.Model = choice.Model
            segment.DisplayName = choice.DisplayName
            segment.Scale = choice.Scale
            SegmentEditingRules.ApplySegmentResolutionRule(config)
            SaveSegmentEdits()
        End Sub

        Private Sub ApplySegmentSize(row As SegmentRowControls, changeWidth As Boolean)
            If IsDisposed OrElse Disposing Then Return
            Dim config = SelectedSegmentConfig()
            Dim segment = row.Segment
            Dim box = If(changeWidth, row.WidthBox, row.HeightBox)
            If Not CanEditSegments(config) OrElse Not IsCurrentSegment(config, row) OrElse Not box.Enabled OrElse
                SegmentEditingRules.SegmentFixedScale(config) > 0 OrElse Not IsSegmentCustomBackend(segment.Backend) Then Return
            Dim value As Integer
            If Not Integer.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, value) OrElse value <= 0 Then
                RenderSegmentRows()
                SetSegmentStatus("目标宽高必须是正整数。", ExtControlTone.Danger)
                Return
            End If
            If value = If(changeWidth, segment.TargetWidth, segment.TargetHeight) Then Return
            Dim width = If(changeWidth, value, segment.TargetWidth)
            Dim height = If(changeWidth, segment.TargetHeight, value)
            If width <= 0 Then width = Math.Max(1, config.SourceWidth * 2)
            If height <= 0 Then height = Math.Max(1, config.SourceHeight * 2)
            For Each item In config.Segments
                item.TargetWidth = width
                item.TargetHeight = height
            Next
            SaveSegmentEdits()
        End Sub

        Private Sub ApplySegmentBoundary(row As SegmentRowControls, changeStart As Boolean)
            If IsDisposed OrElse Disposing Then Return
            Dim config = SelectedSegmentConfig()
            Dim segment = row.Segment
            Dim box = If(changeStart, row.StartBox, row.EndBox)
            If Not CanEditSegments(config) OrElse Not IsCurrentSegment(config, row) OrElse Not box.Enabled Then Return
            Dim seconds = UsesSegmentSeconds(config)
            If box.Text = SegmentBoundaryText(segment, seconds, changeStart) Then Return
            Dim rightIndex = If(changeStart, row.Index, row.Index + 1)
            If rightIndex <= 0 OrElse rightIndex >= config.Segments.Count Then Return
            Dim previous = config.Segments(rightIndex - 1)
            Dim following = config.Segments(rightIndex)
            If seconds Then
                Dim probe = SelectedSegmentProbe()
                Dim value As Double
                If probe Is Nothing OrElse Not TryParseSegmentSeconds(box.Text, value) OrElse Not Double.IsFinite(value) Then
                    RenderSegmentRows()
                    SetSegmentStatus("请输入有效的秒数。", ExtControlTone.Danger)
                    Return
                End If
                Dim snapped = SegmentEditingRules.SnapSegmentBoundary(probe, value, previous.StartSeconds, following.EndSeconds)
                If snapped < 0 Then
                    RenderSegmentRows()
                    SetSegmentStatus("附近没有可用的内部关键帧。", ExtControlTone.Danger)
                    Return
                End If
                previous.EndSeconds = snapped
                following.StartSeconds = snapped
            Else
                ' 帧号从 1 开始，前段末帧与后段首帧必须相邻且每段至少保留一帧。
                Dim value As Long
                If Not Long.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, value) OrElse
                    If(changeStart, value <= previous.Start OrElse value > following.[End],
                                    value < previous.Start OrElse value >= following.[End]) Then
                    RenderSegmentRows()
                    SetSegmentStatus("帧号无效，断点两侧都需要至少保留一帧。", ExtControlTone.Danger)
                    Return
                End If
                previous.[End] = If(changeStart, value - 1, value)
                following.Start = previous.[End] + 1
            End If
            SaveSegmentEdits()
        End Sub

        Private Sub OnDeleteSegment(row As SegmentRowControls)
            Dim config = SelectedSegmentConfig()
            If Not CanEditSegments(config) OrElse Not IsCurrentSegment(config, row) OrElse config.Segments.Count <= 1 Then Return
            Dim index = row.Index
            Dim removed = config.Segments(index)
            config.Segments.RemoveAt(index)
            If String.Equals(config.BoundaryMode, "seconds", StringComparison.OrdinalIgnoreCase) Then
                If index = 0 Then
                    config.Segments(0).StartSeconds = 0
                Else
                    config.Segments(index - 1).EndSeconds = removed.EndSeconds
                End If
                config.Segments(config.Segments.Count - 1).EndSeconds = config.DurationSeconds
            Else
                If index = 0 Then
                    config.Segments(0).Start = 1
                Else
                    config.Segments(index - 1).[End] = removed.[End]
                End If
                config.Segments(config.Segments.Count - 1).[End] = config.FrameCount
            End If
            SegmentEditingRules.ApplySegmentResolutionRule(config)
            SaveSegmentEdits()
        End Sub

        Private Shared Function FormatSegmentSeconds(value As Double) As String
            Return value.ToString("0.###", CultureInfo.InvariantCulture)
        End Function

        Private Shared Function TryParseSegmentSeconds(text As String, ByRef value As Double) As Boolean
            If Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, value) Then Return True
            Return Double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, value)
        End Function

        Private Sub ValidateAndShowSegmentConfig()
            Dim config = SelectedSegmentConfig()
            If config Is Nothing Then Return
            If Not CanEditSegments(config) Then
                SetSegmentStatus("开启此文件分段后即可设置处理方式、断点和输出尺寸。")
                Return
            End If
            Dim errorText = SegmentEditingRules.ValidateSegmentRanges(config)
            If errorText.Length > 0 Then
                SetSegmentStatus("配置未通过：" & errorText, ExtControlTone.Danger)
                Return
            End If
            Dim fixedScale = SegmentEditingRules.SegmentFixedScale(config)
            Dim sizeText As String
            If fixedScale > 0 Then
                sizeText = "模型倍率优先 " & fixedScale & "x → " &
                    config.Segments(0).TargetWidth & "×" & config.Segments(0).TargetHeight &
                    "；FFmpeg / Anime4K 自动跟随"
            Else
                sizeText = "自定义统一输出 " & config.Segments(0).TargetWidth & "×" & config.Segments(0).TargetHeight
            End If
            Dim coverage = If(String.Equals(config.BoundaryMode, "seconds", StringComparison.OrdinalIgnoreCase),
                "已自动覆盖 0-" & FormatSegmentSeconds(config.DurationSeconds) & " 秒；内部断点吸附关键帧",
                "已连续覆盖 1-" & config.FrameCount & " 帧")
            SetSegmentStatus(coverage & "。" & sizeText & "。", ExtControlTone.Success)
        End Sub

    End Class

End Namespace
