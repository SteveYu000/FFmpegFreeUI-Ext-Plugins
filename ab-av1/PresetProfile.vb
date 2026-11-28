Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text.Encodings.Web
Imports System.Text.Json
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Threading.Tasks

''' <summary>
''' 读取 FFmpegFreeUI v6 JSON 预设，验证其视频处理链能否由 ab-av1 等价表示，
''' 并生成对应的 crf-search 参数。
''' </summary>
Public NotInheritable Class PresetProfile

    Private Shared ReadOnly JsonWriteOptions As New JsonSerializerOptions With {
        .WriteIndented = True,
        .Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    }

    Private ReadOnly _root As JsonObject
    Private ReadOnly _svtArguments As New List(Of String)()
    Private ReadOnly _extraEncoderArguments As New List(Of String)()
    Private ReadOnly _inputEncoderArguments As New List(Of String)()
    Private ReadOnly _pendingSvtParameterGroups As New List(Of String)()
    Private ReadOnly _searchOwnedArguments As New List(Of String)()
    Private _effectiveEncoder As String
    Private _effectivePreset As String
    Private _effectivePresetUsesFfmpegQualityArgument As Boolean
    Private _effectivePixelFormat As String
    Private _effectiveVideoFilter As String
    Private _keyint As String
    Private _sceneChangeDetection As String

    Private Sub New(sourcePath As String, root As JsonObject, validateProcessingChain As Boolean)
        Me.SourcePath = sourcePath
        _root = root

        _effectiveEncoder = GetString("视频参数_编码器_具体编码")
        _effectivePreset = GetString("视频参数_编码器_编码预设")
        _effectivePresetUsesFfmpegQualityArgument = UsesFfmpegQualityPreset(_effectiveEncoder)
        _effectivePixelFormat = GetString("视频参数_色彩管理_像素格式")
        _effectiveVideoFilter = GetString("自定义参数_视频滤镜")
        OutputContainer = GetString("输出容器")

        If validateProcessingChain Then ValidateProcessingChainCompatibility()
        MapStructuredEncoderArguments()
        ParseAdditionalArguments(GetString("视频参数_质量控制_进阶参数集"))
        ParseAdditionalArguments(GetString("自定义参数_视频参数"))
        ResolveSvtParameterGroups()
    End Sub

    Public ReadOnly Property SourcePath As String

    Public ReadOnly Property Encoder As String
        Get
            Return _effectiveEncoder
        End Get
    End Property

    Public ReadOnly Property PixelFormat As String
        Get
            Return _effectivePixelFormat
        End Get
    End Property

    Public ReadOnly Property OutputContainer As String

    Public ReadOnly Property EncoderPreset As String
        Get
            Return _effectivePreset
        End Get
    End Property

    Public ReadOnly Property SvtArgumentCount As Integer
        Get
            Return _svtArguments.Count
        End Get
    End Property

    ''' <summary>
    ''' 只保留在 3FUI 正式编码预设中、不能重复传给 ab-av1 搜索过程的参数数量。
    ''' 这些参数从不会被从用户预设中删除或改写。
    ''' </summary>
    Public ReadOnly Property SearchOwnedArgumentCount As Integer
        Get
            Return _searchOwnedArguments.Count
        End Get
    End Property

    ''' <summary>静态预设校验只暂缓显式 0:v:0；真正执行时必须逐个确认输入恰好只有一条视频流。</summary>
    Friend Async Function ValidateInputAsync(inputPath As String,
                                            cancellationToken As CancellationToken) As Task
        cancellationToken.ThrowIfCancellationRequested()
        ValidateProcessingChainCompatibility()
        If Not HasItems("流控制_将视频参数应用于指定流") Then Return

        Dim count = Await VideoStreamProbe.CountAsync(inputPath, cancellationToken).ConfigureAwait(False)
        If count <> 1 Then
            Throw New PresetCompatibilityException(
                $"已指定视频流 0:v:0，但输入文件包含 {count} 条视频流；当前仅允许恰好一条视频流的输入，无法确认其他情况下的 ab-av1 采样与正式编码一致。")
        End If
    End Function

    Public Shared Function Load(sourceFilePath As String) As PresetProfile
        If String.IsNullOrWhiteSpace(sourceFilePath) Then Throw New ArgumentException("请选择 FFmpegFreeUI v6 预设。", NameOf(sourceFilePath))
        If Not File.Exists(sourceFilePath) Then Throw New FileNotFoundException("找不到 FFmpegFreeUI 预设文件。", sourceFilePath)

        Dim parsed = JsonNode.Parse(File.ReadAllText(sourceFilePath))
        Dim root = TryCast(parsed, JsonObject)
        If root Is Nothing Then Throw New InvalidDataException("预设文件的根节点不是 JSON 对象。")

        Return New PresetProfile(Path.GetFullPath(sourceFilePath), root, validateProcessingChain:=True)
    End Function

    Public Shared Function LoadJson(presetJson As String) As PresetProfile
        If String.IsNullOrWhiteSpace(presetJson) Then
            Throw New ArgumentException("FFmpegFreeUI 没有提供可供 ab-av1 分析的预设。", NameOf(presetJson))
        End If

        Dim parsed = JsonNode.Parse(presetJson)
        Dim root = TryCast(parsed, JsonObject)
        If root Is Nothing Then Throw New InvalidDataException("FFmpegFreeUI 预设的根节点不是 JSON 对象。")
        Return New PresetProfile(String.Empty, root, validateProcessingChain:=True)
    End Function

    ''' <summary>
    ''' 为原生命令行模板读取当前面板快照。预览只做 JSON 和参数映射，不替用户补全、
    ''' 替换或校验编码器；任务执行仍调用 LoadJson 检查无法等价采样的画面处理链。
    ''' </summary>
    Public Shared Function LoadJsonForPreview(presetJson As String) As PresetProfile
        If String.IsNullOrWhiteSpace(presetJson) Then
            Throw New ArgumentException("FFmpegFreeUI 没有提供可供 ab-av1 预览的预设。", NameOf(presetJson))
        End If

        Dim parsed = JsonNode.Parse(presetJson)
        Dim root = TryCast(parsed, JsonObject)
        If root Is Nothing Then Throw New InvalidDataException("FFmpegFreeUI 预设的根节点不是 JSON 对象。")

        Return New PresetProfile(String.Empty, root, validateProcessingChain:=False)
    End Function

    Public Function GetSummary() As String
        Dim presetText = If(String.IsNullOrWhiteSpace(EncoderPreset), "默认", EncoderPreset)
        Dim pixelText = If(String.IsNullOrWhiteSpace(PixelFormat), "编码器默认", PixelFormat)
        Dim encoderText = If(String.IsNullOrWhiteSpace(Encoder), "未指定编码器", Encoder)
        Return $"{encoderText} · preset {presetText} · {pixelText} · {_svtArguments.Count} 个 SVT 参数 · {_extraEncoderArguments.Count} 个输出参数 · {_inputEncoderArguments.Count} 个输入参数"
    End Function

    Public Function BuildSearchArguments(inputPath As String,
                                         settings As SearchSettings,
                                         Optional jsonOutput As Boolean = False) As List(Of String)
        If Not File.Exists(inputPath) Then Throw New FileNotFoundException("找不到输入文件。", inputPath)
        settings.Validate()

        Return BuildSearchArgumentsCore(Path.GetFullPath(inputPath), settings, jsonOutput)
    End Function

    ''' <summary>生成使用输入文件占位符的命令行参数模板。</summary>
    Public Function BuildSearchArgumentTemplate(settings As SearchSettings,
                                                 Optional jsonOutput As Boolean = False) As List(Of String)
        settings.Validate()
        Return BuildSearchArgumentsCore("<输入文件>", settings, jsonOutput)
    End Function

    Private Function BuildSearchArgumentsCore(inputArgument As String,
                                               settings As SearchSettings,
                                               jsonOutput As Boolean) As List(Of String)
        Dim arguments = BuildEncodeArgumentsCore("crf-search", inputArgument)
        AppendSearchSettingsArguments(arguments, settings, jsonOutput)
        Return arguments
    End Function

    Private Function BuildEncodeArgumentsCore(commandName As String, inputArgument As String) As List(Of String)
        Dim arguments As New List(Of String) From {
            commandName,
            "--input", inputArgument
        }

        ' 未选择编码器时不替用户补 libsvtav1。省略该项后如何处理由 ab-av1 自己决定。
        If Not String.IsNullOrWhiteSpace(Encoder) Then
            arguments.Add("--encoder")
            arguments.Add(Encoder)
        End If

        If Not String.IsNullOrWhiteSpace(EncoderPreset) Then
            If _effectivePresetUsesFfmpegQualityArgument Then
                arguments.Add("--enc")
                arguments.Add("quality=" & EncoderPreset)
            Else
                arguments.Add("--preset")
                arguments.Add(EncoderPreset)
            End If
        End If

        If Not String.IsNullOrWhiteSpace(PixelFormat) Then
            arguments.Add("--pix-format")
            arguments.Add(PixelFormat)
        End If

        If Not String.IsNullOrWhiteSpace(_effectiveVideoFilter) Then
            arguments.Add("--vfilter")
            arguments.Add(_effectiveVideoFilter)
        End If

        If Not String.IsNullOrWhiteSpace(_keyint) Then
            arguments.Add("--keyint")
            arguments.Add(_keyint)
        End If

        If Not String.IsNullOrWhiteSpace(_sceneChangeDetection) Then
            arguments.Add("--scd")
            arguments.Add(_sceneChangeDetection)
        End If

        For Each value In _svtArguments
            arguments.Add("--svt")
            arguments.Add(value)
        Next

        For Each value In _extraEncoderArguments
            arguments.Add("--enc")
            arguments.Add(value)
        Next

        For Each value In _inputEncoderArguments
            arguments.Add("--enc-input")
            arguments.Add(value)
        Next

        Return arguments
    End Function

    Public Function BuildSampleEncodeArguments(inputPath As String,
                                               settings As SampleEncodeSettings,
                                               Optional jsonOutput As Boolean = False) As List(Of String)
        If Not File.Exists(inputPath) Then Throw New FileNotFoundException("找不到输入文件。", inputPath)
        Return BuildSampleEncodeArgumentsCore(Path.GetFullPath(inputPath), settings, jsonOutput)
    End Function

    Public Function BuildSampleEncodeArgumentTemplate(settings As SampleEncodeSettings,
                                                       Optional jsonOutput As Boolean = False) As List(Of String)
        Return BuildSampleEncodeArgumentsCore("<输入文件>", settings, jsonOutput)
    End Function

    Private Function BuildSampleEncodeArgumentsCore(inputArgument As String,
                                                     settings As SampleEncodeSettings,
                                                     jsonOutput As Boolean) As List(Of String)
        settings.Validate()
        Dim arguments = BuildEncodeArgumentsCore("sample-encode", inputArgument)
        arguments.AddRange({"--crf", SearchSettings.FormatNumber(settings.Crf)})
        If settings.Samples.HasValue Then
            arguments.AddRange({"--samples", settings.Samples.Value.ToString(CultureInfo.InvariantCulture)})
        End If
        arguments.AddRange({"--sample-duration", settings.SampleDuration.Trim()})
        If settings.Metric = QualityScoreMetric.Xpsnr Then
            arguments.Add("--xpsnr")
        Else
            Dim modelArgument = BuildVmafModelArgument(settings.VmafModel)
            If modelArgument <> String.Empty Then arguments.AddRange({"--vmaf", modelArgument})
        End If
        If jsonOutput Then arguments.AddRange({"--stdout-format", "json"})
        Return arguments
    End Function

    ''' <summary>只从实际参数向量生成样本参数总览，不读取音频、字幕、封装等未参与采样的预设字段。</summary>
    Public Function BuildSampleParameterPreview(settings As SampleEncodeSettings) As String
        Dim arguments = BuildSampleEncodeArgumentTemplate(settings)
        Dim captions As New Dictionary(Of String, String) From {
            {"--input", "输入文件"}, {"--encoder", "视频编码器"}, {"--preset", "编码预设"},
            {"--pix-format", "像素格式"}, {"--vfilter", "视频滤镜"}, {"--keyint", "关键帧间隔"},
            {"--scd", "场景切换检测"}, {"--svt", "SVT 参数"}, {"--enc", "视频编码参数"},
            {"--enc-input", "解码输入参数"}, {"--crf", "CRF"}, {"--samples", "采样数量"},
            {"--sample-duration", "单段时长"}, {"--vmaf", "VMAF 模型"}, {"--xpsnr", "评分指标"}
        }
        Dim lines As New List(Of String)()
        Dim index = 1
        While index < arguments.Count
            Dim optionName = arguments(index)
            Dim value = If(optionName = "--xpsnr", "XPSNR", arguments(index + 1))
            Dim caption As String = Nothing
            If Not captions.TryGetValue(optionName, caption) Then caption = optionName
            lines.Add($"{caption}：{value}")
            index += If(optionName = "--xpsnr", 1, 2)
        End While
        Return String.Join(Environment.NewLine, lines)
    End Function

    Private Shared Sub AppendSearchSettingsArguments(arguments As List(Of String),
                                                     settings As SearchSettings,
                                                     jsonOutput As Boolean)

        arguments.Add(If(
            settings.Metric = QualityScoreMetric.Xpsnr,
            "--min-xpsnr",
            "--min-vmaf"))
        arguments.Add(SearchSettings.FormatNumber(settings.TargetScore))
        arguments.Add("--min-crf")
        arguments.Add(SearchSettings.FormatNumber(settings.MinCrf))
        arguments.Add("--max-crf")
        arguments.Add(SearchSettings.FormatNumber(settings.MaxCrf))

        If settings.Samples.HasValue Then
            arguments.Add("--samples")
            arguments.Add(settings.Samples.Value.ToString(CultureInfo.InvariantCulture))
        End If

        arguments.Add("--sample-duration")
        arguments.Add(settings.SampleDuration.Trim())

        If settings.ScoreTolerance.HasValue Then
            arguments.AddRange({"--score-tolerance", SearchSettings.FormatScoreTolerance(settings.ScoreTolerance.Value)})
        ElseIf settings.Thorough Then
            arguments.Add("--thorough")
        End If

        If settings.Metric = QualityScoreMetric.Vmaf Then
            Dim vmafModelArgument = BuildVmafModelArgument(settings.VmafModel)
            If vmafModelArgument <> "" Then
                arguments.Add("--vmaf")
                arguments.Add(vmafModelArgument)
            End If
        End If

        If jsonOutput Then
            arguments.Add("--stdout-format")
            arguments.Add("json")
        End If
    End Sub

    ''' <summary>
    ''' 将模型名称或 JSON 路径转换为 ab-av1 的 --vmaf 参数。
    ''' ab-av1 会把该值直接拼入 libvmaf 滤镜，因此 Windows 路径必须按 FFmpeg 滤镜语法转义。
    ''' </summary>
    Public Shared Function BuildVmafModelArgument(model As String) As String
        Dim value = If(model, String.Empty).Trim()
        If value = "" Then Return String.Empty

        Dim modelOption As String
        If value.StartsWith("model=", StringComparison.OrdinalIgnoreCase) Then
            modelOption = value.Substring("model=".Length)
        ElseIf value.StartsWith("path=", StringComparison.OrdinalIgnoreCase) OrElse
               value.StartsWith("version=", StringComparison.OrdinalIgnoreCase) Then
            modelOption = value
        ElseIf value.EndsWith(".json", StringComparison.OrdinalIgnoreCase) Then
            modelOption = "path=" & Path.GetFullPath(value)
        Else
            modelOption = "version=" & value
        End If

        Return "model=" & EscapeFilterValue(modelOption)
    End Function

    Private Shared Function EscapeFilterValue(value As String) As String
        Return If(value, String.Empty).
            Replace("\", "\\").
            Replace(":", "\:").
            Replace("'", "\'")
    End Function

    Public Function CreateTemporaryPreset(crf As Double) As String
        Dim presetJson = ApplyCrf(crf)
        Dim temporaryDirectory = Path.Combine(Path.GetTempPath(), "ffmpegfreeui-ab-av1")
        Directory.CreateDirectory(temporaryDirectory)
        Dim temporaryPresetPath = Path.Combine(temporaryDirectory, $"preset-{Guid.NewGuid():N}.json")
        File.WriteAllText(temporaryPresetPath, presetJson)
        Return temporaryPresetPath
    End Function

    Public Function ApplyCrf(crf As Double) As String
        Dim clone = DirectCast(_root.DeepClone(), JsonObject)
        clone("视频参数_比特率_控制方式") = 1
        clone("视频参数_质量控制_参数名") = GetNativeQualityParameterName(Encoder)

        Dim crfText = SearchSettings.FormatNumber(crf)
        clone("视频参数_质量控制_值") = crfText

        Return clone.ToJsonString(JsonWriteOptions)
    End Function

    ''' <summary>
    ''' 与 ab-av1 的编码器质量参数映射保持一致，使搜索值能由 3FUI 原生命令复用。
    ''' 编码器名称本身始终原样保留；未知编码器沿用 ab-av1 的 -crf 默认分支。
    ''' </summary>
    Friend Shared Function GetNativeQualityParameterName(encoder As String) As String
        Dim value = If(encoder, String.Empty).Trim()
        If value.Equals("librav1e", StringComparison.OrdinalIgnoreCase) OrElse
           value.Equals("libvvenc", StringComparison.OrdinalIgnoreCase) OrElse
           value.EndsWith("_vulkan", StringComparison.OrdinalIgnoreCase) Then Return "qp"
        If value.Equals("mpeg2video", StringComparison.OrdinalIgnoreCase) OrElse
           value.EndsWith("_vaapi", StringComparison.OrdinalIgnoreCase) Then Return "q"
        If value.Equals("hevc_videotoolbox", StringComparison.OrdinalIgnoreCase) Then Return "q:v"
        If value.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase) Then Return "cq"
        If value.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase) Then Return "global_quality"
        Return "crf"
    End Function

    Private Sub ValidateProcessingChainCompatibility()
        Dim issues As New List(Of String)()

        If GetInteger("预设文件版本", 0) <> 6 Then issues.Add("仅支持 FFmpegFreeUI v6 预设")

        AddIssueWhenNotEmpty(issues, "视频参数_分辨率", "分辨率调整")
        AddIssueWhenNotEmpty(issues, "视频参数_分辨率自动计算_宽度", "自动计算分辨率")
        AddIssueWhenNotEmpty(issues, "视频参数_分辨率自动计算_高度", "自动计算分辨率")
        AddIssueWhenNotEmpty(issues, "视频参数_分辨率_裁剪滤镜参数", "裁剪滤镜")
        AddIssueWhenNotEmpty(issues, "视频参数_帧速率", "帧率转换")
        AddIssueWhenNotEmpty(issues, "视频参数_插帧_目标帧率", "插帧")
        AddIssueWhenNotEmpty(issues, "视频参数_动态模糊_连续混合帧数", "动态模糊")
        AddIssueWhenNotZero(issues, "视频参数_降噪_方式", "内置降噪滤镜")
        AddIssueWhenNotZero(issues, "视频参数_锐化_方式", "内置锐化滤镜")
        AddIssueWhenNotZero(issues, "视频参数_胶片颗粒_方式", "FFmpegFreeUI 胶片颗粒滤镜")
        AddIssueWhenNotZero(issues, "视频参数_平滑断层_方式", "平滑断层滤镜")
        AddIssueWhenNotZero(issues, "视频参数_处理扫描方式", "扫描方式处理")
        AddIssueWhenNotZero(issues, "视频参数_画面翻转_角度翻转", "画面角度翻转")
        AddIssueWhenNotZero(issues, "视频参数_画面翻转_镜像翻转", "画面镜像翻转")
        AddIssueWhenNotZero(issues, "视频参数_烧录字幕_滤镜选择", "字幕烧录")
        AddIssueWhenNotEmpty(issues, "视频参数_色彩管理_滤镜选择", "色彩管理滤镜")
        AddIssueWhenTrue(issues, "视频参数_色彩管理_启用调整亮度", "亮度调整")
        AddIssueWhenTrue(issues, "视频参数_色彩管理_启用调整对比度", "对比度调整")
        AddIssueWhenTrue(issues, "视频参数_色彩管理_启用调整饱和度", "饱和度调整")
        AddIssueWhenTrue(issues, "视频参数_色彩管理_启用调整伽马", "伽马调整")
        AddIssueWhenTrue(issues, "视频参数_视频帧服务器_使用AviSynth", "AviSynth")
        AddIssueWhenTrue(issues, "视频参数_视频帧服务器_使用VapourSynth", "VapourSynth")
        AddIssueWhenNotEmpty(issues, "自定义参数_完全自己写", "完全自定义命令行")
        AddIssueWhenNotEmpty(issues, "自定义参数_开头参数", "自定义开头参数")
        AddIssueWhenNotEmpty(issues, "自定义参数_之前参数", "自定义输入前参数")
        AddIssueWhenNotEmpty(issues, "自定义参数_之后参数", "自定义输出后参数")
        AddIssueWhenNotEmpty(issues, "自定义参数_最后参数", "自定义末尾参数")
        AddIssueWhenNotZero(issues, "剪辑区间_方法", "剪辑区间")

        If HasItems("滤镜排序系统") Then issues.Add("FFmpegFreeUI 内置滤镜排序")
        If HasItems("视频参数_超分_滤镜叠加策略组") Then issues.Add("超分滤镜")
        If HasItems("流控制_将视频参数应用于指定流") AndAlso Not SelectsFirstVideoStream() Then
            issues.Add("非默认视频流选择")
        End If

        If issues.Count > 0 Then
            Throw New PresetCompatibilityException(
                "以下视频处理暂时无法等价映射到 ab-av1，继续搜索会使 CRF 失真：" &
                Environment.NewLine & "• " & String.Join(Environment.NewLine & "• ", issues.Distinct()))
        End If
    End Sub

    Private Function SelectsFirstVideoStream() As Boolean
        Dim streams = TryCast(_root("流控制_将视频参数应用于指定流"), JsonArray)
        If streams Is Nothing OrElse streams.Count <> 1 Then Return False
        Dim selected = TryCast(streams(0), JsonValue)
        Dim text As String = Nothing
        Return selected IsNot Nothing AndAlso selected.TryGetValue(Of String)(text) AndAlso
               String.Equals(text?.Trim(), "0:v:0", StringComparison.Ordinal)
    End Function

    Private Sub MapStructuredEncoderArguments()
        AddStructuredEncoderArgument("profile:v", GetString("视频参数_编码器_配置文件"))

        Dim tune = GetString("视频参数_编码器_场景优化")
        If Not String.IsNullOrWhiteSpace(tune) Then
            AddStructuredEncoderArgument(
                If(Encoder.EndsWith("_amf", StringComparison.OrdinalIgnoreCase), "usage", "tune"),
                tune)
        End If

        AddStructuredEncoderArgument("gpu", GetString("视频参数_编码器_gpu"))
        AddStructuredEncoderArgument("threads", GetString("视频参数_编码器_threads"))

        AddStructuredInputArgument("hwaccel", GetString("解码参数_解码器"))
        AddStructuredInputArgument("threads", GetString("解码参数_CPU解码线程数"))
        AddStructuredInputArgument("hwaccel_output_format", GetString("解码参数_解码数据格式"))

        Dim deviceName = GetString("解码参数_指定硬件的参数名").Trim().TrimStart("-"c)
        Dim deviceValue = GetString("解码参数_指定硬件的参数")
        If Not String.IsNullOrWhiteSpace(deviceName) AndAlso Not String.IsNullOrWhiteSpace(deviceValue) Then
            AddStructuredInputArgument(deviceName, deviceValue)
        End If
    End Sub

    Private Sub AddStructuredEncoderArgument(name As String, value As String)
        If Not String.IsNullOrWhiteSpace(value) Then
            _extraEncoderArguments.Add(name & "=" & value)
        End If
    End Sub

    Private Sub AddStructuredInputArgument(name As String, value As String)
        If Not String.IsNullOrWhiteSpace(value) Then
            If Not TryMapDedicatedAbAv1InputArgument(name, value) Then
                _inputEncoderArguments.Add(name & "=" & value)
            End If
        End If
    End Sub

    Private Shared Function UsesFfmpegQualityPreset(value As String) As Boolean
        Return value.EndsWith("_amf", StringComparison.OrdinalIgnoreCase) OrElse
               value.EndsWith("_vulkan", StringComparison.OrdinalIgnoreCase)
    End Function

    Private Sub ParseAdditionalArguments(raw As String)
        If String.IsNullOrWhiteSpace(raw) Then Return

        Dim tokens = CommandLineTokenizer.Tokenize(raw)
        Dim index = 0
        While index < tokens.Count
            Dim optionToken = tokens(index)
            If Not LooksLikeOption(optionToken) Then
                ' 不替用户判断裸参数是否正确；交给 ab-av1 的 --enc 解析并报告。
                _extraEncoderArguments.Add(optionToken)
                index += 1
                Continue While
            End If

            Dim optionName = optionToken.TrimStart("-"c)
            Dim value As String = Nothing
            Dim inlineValueSeparator = optionName.IndexOf("="c)
            If inlineValueSeparator > 0 Then
                value = optionName.Substring(inlineValueSeparator + 1)
                optionName = optionName.Substring(0, inlineValueSeparator)
            ElseIf index + 1 < tokens.Count AndAlso Not LooksLikeOption(tokens(index + 1)) Then
                value = tokens(index + 1)
                index += 1
            End If

            If optionName.Equals("svtav1-params", StringComparison.OrdinalIgnoreCase) Then
                If String.IsNullOrWhiteSpace(value) Then
                    _extraEncoderArguments.Add(optionName)
                    index += 1
                    Continue While
                End If
                _pendingSvtParameterGroups.Add(value)
            ElseIf TryMapDedicatedAbAv1Argument(optionName, value) Then
                ' ab-av1 禁止通过 --enc 重复传入这些参数，因此转到它的一级选项。
            Else
                AddEncoderArgument(optionName, value)
            End If

            index += 1
        End While
    End Sub

    Private Sub ResolveSvtParameterGroups()
        For Each value In _pendingSvtParameterGroups
            If IsSvtEncoder(Encoder) Then
                ParseSvtParameters(value)
            Else
                ' 其他编码器不会被自动改成 SVT。保留用户原参数，由 ab-av1 诊断该冲突。
                _extraEncoderArguments.Add("svtav1-params=" & value)
            End If
        Next
        _pendingSvtParameterGroups.Clear()
    End Sub

    Private Sub ParseSvtParameters(value As String)
        For Each parameter In value.Split(":"c, StringSplitOptions.RemoveEmptyEntries Or StringSplitOptions.TrimEntries)
            Dim separator = parameter.IndexOf("="c)
            If separator <= 0 OrElse separator = parameter.Length - 1 Then
                If Not TryMapReservedSvtArgument(parameter, Nothing, parameter) Then
                    _svtArguments.Add(parameter)
                End If
                Continue For
            End If

            Dim name = parameter.Substring(0, separator).Trim()
            Dim parameterValue = parameter.Substring(separator + 1).Trim()
            If Not TryMapReservedSvtArgument(name, parameterValue, parameter) Then
                _svtArguments.Add(name & "=" & parameterValue)
            End If
        Next
    End Sub

    Private Function TryMapReservedSvtArgument(name As String,
                                               value As String,
                                               originalArgument As String) As Boolean

        Dim normalizedName = If(name, String.Empty).Trim().TrimStart("-"c)
        Dim deniedPrefixes = {"crf", "preset", "keyint", "scd", "input-depth"}
        Dim deniedPrefix = deniedPrefixes.FirstOrDefault(
            Function(candidate) normalizedName.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
        If deniedPrefix Is Nothing Then Return False

        ' ab-av1 本身以前缀匹配拒绝这五类 --svt 值。只有名称完全匹配时才能安全转换。
        If normalizedName.Equals(deniedPrefix, StringComparison.OrdinalIgnoreCase) AndAlso value IsNot Nothing Then
            Select Case deniedPrefix
                Case "preset"
                    _effectivePreset = value
                    _effectivePresetUsesFfmpegQualityArgument = False
                    Return True
                Case "keyint"
                    _keyint = value
                    Return True
                Case "scd"
                    _sceneChangeDetection = NormalizeSceneChangeDetection(value)
                    Return True
                Case "crf", "input-depth"
                    ' crf 和输入位深由 ab-av1 的搜索/像素格式流程掌控，且没有可重复传入的等价选项。
            End Select
        End If

        _searchOwnedArguments.Add(originalArgument)
        Return True
    End Function

    Private Function TryMapDedicatedAbAv1Argument(optionName As String, value As String) As Boolean
        Dim normalizedName = If(optionName, String.Empty).Trim().TrimStart("-"c)

        Select Case normalizedName.ToLowerInvariant()
            Case "preset"
                If value Is Nothing Then Return False
                _effectivePreset = value
                _effectivePresetUsesFfmpegQualityArgument = False
                Return True
            Case "pix_fmt"
                If value Is Nothing Then Return False
                _effectivePixelFormat = value
                Return True
            Case "vf", "filter:v"
                If value Is Nothing Then Return False
                _effectiveVideoFilter = value
                Return True
            Case "c:v", "c:v:0", "codec:v", "codec:v:0", "vcodec"
                If value Is Nothing Then Return False
                _effectiveEncoder = value
                Return True
            Case "crf", "i", "y", "n", "c:a", "codec:a", "acodec"
                ' 这些选项由 ab-av1 的搜索输入、动态 CRF 或无音频样本负责。
                ' 只从搜索子命令排除；3FUI 保存的原预设和最终 FFmpeg 命令不变。
                _searchOwnedArguments.Add(If(value Is Nothing, optionName, optionName & "=" & value))
                Return True
        End Select

        Return False
    End Function

    Private Function TryMapDedicatedAbAv1InputArgument(optionName As String, value As String) As Boolean
        Dim normalizedName = If(optionName, String.Empty).Trim().TrimStart("-"c)

        Select Case normalizedName.ToLowerInvariant()
            Case "preset"
                _effectivePreset = value
                _effectivePresetUsesFfmpegQualityArgument = False
                Return True
            Case "pix_fmt"
                _effectivePixelFormat = value
                Return True
            Case "vf", "filter:v"
                _effectiveVideoFilter = value
                Return True
            Case "crf", "i", "y", "n"
                _searchOwnedArguments.Add(optionName & "=" & value)
                Return True
        End Select

        Return False
    End Function

    Private Shared Function NormalizeSceneChangeDetection(value As String) As String
        Dim normalized = If(value, String.Empty).Trim()
        If normalized.Equals("1", StringComparison.Ordinal) OrElse
           normalized.Equals("true", StringComparison.OrdinalIgnoreCase) Then Return "true"
        If normalized.Equals("0", StringComparison.Ordinal) OrElse
           normalized.Equals("false", StringComparison.OrdinalIgnoreCase) Then Return "false"
        Return value
    End Function

    Private Sub AddEncoderArgument(optionName As String, value As String)
        ' --enc 会把 name=value 还原为 FFmpeg 的 -name value。除 ab-av1 明确保留的选项外，
        ' 不维护编码器白名单，也不修正用户的名称或值。
        _extraEncoderArguments.Add(If(value Is Nothing, optionName, optionName & "=" & value))
    End Sub

    Private Shared Function IsSvtEncoder(value As String) As Boolean
        Return String.Equals(value, "libsvtav1", StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(value, "svt-av1", StringComparison.OrdinalIgnoreCase)
    End Function

    Private Shared Function LooksLikeOption(value As String) As Boolean
        If String.IsNullOrEmpty(value) OrElse value(0) <> "-"c Then Return False
        If value.Length = 1 Then Return True
        Return Not Char.IsDigit(value(1)) AndAlso value(1) <> "."c
    End Function

    Private Sub AddIssueWhenNotEmpty(issues As List(Of String), field As String, description As String)
        If Not String.IsNullOrWhiteSpace(GetString(field)) Then issues.Add(description)
    End Sub

    Private Sub AddIssueWhenNotZero(issues As List(Of String), field As String, description As String)
        If GetInteger(field, 0) <> 0 Then issues.Add(description)
    End Sub

    Private Sub AddIssueWhenTrue(issues As List(Of String), field As String, description As String)
        If GetBoolean(field) Then issues.Add(description)
    End Sub

    Private Function HasItems(field As String) As Boolean
        Dim array = TryCast(_root(field), JsonArray)
        Return array IsNot Nothing AndAlso array.Count > 0
    End Function

    Private Function GetString(name As String) As String
        Return GetStringFrom(_root, name)
    End Function

    Private Shared Function GetStringFrom(root As JsonObject, name As String) As String
        Dim node = root(name)
        If node Is Nothing Then Return String.Empty

        Dim value = TryCast(node, JsonValue)
        If value Is Nothing Then Return String.Empty

        Dim result As String = Nothing
        If value.TryGetValue(result) Then Return If(result, String.Empty)
        Return node.ToJsonString().Trim(""""c)
    End Function

    Private Function GetInteger(name As String, defaultValue As Integer) As Integer
        Dim value = TryCast(_root(name), JsonValue)
        If value Is Nothing Then Return defaultValue

        Dim result As Integer
        If value.TryGetValue(result) Then Return result
        Return defaultValue
    End Function

    Private Function GetBoolean(name As String) As Boolean
        Dim value = TryCast(_root(name), JsonValue)
        If value Is Nothing Then Return False

        Dim result As Boolean
        Return value.TryGetValue(result) AndAlso result
    End Function

End Class
