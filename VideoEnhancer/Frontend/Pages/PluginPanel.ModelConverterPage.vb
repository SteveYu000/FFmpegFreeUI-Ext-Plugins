Imports System
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports VideoEnhancer

Namespace videoenhancer

    Public Partial Class PluginPanel

        ' ── 模型转换器页 ──
        Private Shared Event TensorRtEngineBuilt(interpolation As Boolean)
        Private _convertInput As IExtTextBox
        Private _convertOutput As IExtTextBox
        Private _lblConvertStatus As IExtLabel
        Private _convertProgress As IExtProgressBar
        Private _btnPickPth As IExtButton
        Private _btnConvert As IExtButton
        Private _convertInputPath As String = ""
        Private _convertInspectionVersion As Integer
        Private _convertIsInterpolation As Boolean = False
        Private _convertArchitecture As String = ""
        Private _conversionRunning As Boolean = False
        Private ReadOnly _conversionGate As New Object()
        Private _conversionCancellation As CancellationTokenSource

        Private Sub CancelModelConversion()
            SyncLock _conversionGate
                If _conversionCancellation IsNot Nothing Then
                    Try
                        _conversionCancellation.Cancel()
                    Catch
                    End Try
                End If
            End SyncLock
        End Sub

        Private Sub BuildOfficialConverterPage()
            Dim root = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(20)})
            Dim heading = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            heading.Add(_ui.CreateLabel("模型转换", New ExtLabelOptions With {.FontSizeInPoints = 13}))
            heading.Add(_ui.CreateLabel("超分权重与 RIFE 补帧权重使用各自的 TensorRT 构建流程",
                New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}), 1,
                New ExtLayoutItemOptions With {.MinimumWidth = 200, .VerticalAlignment = ExtLayoutAlignment.Center})
            root.Add(heading)

            Dim source = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            _convertInput = _ui.CreateTextBox(New ExtTextBoxOptions With {
                .PrefixText = "输入模型", .PrefixForeColor = System.Drawing.Color.Orange, .Placeholder = "支持 .pth / .pt / .pkl / .onnx", .ReadOnly = True
            })
            _btnPickPth = _ui.CreateButton("选择或拖入权重")
            AddHandler _btnPickPth.Click, AddressOf OnPickPthClick
            source.Add(_btnPickPth, options:=New ExtLayoutItemOptions With {.Width = 140})
            source.Add(_convertInput, 1, New ExtLayoutItemOptions With {.MinimumWidth = 220})
            root.Add(source)

            _convertOutput = _ui.CreateTextBox(New ExtTextBoxOptions With {
                .PrefixText = "输出目录", .PrefixForeColor = System.Drawing.Color.Orange, .Placeholder = "选择模型后自动确定", .ReadOnly = True
            })
            root.Add(_convertOutput)
            root.AddSpacing(10)
            Dim infoTitle = _ui.CreateLabel("PyTorch / ONNX → TensorRT Engine")
            Dim info = _ui.CreateLabel("超分和 RIFE 的 Engine 保存到 models\Engine-Cache，保留源模型。" &
                Environment.NewLine & "转换完全在本机进行，不会上传模型，复杂模型可能需要数分钟。" &
                Environment.NewLine & "Engine 与显卡、TensorRT 和 CUDA 版本绑定，更换设备后建议重新转换。",
                New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            root.Add(infoTitle)
            root.Add(info)
            root.AddStretch()

            _convertProgress = _ui.CreateProgressBar()
            _convertProgress.Visible = False
            root.Add(_convertProgress)
            _lblConvertStatus = _ui.CreateLabel("等待选择模型…", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            _btnConvert = _ui.CreateButton("开始离线转换", New ExtButtonOptions With {.Tone = ExtControlTone.Success})
            _btnConvert.Enabled = False
            AddHandler _btnConvert.Click, AddressOf OnConvertModelClick
            Dim actions = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            actions.Add(_btnConvert, options:=New ExtLayoutItemOptions With {.MinimumWidth = 148, .VerticalAlignment = ExtLayoutAlignment.Center})
            actions.Add(_lblConvertStatus, 1, New ExtLayoutItemOptions With {.MinimumWidth = 160, .VerticalAlignment = ExtLayoutAlignment.Center})
            root.Add(actions)
            _pageConverter.SetLayout(root)

            For Each target In New IExtControl() {_pageConverter, root, heading, source, _convertInput, _convertOutput, _btnPickPth,
                                                  infoTitle, info, actions, _btnConvert, _lblConvertStatus, _convertProgress}
                target.Control.AllowDrop = True
                AddHandler target.Control.DragEnter, AddressOf OnConverterDragEnter
                AddHandler target.Control.DragDrop, AddressOf OnConverterDragDrop
            Next
        End Sub

        Private Sub OnConverterDragEnter(sender As Object, e As DragEventArgs)
            If Not _conversionRunning AndAlso e.Data IsNot Nothing AndAlso e.Data.GetDataPresent(DataFormats.FileDrop) Then
                Dim paths = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
                If paths IsNot Nothing AndAlso paths.Length > 0 AndAlso
                    IsTensorRtSourceExtension(paths(0)) Then
                    e.Effect = DragDropEffects.Copy
                    Return
                End If
            End If
            e.Effect = DragDropEffects.None
        End Sub

        Private Sub OnConverterDragDrop(sender As Object, e As DragEventArgs)
            If _conversionRunning OrElse e.Data Is Nothing Then Return
            Dim paths = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
            If paths IsNot Nothing AndAlso paths.Length > 0 Then
                SelectConverterInput(paths(0))
            End If
        End Sub

        Private Sub OnPickPthClick(sender As Object, e As EventArgs)
            Using dialog As New OpenFileDialog With {
                .AddToRecent = False, .RestoreDirectory = True,
                .Title = "选择超分 ONNX 模型或 PyTorch 权重",
                .Filter = "模型 (*.pth;*.pt;*.pkl;*.onnx)|*.pth;*.pt;*.pkl;*.onnx|所有文件 (*.*)|*.*",
                .CheckFileExists = True,
                .Multiselect = False
            }
                If dialog.ShowDialog(View) = DialogResult.OK Then
                    SelectConverterInput(dialog.FileName)
                End If
            End Using
        End Sub

        Private Async Sub SelectConverterInput(modelPath As String)
            If _conversionRunning Then Return
            If Not File.Exists(modelPath) OrElse Not IsTensorRtSourceExtension(modelPath) Then
                SetConverterStatus("只支持有效的 .pth、.pt、.pkl 或 .onnx 模型文件。", ExtControlTone.Danger)
                Return
            End If
            Dim selectedPath = Path.GetFullPath(modelPath)
            ' 连续拖入 A、B、A 时，第一次 A 返回的架构不能覆盖最后一次选择。
            _convertInspectionVersion += 1
            Dim inspectionVersion = _convertInspectionVersion
            _convertInputPath = selectedPath
            _convertInput.Text = selectedPath
            _convertOutput.Text = ""
            _btnConvert.Text = "开始离线转换"
            _convertIsInterpolation = False
            _convertArchitecture = ""
            _btnConvert.Enabled = False
            SetConverterStatus("正在读取权重结构并识别模型架构…", ExtControlTone.Primary)

            Dim isOnnx = String.Equals(Path.GetExtension(selectedPath), ".onnx", StringComparison.OrdinalIgnoreCase)
            Dim inspection As Tuple(Of Boolean, String, String)
            Try
                inspection = If(isOnnx, New Tuple(Of Boolean, String, String)(False, "", ""),
                                Await Task.Run(Function() InspectConverterModel(selectedPath)))
            Catch ex As Exception
                If Not IsDisposed AndAlso Not Disposing AndAlso _convertInspectionVersion = inspectionVersion Then
                    SetConverterStatus(ex.Message, ExtControlTone.Danger)
                End If
                Return
            End Try
            If IsDisposed OrElse Disposing OrElse _convertInspectionVersion <> inspectionVersion Then Return
            If inspection.Item1 Then
                _convertIsInterpolation = True
                _convertArchitecture = inspection.Item2
            ElseIf Not String.IsNullOrWhiteSpace(inspection.Item3) AndAlso
                Not String.Equals(Path.GetExtension(_convertInputPath), ".pth", StringComparison.OrdinalIgnoreCase) Then
                SetConverterStatus(inspection.Item3, ExtControlTone.Danger)
                Return
            End If

            _convertOutput.Text = ConverterOutputDirectory(_convertIsInterpolation)
            _btnConvert.Enabled = Not _conversionRunning
            If _convertIsInterpolation Then
                _btnConvert.Text = "预构建 1080p RIFE Engine"
                SetConverterStatus("已识别 " & _convertArchitecture & "。将使用 RVE flow/encode 专用构建流程。", ExtControlTone.Success)
            Else
                _btnConvert.Text = "开始转换  →"
                SetConverterStatus("超分模型已就绪，点击「开始转换」。", ExtControlTone.Success)
            End If
        End Sub

        Private Shared Function IsTensorRtSourceExtension(filePath As String) As Boolean
            Dim extension = Path.GetExtension(filePath)
            Return String.Equals(extension, ".pth", StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(extension, ".pt", StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(extension, ".pkl", StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(extension, ".onnx", StringComparison.OrdinalIgnoreCase)
        End Function

        Private Async Sub OnConvertModelClick(sender As Object, e As EventArgs)
            If _conversionRunning OrElse Not File.Exists(_convertInputPath) Then Return
            Dim inputPath = _convertInputPath
            Dim isInterpolation = _convertIsInterpolation
            Dim outputDir = ConverterOutputDirectory(isInterpolation)
            _conversionRunning = True
            _btnConvert.Enabled = False
            _btnPickPth.Enabled = False
            _convertProgress.Value = 0
            SetConverterStatus("正在离线编译 TensorRT Engine。复杂模型可能需要数分钟，请勿关闭程序…", ExtControlTone.Primary)
            Dim cancellation As New CancellationTokenSource()
            SyncLock _conversionGate
                _conversionCancellation = cancellation
            End SyncLock
            Try
                Dim progress = Sub(line As String)
                                   Dim match = Regex.Match(line.Trim(), "^VIDEOENHANCER_TRT_PROGRESS\|[^|]+\|(\d+)\|?(.*)$", RegexOptions.IgnoreCase)
                                   If Not match.Success Then Return
                                   Dim percent As Integer
                                   If Not Integer.TryParse(match.Groups(1).Value, percent) Then Return
                                   percent = Math.Max(0, Math.Min(100, percent))
                                   Dim detail = match.Groups(2).Value.Trim()
                                   Dim statusText = "构建 TensorRT Engine " & percent.ToString() & "%" & If(String.IsNullOrWhiteSpace(detail), "", " · " & detail)
                                   Try
                                       If Not IsDisposed AndAlso IsHandleCreated Then
                                           BeginInvoke(New Action(
                                               Sub()
                                                   If IsDisposed OrElse Disposing OrElse _conversionCancellation IsNot cancellation Then Return
                                                   _convertProgress.Value = percent
                                                   _convertProgress.Visible = True
                                                   SetConverterStatus(statusText, ExtControlTone.Primary)
                                               End Sub))
                                       End If
                                   Catch ex As InvalidOperationException
                                   End Try
                               End Sub
                Dim request = If(isInterpolation,
                    New BackendRequest(BackendAction.PrepareInterpolationEngine) With {.Path = inputPath, .Width = 1920, .Height = 1080},
                    New BackendRequest(BackendAction.PrepareUpscaleEngine) With {.Path = inputPath})
                Dim result = Await Task.Run(Function() RunConverterJob(request, progress, cancellation.Token))
                If IsDisposed OrElse Disposing Then Return
                If result.Item1 = 0 Then
                    Dim enginePath = LastEnginePath(result.Item2)
                    If isInterpolation Then
                        SetConverterStatus("RIFE Engine 已就绪。实际任务分辨率不同时会自动构建对应缓存。", ExtControlTone.Success)
                    Else
                        SetConverterStatus("转换完成 · " & If(String.IsNullOrWhiteSpace(enginePath), outputDir, enginePath), ExtControlTone.Success)
                    End If
                    RaiseEvent TensorRtEngineBuilt(isInterpolation)
                Else
                    SetConverterStatus("转换失败，" & LastNonEmptyLine(result.Item2), ExtControlTone.Danger)
                End If
            Catch ex As Exception
                If Not IsDisposed AndAlso Not Disposing Then SetConverterStatus("转换失败，" & ex.Message, ExtControlTone.Danger)
            Finally
                SyncLock _conversionGate
                    If Object.ReferenceEquals(_conversionCancellation, cancellation) Then _conversionCancellation = Nothing
                End SyncLock
                cancellation.Dispose()
                _conversionRunning = False
                If Not IsDisposed AndAlso Not Disposing Then
                    _convertProgress.Visible = False
                    _btnPickPth.Enabled = True
                    _btnConvert.Enabled = File.Exists(_convertInputPath)
                End If
            End Try
        End Sub

        ' 只刷新对应的 TensorRT 列表，避免切换其他参数页正在使用的模型或重建分段编辑行。
        Private Sub OnTensorRtEngineBuilt(interpolation As Boolean)
            If IsDisposed OrElse Disposing OrElse Not _parameterMode OrElse CatalogBackend(interpolation) <> "tensorrt" Then Return
            If interpolation Then
                RefreshInterpModels()
            Else
                RefreshUpscaleModels()
            End If
        End Sub

        Private Shared Function RunConverterJob(request As BackendRequest, progress As Action(Of String),
                                                cancellation As CancellationToken) As Tuple(Of Integer, String)
            Dim output As New StringBuilder()
            Using job As New BackendServiceJob(request, cancellation)
                AddHandler job.OutputLine,
                    Sub(sender, e)
                        If String.IsNullOrWhiteSpace(e.Data) Then Return
                        SyncLock output
                            output.AppendLine(e.Data)
                        End SyncLock
                        progress?.Invoke(e.Data)
                    End Sub
                AddHandler job.ErrorLine,
                    Sub(sender, e)
                        If String.IsNullOrWhiteSpace(e.Data) Then Return
                        SyncLock output
                            output.AppendLine(e.Data)
                        End SyncLock
                    End Sub
                job.Start()
                job.BeginOutputRead()
                job.BeginErrorRead()
                job.Wait()
                Return Tuple.Create(job.ResultCode, output.ToString())
            End Using
        End Function

        Private Function ResolveCoreRoot() As String
            Return PluginConfig.ApplicationRoot
        End Function

        Private Function ConverterOutputDirectory(isRife As Boolean) As String
            Return Path.Combine(ResolveCoreRoot(), "models", "Engine-Cache", If(isRife, "RIFE", "TensorRT-Personalized"))
        End Function

        Private Sub SetConverterStatus(text As String, tone As ExtControlTone)
            _lblConvertStatus.Tone = tone
            _lblConvertStatus.Text = If(text, "")
            _lblConvertStatus.ToolTip = text
        End Sub

        Friend Shared Function LastNonEmptyLine(text As String) As String
            If String.IsNullOrWhiteSpace(text) Then Return "未返回详细信息"
            Dim lines = text.Replace(Convert.ToChar(13), Convert.ToChar(10)).Split(Convert.ToChar(10))
            For i As Integer = lines.Length - 1 To 0 Step -1
                If Not String.IsNullOrWhiteSpace(lines(i)) Then Return lines(i).Trim()
            Next
            Return "未返回详细信息"
        End Function

        Private Shared Function LastEnginePath(text As String) As String
            If Not String.IsNullOrWhiteSpace(text) Then
                Dim lines = text.Replace(Convert.ToChar(13), Convert.ToChar(10)).Split(Convert.ToChar(10))
                For i As Integer = lines.Length - 1 To 0 Step -1
                    Dim line = lines(i).Trim()
                    If line.EndsWith(".engine", StringComparison.OrdinalIgnoreCase) AndAlso Not line.Contains("|"c) Then
                        Return line
                    End If
                Next
            End If
            Return LastNonEmptyLine(text)
        End Function

        ''' <summary>从后端诊断输出中提取可直接展示给用户的错误正文。</summary>
        Private Shared Function BackendErrorMessage(text As String, fallback As String) As String
            If String.IsNullOrWhiteSpace(text) Then Return fallback
            Dim lines = text.Replace(Convert.ToChar(13), Convert.ToChar(10)).Split(Convert.ToChar(10))
            For Each rawLine In lines
                Dim line = rawLine.Trim()
                If line.StartsWith("[错误]", StringComparison.Ordinal) Then
                    Return line.Substring(4).Trim()
                End If
            Next
            For Each rawLine In lines
                Dim line = rawLine.Trim()
                If line.Length > 0 AndAlso Not line.Contains("|") Then Return line
            Next
            Return fallback
        End Function

        Private Function InspectConverterModel(modelPath As String) As Tuple(Of Boolean, String, String)
            Dim request As New BackendRequest(BackendAction.InspectInterpolationModel) With {.Path = modelPath}
            Dim capture = RunConverterJob(request, Nothing, CancellationToken.None)
            Dim jsonLine = capture.Item2.Replace(Convert.ToChar(13).ToString(), "").
                Split(Convert.ToChar(10)).
                Select(Function(line) line.Trim()).LastOrDefault(Function(line) line.StartsWith("{") OrElse line.StartsWith("["))
            If String.IsNullOrWhiteSpace(jsonLine) Then
                Return New Tuple(Of Boolean, String, String)(False, "", LastNonEmptyLine(capture.Item2))
            End If
            Try
                Using document = JsonDocument.Parse(jsonLine)
                    Dim item = If(document.RootElement.ValueKind = JsonValueKind.Array, document.RootElement(0), document.RootElement)
                    Dim architecture = item.GetProperty("architecture").GetString()
                    Dim canTensorRt = item.GetProperty("tensorrt").GetBoolean()
                    Dim modelError = item.GetProperty("error").GetString()
                    If canTensorRt Then Return New Tuple(Of Boolean, String, String)(True, architecture, "")
                    If Not String.IsNullOrWhiteSpace(architecture) Then
                        Return New Tuple(Of Boolean, String, String)(False, architecture,
                            architecture & " 当前只支持 CUDA/PyTorch 补帧，不支持 TensorRT。")
                    End If
                    Return New Tuple(Of Boolean, String, String)(False, "", modelError)
                End Using
            Catch ex As Exception
                Return New Tuple(Of Boolean, String, String)(False, "", "模型架构检查失败，" & ex.Message)
            End Try
        End Function

    End Class

End Namespace
