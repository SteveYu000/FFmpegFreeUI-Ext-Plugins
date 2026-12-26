Imports System.Collections.Concurrent
Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json
Imports System.Text.RegularExpressions
Imports System.Threading
Imports System.Threading.Tasks
Imports SuspendedProcess = FFmpegFreeUI.Ext.AbAv1.ProcessTreeController.SuspendedProcess

Public NotInheritable Class AbAv1Runner

    Private Shared ReadOnly CapabilityProbeGate As New SemaphoreSlim(1, 1)
    Private Shared ReadOnly AnsiEscapeRegex As New Regex(
        "\x1B\[[0-?]*[ -/]*[@-~]",
        RegexOptions.Compiled Or RegexOptions.CultureInvariant)
    Private Shared ReadOnly HumanResultRegex As New Regex(
        "\bcrf\s+(?<crf>-?\d+(?:\.\d+)?)\s+(?<metric>VMAF|XPSNR)\s+(?<score>[+-]?(?:\d+(?:\.\d+)?|inf(?:inity)?))\s+predicted\s+(?:video\s+stream|image)\s+size\s+(?<size>\d+(?:\.\d+)?)\s+(?<unit>[KMGTPE]?i?B)\b",
        RegexOptions.Compiled Or RegexOptions.CultureInvariant Or RegexOptions.IgnoreCase)
    Private Shared ReadOnly HumanAttemptRegex As New Regex(
        "\bcrf\s+(?<crf>-?\d+(?:\.\d+)?)\s+(?<metric>VMAF|XPSNR)\s+(?<score>[+-]?(?:\d+(?:\.\d+)?|inf(?:inity)?))\b",
        RegexOptions.Compiled Or RegexOptions.CultureInvariant Or RegexOptions.IgnoreCase)

    Private Shared _capabilityExecutable As String = String.Empty
    Private Shared _capabilityTimestamp As DateTime
    Private Shared _capabilities As (JsonOutput As Boolean, ScoreTolerance As Boolean)

    Private ReadOnly _processLock As New Object()
    Private _currentProcess As Process
    Private _currentCommandLine As String = String.Empty
    Private _suspendedProcesses As IReadOnlyList(Of SuspendedProcess) = Array.Empty(Of SuspendedProcess)()

    Public ReadOnly Property HasActiveProcess As Boolean
        Get
            SyncLock _processLock
                Return _currentProcess IsNot Nothing AndAlso Not HasExitedSafely(_currentProcess)
            End SyncLock
        End Get
    End Property

    Public ReadOnly Property IsPaused As Boolean
        Get
            SyncLock _processLock
                Return _suspendedProcesses.Count > 0
            End SyncLock
        End Get
    End Property

    ''' <summary>最近一次搜索实际使用的完整命令行。</summary>
    Public ReadOnly Property CurrentCommandLine As String
        Get
            SyncLock _processLock
                Return _currentCommandLine
            End SyncLock
        End Get
    End Property

    Public Function TryPause(ByRef errorMessage As String) As Boolean
        SyncLock _processLock
            If _currentProcess Is Nothing OrElse HasExitedSafely(_currentProcess) Then
                errorMessage = "ab-av1 进程尚未启动或已经结束。"
                Return False
            End If
            If _suspendedProcesses.Count > 0 Then
                errorMessage = String.Empty
                Return True
            End If

            Dim suspended As IReadOnlyList(Of SuspendedProcess) = Nothing
            If Not ProcessTreeController.TrySuspend(_currentProcess.Id, suspended, errorMessage) Then Return False
            _suspendedProcesses = suspended
            Return True
        End SyncLock
    End Function

    Public Function TryResume(ByRef errorMessage As String) As Boolean
        SyncLock _processLock
            If _suspendedProcesses.Count = 0 Then
                errorMessage = "任务当前没有暂停。"
                Return False
            End If

            Dim resumed = ProcessTreeController.TryResume(_suspendedProcesses, errorMessage)
            If resumed Then _suspendedProcesses = Array.Empty(Of SuspendedProcess)()
            Return resumed
        End SyncLock
    End Function

    Public Shared Async Function BuildCommandLineAsync(profile As PresetProfile,
                                                        inputPath As String,
                                                        settings As SearchSettings,
                                                        cancellationToken As CancellationToken) As Task(Of String)
        Dim executable = GetExecutablePath()
        Dim useJsonOutput = Await DetermineJsonOutputAsync(executable, cancellationToken, settings.ScoreTolerance.HasValue).ConfigureAwait(False)
        Dim arguments = profile.BuildSearchArguments(inputPath, settings, useJsonOutput)
        Return FormatCommandLine(executable, arguments)
    End Function

    Public Shared Async Function BuildCommandLineTemplateAsync(profile As PresetProfile,
                                                                settings As SearchSettings,
                                                                cancellationToken As CancellationToken) As Task(Of String)
        Dim executable = GetExecutablePath()
        Dim useJsonOutput = Await DetermineJsonOutputAsync(executable, cancellationToken, settings.ScoreTolerance.HasValue).ConfigureAwait(False)
        Dim arguments = profile.BuildSearchArgumentTemplate(settings, useJsonOutput)
        Return FormatCommandLine(executable, arguments)
    End Function

    Public Async Function SearchAsync(profile As PresetProfile,
                                      inputPath As String,
                                      settings As SearchSettings,
                                      progress As IProgress(Of SearchProgress),
                                      cancellationToken As CancellationToken) As Task(Of SearchResult)
        Dim executable = GetExecutablePath()
        Await profile.ValidateInputAsync(inputPath, cancellationToken).ConfigureAwait(False)

        progress?.Report(New SearchProgress("正在检查 ab-av1 功能支持……"))
        Dim useJsonOutput = Await DetermineJsonOutputAsync(executable, cancellationToken, settings.ScoreTolerance.HasValue).ConfigureAwait(False)
        progress?.Report(New SearchProgress(
            If(useJsonOutput, "ab-av1 将使用 JSON 输出。", "ab-av1 将使用兼容文本输出。")))
        Dim arguments = profile.BuildSearchArguments(inputPath, settings, useJsonOutput)
        SetCurrentCommandLine(FormatCommandLine(executable, arguments))

        Dim stderrLines As New ConcurrentQueue(Of String)()
        Dim result = Await RunProcessAsync(Of SearchResult)(executable, arguments, Me, cancellationToken,
            Async Function(process)
                progress?.Report(New SearchProgress("ab-av1 进程已启动。"))
                Dim stdoutTask = If(useJsonOutput,
                    ReadJsonStdoutAsync(process.StandardOutput, settings.Metric, progress, cancellationToken),
                    ReadHumanStdoutAsync(process.StandardOutput, settings.Metric, progress, cancellationToken))
                Dim stderrTask = ReadStderrAsync(process.StandardError, stderrLines, progress, cancellationToken)

                Dim output = Await stdoutTask.ConfigureAwait(False)
                Await stderrTask.ConfigureAwait(False)
                Return output
            End Function,
            Sub() progress?.Report(New SearchProgress("ab-av1 进程已退出，正在读取搜索结果。"))).ConfigureAwait(False)
        If result.ExitCode <> 0 Then Throw New InvalidOperationException(BuildFailureMessage(result.ExitCode, stderrLines))
        If result.Output Is Nothing Then Throw New InvalidDataException("ab-av1 已结束，但没有输出可识别的 CRF 搜索结果。")
        Return result.Output
    End Function

    Private Shared Async Function RunProcessAsync(Of TResult)(executable As String,
                                                              arguments As IEnumerable(Of String),
                                                              owner As AbAv1Runner,
                                                              cancellationToken As CancellationToken,
                                                              readResult As Func(Of Process, Task(Of TResult)),
                                                              Optional onExit As Action = Nothing) As Task(Of (ExitCode As Integer, Output As TResult))
        cancellationToken.ThrowIfCancellationRequested()
        Using work As New AbAv1WorkDirectory(), process As New Process()
            Dim startInfo As New ProcessStartInfo With {
                .FileName = executable,
                .WorkingDirectory = work.FullName,
                .UseShellExecute = False,
                .CreateNoWindow = True,
                .RedirectStandardOutput = True,
                .RedirectStandardError = True,
                .StandardOutputEncoding = Encoding.UTF8,
                .StandardErrorEncoding = Encoding.UTF8
            }
            PluginEnvironment.ConfigureChildProcessEnvironment(startInfo)
            For Each argument In arguments
                startInfo.ArgumentList.Add(argument)
            Next
            process.StartInfo = startInfo
            cancellationToken.ThrowIfCancellationRequested()
            Dim output As Task(Of TResult)
            Using job = ProcessJob.TryCreate()
                If Not process.Start() Then Throw New InvalidOperationException("无法启动 ab-av1.exe。")
                Try
                    ProcessJob.TryAssign(job, process)
                    owner?.RegisterProcess(process)
                    output = readResult(process)
                    Dim exited = process.WaitForExitAsync(cancellationToken)
                    '解析提前失败时及时终止，避免进程阻塞在无人读取的输出管道上。
                    If Await Task.WhenAny(exited, output).ConfigureAwait(False) Is output Then
                        Await output.ConfigureAwait(False)
                    End If
                    Await exited.ConfigureAwait(False)
                Finally
                    TerminateProcess(process)
                    owner?.UnregisterProcess(process)
                End Try
            End Using
            '子进程可能继承输出管道。父进程退出后先关闭 Job，再等待管道 EOF。
            onExit?.Invoke()
            Return (process.ExitCode, Await output.ConfigureAwait(False))
        End Using
    End Function

    Private Shared Function GetExecutablePath() As String
        Dim executable = PluginEnvironment.AbAv1Path
        If Not File.Exists(executable) Then
            Throw New FileNotFoundException(
                $"请将 ab-av1.exe 放到插件目录：{PluginEnvironment.PluginDirectory}",
                executable)
        End If
        Return executable
    End Function

    Private Sub SetCurrentCommandLine(value As String)
        SyncLock _processLock
            _currentCommandLine = value
        End SyncLock
    End Sub

    Private Shared Function FormatCommandLine(executable As String,
                                               arguments As IEnumerable(Of String)) As String
        Dim commandLine As New StringBuilder(QuoteCommandLineArgument(executable))
        For Each argument In arguments
            commandLine.Append(" "c)
            commandLine.Append(QuoteCommandLineArgument(argument))
        Next
        Return commandLine.ToString()
    End Function

    Friend Shared Function FormatArgumentList(arguments As IEnumerable(Of String)) As String
        If arguments Is Nothing Then Return String.Empty
        Return String.Join(" ", arguments.Select(AddressOf QuoteCommandLineArgument))
    End Function

    Private Shared Function QuoteCommandLineArgument(value As String) As String
        Dim argument = If(value, String.Empty)
        Dim requiresQuotes = argument.Length = 0 OrElse
                             argument.Any(
                                 Function(character)
                                     Return Char.IsWhiteSpace(character) OrElse
                                            character = """"c OrElse
                                            "&|<>^()".Contains(character)
                                 End Function)
        If Not requiresQuotes Then Return argument

        '遵循 CommandLineToArgvW 的反斜杠/双引号规则，同时给模板中的 <输入文件> 加引号。
        Dim quoted As New StringBuilder()
        quoted.Append(""""c)
        Dim backslashCount = 0
        For Each character In argument
            If character = "\"c Then
                backslashCount += 1
            ElseIf character = """"c Then
                quoted.Append("\"c, backslashCount * 2 + 1)
                quoted.Append(character)
                backslashCount = 0
            Else
                quoted.Append("\"c, backslashCount)
                quoted.Append(character)
                backslashCount = 0
            End If
        Next
        quoted.Append("\"c, backslashCount * 2)
        quoted.Append(""""c)
        Return quoted.ToString()
    End Function

    Private Sub RegisterProcess(process As Process)
        SyncLock _processLock
            _currentProcess = process
            _suspendedProcesses = Array.Empty(Of SuspendedProcess)()
        End SyncLock
    End Sub

    Private Sub UnregisterProcess(process As Process)
        SyncLock _processLock
            If Object.ReferenceEquals(_currentProcess, process) Then
                _currentProcess = Nothing
                _suspendedProcesses = Array.Empty(Of SuspendedProcess)()
            End If
        End SyncLock
    End Sub

    Private Shared Sub TerminateProcess(process As Process)
        Try
            If Not process.HasExited Then process.Kill(entireProcessTree:=True)
        Catch
            '子进程可能已经退出；即使终止进程树部分失败，也要等待主进程退出。
        End Try
        Try
            process.WaitForExit(2000)
        Catch
            '关闭 Job 时还会终止剩余进程。
        End Try
    End Sub

    Private Shared Function HasExitedSafely(process As Process) As Boolean
        Try
            Return process.HasExited
        Catch
            Return True
        End Try
    End Function

    Private Shared Async Function DetermineJsonOutputAsync(executable As String,
                                                           cancellationToken As CancellationToken,
                                                           Optional requireScoreTolerance As Boolean = False) As Task(Of Boolean)
        Dim timestamp = File.GetLastWriteTimeUtc(executable)
        Await CapabilityProbeGate.WaitAsync(cancellationToken).ConfigureAwait(False)
        Try
            If Not String.Equals(_capabilityExecutable, executable, StringComparison.OrdinalIgnoreCase) OrElse
               _capabilityTimestamp <> timestamp Then
                _capabilities = Await ProbeSearchCapabilitiesAsync(executable, cancellationToken).ConfigureAwait(False)
                _capabilityExecutable = executable
                _capabilityTimestamp = timestamp
            End If

            If requireScoreTolerance AndAlso Not _capabilities.ScoreTolerance Then
                Throw New NotSupportedException("当前 ab-av1 不支持分数容差。请使用 ab-av1 0.12.0 或更新版本，或将分数容差留空。")
            End If
            Return _capabilities.JsonOutput
        Finally
            CapabilityProbeGate.Release()
        End Try
    End Function

    Private Shared Async Function ProbeSearchCapabilitiesAsync(executable As String,
                                                                cancellationToken As CancellationToken) As Task(Of (JsonOutput As Boolean, ScoreTolerance As Boolean))
        Dim result = Await RunProcessAsync(Of String)(executable, {"crf-search", "--help"}, Nothing, cancellationToken,
            Async Function(process)
                Dim stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken)
                Dim stderrTask = process.StandardError.ReadToEndAsync(cancellationToken)
                Dim stdout = Await stdoutTask.ConfigureAwait(False)
                Dim stderr = Await stderrTask.ConfigureAwait(False)
                Return stdout & Environment.NewLine & stderr
            End Function).ConfigureAwait(False)
        If result.ExitCode <> 0 Then Return (False, False)
        Return (result.Output.Contains("--stdout-format", StringComparison.Ordinal),
                result.Output.Contains("--score-tolerance", StringComparison.Ordinal))
    End Function

    Private Shared Async Function ReadJsonStdoutAsync(reader As StreamReader,
                                                       metric As QualityScoreMetric,
                                                       progress As IProgress(Of SearchProgress),
                                                       cancellationToken As CancellationToken) As Task(Of SearchResult)
        Dim finalResult As SearchResult = Nothing

        While True
            Dim line = Await reader.ReadLineAsync(cancellationToken).ConfigureAwait(False)
            If line Is Nothing Then Exit While
            If String.IsNullOrWhiteSpace(line) Then Continue While

            Try
                Using document = JsonDocument.Parse(line)
                    Dim root = document.RootElement
                    Dim type = GetString(root, "type")

                    Select Case type
                        Case "sample-encode-done"
                            Dim crf = GetDouble(root, "crf")
                            Dim score = GetOptionalDouble(root, SearchSettings.GetMetricId(metric))
                            Dim message = $"测试 CRF {FormatNumber(crf)}"
                            If score.HasValue Then
                                message &= $" · {SearchSettings.GetMetricDisplayName(metric)} {FormatScore(score.Value)}"
                            End If
                            progress?.Report(New SearchProgress(message, crf, score, metric))

                        Case "crf-search-done"
                            Dim score = GetOptionalDouble(root, SearchSettings.GetMetricId(metric))
                            If Not score.HasValue Then
                                Throw New InvalidDataException(
                                    $"ab-av1 JSON 结果缺少 {SearchSettings.GetMetricDisplayName(metric)} 分数字段。")
                            End If
                            finalResult = New SearchResult With {
                                .Crf = GetDouble(root, "crf"),
                                .Metric = metric,
                                .Score = score.Value,
                                .PredictedEncodeSize = GetOptionalInt64(root, "predicted_encode_size").GetValueOrDefault(),
                                .PredictedEncodeSeconds = GetOptionalDouble(root, "predicted_encode_seconds").GetValueOrDefault()
                            }

                        Case "crf-search-error"
                            Dim message = GetString(root, "message")
                            If String.IsNullOrWhiteSpace(message) Then message = "ab-av1 未找到满足条件的 CRF。"
                            Throw New InvalidOperationException(message)
                    End Select
                End Using
            Catch ex As JsonException
                Throw New InvalidDataException($"无法解析 ab-av1 JSON 输出：{line}", ex)
            End Try
        End While

        Return finalResult
    End Function

    Private Shared Async Function ReadHumanStdoutAsync(reader As StreamReader,
                                                        metric As QualityScoreMetric,
                                                        progress As IProgress(Of SearchProgress),
                                                        cancellationToken As CancellationToken) As Task(Of SearchResult)
        Dim finalResult As SearchResult = Nothing

        While True
            Dim line = Await reader.ReadLineAsync(cancellationToken).ConfigureAwait(False)
            If line Is Nothing Then Exit While
            Dim clean = StripTerminalFormatting(line).Trim()
            If clean.Length = 0 Then Continue While

            Dim parsed = TryParseHumanResult(clean, metric)
            If parsed IsNot Nothing Then
                finalResult = parsed
                progress?.Report(New SearchProgress(
                    $"找到 CRF {FormatNumber(parsed.Crf)} · {SearchSettings.GetMetricDisplayName(parsed.Metric)} {FormatScore(parsed.Score)}",
                    parsed.Crf,
                    parsed.Score,
                    parsed.Metric))
            Else
                progress?.Report(New SearchProgress(clean))
            End If
        End While

        Return finalResult
    End Function

    Private Shared Async Function ReadStderrAsync(reader As StreamReader,
                                                   stderrLines As ConcurrentQueue(Of String),
                                                   progress As IProgress(Of SearchProgress),
                                                   cancellationToken As CancellationToken) As Task
        While True
            Dim line = Await reader.ReadLineAsync(cancellationToken).ConfigureAwait(False)
            If line Is Nothing Then Exit While
            If String.IsNullOrWhiteSpace(line) Then Continue While

            stderrLines.Enqueue(line.Trim())
            While stderrLines.Count > 40
                Dim discarded As String = Nothing
                stderrLines.TryDequeue(discarded)
            End While

            Dim clean = StripTerminalFormatting(line.Replace(ControlChars.Cr, " ")).Trim()
            If clean.Length > 0 Then
                Dim attempt = TryParseHumanAttempt(clean)
                progress?.Report(If(attempt, New SearchProgress(clean)))
            End If
        End While
    End Function

    Private Shared Function TryParseHumanResult(line As String,
                                                expectedMetric As QualityScoreMetric) As SearchResult
        Dim match = HumanResultRegex.Match(line)
        If Not match.Success Then Return Nothing

        Dim crf As Double
        Dim score As Double
        Dim size As Double
        Dim metric As QualityScoreMetric
        If Not SearchSettings.TryParseMetric(match.Groups("metric").Value, metric) OrElse
           metric <> expectedMetric Then Return Nothing
        If Not TryParseInvariant(match.Groups("crf").Value, crf) OrElse
           Not TryParseInvariant(match.Groups("score").Value, score) OrElse
           Not TryParseInvariant(match.Groups("size").Value, size) Then
            Return Nothing
        End If

        Return New SearchResult With {
            .Crf = crf,
            .Metric = metric,
            .Score = score,
            .PredictedEncodeSize = ConvertHumanBytes(size, match.Groups("unit").Value)
        }
    End Function

    Private Shared Function TryParseHumanAttempt(line As String) As SearchProgress
        Dim match = HumanAttemptRegex.Match(line)
        If Not match.Success Then Return Nothing

        Dim crf As Double
        Dim score As Double
        Dim metric As QualityScoreMetric
        If Not SearchSettings.TryParseMetric(match.Groups("metric").Value, metric) Then Return Nothing
        If Not TryParseInvariant(match.Groups("crf").Value, crf) OrElse
           Not TryParseInvariant(match.Groups("score").Value, score) Then
            Return Nothing
        End If

        Return New SearchProgress(
            $"测试 CRF {FormatNumber(crf)} · {SearchSettings.GetMetricDisplayName(metric)} {FormatScore(score)}",
            crf,
            score,
            metric)
    End Function

    Private Shared Function ConvertHumanBytes(value As Double, unit As String) As Long
        Dim factor As Double
        Select Case unit.ToUpperInvariant()
            Case "B"
                factor = 1
            Case "KB"
                factor = 1000
            Case "MB"
                factor = 1000 ^ 2
            Case "GB"
                factor = 1000 ^ 3
            Case "TB"
                factor = 1000 ^ 4
            Case "KIB"
                factor = 1024
            Case "MIB"
                factor = 1024 ^ 2
            Case "GIB"
                factor = 1024 ^ 3
            Case "TIB"
                factor = 1024 ^ 4
            Case Else
                Return 0
        End Select

        Dim bytes = value * factor
        If Double.IsNaN(bytes) OrElse bytes <= 0 OrElse bytes > Long.MaxValue Then Return 0
        Return CLng(Math.Round(bytes, MidpointRounding.AwayFromZero))
    End Function

    Private Shared Function TryParseInvariant(value As String, ByRef result As Double) As Boolean
        Select Case If(value, String.Empty).Trim().ToLowerInvariant()
            Case "inf", "+inf", "infinity", "+infinity"
                result = Double.PositiveInfinity
                Return True
            Case "-inf", "-infinity"
                result = Double.NegativeInfinity
                Return True
        End Select
        Return Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, result)
    End Function

    Private Shared Function StripTerminalFormatting(value As String) As String
        Return AnsiEscapeRegex.Replace(value, String.Empty)
    End Function

    Private Shared Function BuildFailureMessage(exitCode As Integer, stderrLines As ConcurrentQueue(Of String)) As String
        Dim detail = String.Join(Environment.NewLine, stderrLines.TakeLast(12))
        If String.IsNullOrWhiteSpace(detail) Then detail = "没有错误输出。"
        Return $"ab-av1 退出，代码 {exitCode}：{Environment.NewLine}{detail}"
    End Function

    Private Shared Function GetString(root As JsonElement, name As String) As String
        Dim value As JsonElement
        If root.TryGetProperty(name, value) AndAlso value.ValueKind = JsonValueKind.String Then
            Return value.GetString()
        End If
        Return String.Empty
    End Function

    Private Shared Function GetDouble(root As JsonElement, name As String) As Double
        Return GetOptionalDouble(root, name).
            GetValueOrDefault(Double.NaN)
    End Function

    Private Shared Function GetOptionalDouble(root As JsonElement, name As String) As Double?
        Dim value As JsonElement
        If Not root.TryGetProperty(name, value) Then Return Nothing
        If value.ValueKind = JsonValueKind.Number Then
            Dim result As Double
            If value.TryGetDouble(result) Then Return result
        End If
        If value.ValueKind = JsonValueKind.String Then
            Dim result As Double
            If TryParseInvariant(value.GetString(), result) Then Return result
        End If
        Return Nothing
    End Function

    Private Shared Function GetOptionalInt64(root As JsonElement, name As String) As Long?
        Dim value As JsonElement
        If root.TryGetProperty(name, value) AndAlso value.ValueKind = JsonValueKind.Number Then
            Dim result As Long
            If value.TryGetInt64(result) Then Return result
        End If
        Return Nothing
    End Function

    Private Shared Function FormatNumber(value As Double) As String
        Return value.ToString("0.###", CultureInfo.InvariantCulture)
    End Function

    Private Shared Function FormatScore(value As Double) As String
        If Double.IsPositiveInfinity(value) Then Return "inf"
        If Double.IsNegativeInfinity(value) Then Return "-inf"
        Return FormatNumber(value)
    End Function

End Class
