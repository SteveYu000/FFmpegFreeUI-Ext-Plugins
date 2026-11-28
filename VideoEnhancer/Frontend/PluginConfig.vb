Imports System
Imports System.IO
Imports System.Text
Imports System.Text.Json
Imports System.Text.Json.Serialization

Namespace videoenhancer

    ''' <summary>插件配置，持久化到 Plugin\videoenhancer\videoenhancer.plugin.json。</summary>
    Public Class PluginConfig

        ''' <summary>配置保存完成后通知界面订阅者；事件不参与 JSON 持久化。</summary>
        Public Event Saved As EventHandler

        Public Property Model As String = ""
        <JsonIgnore>
        Public ReadOnly Property Enabled As Boolean
            Get
                Return UpscaleEnabled OrElse InterpEnabled OrElse RtxHdrEnabled OrElse SegmentedEnabled
            End Get
        End Property
        ''' <summary>超分开关：启用 Ext 任务链的视频流增强阶段。</summary>
        Public Property UpscaleEnabled As Boolean = False
        ''' <summary>补帧开关：启用 RIFE、GIMM-VFI 或 GMFSS 补帧，可与超分组合。</summary>
        Public Property InterpEnabled As Boolean = False
        ''' <summary>补帧模型：使用 models\Frame-Interpolation 下的架构相对路径。</summary>
        Public Property InterpModel As String = ""
        ''' <summary>补帧倍率（RIFE --interpolate_factor，默认 2；须为大于 1 的数字）。</summary>
        Public Property InterpFactor As Double = 2.0
        ''' <summary>RIFE 动态光流尺度；仅 CUDA/PyTorch 有效，TensorRT 由 RVE 自动禁用。</summary>
        Public Property InterpDynamicScaledOpticalFlow As Boolean = False
        ''' <summary>RIFE 转场检测阈值；数值越低越容易判定为转场。</summary>
        Public Property SceneDetectThreshold As Double = 4.0
        ''' <summary>超分分块边长；0 表示使用 RVE 默认处理，不按显存自动试探。</summary>
        Public Property UpscaleTileSize As Integer = 0
        Private _outputScale As Integer = 0
        ''' <summary>0 表示模型原生倍率；可选倍率范围为 1～8。</summary>
        Public Property OutputScale As Integer
            Get
                Return _outputScale
            End Get
            Set(value As Integer)
                _outputScale = Math.Max(0, Math.Min(8, value))
            End Set
        End Property
        ''' <summary>超分优先使用半精度；关闭时对支持精度控制的后端强制 FP32。</summary>
        Public Property UpscaleHalfPrecision As Boolean = False
        ''' <summary>超分推理后端：ncnn、cuda、tensorrt、onnx 或 flashvsr。</summary>
        Public Property Backend As String = "ncnn"
        ''' <summary>补帧后端：ncnn（8bit 兼容模式）、cuda（PyTorch 权重）或 tensorrt（RIFE 权重自动构建 Engine）。</summary>
        Public Property InterpBackend As String = "cuda"
        ''' <summary>补帧优先使用半精度；关闭时对 CUDA/TensorRT 强制 FP32。</summary>
        Public Property InterpHalfPrecision As Boolean = False
        ''' <summary>组合处理顺序：upscale-first（画质优先，默认）或 interp-first（速度/算力优先）。</summary>
        Public Property ProcessOrder As String = "upscale-first"
        ''' <summary>对视频启用 NVIDIA RTX Video HDR 映射。</summary>
        Public Property RtxHdrEnabled As Boolean = False
        ''' <summary>RTX HDR 对比度（0-200，默认 100）。</summary>
        Public Property RtxHdrContrast As Integer = 100
        ''' <summary>RTX HDR 饱和度（0-200，默认 100）。</summary>
        Public Property RtxHdrSaturation As Integer = 100
        ''' <summary>RTX HDR 中灰度（10-100，默认 44）。</summary>
        Public Property RtxHdrMiddleGray As Integer = 44
        ''' <summary>RTX HDR 最大亮度（400-2000 nit，默认 1000）。</summary>
        Public Property RtxHdrMaxLuminance As Integer = 1000
        ''' <summary>RTX VSR 输出规格：倍率或按横竖方向映射的目标边。</summary>
        Public Property RtxTarget As String = "2x"
        ''' <summary>RTX VSR 质量等级（1-4）。</summary>
        Public Property RtxQuality As Integer = 3
        ''' <summary>按完整视频路径保存的分段超分配置；支持秒级关键帧断点与精确帧。</summary>
        Public Property SegmentedEnabled As Boolean = False
        Public Property SegmentedVideos As New Collections.Generic.List(Of SegmentedVideoConfig)()
        ''' <summary>插件页面首次加载后是否在后台检查稳定版更新。</summary>
        Public Property AutoCheckUpdates As Boolean = True

        Public Shared ReadOnly Property PluginRoot As String
            Get
                Return PortableRuntime.PluginRoot
            End Get
        End Property

        Public Shared ReadOnly Property ApplicationRoot As String
            Get
                Return PortableRuntime.ApplicationRoot
            End Get
        End Property

        Public Shared ReadOnly Property ConfigPath As String
            Get
                Return Path.Combine(ApplicationRoot, "videoenhancer.plugin.json")
            End Get
        End Property

        Public Shared Function Load() As PluginConfig
            Dim cfg As PluginConfig = Nothing
            Try
                Dim sourcePath = ConfigPath
                If File.Exists(sourcePath) Then
                    cfg = JsonSerializer.Deserialize(Of PluginConfig)(File.ReadAllText(sourcePath))
                End If
            Catch
                ' 配置损坏时回退到默认
            End Try
            If cfg Is Nothing Then cfg = New PluginConfig()
            Dim configChanged = cfg.NormalizeRtxHdrParameters()
            If configChanged Then cfg.Save()
            Return cfg
        End Function

        ''' <summary>
        ''' 把 HDR 参数钳制到 RTX 后端的合法范围。
        ''' 返回是否发生修正，供 Load() 决定是否回写配置文件。
        ''' </summary>
        Public Function NormalizeRtxHdrParameters() As Boolean
            Dim changed As Boolean = False
            Dim contrast = ClampRtxHdrContrast(RtxHdrContrast)
            If contrast <> RtxHdrContrast Then RtxHdrContrast = contrast : changed = True
            Dim saturation = ClampRtxHdrSaturation(RtxHdrSaturation)
            If saturation <> RtxHdrSaturation Then RtxHdrSaturation = saturation : changed = True
            Dim middleGray = ClampRtxHdrMiddleGray(RtxHdrMiddleGray)
            If middleGray <> RtxHdrMiddleGray Then RtxHdrMiddleGray = middleGray : changed = True
            Dim maxLuminance = ClampRtxHdrMaxLuminance(RtxHdrMaxLuminance)
            If maxLuminance <> RtxHdrMaxLuminance Then RtxHdrMaxLuminance = maxLuminance : changed = True
            Return changed
        End Function

        Public Shared Function ClampRtxHdrContrast(value As Integer) As Integer
            Return Math.Max(0, Math.Min(200, value))
        End Function

        Public Shared Function ClampRtxHdrSaturation(value As Integer) As Integer
            Return Math.Max(0, Math.Min(200, value))
        End Function

        Public Shared Function ClampRtxHdrMiddleGray(value As Integer) As Integer
            Return Math.Max(10, Math.Min(100, value))
        End Function

        Public Shared Function ClampRtxHdrMaxLuminance(value As Integer) As Integer
            Return Math.Max(400, Math.Min(2000, value))
        End Function

        Public Shared Function FromStateJson(json As String) As PluginConfig
            Try
                Dim settings = VideoEnhancer.EnhancementSettings.FromJson(json)
                Dim options As New JsonSerializerOptions With {.PropertyNameCaseInsensitive = True}
                Dim original = If(JsonSerializer.Deserialize(Of PluginConfig)(If(String.IsNullOrWhiteSpace(json), "{}", json), options), New PluginConfig())
                ' 使用后端补全后的默认值，避免 null 字段进入界面；更新偏好属于界面设置，需要保留。
                Dim normalized = JsonSerializer.Deserialize(Of PluginConfig)(settings.ToJson(), options)
                normalized.AutoCheckUpdates = original.AutoCheckUpdates
                Return normalized
            Catch ex As Exception
                ' 保留宿主中的原始预设，页面以默认值显示；任务准备仍校验原始 JSON 并拒绝无效任务。
                VideoEnhancer.EnhancementTaskRegistry.CurrentParameterError = "预设中的 AI 参数无法读取：" & ex.Message
                Return New PluginConfig()
            End Try
        End Function

        Public Sub Save()
            TrySave()
        End Sub

        ''' <summary>配置写入成功后只通知一次；失败时供界面恢复开关和预设状态。</summary>
        Public Function TrySave() As Boolean
            Dim temporary = ConfigPath & ".new"
            Try
                Directory.CreateDirectory(ApplicationRoot)
                File.WriteAllText(temporary,
                    JsonSerializer.Serialize(Me, New JsonSerializerOptions With {.WriteIndented = True}),
                    New UTF8Encoding(False))
                File.Move(temporary, ConfigPath, True)
                RaiseEvent Saved(Me, EventArgs.Empty)
                Return True
            Catch
                Return False
            Finally
                Try
                    If File.Exists(temporary) Then File.Delete(temporary)
                Catch
                End Try
            End Try
        End Function

    End Class


    Public Class SegmentedVideoConfig
        Public Property Path As String = ""
        Public Property FrameCount As Long
        Public Property DurationSeconds As Double
        Public Property SourceWidth As Integer
        Public Property SourceHeight As Integer
        Public Property BoundaryMode As String = ""
        Public Property AllowMixedModelBackends As Boolean = False
        Public Property Enabled As Boolean
        Public Property Segments As New Collections.Generic.List(Of SegmentedUpscaleRange)()
    End Class

    Public Class SegmentedUpscaleRange
        Public Property Start As Long
        Public Property [End] As Long
        Public Property StartSeconds As Double
        Public Property EndSeconds As Double
        Public Property Backend As String = ""
        Public Property Model As String = ""
        Public Property DisplayName As String = ""
        Public Property Scale As Integer
        Public Property TargetWidth As Integer
        Public Property TargetHeight As Integer
    End Class

End Namespace
