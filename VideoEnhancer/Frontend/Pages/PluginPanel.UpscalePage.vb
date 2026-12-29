Imports System
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Globalization
Imports System.Linq
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private _switchUpscale, _switchUpscaleHalf, _switchInterp, _switchInterpHalf, _switchRtxHdr As IExtCheckBox
        Private _lblSwitch, _lblSwitchInterp, _lblSwitchRtxHdr, _lblProcessOrder As IExtLabel
        Private _lblUpscaleHalf, _lblInterpHalf, _outputScaleHint As IExtLabel
        Private _cmbBackend, _cmbModel, _cmbTileSize, _cmbOutputScale As IExtChoiceBox
        Private _cmbRtxTarget, _cmbRtxQuality, _cmbRtxHdrMode As IExtChoiceBox
        Private _cmbInterpBackend, _cmbInterp, _cmbFactor, _cmbDynamicOpticalFlow As IExtChoiceBox
        Private _cmbSceneThreshold, _cmbProcessOrder As IExtChoiceBox
        Private _scaleOptionsRow, _rtxQualityRow As IExtBoxLayout
        Private ReadOnly _numericChoices As New Dictionary(Of IExtChoiceBox, IReadOnlyList(Of ExtChoice))()

        Private _pendingModelMenu As IExtChoiceBox
        Private _selectedModelBackend As String
        Private _modelsLoaded, _interpModelsLoaded As Boolean
        Private _upscaleQuery, _interpQuery As CancellationTokenSource
        Private ReadOnly _modelLifetime As New CancellationTokenSource()
        Private ReadOnly _modelCatalog As New List(Of ModelCatalogItem)()
        Private ReadOnly _interpModelCatalog As New List(Of ModelCatalogItem)()

        Private Shared ReadOnly OutputFactors As Double() = {0, 1, 1.25, 1.5, 1.75, 2, 2.5, 3, 3.5, 4, 5, 6, 7, 8}

        ' 只接管选项框本身的滚轮，避免经过关闭的下拉框时改写预设。独立弹层仍自行滚动。
        Private NotInheritable Class ParameterWheelRouter
            Inherits NativeWindow

            Private ReadOnly _viewport As Control

            <DllImport("user32.dll", EntryPoint:="SendMessageW")>
            Private Shared Function SendMessage(window As IntPtr, message As Integer, wParam As IntPtr, lParam As IntPtr) As IntPtr
            End Function

            Public Sub New(editor As Control, viewport As Control)
                _viewport = viewport
                AddHandler editor.HandleCreated, Sub() AssignHandle(editor.Handle)
                AddHandler editor.HandleDestroyed, Sub() ReleaseHandle()
                If editor.IsHandleCreated Then AssignHandle(editor.Handle)
            End Sub

            Protected Overrides Sub WndProc(ByRef m As Message)
                Const WM_MOUSEWHEEL As Integer = &H20A
                Const WM_MOUSEHWHEEL As Integer = &H20E
                If m.Msg = WM_MOUSEWHEEL OrElse m.Msg = WM_MOUSEHWHEEL Then
                    If _viewport.IsHandleCreated Then m.Result = SendMessage(_viewport.Handle, m.Msg, m.WParam, m.LParam)
                    Return
                End If
                MyBase.WndProc(m)
            End Sub
        End Class

        Private Function ParameterChoices(prefix As String, ParamArray choices As ExtChoice()) As IExtChoiceBox
            Dim combo = _ui.CreateChoiceBox(choices, New ExtComboBoxOptions With {
                .PrefixText = prefix, .Placeholder = "选择" & prefix & "…"
            })
            Dim wheel As New ParameterWheelRouter(combo.Control, _pageUpscale.Control)
            Return combo
        End Function

        ' 宽窗按原面板比例分配；窄窗用最小输入宽度决定换行，不压缩前缀或下拉箭头。
        Private Function ParameterRow(ParamArray items As (Editor As IExtControl, Weight As Integer, Minimum As Integer)()) As IExtBoxLayout
            Dim row = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            For Each item In items
                row.Add(item.Editor, item.Weight, New ExtLayoutItemOptions With {
                    .MinimumWidth = item.Minimum, .VerticalAlignment = ExtLayoutAlignment.Center
                })
            Next
            Return row
        End Function

        Private Function PrecisionHint(title As String, toggle As IExtCheckBox) As IExtLabel
            Dim hint = _ui.CreateLabel("半精度推理", New ExtLabelOptions With {
                .ToolTip = title & "精度说明" & Environment.NewLine &
                    "开启时优先使用 FP16 加速。可传输高位深帧，但计算精度低于完整的 16bit。" & Environment.NewLine &
                    "关闭时采用 FP32，适合保留 12bit / 16bit 细节。组合任务应同时关闭超分和补帧的半精度。" & Environment.NewLine &
                    "已知不稳定模型使用 FP32。固定精度 ONNX 和预构建 Engine 的内部精度由模型决定。" & Environment.NewLine &
                    "最终输出位深由宿主预设控制，提高输出位深不能恢复已经丢失的信息。"
            })
            AddHandler hint.Control.Click, Sub()
                                               If toggle.Enabled Then toggle.Checked = Not toggle.Checked
                                           End Sub
            Return hint
        End Function

        Private Function ModeHeader(toggle As IExtCheckBox, state As IExtLabel,
                                    Optional precision As IExtCheckBox = Nothing, Optional hint As IExtLabel = Nothing) As IExtBoxLayout
            Dim row = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            row.Add(toggle, options:=New ExtLayoutItemOptions With {.MinimumWidth = 124})
            If precision IsNot Nothing Then
                Dim pair = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Spacing = 4})
                pair.Add(precision, options:=New ExtLayoutItemOptions With {.Width = 26})
                pair.Add(hint, options:=New ExtLayoutItemOptions With {.MinimumWidth = 112})
                row.Add(pair)
            End If
            state.TextAlign = HorizontalAlignment.Right
            row.Add(state, 1, New ExtLayoutItemOptions With {.MinimumWidth = 135})
            Return row
        End Function

        Private Sub BuildOfficialUpscalePage()
            Dim section = _ui.CreateSection("视频处理", New ExtSectionOptions With {
                .Description = "超分与补帧可同时开启，默认先超分再补帧。"
            })
            Dim layout = _ui.CreateVerticalLayout()
            Dim master As New ExtCheckBoxOptions With {.Style = ExtCheckBoxStyle.Master}
            _switchUpscale = _ui.CreateCheckBox("视频超分", master)
            _switchUpscaleHalf = _ui.CreateCheckBox("")
            _lblUpscaleHalf = PrecisionHint("视频超分", _switchUpscaleHalf)
            _lblSwitch = _ui.CreateLabel("")
            layout.Add(ModeHeader(_switchUpscale, _lblSwitch, _switchUpscaleHalf, _lblUpscaleHalf))

            _cmbBackend = ParameterChoices("推理后端",
                New ExtChoice("NCNN (Vulkan)", "ncnn"),
                New ExtChoice("CUDA (PyTorch)", "cuda") With {.ToolTip = "读取 models 目录中的 PyTorch 权重。"},
                New ExtChoice("TensorRT (NVIDIA)", "tensorrt") With {.ToolTip = "使用 PTH 或 ONNX 模型，按输入尺寸自动构建 Engine。"},
                New ExtChoice("ONNX Runtime", "onnx") With {.ToolTip = "使用 ONNX 模型，补帧后端可单独选择。"},
                New ExtChoice("FlashVSR (NVIDIA · 视频)", "flashvsr") With {.ToolTip = "连续帧扩散超分。启用补帧时分两个阶段处理。"},
                New ExtChoice("BasicVSR++ (NVIDIA · 视频)", "basicvsrpp") With {.ToolTip = "支持官方 4x 权重或 1x 优化目录，启用后无法同时补帧。"},
                New ExtChoice("RTX VSR (NVIDIA RTX Video)", "rtxvsr") With {.ToolTip = "无需下载模型。可选倍率或目标分辨率，与补帧组合时先补帧。"})
            _cmbModel = ParameterChoices("放大模型")
            _cmbTileSize = ParameterChoices("分块尺寸",
                New ExtChoice("RVE 默认（0）", "0") With {.ToolTip = "分块越小越省显存，处理时间也越长。"},
                New ExtChoice("128 px", "128"), New ExtChoice("256 px", "256"), New ExtChoice("384 px", "384"),
                New ExtChoice("512 px", "512"), New ExtChoice("768 px", "768"), New ExtChoice("1024 px", "1024"))
            _cmbOutputScale = ParameterChoices("输出倍率", OutputFactors.Select(
                Function(value) New ExtChoice(If(value = 0, "原生", NumberText(value) & "x"), NumberText(value))).ToArray())
            _outputScaleHint = _ui.CreateLabel("")
            _cmbRtxTarget = ParameterChoices("RTX 规格", New ExtChoice("1x 原尺寸", "1x"), New ExtChoice("1.5x"),
                New ExtChoice("2x"), New ExtChoice("3x"), New ExtChoice("4x"), New ExtChoice("1080p"),
                New ExtChoice("1440p"), New ExtChoice("2160p"), New ExtChoice("4320p"))
            _cmbRtxQuality = ParameterChoices("RTX 质量", Enumerable.Range(1, 4).Select(
                Function(value) New ExtChoice("质量 " & value, NumberText(value))).ToArray())
            layout.Add(ParameterRow((_cmbBackend, 38, 248), (_cmbModel, 62, 290), (_cmbRtxTarget, 62, 225)))
            _scaleOptionsRow = ParameterRow((_cmbTileSize, 28, 175), (_cmbOutputScale, 24, 145), (_outputScaleHint, 48, 235))
            _rtxQualityRow = ParameterRow((_cmbRtxQuality, 46, 180))
            _rtxQualityRow.AddStretch(54)
            layout.Add(_scaleOptionsRow)
            layout.Add(_rtxQualityRow)
            layout.AddSpacing(6)
            layout.Add(AddSegmentedEntry())

            _switchInterp = _ui.CreateCheckBox("运动补帧", master)
            _switchInterpHalf = _ui.CreateCheckBox("")
            _lblInterpHalf = PrecisionHint("运动补帧", _switchInterpHalf)
            _lblSwitchInterp = _ui.CreateLabel("")
            layout.AddSpacing(10)
            layout.Add(ModeHeader(_switchInterp, _lblSwitchInterp, _switchInterpHalf, _lblInterpHalf))
            _cmbInterpBackend = ParameterChoices("补帧后端", New ExtChoice("CUDA (PyTorch)", "cuda"),
                New ExtChoice("TensorRT (NVIDIA)", "tensorrt") With {.ToolTip = "按实际输入尺寸为 RIFE 权重生成 Engine。"},
                New ExtChoice("NCNN (内置 RIFE RGB48)", "ncnn") With {.ToolTip = "RIFE 4.7 使用 CPU，其他四款使用 Vulkan。"})
            _cmbInterp = ParameterChoices("补帧模型")
            _cmbFactor = ParameterChoices("补帧倍率", New ExtChoice("2 倍", "2"), New ExtChoice("3 倍", "3"),
                New ExtChoice("4 倍", "4"), New ExtChoice("8 倍", "8"))
            _cmbSceneThreshold = ParameterChoices("转场阈值",
                New ExtChoice("敏感 1.0", "1"), New ExtChoice("较敏感 2.0", "2"), New ExtChoice("官方默认 3.5", "3.5"),
                New ExtChoice("标准 4.0", "4"), New ExtChoice("宽松 6.0", "6"), New ExtChoice("很宽松 8.0", "8"),
                New ExtChoice("极宽松 10.0", "10"))
            _cmbDynamicOpticalFlow = ParameterChoices("动态光流", New ExtChoice("关闭", "off"), New ExtChoice("开启", "on"))
            _cmbProcessOrder = ParameterChoices("处理顺序", New ExtChoice("画质优先，先超分再补帧", "upscale-first"),
                New ExtChoice("速度/算力优先，先补帧再超分", "interp-first"))
            _lblProcessOrder = _ui.CreateLabel("")
            layout.Add(ParameterRow((_cmbInterpBackend, 34, 222), (_cmbInterp, 46, 205), (_cmbFactor, 20, 143)))
            Dim flowRow = ParameterRow((_cmbSceneThreshold, 34, 202), (_cmbDynamicOpticalFlow, 46, 170))
            flowRow.AddStretch(20)
            layout.Add(flowRow)
            layout.Add(ParameterRow((_cmbProcessOrder, 56, 305), (_lblProcessOrder, 44, 180)))

            _switchRtxHdr = _ui.CreateCheckBox("HDR 映射", master)
            _lblSwitchRtxHdr = _ui.CreateLabel("")
            _cmbRtxHdrMode = ParameterChoices("HDR 方式", New ExtChoice("RTX Video HDR"))
            _cmbRtxHdrMode.SelectedIndex = 0
            layout.AddSpacing(10)
            layout.Add(ModeHeader(_switchRtxHdr, _lblSwitchRtxHdr))
            Dim hdrRow = ParameterRow((_cmbRtxHdrMode, 46, 245))
            hdrRow.AddStretch(54)
            layout.Add(hdrRow)
            section.AddLayout(layout)
            BuildHdrNumericFields(section)
            _pageUpscale.AddSection(section)

            AddHandler _switchUpscale.CheckedChanged, AddressOf OnUpscaleSwitchChanged
            AddHandler _switchInterp.CheckedChanged, AddressOf OnInterpSwitchChanged
            AddHandler _switchUpscaleHalf.CheckedChanged, Sub()
                                                             _config.UpscaleHalfPrecision = _switchUpscaleHalf.Checked
                                                             _config.Save()
                                                         End Sub
            AddHandler _switchInterpHalf.CheckedChanged, Sub()
                                                            _config.InterpHalfPrecision = _switchInterpHalf.Checked
                                                            _config.Save()
                                                        End Sub
            AddHandler _switchRtxHdr.CheckedChanged, AddressOf OnRtxHdrSwitchChanged
            AddHandler _cmbBackend.SelectedValueChanged, AddressOf OnBackendSelected
            AddHandler _cmbInterpBackend.SelectedValueChanged, AddressOf OnInterpBackendSelected
            BindModelSelector(_cmbModel, False)
            BindModelSelector(_cmbInterp, True)
            BindParameter(_cmbRtxTarget, Sub(value) _config.RtxTarget = value)
            BindParameter(_cmbRtxQuality, Sub(value) _config.RtxQuality = Integer.Parse(value, CultureInfo.InvariantCulture))
            BindParameter(_cmbTileSize, Sub(value) _config.UpscaleTileSize = Integer.Parse(value, CultureInfo.InvariantCulture))
            BindParameter(_cmbOutputScale, Sub(value) _config.OutputScale = Double.Parse(value, CultureInfo.InvariantCulture))
            BindParameter(_cmbFactor, Sub(value) _config.InterpFactor = Double.Parse(value, CultureInfo.InvariantCulture))
            BindParameter(_cmbSceneThreshold, Sub(value) _config.SceneDetectThreshold = Double.Parse(value, CultureInfo.InvariantCulture))
            BindParameter(_cmbDynamicOpticalFlow, Sub(value) _config.InterpDynamicScaledOpticalFlow = (value = "on"))
            BindParameter(_cmbProcessOrder, Sub(value) _config.ProcessOrder = value)
            AddHandler _pageUpscale.Control.VisibleChanged, AddressOf LoadVisibleModels
            AddHandler _pageUpscale.Control.HandleCreated, AddressOf LoadVisibleModels
        End Sub

        ' 保留宿主提供的输入框。架构子菜单、每项悬停说明及勾选状态交给模型菜单。
        Private Sub BindModelSelector(combo As IExtChoiceBox, interpolation As Boolean)
            Dim anchor = TryCast(combo.Control, ModernComboBox)
            If anchor Is Nothing Then
                AddHandler combo.SelectedValueChanged, Sub() SaveModelSelection(combo.SelectedValue, interpolation)
                AddHandler combo.Control.Click, Sub()
                                                    If combo.Items.Count = 0 Then StartModelLoad(interpolation)
                                                End Sub
                Return
            End If
            anchor.DropDownAnimationDuration = 0
            AddHandler anchor.DropDownOpened,
                Sub()
                    anchor.DroppedDown = False
                    OpenModelSelector(combo, interpolation)
                End Sub
            ' 空列表不会触发 DropDownOpened。首次加载时点击也应在目录就绪后直接展开。
            AddHandler anchor.Click, Sub()
                                         If combo.Items.Count = 0 Then OpenModelSelector(combo, interpolation)
                                     End Sub
            AddHandler anchor.VisibleChanged, Sub()
                                                  If Not anchor.Visible AndAlso _pendingModelMenu Is combo Then _pendingModelMenu = Nothing
                                              End Sub
        End Sub

        Private Sub OpenModelSelector(combo As IExtChoiceBox, interpolation As Boolean)
            If IsDisposed OrElse Disposing OrElse Not combo.Control.Visible OrElse Not combo.Enabled Then Return
            Dim catalog = If(interpolation, _interpModelCatalog, _modelCatalog)
            If catalog.Count = 0 Then
                _pendingModelMenu = combo
                StartModelLoad(interpolation)
                Return
            End If
            _pendingModelMenu = Nothing
            ShowModelMenu(DirectCast(combo.Control, ModernComboBox), catalog, interpolation)
        End Sub

        Private Shared Function NumberText(value As Double) As String
            Return value.ToString(CultureInfo.InvariantCulture)
        End Function

        Private Sub BindParameter(combo As IExtChoiceBox, assign As Action(Of String))
            AddHandler combo.SelectedValueChanged,
                Sub()
                    Dim value = combo.SelectedValue
                    If value Is Nothing Then Return
                    assign(value)
                    If combo Is _cmbOutputScale Then SyncOutputScaleControls()
                    If combo Is _cmbProcessOrder Then UpdateProcessOrderState()
                    _config.Save()
                End Sub
        End Sub

        Private Sub OnUpscaleSwitchChanged(sender As Object, e As EventArgs)
            _config.UpscaleEnabled = _switchUpscale.Checked
            SyncInterpSwitchFromConfig()
            UpdateAdvancedControlState()
            _config.Save()
            If _config.UpscaleEnabled Then RefreshUpscaleModels()
        End Sub

        Private Sub OnInterpSwitchChanged(sender As Object, e As EventArgs)
            _config.InterpEnabled = _switchInterp.Checked
            UpdateAdvancedControlState()
            _config.Save()
            If _config.InterpEnabled Then RefreshInterpModels()
        End Sub

        Private Sub OnRtxHdrSwitchChanged(sender As Object, e As EventArgs)
            Dim previous = _config.RtxHdrEnabled
            _config.RtxHdrEnabled = _switchRtxHdr.Checked
            If Not _config.TrySave() Then
                _config.RtxHdrEnabled = previous
                Using _switchRtxHdr.SuppressValueNotifications()
                    _switchRtxHdr.Checked = previous
                End Using
                ' 预设通知失败时，尽量恢复已写入的本地缓存及宿主状态。
                _config.TrySave()
                ShowStatus("HDR 开关保存失败，已恢复原状态。请检查配置文件是否被占用或不可写。", True)
                Return
            End If
            UpdateAdvancedControlState()
        End Sub

        Private Sub OnBackendSelected(sender As Object, e As EventArgs)
            Dim backend = _cmbBackend.SelectedValue
            If backend Is Nothing OrElse backend = _config.Backend Then Return
            _config.Backend = backend
            SyncInterpSwitchFromConfig()
            UpdateAdvancedControlState()
            _config.Save()
            RefreshUpscaleModels()
            ' 超分后端决定能否组合补帧。同步清掉上一轮选项，避免 BasicVSR++ 禁用后仍显示旧模型。
            RefreshInterpModels()
        End Sub

        Private Sub OnInterpBackendSelected(sender As Object, e As EventArgs)
            Dim backend = _cmbInterpBackend.SelectedValue
            If backend Is Nothing OrElse backend = _config.InterpBackend Then Return
            _config.InterpBackend = backend
            _config.InterpModel = ""
            UpdateAdvancedControlState()
            _config.Save()
            RefreshInterpModels()
            If backend = "ncnn" AndAlso _uiReady AndAlso IsHandleCreated AndAlso View.Visible Then
                ShowInfo(View, "内置 NCNN RIFE 保留 RGB48。4.7 使用 CPU，其他四款使用 Vulkan。", "补帧后端")
            End If
        End Sub

        Private Sub LoadVisibleModels(sender As Object, e As EventArgs)
            If Not _pageUpscale.Control.IsHandleCreated OrElse Not _pageUpscale.Control.Visible Then Return
            If _config.UpscaleEnabled AndAlso Not _modelsLoaded Then StartModelLoad(False)
            If _config.InterpEnabled AndAlso Not _interpModelsLoaded Then StartModelLoad(True)
        End Sub

        Public Sub RefreshModels()
            If IsDisposed OrElse Disposing Then Return
            If Not _parameterMode Then
                RaiseEvent ModelCatalogChanged()
                Return
            End If
            RefreshUpscaleModels()
            InvalidateSegmentModels()
            RefreshInterpModels()
        End Sub

        Private Sub RefreshUpscaleModels()
            StartModelLoad(False, refresh:=True)
        End Sub

        Private Sub RefreshInterpModels()
            StartModelLoad(True, refresh:=True)
        End Sub

        Private Function CatalogBackend(interpolation As Boolean) As String
            Dim backend = If(interpolation, _config.InterpBackend, _config.Backend)
            Return If(String.IsNullOrWhiteSpace(backend), If(interpolation, "cuda", "ncnn"), backend.ToLowerInvariant())
        End Function

        ' 切换后端或恢复预设后，即使旧的目录请求先完成，也不能影响新选择。
        Private Async Sub StartModelLoad(interpolation As Boolean, Optional refresh As Boolean = False)
            If Not _parameterMode OrElse IsDisposed OrElse Disposing Then Return
            Dim previous = If(interpolation, _interpQuery, _upscaleQuery)
            If previous IsNot Nothing AndAlso Not refresh Then Return
            previous?.Cancel()
            Dim backend = CatalogBackend(interpolation)
            Dim combo = If(interpolation, _cmbInterp, _cmbModel)
            If refresh Then
                If _pendingModelMenu Is combo Then _pendingModelMenu = Nothing
                CloseModelMenu()
            End If
            If interpolation Then
                _interpModelsLoaded = False
                _interpModelCatalog.Clear()
            Else
                _modelsLoaded = False
                _modelCatalog.Clear()
            End If
            Using combo.SuppressValueNotifications()
                combo.SetChoices(Array.Empty(Of ExtChoice)())
            End Using
            If Not interpolation AndAlso backend = "rtxvsr" Then Return
            Dim label = If(interpolation, "补帧", "超分")
            combo.Placeholder = "正在读取" & label & "模型…"
            Using request As New CancellationTokenSource()
                If interpolation Then _interpQuery = request Else _upscaleQuery = request
                Try
                    Dim catalog = Await ModelCatalogClient.RunModelCatalogAsync(backend, interpolation, request.Token)
                    If request.IsCancellationRequested OrElse IsDisposed OrElse Disposing OrElse
                        backend <> CatalogBackend(interpolation) Then Return
                    ApplyModelCatalog(catalog, interpolation)
                Catch ex As Exception When request.IsCancellationRequested OrElse IsDisposed OrElse Disposing
                    ' 切换或退出时取消旧查询，不改变新请求的提示。
                Catch ex As Exception
                    If _pendingModelMenu Is combo Then _pendingModelMenu = Nothing
                    combo.Placeholder = label & "模型读取失败，点击重试"
                    ShowStatus(combo.Placeholder & "。" & ex.Message, True)
                Finally
                    If _interpQuery Is request Then _interpQuery = Nothing
                    If _upscaleQuery Is request Then _upscaleQuery = Nothing
                End Try
            End Using
        End Sub

        Private Shared Function UniqueModelLabel(labels As HashSet(Of String), text As String) As String
            Dim candidate = text
            Dim index = 1
            While Not labels.Add(candidate)
                index += 1
                candidate = $"{text} ({index})"
            End While
            Return candidate
        End Function

        ' 选项框要求所有可见文字唯一（含标题）。同名权重以目录 ID 区分，传给后端的始终是原始 ID。
        Private Shared Function ModelChoices(catalog As List(Of ModelCatalogItem), interpolation As Boolean) As List(Of ExtChoice)
            Dim choices As New List(Of ExtChoice)()
            Dim labels As New HashSet(Of String)(StringComparer.Ordinal)
            For Each group In catalog.GroupBy(Function(item) ModelDescriptionProvider.ModelArchitectureGroup(item), StringComparer.OrdinalIgnoreCase).
                    OrderBy(Function(item) item.Key, StringComparer.CurrentCultureIgnoreCase)
                Dim title = UniqueModelLabel(labels, "【" & group.Key & "】")
                choices.Add(New ExtChoice(title) With {.IsHeader = True})
                For Each item In group.OrderBy(Function(entry) entry.DisplayName, StringComparer.CurrentCultureIgnoreCase).
                        ThenBy(Function(entry) entry.Id, StringComparer.OrdinalIgnoreCase)
                    Dim name = If(String.IsNullOrWhiteSpace(item.DisplayName), item.Id,
                                  ModelDescriptionProvider.ModelDisplayText(item, interpolation))
                    If labels.Contains(name) Then name &= " · " & item.Id
                    choices.Add(New ExtChoice(UniqueModelLabel(labels, name), item.Id) With {
                        .ToolTip = ModelDescriptionProvider.ModelTooltipText(item, interpolation)
                    })
                Next
            Next
            Return choices
        End Function

        ' 二级菜单按模型 ID 选中，折叠的框内只显示名称。其他实现仍可直接使用 SDK 的分组列表。
        Private Shared Sub DisplayModel(combo As IExtChoiceBox, selected As ModelCatalogItem)
            Using combo.SuppressValueNotifications()
                If TypeOf combo.Control Is ModernComboBox Then
                    If selected Is Nothing Then
                        combo.SetChoices(Array.Empty(Of ExtChoice)())
                        Return
                    End If
                    Dim name = If(String.IsNullOrWhiteSpace(selected.DisplayName), selected.Id, selected.DisplayName)
                    combo.SetChoices({New ExtChoice(name, selected.Id)})
                End If
                combo.SelectedValue = selected?.Id
            End Using
        End Sub

        Private Sub ApplyModelCatalog(catalog As List(Of ModelCatalogItem), interpolation As Boolean)
            Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            catalog = catalog.Where(Function(item) item IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(item.Id) AndAlso seen.Add(item.Id)).ToList()
            Dim target = If(interpolation, _interpModelCatalog, _modelCatalog)
            Dim combo = If(interpolation, _cmbInterp, _cmbModel)
            Dim configured = If(interpolation, _config.InterpModel, _config.Model)
            Dim selected = catalog.FirstOrDefault(Function(item) String.Equals(item.Id, configured, StringComparison.OrdinalIgnoreCase))
            Dim enabled = If(interpolation, _config.InterpEnabled, _config.UpscaleEnabled)
            ' 恢复预设、切页和后台刷新不能把暂时缺失的模型替换成目录首项。
            ' 首次开启或用户明确切换超分后端时，才自动选择一个兼容模型。
            Dim changedBackend = Not interpolation AndAlso _selectedModelBackend <> CatalogBackend(False)
            Dim missing = selected Is Nothing AndAlso Not String.IsNullOrWhiteSpace(configured)
            Dim chooseDefault = selected Is Nothing AndAlso enabled AndAlso catalog.Count > 0 AndAlso (Not missing OrElse changedBackend)
            If chooseDefault Then selected = catalog(0)
            If Not TypeOf combo.Control Is ModernComboBox Then
                Using combo.SuppressValueNotifications()
                    combo.SetChoices(ModelChoices(catalog, interpolation))
                End Using
            End If
            DisplayModel(combo, selected)
            If Not interpolation AndAlso selected IsNot Nothing Then _selectedModelBackend = CatalogBackend(False)
            target.Clear()
            target.AddRange(catalog)
            If interpolation Then _interpModelsLoaded = target.Count > 0 Else _modelsLoaded = target.Count > 0
            combo.Placeholder = If(missing AndAlso Not chooseDefault, "未找到模型 " & configured,
                                   If(target.Count > 0, "选择", "未找到") & If(interpolation, "补帧", "放大") & "模型")
            If chooseDefault Then
                SaveModelSelection(selected.Id, interpolation)
            ElseIf Not interpolation Then
                SyncOutputScaleControls()
            End If
            If _pendingModelMenu IsNot combo Then Return
            If target.Count = 0 OrElse Not IsHandleCreated Then
                _pendingModelMenu = Nothing
                Return
            End If
            Dim first = target(0)
            BeginInvoke(Sub()
                            If _pendingModelMenu IsNot combo Then Return
                            _pendingModelMenu = Nothing
                            If target.Count > 0 AndAlso target(0) Is first Then OpenModelSelector(combo, interpolation)
                        End Sub)
        End Sub

        Private Sub SaveModelSelection(id As String, interpolation As Boolean)
            If String.IsNullOrWhiteSpace(id) OrElse IsDisposed OrElse Disposing Then Return
            Dim combo = If(interpolation, _cmbInterp, _cmbModel)
            Dim catalog = If(interpolation, _interpModelCatalog, _modelCatalog)
            Dim entry = catalog.FirstOrDefault(Function(item) String.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
            If entry Is Nothing Then Return
            If combo.SelectedValue <> entry.Id Then DisplayModel(combo, entry)
            If interpolation Then
                If (id.StartsWith("GIMM-VFI/", StringComparison.OrdinalIgnoreCase) OrElse
                    id.StartsWith("GMFSS/", StringComparison.OrdinalIgnoreCase)) AndAlso
                   Not String.Equals(_config.InterpBackend, "cuda", StringComparison.OrdinalIgnoreCase) Then
                    _config.InterpBackend = "cuda"
                    Using _cmbInterpBackend.SuppressValueNotifications()
                        _cmbInterpBackend.SelectedValue = "cuda"
                    End Using
                    ShowStatus("该补帧模型仅支持 CUDA/PyTorch，已自动切换后端", False)
                End If
                _config.InterpModel = id
                UpdateAdvancedControlState()
            Else
                If Not String.IsNullOrWhiteSpace(_config.Model) AndAlso
                   Not String.Equals(_config.Model, id, StringComparison.OrdinalIgnoreCase) Then _config.OutputScale = 0
                _config.Model = id
                _selectedModelBackend = CatalogBackend(False)
                SyncOutputScaleControls()
            End If
            _config.Save()
        End Sub

        Private Sub SyncInterpSwitchFromConfig()
            ' 仅实际启用 BasicVSR++ 超分时限制补帧，单独补帧不受预存后端影响。
            Dim incompatible = _config.UpscaleEnabled AndAlso CatalogBackend(False) = "basicvsrpp"
            If incompatible Then
                _config.InterpEnabled = False
                _config.InterpModel = ""
                If _pendingModelMenu Is _cmbInterp Then _pendingModelMenu = Nothing
                DisplayModel(_cmbInterp, Nothing)
            End If
            Using _switchInterp.SuppressValueNotifications()
                _switchInterp.Checked = _config.InterpEnabled
                _switchInterp.Enabled = Not incompatible
            End Using
        End Sub

        Private Sub UpdateProcessOrderState()
            Dim combined = _config.UpscaleEnabled AndAlso _config.InterpEnabled
            Dim forceInterpFirst = combined AndAlso CatalogBackend(False) = "rtxvsr"
            If forceInterpFirst Then _config.ProcessOrder = "interp-first"
            Dim interpFirst = String.Equals(_config.ProcessOrder, "interp-first", StringComparison.OrdinalIgnoreCase)
            _cmbProcessOrder.Enabled = combined AndAlso Not forceInterpFirst
            Using _cmbProcessOrder.SuppressValueNotifications()
                _cmbProcessOrder.SelectedValue = If(interpFirst, "interp-first", "upscale-first")
            End Using
            ' 保留右侧说明的位置，使处理顺序框在启用、禁用之间保持相同宽度。
            _lblProcessOrder.Text = If(Not combined, "",
                If(forceInterpFirst, "RTX VSR 固定先补帧再超分", If(interpFirst, "先补帧，再超分", "先超分，再补帧")))
        End Sub

        Private Sub SyncDynamicOpticalFlowCombo()
            Dim supported = VideoEnhancer.EnhancementSettings.SupportsDynamicOpticalFlow(_config.InterpBackend, _config.InterpModel)
            _cmbDynamicOpticalFlow.Enabled = _config.InterpEnabled AndAlso supported
            ' 切到不支持的模型只更新显示，保留上次对 RIFE 或 GMFSS 的设置。
            Using _cmbDynamicOpticalFlow.SuppressValueNotifications()
                _cmbDynamicOpticalFlow.SelectedValue = If(supported AndAlso _config.InterpDynamicScaledOpticalFlow, "on", "off")
            End Using
        End Sub

        Private Sub SyncOutputScaleControls()
            Using _cmbOutputScale.SuppressValueNotifications()
                SelectNumericParameter(_cmbOutputScale, _config.OutputScale, "x")
            End Using
            Dim selected = _modelCatalog.FirstOrDefault(Function(item) String.Equals(item.Id, _config.Model, StringComparison.OrdinalIgnoreCase))
            Dim nativeScale = If(selected Is Nothing, 0, selected.Scale)
            Dim text = If(nativeScale > 0, "原生 " & nativeScale.ToString() & "x", "原生倍率以模型为准")
            Dim output = _config.OutputScale
            If output > 0 AndAlso output <> nativeScale Then
                Dim scale = NumberText(output) & "x"
                If output <> Math.Truncate(output) Then
                    text &= "，无损中间视频缩放至 " & scale
                ElseIf CatalogBackend(False) = "tensorrt" AndAlso nativeScale > output Then
                    text &= "，GPU 引擎内输出 " & scale
                ElseIf selected IsNot Nothing AndAlso selected.InferenceScales IsNot Nothing AndAlso selected.InferenceScales.Contains(CInt(output)) Then
                    text &= "，后端直接推理 " & scale
                Else
                    text &= "，原生推理后缩放至 " & scale
                End If
            End If
            _outputScaleHint.Text = text
        End Sub

        ' 预设允许列表之外的合法数值（例如 2.5 倍补帧）。只补入当前预设的值，不改写预设。
        Private Sub SelectNumericParameter(combo As IExtChoiceBox, value As Double, suffix As String)
            Dim choices As IReadOnlyList(Of ExtChoice) = Nothing
            If Not _numericChoices.TryGetValue(combo, choices) Then
                choices = combo.Choices.ToArray()
                _numericChoices.Add(combo, choices)
            End If
            Dim key = NumberText(value)
            If choices.Any(Function(item) item.Value = key) Then
                If combo.Choices.Count <> choices.Count Then combo.SetChoices(choices)
            ElseIf combo.SelectedValue <> key Then
                combo.SetChoices(choices.Append(New ExtChoice(key & suffix, key)).ToArray())
            End If
            combo.SelectedValue = key
        End Sub

        ' SDK 只接受现有选项的精确值，旧预设中的未知值不应导致页面加载异常。
        Private Shared Sub SelectParameter(combo As IExtChoiceBox, value As String, fallback As Integer)
            For i As Integer = 0 To combo.Choices.Count - 1
                Dim choice = combo.Choices(i)
                If String.Equals(If(choice.Value, choice.Text), value, StringComparison.OrdinalIgnoreCase) Then
                    combo.SelectedIndex = i
                    Return
                End If
            Next
            combo.SelectedIndex = fallback
        End Sub

        Private Sub RefreshUi()
            If Not _parameterMode Then Return
            _selectedModelBackend = CatalogBackend(False)
            Using _pageUpscale.SuppressValueNotifications()
                _switchUpscale.Checked = _config.UpscaleEnabled
                _switchUpscaleHalf.Checked = _config.UpscaleHalfPrecision
                _switchInterpHalf.Checked = _config.InterpHalfPrecision
                _switchRtxHdr.Checked = _config.RtxHdrEnabled
                _switchSegmentedMode.Checked = _config.SegmentedEnabled
                SyncInterpSwitchFromConfig()
                SelectParameter(_cmbBackend, _config.Backend, 0)
                SelectParameter(_cmbInterpBackend, _config.InterpBackend, 0)
                SelectNumericParameter(_cmbFactor, _config.InterpFactor, " 倍")
                SelectNumericParameter(_cmbSceneThreshold, _config.SceneDetectThreshold, "")
                SelectNumericParameter(_cmbTileSize, _config.UpscaleTileSize, " px")
                SelectParameter(_cmbRtxTarget, _config.RtxTarget, 2)
                _cmbRtxQuality.SelectedIndex = Math.Clamp(_config.RtxQuality, 1, 4) - 1
                SyncRtxHdrNumericControls()
                UpdateAdvancedControlState()
            End Using
            RefreshSegmentSelection()
        End Sub

        Private Shared Sub SetModeState(label As IExtLabel, enabled As Boolean, activeColor As Color, Optional activeText As String = "已开启")
            label.Text = If(enabled, activeText, "关闭")
            label.ForeColor = If(enabled, activeColor, Color.DarkGray)
        End Sub

        Private Sub UpdateAdvancedControlState()
            Dim backend = CatalogBackend(False)
            Dim interpBackend = CatalogBackend(True)
            Dim upscale = _config.UpscaleEnabled
            Dim interp = _config.InterpEnabled
            Dim hdr = _config.RtxHdrEnabled
            Dim rtxVsr = backend = "rtxvsr"
            SetModeState(_lblSwitch, upscale, Color.CornflowerBlue)
            SetModeState(_lblSwitchInterp, interp, Color.YellowGreen)
            SetModeState(_lblSwitchRtxHdr, hdr, Color.MediumPurple, "RTX Video HDR")
            _btnEditSegmented.Enabled = _config.SegmentedEnabled
            _cmbBackend.Enabled = upscale
            _cmbModel.Visible = Not rtxVsr
            _scaleOptionsRow.Visible = Not rtxVsr
            _rtxQualityRow.Visible = rtxVsr
            _cmbTileSize.Visible = Not rtxVsr
            _cmbOutputScale.Visible = Not rtxVsr
            _outputScaleHint.Visible = Not rtxVsr
            _cmbRtxTarget.Visible = rtxVsr
            _cmbRtxQuality.Visible = rtxVsr
            _cmbRtxTarget.Enabled = upscale AndAlso rtxVsr
            _cmbRtxQuality.Enabled = upscale AndAlso rtxVsr
            _cmbModel.Enabled = upscale AndAlso Not rtxVsr
            _cmbOutputScale.Enabled = upscale AndAlso Not rtxVsr
            _cmbTileSize.Enabled = upscale AndAlso (backend = "ncnn" OrElse backend = "cuda" OrElse backend = "tensorrt" OrElse backend = "onnx")
            _switchUpscaleHalf.Enabled = upscale AndAlso (backend = "cuda" OrElse backend = "tensorrt")
            _switchInterpHalf.Enabled = interp AndAlso (interpBackend = "cuda" OrElse interpBackend = "tensorrt")
            _cmbInterpBackend.Enabled = interp
            _cmbInterp.Enabled = interp
            _cmbFactor.Enabled = interp
            _cmbSceneThreshold.Enabled = interp
            _cmbRtxHdrMode.Enabled = hdr
            _numRtxHdrContrast.Enabled = hdr
            _numRtxHdrSaturation.Enabled = hdr
            _numRtxHdrMiddleGray.Enabled = hdr
            _numRtxHdrMaxLuminance.Enabled = hdr
            SyncOutputScaleControls()
            SyncDynamicOpticalFlowCombo()
            UpdateProcessOrderState()
        End Sub
    End Class
End Namespace
