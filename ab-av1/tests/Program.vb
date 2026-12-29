Imports System.Globalization
Imports System.Collections.Concurrent
Imports System.Diagnostics
Imports System.Drawing
Imports System.IO
Imports System.Text.Json
Imports System.Text.Json.Nodes
Imports System.Threading
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.AbAv1
Imports FFmpegFreeUI.Ext.PluginSdk

Module Program

    Private _assertions As Integer

    <STAThread>
    Sub Main(args As String())
        If args.Length >= 2 AndAlso args(0) = "--real-sample" Then
            RunRealSampleAsync(args(1)).GetAwaiter().GetResult()
            Return
        End If
        If args.Length >= 2 AndAlso String.Equals(args(0), "--real-runner", StringComparison.OrdinalIgnoreCase) Then
            Dim scoreTolerance As Double? = Nothing
            If args.Length >= 3 Then scoreTolerance = Double.Parse(args(2), CultureInfo.InvariantCulture)
            RunRealAbAv1RunnerAsync(args(1), scoreTolerance).GetAwaiter().GetResult()
            Return
        End If
        If args.Contains("--visual-smoke", StringComparer.OrdinalIgnoreCase) Then
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)
            RenderQualitySettingsPanel(visible:=True)
            Return
        End If
        TestPluginDiscoveryContract()
        TestPluginMetadata()
        TestQualitySettingsPanelState()
        TestNativeQualityVisibility()
        TestVmafModelAutoSelection()
        TestSampleEncodeMappingAndPage()
        TestHostPresetSnapshotAndNavigation()
        TestAutomaticVmafModelScan()
        TestPresetOverviewProviderState()
        TestHostCapabilities()
        TestPluginRegistrationAndPipelineAsync().GetAwaiter().GetResult()
        TestCommandLineTokenizer()
        TestPresetMappingAndCrfWriteBack()
        TestMultipleEncoderMappingAndExactPassThrough()
        TestAbAv1ReservedArgumentMapping()
        TestVmafModelArguments()
        TestVmafModelHelpParser()
        TestAbAv1RunnerProcessIntegrationAsync().GetAwaiter().GetResult()
        TestSampleEncodeRunnerAsync().GetAwaiter().GetResult()
        TestRunDirectoryCleanup()
        TestProcessLifecycleAsync().GetAwaiter().GetResult()
        TestSingleVideoStreamSelectionAsync().GetAwaiter().GetResult()
        If args.Contains("--render", StringComparer.OrdinalIgnoreCase) Then RenderQualitySettingsPanel()
        Console.WriteLine($"PASS: {_assertions} assertions")
    End Sub

    Private Sub TestHostCapabilities()
        For Each unsupported In {New FakeHost(New Version(2, 6, 0)), New FakeHost(supportFactory:=False)}
            Dim rejected = False
            Try
                Dim plugin As New AbAv1Plugin()
                plugin.Initialize(unsupported)
            Catch ex As NotSupportedException
                rejected = ex.Message.Contains("2.7", StringComparison.Ordinal)
            End Try
            IsTrue(rejected, "unsupported host receives an actionable API version error")
            Equal(0, unsupported.UiRegistry.Extensions.Count, "unsupported host has no partial registrations")
        Next
        Dim fallback As New FakeHost(supportInsertions:=False)
        Dim fallbackPlugin As New AbAv1Plugin()
        fallbackPlugin.Initialize(fallback)
        Dim entry = fallback.UiRegistry.Extensions.Single(Function(extension) extension.Id = "sample-encode")
        Equal(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityAfterGlobal, entry.AnchorId,
              "sample button falls back to the quality page slot when right insertion is unavailable")
        Equal(0, fallback.Insertions.Entries.Count, "button is only registered once")
    End Sub

    Private Async Function RunRealSampleAsync(inputPath As String) As Task
        Dim preset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        preset("流控制_将视频参数应用于指定流") = New JsonArray(JsonValue.Create("0:v:0"))
        preset("视频参数_编码器_具体编码") = "libx264"
        preset("视频参数_编码器_编码预设") = "ultrafast"
        preset("视频参数_色彩管理_像素格式") = "yuv420p"
        Dim profile = PresetProfile.LoadJson(preset.ToJsonString())
        For Each metric In {QualityScoreMetric.Vmaf, QualityScoreMetric.Xpsnr}
            Dim result = Await New AbAv1Runner().SampleEncodeAsync(profile, inputPath,
                New SampleEncodeSettings With {.Crf = 28, .Samples = 1, .SampleDuration = "1s", .Metric = metric},
                New InlineProgress(Of SearchProgress)(Sub(update) Console.WriteLine(update.Message)),
                CancellationToken.None).ConfigureAwait(False)
            If Double.IsNaN(result.Score) OrElse result.PredictedEncodeSize <= 0 OrElse result.PredictedEncodeSeconds <= 0 Then
                Throw New InvalidDataException("Real sample did not return valid score, size and time predictions")
            End If
            Console.WriteLine($"REAL_SAMPLE: CRF={result.Crf}; METRIC={result.Metric}; SCORE={result.Score}; BYTES={result.PredictedEncodeSize}; SECONDS={result.PredictedEncodeSeconds}")
        Next
    End Function

    Private Async Function RunRealAbAv1RunnerAsync(inputPath As String, scoreTolerance As Double?) As Task
        If Not File.Exists(inputPath) Then Throw New FileNotFoundException("Real test input not found", inputPath)

        Dim realPreset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        realPreset("流控制_将视频参数应用于指定流") = New JsonArray(JsonValue.Create("0:v:0"))
        realPreset("视频参数_质量控制_进阶参数集") =
            "-svtav1-params keyint=8s:scd=1:tune=0:crf=31:input-depth=10"
        Dim profile = PresetProfile.LoadJson(realPreset.ToJsonString())
        Dim settings As New SearchSettings With {
            .Metric = QualityScoreMetric.Vmaf,
            .TargetScore = 80,
            .ScoreTolerance = scoreTolerance,
            .MinCrf = 20,
            .MaxCrf = 55,
            .Samples = 1,
            .SampleDuration = "1s"
        }
        Dim runner As New AbAv1Runner()
        Dim result = Await runner.SearchAsync(
            profile,
            Path.GetFullPath(inputPath),
            settings,
            New InlineProgress(Of SearchProgress)(
                Sub(value)
                    If value IsNot Nothing Then Console.WriteLine("PROGRESS: " & value.Message)
                End Sub),
            CancellationToken.None).ConfigureAwait(False)

        If Double.IsNaN(result.Crf) OrElse Double.IsNaN(result.Score) Then
            Throw New InvalidDataException("Real ab-av1 result contains NaN")
        End If
        If JsonNode.Parse(profile.ApplyCrf(result.Crf))("流控制_将视频参数应用于指定流")(0).GetValue(Of String)() <> "0:v:0" Then
            Throw New InvalidDataException("Real search did not preserve the original video mapping")
        End If
        Console.WriteLine(
            $"REAL_RESULT: CRF={result.Crf.ToString("0.###", CultureInfo.InvariantCulture)}; " &
            $"{SearchSettings.GetMetricDisplayName(result.Metric)}={result.Score.ToString("0.###", CultureInfo.InvariantCulture)}; " &
            $"BYTES={result.PredictedEncodeSize}; SECONDS={result.PredictedEncodeSeconds:0.###}")
    End Function

    Private Sub CheckPrefixes(ui As TestControlFactory, expected As Integer)
        Dim inputs = ui.Controls.OfType(Of IExtInputAppearance)().ToArray()
        Equal(expected, inputs.Length, "all prefixed editors accounted for")
        For Each editor As IExtInputAppearance In inputs
            Equal(Of Color?)(Color.Orange, editor.PrefixForeColor, "normal text and combo prefixes use the same orange")
        Next
    End Sub

    Private Sub TestNativeQualityVisibility()
        Dim context As New FakeUiContext()
        Using page As New Panel With {.Visible = False}
            Dim row As New Panel With {.Dock = DockStyle.Top}
            Dim help As New Label()
            row.Controls.AddRange({context.NativeMetric, context.NativeValue, help})
            page.Controls.AddRange({context.AnchorControl, row})
            Using panel As New QualitySettingsPanel(context, New TestControlFactory())
                Dim enabled = New AbAv1PluginState With {.Enabled = True}.Serialize()
                context.Restore(enabled)
                page.Visible = True
                IsTrue(Not row.Visible AndAlso Not help.Visible, "restored target mode collapses the independent native quality row on first display")
                IsTrue(context.AnchorControl.Visible, "quality mode selector remains available")
                context.Restore(enabled)
                panel.SetActive(False)
                IsTrue(row.Visible AndAlso help.Visible, "returning to a native mode restores the row including help")
                row.Visible = False
                panel.SetActive(True)
                panel.SetActive(False)
                IsTrue(Not row.Visible, "native row hidden by its owner stays hidden")
                row.Visible = True
                panel.SetActive(True)
                IsTrue(Not row.Visible, "switching to target mode hides the row again")
            End Using
            IsTrue(row.Visible, "unloading an active plugin restores native row visibility")
        End Using

        Dim sharedContext As New FakeUiContext()
        sharedContext.AnchorControl.Controls.AddRange({sharedContext.NativeMetric, sharedContext.NativeValue})
        Using panel As New QualitySettingsPanel(sharedContext, New TestControlFactory())
            panel.SetActive(True)
            IsTrue(sharedContext.AnchorControl.Visible AndAlso Not sharedContext.NativeMetric.Visible AndAlso
                Not sharedContext.NativeValue.Visible, "a shared row hides only the two native fields")
        End Using
        IsTrue(sharedContext.NativeMetric.Visible AndAlso sharedContext.NativeValue.Visible, "unloading restores both shared fields")

        ' v2.7 会给质量值旁的其他插件分配插入容器。该容器应与目标行一起折叠、恢复。
        Dim peerContext As New FakeUiContext()
        Using page As New Panel()
            Dim row As New Panel With {.Dock = DockStyle.Top}
            Dim help As New Label With {.Dock = DockStyle.Fill}
            Dim slot As New Panel With {.Name = "PluginSlot_peer_extra"}
            Dim extra As New Button()
            slot.Controls.Add(extra)
            row.Controls.AddRange({peerContext.NativeMetric, peerContext.NativeValue, help, slot})
            page.Controls.AddRange({peerContext.AnchorControl, row})
            Using panel As New QualitySettingsPanel(peerContext, New TestControlFactory())
                panel.SetActive(True)
                IsTrue(Not row.Visible AndAlso Not help.Visible AndAlso Not extra.Visible, "peer insertion does not leave a stray native help icon")
                panel.SetActive(False)
                IsTrue(row.Visible AndAlso help.Visible AndAlso extra.Visible, "peer insertion returns with its native row")
            End Using
            IsTrue(Not extra.IsDisposed, "the plugin does not own another insertion")
        End Using
    End Sub

    Private Sub TestQualitySettingsPanelState()
        Dim context As New FakeUiContext With {
            .StateJson = New AbAv1PluginState With {
                .Enabled = True, .TargetVmaf = 97, .MinCrf = 8, .MaxCrf = 48,
                .Samples = 5, .SampleDuration = "12s", .Thorough = True, .VmafModel = "vmaf_v0.6.1"
            }.Serialize()
        }
        Dim ui As New TestControlFactory()
        Dim saves = 0
        Using panel As New QualitySettingsPanel(context, ui, stateChanged:=Sub(json) saves += 1)
            IsTrue(panel.View.Visible, "settings visible for VMAF mode")
            Equal(0, saves, "initial restore is silent")
            Dim fields = ui.Controls.OfType(Of IExtTextBox)().ToDictionary(Function(input) input.PrefixText)
            Equal(6, fields.Count, "target and five search fields use SDK prefixes")
            CheckPrefixes(ui, 8)
            Equal("8", fields("最小 CRF").Text, "minimum CRF restored")
            Equal("48", fields("最大 CRF").Text, "maximum CRF restored")
            Equal("5", fields("采样数量").Text, "sample count restored")
            Equal("12s", fields("单段时长").Text, "sample duration restored")
            Dim metric = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) Not combo.Editable)
            Dim model = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) combo.Editable)
            Dim score = fields("目标分数")
            Dim thorough = ui.Controls.OfType(Of IExtCheckBox)().Single()
            Dim tolerance = fields("分数容差")
            Dim labels = ui.Controls.OfType(Of IExtLabel)()
            Dim status = labels.Single(Function(label) label.Control.Name = "AbAv1QualityValueStatus")
            Dim validation = labels.Single(Function(label) label.Control.Name = "AbAv1ValidationStatus")
            Dim modelButtons = ui.Controls.OfType(Of IExtButton)().ToArray()
            IsTrue(modelButtons.Select(Function(item) item.Text).ToHashSet().SetEquals({"扫描模型", "本地 JSON"}),
                   "both model actions are present")
            Equal("ab-av1 已就绪", status.Text, "environment status")
            Equal("评分指标", metric.PrefixText, "SDK metric prefix")
            IsTrue(metric.Items.SequenceEqual({"VMAF", "XPSNR"}), "only supported metrics listed")
            Equal("VMAF", metric.Text, "VMAF metric restored")
            Equal("97", score.Text, "target VMAF restored")
            Equal("VMAF 模型", model.PrefixText, "model prefix")
            Equal("vmaf_v0.6.1", model.Text, "explicit model survives restore before scan")
            IsTrue(labels.Any(Function(label) label.ToolTip = VmafModelScanner.AutomaticModelHelp), "model help")
            IsTrue(labels.Any(Function(label) If(label.ToolTip, "").Contains("控制提前结束搜索")), "tolerance help")
            IsTrue(labels.Any(Function(label) label.ToolTip = "搜索到更贴近目标值"), "thorough help")
            IsTrue(labels.Where(Function(label) Not String.IsNullOrEmpty(label.ToolTip)).
                   All(Function(label) String.IsNullOrEmpty(label.Text)), "help uses the host information icon without duplicate captions")
            Equal("彻底搜索", thorough.Text, "thorough option")
            IsTrue(thorough.Checked, "thorough selection restored from preset")
            IsTrue(Not tolerance.Enabled, "thorough search disables custom score tolerance")
            thorough.Checked = False
            IsTrue(Not AbAv1PluginState.Deserialize(context.StateJson).Thorough, "unchecking updates saved state")
            tolerance.Text = "0"
            Equal(Of Double?)(0, AbAv1PluginState.Deserialize(context.StateJson).ScoreTolerance, "zero tolerance is saved")
            IsTrue(Not thorough.Enabled, "custom score tolerance disables thorough search")
            Dim previousSaves = saves
            context.Restore(context.StateJson)
            Equal(previousSaves, saves, "preset restore does not feed back into the host")
            Equal("0", tolerance.Text, "zero tolerance restored as a value")
            Dim normalPrefix = tolerance.PrefixForeColor
            tolerance.Text = "-1"
            IsTrue(Not Object.Equals(normalPrefix, tolerance.PrefixForeColor), "negative tolerance prefix is marked invalid")
            IsTrue(validation.Control.Visible AndAlso validation.Text.Contains("分数容差"), "negative tolerance error shown")
            Equal(ExtControlTone.Danger, validation.Tone, "validation uses the host danger tone")
            Equal(Of Double?)(0, AbAv1PluginState.Deserialize(context.StateJson).ScoreTolerance, "invalid tolerance preserves last valid state")
            tolerance.Text = String.Empty
            Equal(normalPrefix, tolerance.PrefixForeColor, "corrected tolerance restores theme prefix")
            IsTrue(Not AbAv1PluginState.Deserialize(context.StateJson).ScoreTolerance.HasValue, "clearing tolerance restores the default")
            IsTrue(thorough.Enabled, "clearing tolerance re-enables thorough search")
            thorough.Checked = True
            IsTrue(AbAv1PluginState.Deserialize(context.StateJson).Thorough, "thorough checkbox can be re-enabled")

            fields("最小 CRF").Text = "48"
            Equal(8.0, AbAv1PluginState.Deserialize(context.StateJson).MinCrf, "bad CRF range preserves last valid value")
            fields("最小 CRF").Text = "10"
            Equal(10.0, AbAv1PluginState.Deserialize(context.StateJson).MinCrf, "corrected CRF range saved")
            fields("采样数量").Text = "0"
            Equal(Of Integer?)(5, AbAv1PluginState.Deserialize(context.StateJson).Samples, "zero sample count rejected")
            fields("采样数量").Text = String.Empty
            IsTrue(Not AbAv1PluginState.Deserialize(context.StateJson).Samples.HasValue, "empty samples restore automatic sampling")
            fields("单段时长").Text = ""
            Equal("12s", AbAv1PluginState.Deserialize(context.StateJson).SampleDuration, "empty duration rejected")
            fields("单段时长").Text = "8s"
            Equal("8s", AbAv1PluginState.Deserialize(context.StateJson).SampleDuration, "duration edit saved")
            IsTrue(Not validation.Control.Visible, "cleared validation does not reserve a row")

            If ui.IsReal Then CheckResponsiveLayout(panel.View, ui)
            Dim vmafHeight = panel.View.Height
            metric.SelectedIndex = 1
            Equal(QualityScoreMetric.Xpsnr, AbAv1PluginState.Deserialize(context.StateJson).Metric, "XPSNR metric saved")
            Equal("40", score.Text, "XPSNR target has its own default")
            IsTrue(Not model.Control.Visible, "model row hidden for XPSNR")
            IsTrue(modelButtons.All(Function(item) Not item.Control.Visible), "model actions hidden with the selector")
            If ui.IsReal Then IsTrue(panel.View.Height < vmafHeight, "SDK layout collapses VMAF row")
            score.Text = "-2.5"
            Equal(-2.5, AbAv1PluginState.Deserialize(context.StateJson).TargetXpsnr, "negative XPSNR target accepted")
            score.Text = "NaN"
            Equal(-2.5, AbAv1PluginState.Deserialize(context.StateJson).TargetXpsnr, "nonfinite XPSNR target rejected")
            metric.SelectedIndex = 0
            Equal("97", score.Text, "switching back restores VMAF target")
            IsTrue(model.Control.Visible, "VMAF model row shown again")
            IsTrue(modelButtons.All(Function(item) item.Control.Visible), "model actions return with VMAF")
            If ui.IsReal Then Equal(vmafHeight, panel.View.Height, "returning to VMAF restores the full settings height")
            For Each invalid In {"", "invalid", "101"}
                score.Text = invalid
                IsTrue(validation.Control.Visible AndAlso validation.Text.Contains("VMAF"), "invalid VMAF score reported")
                Equal(Of Color?)(Color.IndianRed, score.PrefixForeColor, "target prefix marks input error")
                Equal(97.0, AbAv1PluginState.Deserialize(context.StateJson).TargetVmaf, "bad score preserves last valid state")
                score.Text = "97"
                IsTrue(Not validation.Control.Visible, "correcting the same field clears the error")
                Equal(Of Color?)(Color.Orange, score.PrefixForeColor, "valid target restores the orange prefix")
            Next
            score.Text = "101"
            panel.SetActive(False)
            IsTrue(Not status.Control.Visible, "host mode hides the plugin environment status")
            panel.SetActive(True)
            IsTrue(status.Control.Visible, "target mode shows the environment status")
            Equal("97", score.Text, "saved score restored after native mode round trip")
            IsTrue(Not validation.Control.Visible, "transient target error cleared after round trip")
            context.Restore(New AbAv1PluginState With {.Enabled = False}.Serialize())
            IsTrue(Not panel.View.Visible, "settings hidden for native mode")
            Equal("-crf", context.NativeMetric.Text, "native metric untouched")
            Equal("31", context.NativeValue.Text, "native quality value untouched")
            panel.SetActive(True)
            IsTrue(panel.View.Visible, "choice callback shows settings")
        End Using

        Dim disposedPanel As New QualitySettingsPanel(New FakeUiContext(), New TestControlFactory())
        disposedPanel.Dispose()
        disposedPanel.Dispose()
        IsTrue(disposedPanel.View.IsDisposed, "settings panel disposal is idempotent")
    End Sub

    ' 用宿主控件工厂实测不同宽度下的同级控件边界。测试替身只验证状态和事件。
    Private Sub CheckResponsiveLayout(root As Control, ui As TestControlFactory)
        Dim scrollablePage = ui.Controls.OfType(Of IExtPage)().Any(Function(page) page.Control Is root)
        For Each width In {640, 807, 1120}
            root.Width = width
            root.PerformLayout()
            Dim children = ui.Controls.Select(Function(item) item.Control).
                Where(Function(view) view.Parent IsNot Nothing AndAlso view.Visible).ToArray()
            IsTrue(children.Length > 0, "SDK controls mounted")
            For Each child In children
                IsTrue(child.Left >= 0 AndAlso child.Right <= child.Parent.ClientSize.Width,
                       $"SDK control {child.Name} inside width {width}, bounds {child.Bounds}")
                IsTrue(child.Width > 0 AndAlso child.Height > 0, $"SDK control {child.Name} has visible bounds at width {width}")
                ' 页面允许根布局滚动，布局中的子控件仍须完整落在各自的行内。
                If child.Parent IsNot root OrElse Not scrollablePage Then
                    IsTrue(child.Top >= 0 AndAlso child.Bottom <= child.Parent.ClientSize.Height,
                           $"SDK control {child.Name} within parent height at width {width}, bounds {child.Bounds}")
                End If
                IsTrue(Not children.Any(Function(other) other IsNot child AndAlso other.Parent Is child.Parent AndAlso
                                                        other.Bounds.IntersectsWith(child.Bounds)),
                       $"SDK control {child.Name} does not overlap siblings at width {width}")
            Next
            For Each tip In ui.Controls.OfType(Of IExtLabel)().Where(Function(item) Not String.IsNullOrEmpty(item.ToolTip))
                Dim icon = tip.Control
                Dim editor = ui.Controls.OfType(Of IExtEditor)().Single(Function(item) item.Control.Parent Is icon.Parent).Control
                IsTrue(icon.Left >= editor.Right AndAlso icon.Top = editor.Top AndAlso icon.Height = editor.Height,
                       $"help icon stays next to its editor at width {width}")
            Next
        Next
    End Sub

    Private Sub TestVmafModelAutoSelection()
        Dim context As New FakeUiContext With {.StateJson = New AbAv1PluginState With {.Enabled = True}.Serialize()}
        Dim ui As New TestControlFactory()
        Using panel As New QualitySettingsPanel(context, ui)
            Dim modelSelector = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) combo.Editable)
            Equal("Auto", modelSelector.Items(0).ToString(), "automatic model is the first dropdown option")
            Equal("Auto", modelSelector.Text, "legacy empty model is displayed as Auto")
            Equal(String.Empty, AbAv1PluginState.Deserialize(context.StateJson).VmafModel, "displaying Auto preserves the empty stored model")

            modelSelector.SetItems({"Auto", "vmaf_v0.6.1"})
            modelSelector.SelectedIndex = 1
            Equal("vmaf_v0.6.1", AbAv1PluginState.Deserialize(context.StateJson).VmafModel, "explicit model selection is saved")
            modelSelector.SelectedIndex = 0
            Dim automaticState = AbAv1PluginState.Deserialize(context.StateJson)
            Equal(String.Empty, automaticState.VmafModel, "selecting Auto clears the explicit stored model")
            Dim profile = PresetProfile.LoadJsonForPreview(CreateMinimalPresetJson())
            IsTrue(
                Not profile.BuildSearchArgumentTemplate(automaticState.ToSearchSettings()).Contains("--vmaf"),
                "Auto does not emit an explicit VMAF model argument")

            context.Restore(context.StateJson)
            Equal("Auto", modelSelector.Text, "Auto selection survives preset restoration")
            modelSelector.Text = "C:\models\custom.json"
            Equal("C:\models\custom.json", AbAv1PluginState.Deserialize(context.StateJson).VmafModel, "custom model paths remain editable")
            modelSelector.SelectedIndex = 0
            Equal(String.Empty, AbAv1PluginState.Deserialize(context.StateJson).VmafModel, "Auto can replace a custom model path")
            Equal(1, modelSelector.Items.Cast(Of String)().Count(Function(item) item = "Auto"), "Auto is not duplicated during preset restoration")
        End Using
    End Sub

    Private Sub TestSampleEncodeMappingAndPage()
        Dim preset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        preset("音频参数_编码器") = "audio-must-not-appear"
        preset("自定义参数_音频参数") = "-b:a 192k"
        preset("输出容器") = "container-must-not-appear"
        preset("视频参数_质量控制_进阶参数集") = "-preset 8 -crf 12 -c:a aac -svtav1-params keyint=8s:scd=1:tune=0"
        Dim profile = PresetProfile.LoadJsonForPreview(preset.ToJsonString())
        Dim settings As New SampleEncodeSettings With {.Crf = 24, .Samples = 3, .SampleDuration = "2s"}
        Dim arguments = profile.BuildSampleEncodeArgumentTemplate(settings)
        Equal("sample-encode", arguments(0), "sample encode uses its own command")
        ContainsPair(arguments, "--crf", "24")
        ContainsPair(arguments, "--preset", "8")
        ContainsPair(arguments, "--samples", "3")
        ContainsPair(arguments, "--sample-duration", "2s")
        ContainsPair(arguments, "--keyint", "8s")
        ContainsPair(arguments, "--scd", "true")
        ContainsPair(arguments, "--svt", "tune=0")
        IsTrue(Not arguments.Contains("--min-vmaf") AndAlso Not arguments.Contains("--min-crf"), "sample encode does not run a CRF search")
        IsTrue(Not arguments.Contains("--vmaf"), "automatic sample model emits no model argument")
        Dim preview = profile.BuildSampleParameterPreview(settings)
        IsTrue(preview.Contains("CRF：24", StringComparison.Ordinal), "sample preview shows the evaluated CRF")
        IsTrue(preview.Contains("编码预设：8", StringComparison.Ordinal), "sample preview uses effective mapped arguments")
        IsTrue(Not preview.Contains("audio-must-not-appear", StringComparison.Ordinal) AndAlso
               Not preview.Contains("container-must-not-appear", StringComparison.Ordinal) AndAlso
               Not preview.Contains("aac", StringComparison.Ordinal), "sample preview omits filtered audio and container settings")
        settings.Metric = QualityScoreMetric.Xpsnr
        settings.VmafModel = "missing-model.json"
        arguments = profile.BuildSampleEncodeArgumentTemplate(settings)
        IsTrue(arguments.Contains("--xpsnr") AndAlso Not arguments.Contains("--vmaf"), "XPSNR sample ignores VMAF-only model")
        IsTrue(profile.BuildSampleParameterPreview(settings).Contains("评分指标：XPSNR", StringComparison.Ordinal), "sample preview describes XPSNR flag")

        Dim latestPreset = CreateMinimalPresetJson()
        Dim captures = 0
        Dim capture As Func(Of String) = Function()
                                            captures += 1
                                            Return latestPreset
                                        End Function
        Dim ui As New TestControlFactory()
        Using panel As New SampleEncodePanel(ui, capture, Sub() Return, New AbAv1PluginState(), "23")
            CheckPrefixes(ui, 5)
            Equal(23.0, panel.ReadSettings().Crf, "sample CRF starts from the native quality value")
            Dim model = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) combo.Editable)
            Equal("Auto", model.Text, "sample model defaults to Auto")
            Equal("Auto", model.Items(0), "sample model list starts with Auto")
            model.Text = "vmaf_v0.6.1"
            Equal("vmaf_v0.6.1", panel.ReadSettings().VmafModel, "sample page accepts explicit model")
            model.SelectedIndex = 0
            Equal(String.Empty, panel.ReadSettings().VmafModel, "sample Auto preserves empty backend model semantics")
            Dim metric = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) Not combo.Editable)
            Dim list = ui.Controls.OfType(Of IExtTable)().Single()
            Dim heading = ui.Controls.OfType(Of IExtLabel)().Single(Function(label) label.Control.Name = "AbAv1SampleHeading")
            Dim previewEditor = ui.Controls.OfType(Of IExtTextViewer)().Single()
            Dim buttons = ui.Controls.OfType(Of IExtButton)().ToArray()
            Dim startButton = buttons.Single(Function(button) button.Text = "开始")
            Dim pauseButton = buttons.Single(Function(button) button.Text = "暂停 / 恢复")
            Dim stopButton = buttons.Single(Function(button) button.Text = "停止")
            Dim removeButton = buttons.Single(Function(button) button.Text = "移除")
            Dim resetButton = buttons.Single(Function(button) button.Text = "重置状态")
            Equal(ExtControlTone.Success, startButton.Tone, "start button uses semantic success tone")
            Equal(ExtControlTone.Danger, stopButton.Tone, "stop button uses semantic danger tone")
            Equal("评分指标", metric.PrefixText, "sample metric uses inline prefix")
            Equal("选择评分指标", metric.Placeholder, "sample metric keeps its selection hint")
            Equal("VMAF 模型", model.PrefixText, "sample model uses inline prefix")
            IsTrue(ui.Controls.OfType(Of IExtLabel)().Any(Function(label) label.ToolTip = VmafModelScanner.AutomaticModelHelp),
                   "sample page keeps the automatic model explanation")
            IsTrue(panel.View.AllowDrop AndAlso list.Control.AllowDrop, "file drops accepted by the sample page and table")
            Equal(HorizontalAlignment.Center, heading.TextAlign, "sample page heading is centered")
            Equal("AbAv1SampleParameterPreview", previewEditor.Control.Name, "read-only SDK preview")
            Equal(6, list.Columns.Count, "sample table retains file, status, CRF, score, size and time")
            IsTrue(buttons.Any(Function(button) button.Text = "← 返回"), "sample page has the concise back action")
            IsTrue(Not buttons.Any(Function(button) button.Text = "选择预设" OrElse button.Text = "复制命令行"),
                   "sample page uses the current preset and has no command template")
            panel.View.Size = New Size(1120, 650)
            If ui.IsReal Then CheckResponsiveLayout(panel.View, ui)
            metric.SelectedIndex = 1
            IsTrue(Not model.Control.Visible, "XPSNR hides sample model controls")
            Equal(QualityScoreMetric.Xpsnr, panel.ReadSettings().Metric, "XPSNR sample metric selected")
            metric.SelectedIndex = 0
            IsTrue(model.Control.Visible, "VMAF restores sample model controls")
            Dim newPreset = JsonNode.Parse(latestPreset).AsObject()
            newPreset("视频参数_编码器_具体编码") = "libx264"
            latestPreset = newPreset.ToJsonString()
            panel.RefreshFromHost()
            IsTrue(panel.PreviewText.Contains("libx264", StringComparison.Ordinal), "refresh uses new current host settings")
            Equal(2, captures, "preview uses fresh captures without a background polling timer")

            Dim inputPath = Path.Combine(Path.GetTempPath(), "ab-av1-sample-page-" & Guid.NewGuid().ToString("N") & ".bin")
            File.WriteAllBytes(inputPath, {CByte(0)})
            Try
                Equal(1, panel.AddFilePaths({inputPath, inputPath}), "sample queue deduplicates files")
                Dim task = panel.RunPendingAsync()
                WaitForCondition(Function() task.IsCompleted, "sample page queue completes")
                task.GetAwaiter().GetResult()
                Equal(3, captures, "starting queue recaptures current host parameters")
                Equal("已完成", list.Rows(0).Cells(1), "sample queue reports completion")
                Equal("23", list.Rows(0).Cells(2), "sample queue retains evaluated CRF")
                IsTrue(list.Rows(0).Cells(3).Contains("95.2", StringComparison.Ordinal), "sample queue displays score")
                IsTrue(list.Rows(0).Cells(5) <> "—", "sample queue displays predicted time")
                Equal(latestPreset, newPreset.ToJsonString(), "sample evaluation does not modify host preset")
                list.SelectedKeys = {inputPath}
                ClickTestButton(resetButton)
                Equal("等待", list.Rows(0).Cells(1), "sample queue supports resetting completed task")
                ClickTestButton(stopButton)
                Equal("已停止", list.Rows(0).Cells(1), "sample queue can stop a pending task")
                ClickTestButton(removeButton)
                Equal(0, list.Rows.Count, "sample queue removes selected inactive task")
                panel.AddFilePaths({inputPath})
                list.SelectedKeys = {inputPath}
                Dim deleteKey As New KeyEventArgs(Keys.Delete)
                GetType(Control).GetMethod("OnKeyDown", Reflection.BindingFlags.Instance Or Reflection.BindingFlags.NonPublic).
                    Invoke(list.Control, {deleteKey})
                IsTrue(deleteKey.Handled AndAlso list.Rows.Count = 0, "Delete removes the selected sample task")
                panel.AddFilePaths({inputPath})
                Dim crfEditor = ui.Controls.OfType(Of IExtTextBox)().Single(Function(editor) editor.Placeholder = "要评估的 CRF")
                crfEditor.Text = "99.999"
                Dim slowTask = panel.RunPendingAsync()
                WaitForCondition(Function() panel.IsRunning, "sample queue enters running state")
                list.SelectedKeys = {inputPath}
                Equal("暂停", pauseButton.Text, "pause action enabled")
                ClickTestButton(pauseButton)
                Equal("已暂停", list.Rows(0).Cells(1), "sample queue pauses active process")
                Equal("恢复", pauseButton.Text, "resume action enabled")
                ClickTestButton(pauseButton)
                Equal("样本编码中", list.Rows(0).Cells(1), "sample queue resumes paused process")
                ClickTestButton(pauseButton)
                ClickTestButton(stopButton)
                WaitForCondition(Function() slowTask.IsCompleted, "stopping a paused sample task completes")
                slowTask.GetAwaiter().GetResult()
                Equal("已停止", list.Rows(0).Cells(1), "stopping a paused task kills its process")
            Finally
                File.Delete(inputPath)
            End Try
        End Using
    End Sub

    Private Sub ClickTestButton(button As IExtButton)
        GetType(Control).GetMethod("OnClick", Reflection.BindingFlags.Instance Or Reflection.BindingFlags.NonPublic).
            Invoke(button.Control, {EventArgs.Empty})
    End Sub

    Private Sub TestHostPresetSnapshotAndNavigation()
        Dim context As New FakeUiContext()
        Dim ui As New TestControlFactory()
        Dim surface = context.Surface
        Using navigation As New SampleEncodePageHost(context, ui)
            Equal(0, surface.CaptureCount, "sample page snapshot is lazy")
            navigation.Open()
            IsTrue(surface.Detail.IsCurrent, "sample page shown through parameter subpage API")
            IsTrue(navigation.Page.View Is surface.Detail.View, "host mounts the page produced by the SDK")
            Equal(1, surface.CaptureCount, "first open reads the owning surface once")
            Equal(31.0, navigation.Page.ReadSettings().Crf, "sample page reads the current native CRF")
            Dim page = navigation.Page
            ClickTestButton(ui.Controls.OfType(Of IExtButton)().Single(Function(button) button.Text = "← 返回"))
            IsTrue(Not surface.Detail.IsCurrent, "back returns to host navigation")
            IsTrue(Not page.View.Visible AndAlso Not page.IsDisposed, "back retains the existing page and queue")
            Dim changed = JsonNode.Parse(surface.CurrentPreset).AsObject()
            changed("视频参数_编码器_具体编码") = "libx265"
            surface.CurrentPreset = changed.ToJsonString()
            navigation.Open()
            Equal(2, surface.CaptureCount, "reopening recaptures unsaved parameters")
            IsTrue(navigation.Page Is page, "reopening retains page identity")
            IsTrue(navigation.Page.PreviewText.Contains("libx265", StringComparison.Ordinal), "reopening uses latest parameters")
            Dim other As New FakeUiContext With {.StateJson = New AbAv1PluginState With {.Enabled = True}.Serialize()}
            Using independent As New SampleEncodePageHost(other, New TestControlFactory())
                independent.Open()
                IsTrue(Not independent.Page.PreviewText.Contains("libx265", StringComparison.Ordinal), "snapshot never crosses parameter panel instances")
                Equal(30.0, independent.Page.ReadSettings().Crf, "target mode does not use a score as CRF")
            End Using
            IsTrue(surface.Detail.IsCurrent, "closing another surface does not affect the first")
            Dim disposedDetail = surface.Detail
            page.View.Dispose()
            navigation.Open()
            IsTrue(disposedDetail.IsDisposed, "reopening drops the invalid navigation handle")
            IsTrue(navigation.Page IsNot page AndAlso Not navigation.Page.IsDisposed AndAlso surface.Detail.IsCurrent,
                   "the host can reopen a sample page after it destroyed the old view")
            IsTrue(navigation.Page.PreviewText.Contains("libx265", StringComparison.Ordinal), "replacement sample page captures the owning preset")
        End Using
        IsTrue(surface.Detail.IsDisposed AndAlso surface.Detail.View.IsDisposed, "navigation cleanup releases the host handle and page")
    End Sub

    Private Async Function TestSampleEncodeRunnerAsync() As Task
        Dim inputPath = Path.Combine(Path.GetTempPath(), "ab-av1-sample-runner-" & Guid.NewGuid().ToString("N") & ".bin")
        File.WriteAllBytes(inputPath, {CByte(0)})
        Try
            Dim profile = PresetProfile.LoadJson(CreateMinimalPresetJson())
            For Each metric In {QualityScoreMetric.Vmaf, QualityScoreMetric.Xpsnr}
                For Each duration In {"1s", "legacy-json"}
                    Dim settings As New SampleEncodeSettings With {.Metric = metric, .Crf = 24, .SampleDuration = duration}
                    Dim runner As New AbAv1Runner()
                    Dim result = Await runner.SampleEncodeAsync(profile, inputPath, settings, Nothing, CancellationToken.None).ConfigureAwait(False)
                    Equal(24.0, result.Crf, "sample JSON preserves requested CRF")
                    Equal(metric, result.Metric, "sample JSON preserves metric")
                    Equal(If(metric = QualityScoreMetric.Vmaf, 95.2, 38.2), result.Score, "sample JSON reads selected score")
                    Equal(123456789L, result.PredictedEncodeSize, "sample JSON predicted size")
                    Equal(321.5, result.PredictedEncodeSeconds, "sample JSON predicted time")
                    Equal(42.1, result.PredictedEncodePercent, "sample JSON predicted percent")
                    IsTrue(runner.CurrentCommandLine.Contains("sample-encode", StringComparison.Ordinal), "sample runner retains actual command")
                    IsTrue(Not runner.HasActiveProcess, "sample runner releases completed process")
                Next
            Next
            For Each scenario In {"invalid-json", "missing-score", "nonzero"}
                Dim failed = False
                Try
                    Await New AbAv1Runner().SampleEncodeAsync(profile, inputPath,
                        New SampleEncodeSettings With {.SampleDuration = scenario}, Nothing, CancellationToken.None).ConfigureAwait(False)
                Catch ex As Exception
                    failed = TypeOf ex Is InvalidDataException OrElse TypeOf ex Is InvalidOperationException
                End Try
                IsTrue(failed, "sample runner rejects " & scenario)
            Next
            Using cancellation As New CancellationTokenSource(TimeSpan.FromMilliseconds(350))
                Dim runner As New AbAv1Runner()
                Dim canceled = False
                Try
                    Await runner.SampleEncodeAsync(profile, inputPath, New SampleEncodeSettings With {.Crf = 99.999}, Nothing, cancellation.Token).ConfigureAwait(False)
                Catch ex As OperationCanceledException
                    canceled = True
                End Try
                IsTrue(canceled, "sample cancellation propagates")
                IsTrue(Not runner.HasActiveProcess, "sample cancellation terminates the process")
            End Using
        Finally
            File.Delete(inputPath)
        End Try
    End Function

    Private Sub TestAutomaticVmafModelScan()
        Dim scanCalls = 0
        Dim scanner =
            Function(cancellationToken As CancellationToken) As Task(Of VmafModelScanResult)
                cancellationToken.ThrowIfCancellationRequested()
                scanCalls += 1
                Return Task.FromResult(
                    New VmafModelScanResult(
                        New String() {"vmaf_v0.6.1", "vmaf_4k_v0.6.1"},
                        "ffmpeg.exe",
                        String.Empty))
            End Function
        Dim context As New FakeUiContext With {
            .StateJson = New AbAv1PluginState With {
                .Enabled = False,
                .Metric = QualityScoreMetric.Vmaf
            }.Serialize()
        }
        Dim ui As New TestControlFactory()
        Using panel As New QualitySettingsPanel(context, ui, scanModelsAsync:=scanner)
            Dim panelHandle = panel.View.Handle
            IsTrue(panel.View.IsHandleCreated, "automatic model scan test panel handle created")
            Equal(0, scanCalls, "inactive native quality mode does not scan VMAF models")

            panel.SetActive(True)
            WaitForCondition(
                Function() scanCalls = 1,
                "selecting target-score mode starts automatic VMAF model scan")
            Equal(1, scanCalls, "selecting target-score mode scans VMAF models automatically")
            Dim modelSelector = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) combo.Editable)
            Equal("Auto", modelSelector.Items(0).ToString(), "automatic scan retains Auto as the first option")
            Equal("Auto", modelSelector.Text, "automatic scan preserves the automatic model selection")
            IsTrue(
                modelSelector.Items.Cast(Of String)().Contains("vmaf_v0.6.1"),
                "automatic scan populates standard VMAF model")
            IsTrue(
                modelSelector.Items.Cast(Of String)().Contains("vmaf_4k_v0.6.1"),
                "automatic scan populates 4K VMAF model")

            panel.SetActive(False)
            panel.SetActive(True)
            Application.DoEvents()
            Equal(1, scanCalls, "reselecting target-score mode reuses the populated model list")
            Dim metric = ui.Controls.OfType(Of IExtComboBox)().Single(Function(combo) Not combo.Editable)
            metric.Text = "XPSNR"
            metric.Text = "VMAF"
            Equal(1, scanCalls, "switching metrics does not repeat an existing model scan")
            modelSelector.Text = "C:\models\local.json"
            ClickTestButton(ui.Controls.OfType(Of IExtButton)().Single(Function(button) button.Text = "扫描模型"))
            Equal(2, scanCalls, "manual scan refreshes the model list")
            Equal("C:\models\local.json", modelSelector.Text, "rescan retains the typed model path")
            Equal(3, modelSelector.Items.Count, "rescan does not duplicate models or Auto")
        End Using

        Dim xpsnrCalls = 0
        Dim xpsnrContext As New FakeUiContext With {
            .StateJson = New AbAv1PluginState With {
                .Enabled = False,
                .Metric = QualityScoreMetric.Xpsnr
            }.Serialize()
        }
        Using panel As New QualitySettingsPanel(
            xpsnrContext, New TestControlFactory(),
            scanModelsAsync:=
                Function(cancellationToken)
                    xpsnrCalls += 1
                    Return Task.FromResult(
                        New VmafModelScanResult(Array.Empty(Of String)(), "ffmpeg.exe", String.Empty))
                End Function)
            Dim panelHandle = panel.View.Handle
            panel.SetActive(True)
            Application.DoEvents()
            Equal(0, xpsnrCalls, "XPSNR target-score mode does not scan VMAF models")
        End Using
    End Sub

    Private Sub WaitForCondition(condition As Func(Of Boolean), description As String)
        Dim timeout = Stopwatch.StartNew()
        Do
            If condition.Invoke() Then Return
            Application.DoEvents()
            Thread.Sleep(10)
        Loop While timeout.Elapsed < TimeSpan.FromSeconds(2)

        Throw New InvalidOperationException("Timed out: " & description)
    End Sub

    Private Sub TestPresetOverviewProviderState()
        Dim migrated = AbAv1PluginState.Deserialize("{""Version"":1,""TargetVmaf"":92.5}")
        Equal(2, migrated.Version, "legacy state migrates to score schema v2")
        Equal(QualityScoreMetric.Vmaf, migrated.Metric, "legacy state remains VMAF")
        Equal(92.5, migrated.TargetScore, "legacy target VMAF is retained")

        Dim storedState As New AbAv1PluginState With {
            .Enabled = True,
            .TargetVmaf = 96.5,
            .MinCrf = 10,
            .MaxCrf = 42,
            .Samples = 4,
            .SampleDuration = "15s",
            .Thorough = True,
            .VmafModel = "vmaf_v0.6.1"
        }
        Dim host As New FakeHost()
        Dim plugin As New AbAv1Plugin()
        plugin.Initialize(host)
        Dim provider = host.PresetOverviewRegistry.RowProviders.Single()
        Dim context As New ExtPluginPresetOverviewContext(
            AbAv1Plugin.PluginId,
            CreateMinimalPresetJson(),
            storedState.Serialize())

        IsTrue(AbAv1PluginState.HasStoredState(context.PluginStateJson), "stored plugin state detected")
        IsTrue(Not AbAv1PluginState.HasStoredState("{}"), "empty plugin state detected")
        provider.Callback.Invoke(context)

        Equal(7, context.Rows.Count, "seven AB-AV1 preset overview rows")
        Equal("AB-AV1 目标 VMAF：96.5", context.Rows(0).Text, "overview target VMAF")
        Equal("AB-AV1 最小 CRF：10", context.Rows(1).Text, "overview minimum CRF")
        Equal("AB-AV1 最大 CRF：42", context.Rows(2).Text, "overview maximum CRF")
        Equal("AB-AV1 采样数量：4", context.Rows(3).Text, "overview samples")
        Equal("AB-AV1 单段时长：15s", context.Rows(4).Text, "overview duration")
        Equal("AB-AV1 彻底搜索：是", context.Rows(5).Text, "overview thorough mode")
        Equal("AB-AV1 VMAF 模型：vmaf_v0.6.1", context.Rows(6).Text, "overview model")
        IsTrue(context.Rows.All(Function(row) row.Level = ExtPluginPresetOverviewRowLevel.Normal), "overview rows use native normal style")
        IsTrue(context.Rows.Select(Function(row) row.Order).SequenceEqual(Enumerable.Range(0, 7)), "overview row order")
        IsTrue(
            context.Rows.All(
                Function(row) Not row.Text.Contains("已启用", StringComparison.Ordinal) AndAlso
                              Not row.Text.Contains("未启用", StringComparison.Ordinal)),
            "overview omits enabled state")

        Dim choice = host.UiRegistry.ChoiceExtensions.Single()
        Dim nativeChoiceContext As New FakeChoiceContext With {
            .StateJson = storedState.Serialize()
        }
        choice.SelectionChanged.Invoke(nativeChoiceContext, False)
        IsTrue(
            Not AbAv1PluginState.Deserialize(nativeChoiceContext.StateJson).Enabled,
            "switching back to native quality mode disables AB-AV1 state")
        Dim nativeOverviewContext As New ExtPluginPresetOverviewContext(
            AbAv1Plugin.PluginId,
            CreateMinimalPresetJson(),
            nativeChoiceContext.StateJson)
        provider.Callback.Invoke(nativeOverviewContext)
        Equal(
            0,
            nativeOverviewContext.Rows.Count,
            "switching back to native quality mode removes AB-AV1 overview rows")

        Dim selectedPresetState As New AbAv1PluginState With {
            .Enabled = True,
            .TargetVmaf = 88,
            .MinCrf = 2,
            .MaxCrf = 40,
            .SampleDuration = "8s"
        }
        Dim selectedPresetContext As New ExtPluginPresetOverviewContext(
            AbAv1Plugin.PluginId,
            "{""预设文件版本"":6}",
            selectedPresetState.Serialize())
        provider.Callback.Invoke(selectedPresetContext)
        Equal("AB-AV1 目标 VMAF：88", selectedPresetContext.Rows(0).Text, "selected preset state is used independently")

        Dim xpsnrState As New AbAv1PluginState With {
            .Enabled = True,
            .Metric = QualityScoreMetric.Xpsnr,
            .TargetXpsnr = 38.75,
            .ScoreTolerance = 0,
            .MinCrf = 4,
            .MaxCrf = 60,
            .SampleDuration = "10s",
            .VmafModel = "missing-model.json"
        }
        Dim xpsnrContext As New ExtPluginPresetOverviewContext(
            AbAv1Plugin.PluginId,
            "{""预设文件版本"":6}",
            xpsnrState.Serialize())
        provider.Callback.Invoke(xpsnrContext)
        Equal(6, xpsnrContext.Rows.Count, "XPSNR overview omits VMAF model row")
        Equal("AB-AV1 分数容差：0", xpsnrContext.Rows(5).Text, "overview shows the explicit zero tolerance")
        Equal("AB-AV1 目标 XPSNR：38.75", xpsnrContext.Rows(0).Text, "overview target XPSNR")
        IsTrue(
            xpsnrContext.Rows.All(Function(row) Not row.Text.Contains("VMAF 模型", StringComparison.Ordinal)),
            "XPSNR overview contains no VMAF-only setting")

        Dim emptyContext As New ExtPluginPresetOverviewContext(
            AbAv1Plugin.PluginId,
            "{""预设文件版本"":6}",
            "{}")
        provider.Callback.Invoke(emptyContext)
        Equal(0, emptyContext.Rows.Count, "preset without AB-AV1 state has no plugin rows")
    End Sub

    Private Sub RenderQualitySettingsPanel(Optional visible As Boolean = False)
        Dim ui As New TestControlFactory()
        If Not ui.IsReal Then Throw New InvalidOperationException("渲染测试需要将 AB_AV1_TEST_HOST 设为 Ext v2.7 宿主输出目录。")
        Dim context As New FakeUiContext With {
            .StateJson = New AbAv1PluginState With {
                .Enabled = True, .TargetVmaf = 95, .MinCrf = 5, .MaxCrf = 55,
                .Samples = 4, .SampleDuration = "20s", .Thorough = True, .VmafModel = "vmaf_v0.6.1"
            }.Serialize()
        }
        Using form As New Form With {
            .BackColor = Color.FromArgb(24, 24, 24), .ClientSize = New Size(1160, 480),
            .FormBorderStyle = FormBorderStyle.None, .Location = New Point(40, 40),
            .Padding = New Padding(20), .ShowInTaskbar = False, .StartPosition = FormStartPosition.Manual
        }, panel As New QualitySettingsPanel(context, ui)
            Dim view = panel.View
            view.Dock = DockStyle.Top
            form.Controls.Add(view)
            If visible Then
                form.Show()
                For index = 1 To 10
                    Application.DoEvents()
                    Thread.Sleep(50)
                Next
            Else
                view.CreateControl()
                form.PerformLayout()
            End If
            Using bitmap As New Bitmap(view.Width, view.Height)
                view.DrawToBitmap(bitmap, New Rectangle(Point.Empty, bitmap.Size))
                Dim outputPath = Path.Combine(AppContext.BaseDirectory, If(visible, "quality-panel-visible.png", "quality-panel.png"))
                bitmap.Save(outputPath, Imaging.ImageFormat.Png)
                Console.WriteLine("RENDER: " & outputPath)
            End Using
        End Using
    End Sub

    Private Sub TestPluginDiscoveryContract()
        Dim assembly = GetType(AbAv1Runner).Assembly
        IsTrue(Not assembly.GetReferencedAssemblies().Any(Function(item) item.Name.Equals("LakeUI", StringComparison.OrdinalIgnoreCase)),
               "plugin does not link to the host's UI implementation")
        Dim pluginTypes = assembly.GetTypes().Where(
            Function(candidate) candidate.IsClass AndAlso
                Not candidate.IsAbstract AndAlso
                GetType(IExtFFmpegFreeUIPlugin).IsAssignableFrom(candidate)).ToArray()
        Equal(1, pluginTypes.Length, "single Ext plugin entry")

        Dim plugin = DirectCast(Activator.CreateInstance(pluginTypes(0)), IExtFFmpegFreeUIPlugin)
        Equal("ffmpegfreeui.ext.ab-av1", plugin.Id, "stable plugin ID")
        Equal("AB-AV1", plugin.DisplayName, "plugin display name")
        IsTrue(
            Path.GetFileName(assembly.Location).EndsWith(".3fui.dll", StringComparison.OrdinalIgnoreCase),
            "plugin assembly suffix")
    End Sub

    Private Sub TestPluginMetadata()
        Const resourceName As String = "plugin-metadata.json"
        Const repository As String = "https://github.com/SteveYu000/FFmpegFreeUI-Ext-Plugins"
        Dim assembly = GetType(AbAv1Plugin).Assembly
        IsTrue(assembly.GetManifestResourceNames().Contains(resourceName, StringComparer.Ordinal),
               "plugin metadata uses the exact host resource name")

        Using stream = assembly.GetManifestResourceStream(resourceName),
              metadata = JsonDocument.Parse(stream)
            Dim authors = metadata.RootElement.GetProperty("authors")
            Equal(1, authors.GetArrayLength(), "plugin author count")
            Equal("SteveYu000", authors(0).GetString(), "plugin author")

            Dim contact = metadata.RootElement.GetProperty("contact")
            AssertContactUrl(contact, "homepage", repository)
            AssertContactUrl(contact, "issues", repository & "/issues")
            AssertContactUrl(contact, "download", repository & "/releases?q=ab-av1")
        End Using
    End Sub

    Private Sub AssertContactUrl(contact As JsonElement, field As String, expected As String)
        Dim value = contact.GetProperty(field).GetString()
        Dim url As Uri = Nothing
        IsTrue(Uri.TryCreate(value, UriKind.Absolute, url) AndAlso url.Scheme = Uri.UriSchemeHttps,
               $"plugin {field} is an absolute HTTPS URL")
        Equal(expected, value, $"plugin {field} URL")
    End Sub

    Private Async Function TestPluginRegistrationAndPipelineAsync() As Task
        Dim host As New FakeHost()
        Dim plugin As New AbAv1Plugin()
        plugin.Initialize(host)

        Equal(1, host.UiRegistry.ChoiceExtensions.Count, "quality choice registered")
        Equal(1, host.UiRegistry.Extensions.Count, "settings panel registered")
        Equal(1, host.PresetOverviewRegistry.RowProviders.Count, "preset overview provider registered")
        Equal(2, host.PipelineRegistry.Handlers.Count, "capture sanitizer and search pipeline registered")
        Equal(1, host.CommandRegistry.StepProviders.Count, "command preview provider registered")

        Dim settingsExtension = host.UiRegistry.Extensions.Single(
            Function(extension) extension.Id = "target-vmaf-settings")
        Equal(
            ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityAfterGlobal,
            settingsExtension.AnchorId,
            "settings panel anchor")
        Equal(ExtFFmpegFreeUIPluginResources.ParametersVideoQualityFields, settingsExtension.ResourceId,
              "settings panel declares native field visibility changes")
        Equal(ExtPluginResourceAccess.OrderedTransform, settingsExtension.ResourceAccess, "no exclusive replacement")
        Equal(1, host.Insertions.Entries.Count, "one sample button registered by the SDK")
        Dim sampleExtension = host.Insertions.Entries.Single()
        Equal("sample-encode", sampleExtension.Id, "stable sample extension id")
        Dim sampleContext As New FakeUiContext()
        Using sampleButton = sampleExtension.CreateControl.Invoke(sampleContext)
            IsTrue(sampleButton.Parent Is Nothing, "SDK receives an unmounted sample button")
            Equal("AbAv1SampleEncodeButton", sampleButton.Name, "sample button identity")
            IsTrue(sampleButton.Visible, "sample encoding remains available in native CRF mode")
            ClickTestButton(host.Factory.Controls.OfType(Of IExtButton)().Single(Function(button) button.Control Is sampleButton))
            IsTrue(sampleContext.Surface.Detail.IsCurrent, "sample button opens its parameter page")
        End Using
        IsTrue(sampleContext.Surface.Detail.IsDisposed, "removing the sample button releases its navigation handle")
        Equal(
            "target-vmaf-overview",
            host.PresetOverviewRegistry.RowProviders.Single().Id,
            "native preset overview provider ID")

        Dim choice = host.UiRegistry.ChoiceExtensions.Single()
        Equal(
            ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode,
            choice.AnchorId,
            "quality choice anchor")
        Equal(
            ExtFFmpegFreeUIUiChoices.VideoQualityCrf,
            choice.NativeFallbackChoiceId,
            "quality choice native fallback")
        Equal("使用目标分数（ab-av1）", choice.DisplayText, "generic target-score choice text")
        Equal(0, choice.ValueOverrides.Count, "native parameter values remain intact")
        IsTrue(choice.DisabledAnchors.ToHashSet().SetEquals({
            ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityParameterName,
            ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityValue}),
            "the host disables both native editors only while target mode is active")

        Dim choiceContext As New FakeChoiceContext With {
            .StateJson = New AbAv1PluginState With {.Enabled = False}.Serialize()
        }
        choice.SelectionChanged.Invoke(choiceContext, True)
        IsTrue(AbAv1PluginState.Deserialize(choiceContext.StateJson).Enabled, "choice state persisted")
        IsTrue(choice.RestoreSelection.Invoke(choiceContext), "choice restored from preset state")
        Equal(0, choiceContext.RefreshCount, "choice callback avoids duplicate host refresh")

        Dim settingsContext As New FakeUiContext With {.StateJson = choiceContext.StateJson}
        Dim settingsControl = settingsExtension.CreateControl.Invoke(settingsContext)
        IsTrue(settingsControl.Visible, "target mode mounts the SDK settings layout")
        IsTrue(Not settingsContext.NativeMetric.Visible AndAlso Not settingsContext.NativeValue.Visible, "target mode hides native quality fields")
        Dim targetEditor = host.Factory.Controls.OfType(Of IExtTextBox)().Single(
            Function(editor) editor.Control.Name = "AbAv1TargetScore")
        targetEditor.Text = "94"
        Equal(94.0, AbAv1PluginState.Deserialize(settingsContext.StateJson).TargetVmaf,
              "target score updates state used by overview refresh")
        choice.SelectionChanged.Invoke(choiceContext, False)
        IsTrue(Not settingsControl.Visible, "native mode hides only the target settings")
        IsTrue(settingsContext.NativeMetric.Visible AndAlso settingsContext.NativeValue.Visible, "native quality inputs restored on mode change")
        settingsExtension.Cleanup.Invoke(settingsContext)
        IsTrue(settingsControl.IsDisposed, "settings panel cleanup")
        Equal("-crf", settingsContext.NativeMetric.Text, "cleanup preserves native quality parameter")
        Equal("31", settingsContext.NativeValue.Text, "cleanup preserves native CRF value")

        Dim commandProvider = host.CommandRegistry.StepProviders.Single()
        Dim previewState As New AbAv1PluginState With {
            .Enabled = True,
            .TargetVmaf = 96.5,
            .MinCrf = 10,
            .MaxCrf = 42,
            .Samples = 4,
            .SampleDuration = "15s",
            .Thorough = True,
            .VmafModel = "vmaf_v0.6.1"
        }
        Dim previewContext As New ExtPluginCommandContext With {
            .IsPreview = True,
            .PluginId = AbAv1Plugin.PluginId,
            .PluginStateJson = previewState.Serialize(),
            .PresetJson = CreateMinimalPresetJson()
        }
        commandProvider.Callback.Invoke(previewContext)
        Equal(1, previewContext.Steps.Count, "enabled VMAF mode contributes preview command")
        Dim previewStep = previewContext.Steps.Single()
        Equal(ExtPluginCommandStepPlacement.BeforeNative, previewStep.Placement, "ab-av1 command precedes ffmpeg")
        Equal(PluginEnvironment.AbAv1Path, previewStep.ProcessFileName, "ab-av1 command executable")
        Equal(PluginEnvironment.PluginDirectory, previewStep.WorkingDirectory, "ab-av1 command working directory")
        IsTrue(
            previewStep.Arguments.StartsWith("crf-search --input ""<输入文件>""", StringComparison.Ordinal),
            "native command template contains ab-av1 input placeholder")
        IsTrue(previewStep.Arguments.Contains("--min-vmaf 96.5", StringComparison.Ordinal), "command target VMAF")
        IsTrue(previewStep.Arguments.Contains("--min-crf 10 --max-crf 42", StringComparison.Ordinal), "command CRF range")
        IsTrue(previewStep.Arguments.Contains("--samples 4", StringComparison.Ordinal), "command samples")
        IsTrue(previewStep.Arguments.Contains("--thorough", StringComparison.Ordinal), "command thorough flag")
        IsTrue(
            previewStep.Arguments.Contains("--vmaf model=version=vmaf_v0.6.1", StringComparison.Ordinal),
            "command VMAF model")
        IsTrue(
            Not previewStep.Arguments.Contains("--stdout-format", StringComparison.Ordinal),
            "preview command stays human-readable")

        Dim xpsnrPreviewState As New AbAv1PluginState With {
            .Enabled = True,
            .Metric = QualityScoreMetric.Xpsnr,
            .TargetXpsnr = 38.5,
            .ScoreTolerance = 0.0001,
            .MinCrf = 10,
            .MaxCrf = 42,
            .SampleDuration = "15s",
            .VmafModel = "missing-model.json"
        }
        Dim xpsnrPreviewContext As New ExtPluginCommandContext With {
            .IsPreview = True,
            .PluginId = AbAv1Plugin.PluginId,
            .PluginStateJson = xpsnrPreviewState.Serialize(),
            .PresetJson = CreateMinimalPresetJson()
        }
        commandProvider.Callback.Invoke(xpsnrPreviewContext)
        Equal(1, xpsnrPreviewContext.Steps.Count, "enabled XPSNR mode contributes preview command")
        Dim xpsnrStep = xpsnrPreviewContext.Steps.Single()
        Equal("AB-AV1 XPSNR CRF 搜索", xpsnrStep.DisplayName, "XPSNR preview label")
        IsTrue(xpsnrStep.Arguments.Contains("--min-xpsnr 38.5", StringComparison.Ordinal), "command target XPSNR")
        IsTrue(xpsnrStep.Arguments.Contains("--score-tolerance 0.0001", StringComparison.Ordinal), "preview keeps fractional tolerance precision")
        IsTrue(Not xpsnrStep.Arguments.Contains("--thorough", StringComparison.Ordinal), "custom tolerance omits thorough flag")
        IsTrue(Not xpsnrStep.Arguments.Contains("--min-vmaf", StringComparison.Ordinal), "XPSNR command omits VMAF target")
        IsTrue(Not xpsnrStep.Arguments.Contains("--vmaf", StringComparison.Ordinal), "XPSNR command omits VMAF model")

        Dim incompletePreviewContext As New ExtPluginCommandContext With {
            .IsPreview = True,
            .PluginId = AbAv1Plugin.PluginId,
            .PluginStateJson = previewState.Serialize(),
            .PresetJson = New JsonObject From {
                {"预设文件版本", 6}
            }.ToJsonString()
        }
        commandProvider.Callback.Invoke(incompletePreviewContext)
        Equal(1, incompletePreviewContext.Steps.Count, "incomplete preset still contributes preview command")
        Dim incompleteStep = incompletePreviewContext.Steps.Single()
        IsTrue(
            Not incompleteStep.Arguments.Contains("--encoder", StringComparison.Ordinal),
            "empty encoder is not completed in preview")
        IsTrue(
            incompleteStep.Arguments.Contains("--min-vmaf 96.5", StringComparison.Ordinal),
            "incomplete preset retains AB-AV1 search settings")

        Dim incompatiblePreset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        incompatiblePreset("视频参数_分辨率") = "1920x1080"
        Dim fallbackPreviewContext As New ExtPluginCommandContext With {
            .IsPreview = True,
            .PluginId = AbAv1Plugin.PluginId,
            .PluginStateJson = previewState.Serialize(),
            .PresetJson = incompatiblePreset.ToJsonString()
        }
        commandProvider.Callback.Invoke(fallbackPreviewContext)
        Equal(1, fallbackPreviewContext.Steps.Count, "processing-chain mismatch still has an exact preview")
        Dim fallbackStep = fallbackPreviewContext.Steps.Single()
        IsTrue(
            fallbackStep.Arguments.Contains("--encoder libsvtav1", StringComparison.Ordinal),
            "preview retains selected encoder")
        IsTrue(
            fallbackStep.Arguments.Contains("--preset 6", StringComparison.Ordinal) AndAlso
            fallbackStep.Arguments.Contains("--pix-format yuv420p10le", StringComparison.Ordinal),
            "preview retains selected preset mappings")
        IsTrue(
            Not host.LogMessages.Any(
                Function(message) message.Contains("基础预览模板", StringComparison.Ordinal)),
            "preview does not substitute a fallback command")

        Dim actualContext As New ExtPluginCommandContext With {
            .IsPreview = False,
            .PluginStateJson = previewState.Serialize(),
            .PresetJson = CreateMinimalPresetJson()
        }
        commandProvider.Callback.Invoke(actualContext)
        Equal(0, actualContext.Steps.Count, "pipeline remains the sole actual search executor")

        previewState.Enabled = False
        Dim nativeModeContext As New ExtPluginCommandContext With {
            .IsPreview = True,
            .PluginStateJson = previewState.Serialize(),
            .PresetJson = CreateMinimalPresetJson()
        }
        commandProvider.Callback.Invoke(nativeModeContext)
        Equal(0, nativeModeContext.Steps.Count, "native quality mode omits ab-av1 command")

        Dim captureHandler = host.PipelineRegistry.Handlers.Single(
            Function(item) item.StageId = ExtFFmpegFreeUIPipelineStages.PresetAfterCapture)
        Equal(
            ExtFFmpegFreeUIPluginResources.PresetDocument,
            captureHandler.ResourceId,
            "capture sanitizer declares preset resource")
        Dim capturedPreset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        capturedPreset("视频参数_质量控制_参数名") = "XPSNR"
        capturedPreset("视频参数_质量控制_值") = "38"
        Dim captureContext As New ExtPluginPipelineContext With {
            .StageId = ExtFFmpegFreeUIPipelineStages.PresetAfterCapture,
            .PresetJson = capturedPreset.ToJsonString()
        }
        Await captureHandler.Callback(captureContext, CancellationToken.None).AsTask().ConfigureAwait(False)
        Dim sanitizedPreset = JsonNode.Parse(captureContext.PresetJson).AsObject()
        Equal(String.Empty, sanitizedPreset("视频参数_质量控制_参数名").GetValue(Of String)(), "captured metric is not emitted as FFmpeg option")
        Equal(String.Empty, sanitizedPreset("视频参数_质量控制_值").GetValue(Of String)(), "captured score is not emitted as FFmpeg value")
        IsTrue(sanitizedPreset("插件扩展数据") IsNot Nothing, "capture sanitizer retains plugin state")

        Dim nativeCapturedPreset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        nativeCapturedPreset("视频参数_质量控制_参数名") = "crf"
        nativeCapturedPreset("视频参数_质量控制_值") = "23"
        DirectCast(nativeCapturedPreset("插件扩展数据"), JsonObject)(AbAv1Plugin.PluginId) =
            JsonValue.Create(New AbAv1PluginState With {.Enabled = False}.Serialize())
        Dim nativeCaptureContext As New ExtPluginPipelineContext With {
            .StageId = ExtFFmpegFreeUIPipelineStages.PresetAfterCapture,
            .PresetJson = nativeCapturedPreset.ToJsonString()
        }
        Await captureHandler.Callback(nativeCaptureContext, CancellationToken.None).AsTask().ConfigureAwait(False)
        Dim unchangedNativePreset = JsonNode.Parse(nativeCaptureContext.PresetJson).AsObject()
        Equal("crf", unchangedNativePreset("视频参数_质量控制_参数名").GetValue(Of String)(), "native mode parameter remains untouched")
        Equal("23", unchangedNativePreset("视频参数_质量控制_值").GetValue(Of String)(), "native mode value remains untouched")

        Dim handler = host.PipelineRegistry.Handlers.Single(
            Function(item) item.StageId = ExtFFmpegFreeUIPipelineStages.TaskBeforePrepare)
        Equal(
            ExtFFmpegFreeUIPipelineStages.TaskBeforePrepare,
            handler.StageId,
            "search pipeline stage")

        Dim inputPath = Path.Combine(Path.GetTempPath(), "ffmpegfreeui-ext-ab-av1-pipeline-input.bin")
        File.WriteAllBytes(inputPath, New Byte() {0})
        Try
            Dim progressMessages As New ConcurrentQueue(Of ExtPluginPipelineProgress)()
            Dim taskResults As New ConcurrentQueue(Of ExtPluginTaskResult)()
            Dim context As New ExtPluginPipelineContext(
                Sub(value) progressMessages.Enqueue(value),
                Sub(value) taskResults.Enqueue(value)) With {
                .StageId = ExtFFmpegFreeUIPipelineStages.TaskBeforePrepare,
                .PresetJson = CreateFirstVideoStreamPresetJson(),
                .InputPath = inputPath,
                .TaskId = "pipeline-test"
            }

            Await handler.Callback(context, CancellationToken.None).AsTask().ConfigureAwait(False)

            Dim updated = JsonNode.Parse(context.PresetJson).AsObject()
            Equal(
                "28",
                updated("视频参数_质量控制_值").GetValue(Of String)(),
                "pipeline writes searched CRF")
            IsTrue(
                taskResults.Any(Function(item) item.Key = "search.crf" AndAlso item.Value = "28"),
                "pipeline reports CRF result")
            IsTrue(
                taskResults.Any(Function(item) item.Key = "search.vmaf" AndAlso item.Value = "95.2"),
                "pipeline reports VMAF result")
            IsTrue(
                progressMessages.Any(Function(item) item.Fraction.HasValue AndAlso item.Fraction.Value = 1),
                "pipeline reports completion")
            IsTrue(updated("插件扩展数据") IsNot Nothing, "pipeline retains extension state")
            Equal("0:v:0", updated("流控制_将视频参数应用于指定流")(0).GetValue(Of String)(),
                  "pipeline keeps explicit video mapping after the single-video check")

            Dim xpsnrPreset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
            DirectCast(xpsnrPreset("插件扩展数据"), JsonObject)(AbAv1Plugin.PluginId) =
                JsonValue.Create(New AbAv1PluginState With {
                    .Enabled = True,
                    .Metric = QualityScoreMetric.Xpsnr,
                    .TargetXpsnr = 38.5
                }.Serialize())
            Dim xpsnrResults As New ConcurrentQueue(Of ExtPluginTaskResult)()
            Dim xpsnrProgress As New ConcurrentQueue(Of ExtPluginPipelineProgress)()
            Dim xpsnrPipelineContext As New ExtPluginPipelineContext(
                Sub(value) xpsnrProgress.Enqueue(value),
                Sub(value) xpsnrResults.Enqueue(value)) With {
                .StageId = ExtFFmpegFreeUIPipelineStages.TaskBeforePrepare,
                .PresetJson = xpsnrPreset.ToJsonString(),
                .InputPath = inputPath,
                .TaskId = "pipeline-xpsnr-test"
            }
            Await handler.Callback(xpsnrPipelineContext, CancellationToken.None).AsTask().ConfigureAwait(False)
            IsTrue(
                xpsnrResults.Any(Function(item) item.Key = "search.xpsnr" AndAlso item.Value = "38.2"),
                "pipeline reports XPSNR result")
            IsTrue(
                xpsnrProgress.Any(Function(item) item.Message.Contains("XPSNR", StringComparison.Ordinal)),
                "pipeline progress names selected metric")
        Finally
            Try
                If File.Exists(inputPath) Then File.Delete(inputPath)
            Catch
            End Try
        End Try
    End Function

    Private Sub TestCommandLineTokenizer()
        Dim tokens = CommandLineTokenizer.Tokenize(
            "-svtav1-params ""tune=0:keyint=240"" -metadata ""title=hello world""")
        Equal(4, tokens.Count, "token count")
        Equal("-svtav1-params", tokens(0), "first option")
        Equal("tune=0:keyint=240", tokens(1), "quoted SVT value")
        Equal("title=hello world", tokens(3), "quoted metadata value")
    End Sub

    Private Sub TestPresetMappingAndCrfWriteBack()
        Dim preset As New JsonObject()
        preset("预设文件版本") = 6
        preset("视频参数_编码器_具体编码") = "libsvtav1"
        preset("视频参数_编码器_编码预设") = "6"
        preset("视频参数_色彩管理_像素格式") = "yuv420p10le"
        preset("输出容器") = "mkv"
        preset("视频参数_质量控制_进阶参数集") =
            "-svtav1-params keyint=8s:scd=1:tune=0:crf=31:input-depth=10:preset=4"
        preset("自定义参数_视频参数") = "-tile-columns 2"
        preset("插件扩展数据") = New JsonObject From {
            {"ffmpegfreeui.ext.ab-av1", JsonValue.Create("{""Enabled"":true}")}
        }
        Dim presetJson = preset.ToJsonString()

        Dim profile = PresetProfile.LoadJson(presetJson)
        Dim inputPath = Path.Combine(Path.GetTempPath(), "ffmpegfreeui-ext-ab-av1-test-input.bin")
        File.WriteAllBytes(inputPath, New Byte() {0})
        Try
            Dim settings As New SearchSettings With {
                .TargetScore = 96.5,
                .MinCrf = 10,
                .MaxCrf = 50,
                .Samples = 4,
                .SampleDuration = "15s",
                .Thorough = True,
                .VmafModel = "vmaf_v0.6.1"
            }
            Dim arguments = profile.BuildSearchArguments(inputPath, settings, jsonOutput:=True)
            ContainsPair(arguments, "--encoder", "libsvtav1")
            ContainsPair(arguments, "--preset", "4")
            ContainsPair(arguments, "--pix-format", "yuv420p10le")
            ContainsPair(arguments, "--keyint", "8s")
            ContainsPair(arguments, "--scd", "true")
            ContainsPair(arguments, "--svt", "tune=0")
            DoesNotContainPair(arguments, "--svt", "keyint=8s")
            DoesNotContainPair(arguments, "--svt", "scd=1")
            DoesNotContainPair(arguments, "--svt", "crf=31")
            DoesNotContainPair(arguments, "--svt", "input-depth=10")
            DoesNotContainPair(arguments, "--svt", "preset=4")
            Equal(1, arguments.Where(Function(argument) argument = "--preset").Count(), "one effective preset argument")
            Equal(1, arguments.Where(Function(argument) argument = "--keyint").Count(), "one keyint argument")
            Equal(1, arguments.Where(Function(argument) argument = "--scd").Count(), "one SCD argument")
            Equal(2, profile.SearchOwnedArgumentCount, "CRF and input depth remain final-encode-only")
            ContainsPair(arguments, "--enc", "tile-columns=2")
            ContainsPair(arguments, "--min-vmaf", "96.5")
            ContainsPair(arguments, "--samples", "4")
            ContainsPair(arguments, "--sample-duration", "15s")
            ContainsPair(arguments, "--vmaf", "model=version=vmaf_v0.6.1")
            ContainsPair(arguments, "--stdout-format", "json")
            IsTrue(arguments.Contains("--thorough"), "thorough flag")
            IsTrue(Not arguments.Contains("--crf-increment"), "ab-av1 keeps encoder-specific search precision")

            Dim xpsnrSettings As New SearchSettings With {
                .Metric = QualityScoreMetric.Xpsnr,
                .TargetScore = -1.25,
                .MinCrf = 10,
                .MaxCrf = 50,
                .SampleDuration = "15s",
                .VmafModel = "missing-model.json"
            }
            Dim xpsnrArguments = profile.BuildSearchArgumentTemplate(xpsnrSettings)
            ContainsPair(xpsnrArguments, "--min-xpsnr", "-1.25")
            IsTrue(Not xpsnrArguments.Contains("--min-vmaf"), "XPSNR search does not send VMAF target")
            IsTrue(Not xpsnrArguments.Contains("--vmaf"), "XPSNR search ignores stored VMAF model")

            Dim updated = JsonNode.Parse(profile.ApplyCrf(27.5)).AsObject()
            Equal(1, updated("视频参数_比特率_控制方式").GetValue(Of Integer)(), "native CRF mode")
            Equal("crf", updated("视频参数_质量控制_参数名").GetValue(Of String)(), "quality parameter")
            Equal("27.5", updated("视频参数_质量控制_值").GetValue(Of String)(), "quality value")
            Dim advanced = updated("视频参数_质量控制_进阶参数集").GetValue(Of String)()
            IsTrue(advanced.Contains("crf=31", StringComparison.Ordinal), "user advanced arguments remain unchanged")
            IsTrue(advanced.Contains("keyint=8s", StringComparison.Ordinal), "dedicated search mapping does not rewrite preset")
            IsTrue(advanced.Contains("input-depth=10", StringComparison.Ordinal), "search-only omission does not rewrite preset")
            IsTrue(updated("插件扩展数据") IsNot Nothing, "plugin state retained")
        Finally
            File.Delete(inputPath)
        End Try
    End Sub

    Private Sub TestMultipleEncoderMappingAndExactPassThrough()
        Dim settings As New SearchSettings With {
            .TargetScore = 95,
            .MinCrf = 5,
            .MaxCrf = 55,
            .SampleDuration = "20s"
        }

        Dim emptyPreset As New JsonObject From {
            {"预设文件版本", 6}
        }
        Dim emptyArguments = PresetProfile.LoadJson(emptyPreset.ToJsonString()).
            BuildSearchArgumentTemplate(settings)
        IsTrue(Not emptyArguments.Contains("--encoder"), "missing encoder is passed through as missing")

        Dim x265Preset As New JsonObject From {
            {"预设文件版本", 6},
            {"视频参数_编码器_具体编码", "libx265"},
            {"视频参数_编码器_编码预设", "slow"},
            {"视频参数_编码器_配置文件", "main10"},
            {"视频参数_编码器_场景优化", "grain"},
            {"视频参数_编码器_threads", "12"},
            {"视频参数_色彩管理_像素格式", "p010le"},
            {"视频参数_质量控制_进阶参数集", "-x265-params aq-mode=3:rd=4 -crf 23 -preset placebo"},
            {"自定义参数_视频参数", "-metadata ""title=user value"" -unknown-option value"},
            {"输出容器", "mkv"}
        }
        Dim x265Profile = PresetProfile.LoadJson(x265Preset.ToJsonString())
        Dim x265Arguments = x265Profile.BuildSearchArgumentTemplate(settings)
        ContainsPair(x265Arguments, "--encoder", "libx265")
        ContainsPair(x265Arguments, "--pix-format", "p010le")
        ContainsPair(x265Arguments, "--enc", "profile:v=main10")
        ContainsPair(x265Arguments, "--enc", "tune=grain")
        ContainsPair(x265Arguments, "--enc", "threads=12")
        ContainsPair(x265Arguments, "--enc", "x265-params=aq-mode=3:rd=4")
        ContainsPair(x265Arguments, "--preset", "placebo")
        DoesNotContainPair(x265Arguments, "--enc", "crf=23")
        DoesNotContainPair(x265Arguments, "--enc", "preset=placebo")
        Equal(1, x265Arguments.Where(Function(argument) argument = "--preset").Count(), "manual preset replaces structured preset once")
        Equal(1, x265Profile.SearchOwnedArgumentCount, "manual CRF remains final-encode-only")
        ContainsPair(x265Arguments, "--enc", "metadata=title=user value")
        ContainsPair(x265Arguments, "--enc", "unknown-option=value")

        Dim foreignSvtPreset = DirectCast(x265Preset.DeepClone(), JsonObject)
        foreignSvtPreset("视频参数_质量控制_进阶参数集") = "-svtav1-params tune=0:keyint=8s"
        Dim foreignSvtArguments = PresetProfile.LoadJson(foreignSvtPreset.ToJsonString()).
            BuildSearchArgumentTemplate(settings)
        ContainsPair(foreignSvtArguments, "--enc", "svtav1-params=tune=0:keyint=8s")
        IsTrue(Not foreignSvtArguments.Contains("--svt"), "SVT syntax is not invented for another encoder")

        Dim nvencPreset As New JsonObject From {
            {"预设文件版本", 6},
            {"视频参数_编码器_具体编码", "av1_nvenc"},
            {"视频参数_编码器_编码预设", "p7"},
            {"视频参数_编码器_场景优化", "uhq"},
            {"视频参数_编码器_gpu", "1"},
            {"解码参数_解码器", "cuda"},
            {"解码参数_解码数据格式", "cuda"}
        }
        Dim nvencProfile = PresetProfile.LoadJson(nvencPreset.ToJsonString())
        Dim nvencArguments = nvencProfile.BuildSearchArgumentTemplate(settings)
        ContainsPair(nvencArguments, "--encoder", "av1_nvenc")
        ContainsPair(nvencArguments, "--preset", "p7")
        ContainsPair(nvencArguments, "--enc", "tune=uhq")
        ContainsPair(nvencArguments, "--enc", "gpu=1")
        ContainsPair(nvencArguments, "--enc-input", "hwaccel=cuda")
        ContainsPair(nvencArguments, "--enc-input", "hwaccel_output_format=cuda")
        Dim nvencUpdated = JsonNode.Parse(nvencProfile.ApplyCrf(34)).AsObject()
        Equal("cq", nvencUpdated("视频参数_质量控制_参数名").GetValue(Of String)(), "NVENC quality mapping")
        Equal("av1_nvenc", nvencUpdated("视频参数_编码器_具体编码").GetValue(Of String)(), "selected encoder unchanged")

        Dim amfPreset = DirectCast(nvencPreset.DeepClone(), JsonObject)
        amfPreset("视频参数_编码器_具体编码") = "av1_amf"
        amfPreset("视频参数_编码器_编码预设") = "high_quality"
        amfPreset("视频参数_编码器_场景优化") = "transcoding"
        Dim amfArguments = PresetProfile.LoadJson(amfPreset.ToJsonString()).
            BuildSearchArgumentTemplate(settings)
        ContainsPair(amfArguments, "--encoder", "av1_amf")
        ContainsPair(amfArguments, "--enc", "quality=high_quality")
        ContainsPair(amfArguments, "--enc", "usage=transcoding")
        IsTrue(Not amfArguments.Contains("--preset"), "AMF quality field is not relabeled as preset")

        Equal("global_quality", PresetProfile.GetNativeQualityParameterName("av1_qsv"), "QSV quality mapping")
        Equal("q", PresetProfile.GetNativeQualityParameterName("hevc_vaapi"), "VAAPI quality mapping")
        Equal("qp", PresetProfile.GetNativeQualityParameterName("av1_vulkan"), "Vulkan quality mapping")
        Equal("q:v", PresetProfile.GetNativeQualityParameterName("hevc_videotoolbox"), "VideoToolbox quality mapping")
        Equal("crf", PresetProfile.GetNativeQualityParameterName("user_encoder"), "unknown encoder follows ab-av1 default")
    End Sub

    Private Sub TestAbAv1ReservedArgumentMapping()
        Dim settings As New SearchSettings With {
            .TargetScore = 95,
            .MinCrf = 5,
            .MaxCrf = 55,
            .SampleDuration = "20s"
        }
        Dim preset As New JsonObject From {
            {"预设文件版本", 6},
            {"视频参数_编码器_具体编码", "libsvtav1"},
            {"视频参数_编码器_编码预设", "6"},
            {"视频参数_色彩管理_像素格式", "yuv420p10le"},
            {"自定义参数_视频滤镜", "crop=1280:720"},
            {"视频参数_质量控制_进阶参数集",
                "-preset=slow -pix_fmt=yuv420p -vf ""scale=640:-2"" -c:v=libx264 -crf=23 -y -metadata ""title=kept"""}
        }

        Dim profile = PresetProfile.LoadJson(preset.ToJsonString())
        Dim arguments = profile.BuildSearchArgumentTemplate(settings)

        ContainsPair(arguments, "--encoder", "libx264")
        ContainsPair(arguments, "--preset", "slow")
        ContainsPair(arguments, "--pix-format", "yuv420p")
        ContainsPair(arguments, "--vfilter", "scale=640:-2")
        ContainsPair(arguments, "--enc", "metadata=title=kept")
        DoesNotContainPair(arguments, "--enc", "preset=slow")
        DoesNotContainPair(arguments, "--enc", "pix_fmt=yuv420p")
        DoesNotContainPair(arguments, "--enc", "vf=scale=640:-2")
        DoesNotContainPair(arguments, "--enc", "c:v=libx264")
        DoesNotContainPair(arguments, "--enc", "crf=23")
        IsTrue(Not arguments.Contains("y"), "overwrite flag is not duplicated into search samples")
        Equal(1, arguments.Where(Function(argument) argument = "--encoder").Count(), "one effective encoder argument")
        Equal(1, arguments.Where(Function(argument) argument = "--preset").Count(), "one effective generic preset argument")
        Equal(1, arguments.Where(Function(argument) argument = "--pix-format").Count(), "one effective pixel format argument")
        Equal(1, arguments.Where(Function(argument) argument = "--vfilter").Count(), "one effective video filter argument")
        Equal(2, profile.SearchOwnedArgumentCount, "manual CRF and overwrite flag remain final-encode-only")

        For Each encoderAlias In {"c:v", "c:v:0", "codec:v", "codec:v:0", "vcodec"}
            Dim aliasPreset = DirectCast(preset.DeepClone(), JsonObject)
            aliasPreset("视频参数_质量控制_进阶参数集") = $"-{encoderAlias} libx265"
            Dim aliasArguments = PresetProfile.LoadJson(aliasPreset.ToJsonString()).
                BuildSearchArgumentTemplate(settings)
            ContainsPair(aliasArguments, "--encoder", "libx265")
            DoesNotContainPair(aliasArguments, "--enc", encoderAlias & "=libx265")
        Next

        For Each filterAlias In {"vf", "filter:v"}
            Dim aliasPreset = DirectCast(preset.DeepClone(), JsonObject)
            aliasPreset("视频参数_质量控制_进阶参数集") = $"-{filterAlias} scale=320:-2"
            Dim aliasArguments = PresetProfile.LoadJson(aliasPreset.ToJsonString()).
                BuildSearchArgumentTemplate(settings)
            ContainsPair(aliasArguments, "--vfilter", "scale=320:-2")
            DoesNotContainPair(aliasArguments, "--enc", filterAlias & "=scale=320:-2")
        Next

        Dim searchOwnedCases = New (Command As String, EncValue As String)() {
            ("-crf 23", "crf=23"),
            ("-i other.mkv", "i=other.mkv"),
            ("-y", "y"),
            ("-n", "n"),
            ("-c:a aac", "c:a=aac"),
            ("-codec:a aac", "codec:a=aac"),
            ("-acodec aac", "acodec=aac")
        }
        For Each testCase In searchOwnedCases
            Dim ownedPreset = DirectCast(preset.DeepClone(), JsonObject)
            ownedPreset("视频参数_质量控制_进阶参数集") = testCase.Command
            Dim ownedProfile = PresetProfile.LoadJson(ownedPreset.ToJsonString())
            Dim ownedArguments = ownedProfile.BuildSearchArgumentTemplate(settings)
            DoesNotContainPair(ownedArguments, "--enc", testCase.EncValue)
            Equal(1, ownedProfile.SearchOwnedArgumentCount, "reserved search-only argument: " & testCase.Command)
        Next

        Dim inputPixelPreset = DirectCast(preset.DeepClone(), JsonObject)
        inputPixelPreset("视频参数_质量控制_进阶参数集") = ""
        inputPixelPreset("解码参数_指定硬件的参数名") = "-pix_fmt"
        inputPixelPreset("解码参数_指定硬件的参数") = "yuv420p"
        Dim inputPixelArguments = PresetProfile.LoadJson(inputPixelPreset.ToJsonString()).
            BuildSearchArgumentTemplate(settings)
        ContainsPair(inputPixelArguments, "--pix-format", "yuv420p")
        DoesNotContainPair(inputPixelArguments, "--enc-input", "pix_fmt=yuv420p")

        Dim inputCrfPreset = DirectCast(inputPixelPreset.DeepClone(), JsonObject)
        inputCrfPreset("解码参数_指定硬件的参数名") = "-crf"
        inputCrfPreset("解码参数_指定硬件的参数") = "22"
        Dim inputCrfProfile = PresetProfile.LoadJson(inputCrfPreset.ToJsonString())
        Dim inputCrfArguments = inputCrfProfile.BuildSearchArgumentTemplate(settings)
        DoesNotContainPair(inputCrfArguments, "--enc-input", "crf=22")
        Equal(1, inputCrfProfile.SearchOwnedArgumentCount, "input CRF remains final-encode-only")
    End Sub

    Private Sub TestVmafModelArguments()
        Equal(
            "model=version=vmaf_v0.6.1",
            PresetProfile.BuildVmafModelArgument("vmaf_v0.6.1"),
            "built-in VMAF model")
        Equal(String.Empty, PresetProfile.BuildVmafModelArgument(String.Empty), "automatic VMAF model")
    End Sub

    Private Sub TestVmafModelHelpParser()
        Dim help = "  model <string> model config (default ""version=vmaf_v0.6.1|version=vmaf_4k_v0.6.1"")"
        Dim models = VmafModelScanner.ParseModelsFromFilterHelp(help)
        Equal(2, models.Count, "model count")
        Equal("vmaf_v0.6.1", models(0), "default model")
        Equal("vmaf_4k_v0.6.1", models(1), "4K model")
    End Sub

    Private Function CreateFirstVideoStreamPresetJson() As String
        Dim preset = JsonNode.Parse(CreateMinimalPresetJson()).AsObject()
        preset("流控制_将视频参数应用于指定流") = New JsonArray(JsonValue.Create("0:v:0"))
        preset("流控制_将音频参数应用于指定流") = New JsonArray(JsonValue.Create("0:a:1"))
        preset("流控制_将字幕参数应用于指定流") = New JsonArray(JsonValue.Create("0:s:0"))
        Return preset.ToJsonString()
    End Function

    Private Async Function TestSingleVideoStreamSelectionAsync() As Task
        Dim directory = Path.Combine(Path.GetTempPath(), "ab-av1-video-stream-check-" & Guid.NewGuid().ToString("N"))
        IO.Directory.CreateDirectory(directory)
        Dim files As New List(Of String)()
        Try
            Dim failures As New Dictionary(Of String, String) From {
                {"two-videos.bin", "2 条视频流"}, {"no-video.bin", "0 条视频流"},
                {"invalid-probe.bin", "有效 JSON"}, {"missing-streams.bin", "有效的视频流列表"},
                {"missing-index.bin", "视频流信息不完整"}, {"failed-probe.bin", "退出码 7"}
            }
            For Each name In failures.Keys.Concat({"single.bin", "waiting-probe.bin"})
                Dim filePath = Path.Combine(directory, name)
                File.WriteAllBytes(filePath, {CByte(0)})
                files.Add(filePath)
            Next

            Dim json = CreateFirstVideoStreamPresetJson()
            Dim profile = PresetProfile.LoadJson(json)
            For Each metric In {QualityScoreMetric.Vmaf, QualityScoreMetric.Xpsnr}
                Dim result = Await New AbAv1Runner().SearchAsync(profile, Path.Combine(directory, "single.bin"),
                    New SearchSettings With {.Metric = metric, .TargetScore = 38}, Nothing,
                    CancellationToken.None).ConfigureAwait(False)
                Equal(28.0, result.Crf, "single-video explicit map allows CRF search for " & metric.ToString())
                Dim sampleResult = Await New AbAv1Runner().SampleEncodeAsync(profile, Path.Combine(directory, "single.bin"),
                    New SampleEncodeSettings With {.Metric = metric, .Crf = 24}, Nothing,
                    CancellationToken.None).ConfigureAwait(False)
                Equal(24.0, sampleResult.Crf, "single-video explicit map allows sample encoding for " & metric.ToString())
            Next

            Dim updated = JsonNode.Parse(profile.ApplyCrf(28)).AsObject()
            For Each field In {"流控制_将视频参数应用于指定流", "流控制_将音频参数应用于指定流", "流控制_将字幕参数应用于指定流"}
                Equal(JsonNode.Parse(json)(field).ToJsonString(), updated(field).ToJsonString(),
                      "CRF writeback preserves original stream selection: " & field)
            Next

            For Each failure In failures
                For Each sampleMode In {False, True}
                    Dim runner As New AbAv1Runner()
                    Dim rejected = False
                    Try
                        If sampleMode Then
                            Await runner.SampleEncodeAsync(profile, Path.Combine(directory, failure.Key),
                                New SampleEncodeSettings(), Nothing, CancellationToken.None).ConfigureAwait(False)
                        Else
                            Await runner.SearchAsync(profile, Path.Combine(directory, failure.Key),
                                New SearchSettings(), Nothing, CancellationToken.None).ConfigureAwait(False)
                        End If
                    Catch ex As Exception When TypeOf ex Is PresetCompatibilityException OrElse TypeOf ex Is InvalidDataException
                        rejected = True
                        IsTrue(ex.Message.Contains(failure.Value, StringComparison.Ordinal),
                               "input rejection explains the probe result: " & failure.Key)
                    End Try
                    IsTrue(rejected, "unsafe or unconfirmed selection is rejected before search/sample: " & failure.Key)
                    Equal(String.Empty, runner.CurrentCommandLine, "ab-av1 is not started after a failed input check")
                Next
            Next

            Dim subsequent = Await New AbAv1Runner().SearchAsync(profile, Path.Combine(directory, "single.bin"),
                New SearchSettings(), Nothing, CancellationToken.None).ConfigureAwait(False)
            Equal(28.0, subsequent.Crf, "a previous multi-video rejection does not affect the next single-video input")

            Dim noMapResult = Await New AbAv1Runner().SearchAsync(PresetProfile.LoadJson(CreateMinimalPresetJson()),
                Path.Combine(directory, "failed-probe.bin"), New SearchSettings(), Nothing,
                CancellationToken.None).ConfigureAwait(False)
            Equal(28.0, noMapResult.Crf, "presets without explicit video selection do not require ffprobe")

            For Each selections As String() In {New String() {"0:v:1"}, New String() {"1:v:0"},
                                                New String() {"0:v"}, New String() {"0:v:0", "0:v:1"}}
                Dim preset = JsonNode.Parse(json).AsObject()
                preset("流控制_将视频参数应用于指定流") = New JsonArray(selections.Select(Function(value) DirectCast(JsonValue.Create(value), JsonNode)).ToArray())
                Dim rejected = False
                Try
                    PresetProfile.LoadJson(preset.ToJsonString())
                Catch ex As PresetCompatibilityException
                    rejected = True
                End Try
                IsTrue(rejected, "other video selections remain unsupported: " & String.Join(",", selections))
            Next

            Dim incompatible = JsonNode.Parse(json).AsObject()
            incompatible("视频参数_帧速率") = "30"
            Dim processingRejected = False
            Try
                PresetProfile.LoadJson(incompatible.ToJsonString())
            Catch ex As PresetCompatibilityException
                processingRejected = ex.Message.Contains("帧率转换", StringComparison.Ordinal)
            End Try
            IsTrue(processingRejected, "allowing 0:v:0 does not bypass other processing-chain checks")

            Using cancellation As New CancellationTokenSource(TimeSpan.FromMilliseconds(350))
                Dim timer = Stopwatch.StartNew()
                Dim canceled = False
                Try
                    Await profile.ValidateInputAsync(Path.Combine(directory, "waiting-probe.bin"), cancellation.Token).ConfigureAwait(False)
                Catch ex As OperationCanceledException
                    canceled = True
                End Try
                IsTrue(canceled, "canceling a video-stream probe propagates cancellation")
                IsTrue(timer.Elapsed < TimeSpan.FromSeconds(5), "canceling a video-stream probe returns promptly")
            End Using
        Finally
            For Each filePath In files
                File.Delete(filePath)
            Next
            IO.Directory.Delete(directory)
        End Try
    End Function

    Private Async Function TestAbAv1RunnerProcessIntegrationAsync() As Task
        Dim fakeExecutable = PluginEnvironment.AbAv1Path
        Dim inputPath = Path.Combine(Path.GetTempPath(), "ffmpegfreeui-ext-ab-av1-runner-input.bin")
        If Not File.Exists(fakeExecutable) Then
            Throw New FileNotFoundException("Fake ab-av1 test executable was not copied", fakeExecutable)
        End If
        File.WriteAllBytes(inputPath, New Byte() {0})

        Try
            Dim profile = PresetProfile.LoadJson(CreateMinimalPresetJson())
            Dim settings As New SearchSettings With {
                .TargetScore = 95,
                .MinCrf = 5,
                .MaxCrf = 55,
                .SampleDuration = "20s"
            }
            Dim messages As New ConcurrentQueue(Of SearchProgress)()
            Dim runner As New AbAv1Runner()
            Dim result = Await runner.SearchAsync(
                profile,
                inputPath,
                settings,
                New InlineProgress(Of SearchProgress)(
                    Sub(value)
                        messages.Enqueue(value)
                    End Sub),
                CancellationToken.None).ConfigureAwait(False)

            Equal(28.0, result.Crf, "JSON runner CRF")
            Equal(QualityScoreMetric.Vmaf, result.Metric, "JSON runner VMAF metric")
            Equal(95.2, result.Score, "JSON runner VMAF score")
            Equal(123456789L, result.PredictedEncodeSize, "JSON runner predicted bytes")
            Equal(321.5, result.PredictedEncodeSeconds, "JSON runner predicted seconds")
            IsTrue(
                messages.Any(Function(item) item.TestedCrf.HasValue AndAlso item.TestedCrf.Value = 30),
                "JSON runner progress")
            IsTrue(runner.CurrentCommandLine.Contains("crf-search", StringComparison.Ordinal), "runner command line")

            Dim xpsnrSettings As New SearchSettings With {
                .Metric = QualityScoreMetric.Xpsnr,
                .TargetScore = 38,
                .ScoreTolerance = 0,
                .MinCrf = 5,
                .MaxCrf = 55,
                .SampleDuration = "20s",
                .VmafModel = "missing-model.json"
            }
            Dim xpsnrMessages As New ConcurrentQueue(Of SearchProgress)()
            Dim xpsnrRunner As New AbAv1Runner()
            Dim xpsnrResult = Await xpsnrRunner.SearchAsync(
                profile,
                inputPath,
                xpsnrSettings,
                New InlineProgress(Of SearchProgress)(Sub(value) xpsnrMessages.Enqueue(value)),
                CancellationToken.None).ConfigureAwait(False)
            Equal(QualityScoreMetric.Xpsnr, xpsnrResult.Metric, "JSON runner XPSNR metric")
            Equal(38.2, xpsnrResult.Score, "JSON runner XPSNR score")
            IsTrue(xpsnrRunner.CurrentCommandLine.Contains("--score-tolerance 0", StringComparison.Ordinal), "CRF search forwards zero tolerance")
            IsTrue(
                xpsnrMessages.Any(
                    Function(item) item.TestedScore.HasValue AndAlso
                                   item.Metric = QualityScoreMetric.Xpsnr),
                "JSON runner XPSNR progress")

            Dim cancelSettings As New SearchSettings With {
                .TargetScore = 99.999,
                .MinCrf = 5,
                .MaxCrf = 55,
                .SampleDuration = "20s"
            }
            Using cancellation As New CancellationTokenSource(TimeSpan.FromMilliseconds(350))
                Dim timer = Diagnostics.Stopwatch.StartNew()
                Dim canceled = False
                Try
                    Await New AbAv1Runner().SearchAsync(
                        profile,
                        inputPath,
                        cancelSettings,
                        Nothing,
                        cancellation.Token).ConfigureAwait(False)
                Catch ex As OperationCanceledException
                    canceled = True
                End Try
                timer.Stop()
                IsTrue(canceled, "runner cancellation propagated")
                IsTrue(timer.Elapsed < TimeSpan.FromSeconds(5), "runner cancellation killed process promptly")
            End Using
        Finally
            Try
                If File.Exists(inputPath) Then File.Delete(inputPath)
            Catch
            End Try
        End Try
    End Function

    Private Sub TestRunDirectoryCleanup()
        Dim root = Path.Combine(PluginEnvironment.PluginDirectory, ".ab-av1-work")
        Dim orphan = Path.Combine(root, "run-" & Guid.NewGuid().ToString("N"))
        Dim recent = Path.Combine(root, "run-" & Guid.NewGuid().ToString("N"))
        Dim occupied = Path.Combine(root, "run-" & Guid.NewGuid().ToString("N"))
        Dim stale = DateTime.UtcNow.AddHours(-25)
        Directory.CreateDirectory(Path.Combine(orphan, ".ab-av1-leftover"))
        File.WriteAllText(Path.Combine(orphan, ".ab-av1-leftover", "sample"), "data")
        Directory.SetLastWriteTimeUtc(orphan, stale)
        Directory.CreateDirectory(recent)
        Directory.CreateDirectory(occupied)
        Try
            Using busy = File.Create(Path.Combine(occupied, "busy"))
                Directory.SetLastWriteTimeUtc(occupied, stale)
                Using run As New AbAv1WorkDirectory()
                    IsTrue(Not Directory.Exists(orphan), "old orphan with sample removed")
                    IsTrue(Directory.Exists(recent), "recent directory preserved")
                    IsTrue(Directory.Exists(occupied), "occupied directory preserved")
                End Using
            End Using
        Finally
            File.Delete(Path.Combine(occupied, "busy"))
            Directory.Delete(occupied)
            Directory.Delete(recent)
        End Try
    End Sub

    Private Async Function TestProcessLifecycleAsync() As Task
        For Each sample In {False, True}
            For Each outcome In {"success", "failure", "cancel"}
                Await TestRunAsync(sample, outcome).ConfigureAwait(False)
            Next
        Next
    End Function

    Private Async Function TestRunAsync(sample As Boolean, outcome As String) As Task
        Dim description = If(sample, "sample-encode ", "crf-search ") & outcome
        Dim root = Path.Combine(PluginEnvironment.PluginDirectory, ".ab-av1-work")
        Dim profile = PresetProfile.LoadJson(CreateMinimalPresetJson())
        Dim runner As New AbAv1Runner()
        Dim ready As New TaskCompletionSource(Of String())(TaskCreationOptions.RunContinuationsAsynchronously)
        Dim progress As New InlineProgress(Of SearchProgress)(
            Sub(value)
                If value.Message.StartsWith("worker|", StringComparison.Ordinal) Then ready.TrySetResult(value.Message.Split("|"c))
            End Sub)
        Dim scenario = If(outcome = "failure", "work-fail", "work-test")
        Dim inputPath = PluginEnvironment.AbAv1Path
        Using cancellation As New CancellationTokenSource(TimeSpan.FromSeconds(12))
            Dim operation As Task
            If sample Then
                operation = runner.SampleEncodeAsync(profile, inputPath, New SampleEncodeSettings With {.SampleDuration = scenario},
                                                     progress, cancellation.Token)
            Else
                operation = runner.SearchAsync(profile, inputPath, New SearchSettings With {.SampleDuration = scenario},
                                               progress, cancellation.Token)
            End If
            Try
                Dim first = Await Task.WhenAny(ready.Task, operation).ConfigureAwait(False)
                If first Is operation Then Await operation.ConfigureAwait(False)
                IsTrue(ready.Task.IsCompletedSuccessfully, description & " worker started")
                Dim info = Await ready.Task.ConfigureAwait(False)
                Dim run = info(3)
                Equal(root, Path.GetDirectoryName(run), description & " isolated working directory")
                IsTrue(Path.GetFileName(run).StartsWith("run-", StringComparison.Ordinal) AndAlso
                       Guid.TryParseExact(Path.GetFileName(run).Substring(4), "N", Nothing), description & " unique run name")
                IsTrue(File.Exists(Path.Combine(run, ".ab-av1-fake", "slice.bin")), description & " worker created sample")
                IsTrue(Not Directory.Exists(Path.Combine(PluginEnvironment.PluginDirectory, ".ab-av1-fake")), description & " clean plugin root")

                Using parent = Process.GetProcessById(Integer.Parse(info(1), CultureInfo.InvariantCulture)),
                      worker = Process.GetProcessById(Integer.Parse(info(2), CultureInfo.InvariantCulture))
                    Dim message As String = Nothing
                    IsTrue(runner.TryPause(message), description & " pause " & message)
                    IsTrue(runner.IsPaused AndAlso runner.HasActiveProcess, description & " paused")
                    '模拟 PID 已复用，错误的创建时间不能恢复正在等待 ping 的子进程。
                    Dim reused As New ProcessTreeController.SuspendedProcess(worker.Id, worker.StartTime.ToFileTimeUtc() - 1)
                    IsTrue(ProcessTreeController.TryResume({reused}, message), description & " skip reused PID")
                    File.WriteAllText(Path.Combine(run, "ping"), "")
                    Await Task.Delay(100).ConfigureAwait(False)
                    IsTrue(Not File.Exists(Path.Combine(run, "pong")), description & " worker still paused")
                    IsTrue(runner.TryResume(message), description & " resume " & message)
                    WaitForCondition(Function() File.Exists(Path.Combine(run, "pong")), description & " worker resumed")
                    IsTrue(Not runner.IsPaused, description & " resumed")

                    If outcome = "cancel" Then
                        IsTrue(runner.TryPause(message), description & " pause before cancel")
                        Directory.SetLastWriteTimeUtc(run, DateTime.UtcNow.AddHours(-25))
                        Await New AbAv1Runner().SampleEncodeAsync(profile, inputPath, New SampleEncodeSettings(),
                                                                Nothing, CancellationToken.None).ConfigureAwait(False)
                        IsTrue(File.Exists(Path.Combine(run, "ready")) AndAlso Not worker.HasExited AndAlso Not parent.HasExited,
                               description & " concurrent job leaves paused run intact")
                        cancellation.Cancel()
                    Else
                        File.WriteAllText(Path.Combine(run, "finish"), "")
                    End If

                    Dim actual = "success"
                    Try
                        Await operation.ConfigureAwait(False)
                    Catch ex As OperationCanceledException When outcome = "cancel"
                        actual = "cancel"
                    Catch ex As InvalidOperationException When ex.Message.Contains("fake worker failure", StringComparison.Ordinal)
                        actual = "failure"
                    End Try
                    Equal(outcome, actual, description & " expected result")
                    IsTrue(parent.WaitForExit(2000) AndAlso worker.WaitForExit(2000), description & " process tree exited")
                End Using
                IsTrue(Not runner.HasActiveProcess AndAlso Not runner.IsPaused, description & " state reset")
                IsTrue(Not Directory.Exists(run) AndAlso Not Directory.Exists(root), description & " removed run and empty root")
            Finally
                cancellation.Cancel()
            End Try
        End Using
    End Function

    Private Function CreateMinimalPresetJson() As String
        Dim preset As New JsonObject()
        preset("预设文件版本") = 6
        preset("视频参数_编码器_具体编码") = "libsvtav1"
        preset("视频参数_编码器_编码预设") = "6"
        preset("视频参数_色彩管理_像素格式") = "yuv420p10le"
        preset("输出容器") = "mkv"
        preset("插件扩展数据") = New JsonObject From {
            {AbAv1Plugin.PluginId, JsonValue.Create(New AbAv1PluginState With {.Enabled = True}.Serialize())}
        }
        Return preset.ToJsonString()
    End Function

    Private Sub ContainsPair(arguments As IReadOnlyList(Of String), optionName As String, value As String)
        For index = 0 To arguments.Count - 2
            If arguments(index) = optionName AndAlso arguments(index + 1) = value Then
                _assertions += 1
                Return
            End If
        Next
        Throw New InvalidOperationException($"Missing argument pair: {optionName} {value}")
    End Sub

    Private Sub DoesNotContainPair(arguments As IReadOnlyList(Of String), optionName As String, value As String)
        For index = 0 To arguments.Count - 2
            If arguments(index) = optionName AndAlso arguments(index + 1) = value Then
                Throw New InvalidOperationException($"Unexpected argument pair: {optionName} {value}")
            End If
        Next
        _assertions += 1
    End Sub

    Private Sub Equal(Of T)(expected As T, actual As T, description As String)
        If Not EqualityComparer(Of T).Default.Equals(expected, actual) Then
            Throw New InvalidOperationException(
                $"Assertion failed ({description}): expected={expected}, actual={actual}")
        End If
        _assertions += 1
    End Sub

    Private Sub IsTrue(value As Boolean, description As String)
        If Not value Then Throw New InvalidOperationException("Assertion failed: " & description)
        _assertions += 1
    End Sub

    Private NotInheritable Class FakeHost
        Implements IExtFFmpegFreeUIHost

        Public Sub New(Optional version As Version = Nothing, Optional supportInsertions As Boolean = True,
                       Optional supportFactory As Boolean = True)
            ApiVersion = If(version, New Version(2, 7, 0))
            If supportInsertions Then ParameterInsertions = Insertions
            If supportFactory Then ControlFactory = Factory
            CommandRegistry = New FakeCommandRegistry()
            PresetOverviewRegistry = New FakePresetOverviewRegistry()
            UiRegistry = New FakeUiRegistry()
            PipelineRegistry = New FakePipelineRegistry()
            Ui = UiRegistry
            Pipeline = PipelineRegistry
            PresetOverview = PresetOverviewRegistry
            Commands = CommandRegistry
        End Sub

        Public ReadOnly Property UiRegistry As FakeUiRegistry
        Public ReadOnly Property PipelineRegistry As FakePipelineRegistry
        Public ReadOnly Property PresetOverviewRegistry As FakePresetOverviewRegistry
        Public ReadOnly Property CommandRegistry As FakeCommandRegistry
        Public ReadOnly Property LogMessages As New List(Of String)()

        Public ReadOnly Property ApiVersion As Version Implements IExtFFmpegFreeUIHost.ApiVersion
        Public ReadOnly Property Factory As New TestControlFactory()
        Public ReadOnly Property Insertions As New FakeInsertions()
        Public ReadOnly Property ControlFactory As IExtPluginControlFactory Implements IExtFFmpegFreeUIHost.ControlFactory
        Public ReadOnly Property ParameterInsertions As IExtParameterInsertionRegistry Implements IExtFFmpegFreeUIHost.ParameterInsertions
        Public ReadOnly Property ContextMenus As IExtPluginContextMenuRegistry Implements IExtFFmpegFreeUIHost.ContextMenus
        Public ReadOnly Property Backdrop As IExtPluginBackdropService Implements IExtFFmpegFreeUIHost.Backdrop
        Public ReadOnly Property HostVersion As String = "test-host" Implements IExtFFmpegFreeUIHost.HostVersion
        Public ReadOnly Property Ui As IExtPluginUiRegistry Implements IExtFFmpegFreeUIHost.Ui
        Public ReadOnly Property Pipeline As IExtPluginPipelineRegistry Implements IExtFFmpegFreeUIHost.Pipeline
        Public ReadOnly Property PageEntries As IExtPluginPageEntryRegistry = Nothing Implements IExtFFmpegFreeUIHost.PageEntries
        Public ReadOnly Property EncodingQueueToolbar As IExtPluginEncodingQueueToolbarRegistry = Nothing Implements IExtFFmpegFreeUIHost.EncodingQueueToolbar
        Public ReadOnly Property PluginSettings As IExtPluginSettingsRegistry = Nothing Implements IExtFFmpegFreeUIHost.PluginSettings
        Public ReadOnly Property PresetOverview As IExtPluginPresetOverviewRegistry Implements IExtFFmpegFreeUIHost.PresetOverview
        Public ReadOnly Property Behaviors As IExtPluginBehaviorRegistry = Nothing Implements IExtFFmpegFreeUIHost.Behaviors
        Public ReadOnly Property Resources As IExtPluginResourceRegistry = Nothing Implements IExtFFmpegFreeUIHost.Resources
        Public ReadOnly Property ParameterPanel As IExtPluginParameterPanelCatalog = Nothing Implements IExtFFmpegFreeUIHost.ParameterPanel
        Public ReadOnly Property Commands As IExtPluginCommandRegistry Implements IExtFFmpegFreeUIHost.Commands

        Public Sub Log(level As ExtPluginLogLevel,
                       message As String,
                       Optional exception As Exception = Nothing) Implements IExtFFmpegFreeUIHost.Log
            LogMessages.Add(message)
        End Sub
    End Class

    Private NotInheritable Class FakeInsertions
        Implements IExtParameterInsertionRegistry

        Public ReadOnly Property Entries As New List(Of ExtPluginUiExtension)()

        Public Function GetPositions(anchorId As String) As ExtParameterPosition Implements IExtParameterInsertionRegistry.GetPositions
            If anchorId = ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode Then
                Return ExtParameterPosition.Right Or ExtParameterPosition.Below
            End If
            Return ExtParameterPosition.None
        End Function

        Public Function RegisterControl(extension As ExtPluginUiExtension,
                                        position As ExtParameterPosition,
                                        Optional preferredWidth As Integer = 0) As IDisposable Implements IExtParameterInsertionRegistry.RegisterControl
            Equal(ExtParameterPosition.Right, position, "sample button uses the SDK right-hand insertion")
            Equal(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode, extension.AnchorId, "sample button stays beside the mode selector")
            Entries.Add(extension)
            Return New NoopDisposable()
        End Function
    End Class

    Private NotInheritable Class FakeUiRegistry
        Implements IExtPluginUiRegistry

        Public ReadOnly Property Extensions As New List(Of ExtPluginUiExtension)()
        Public ReadOnly Property ChoiceExtensions As New List(Of ExtPluginUiChoiceExtension)()
        Public ReadOnly Property AvailableAnchors As IReadOnlyCollection(Of String) =
            New String() {
                ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityAfterGlobal,
                ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityParameterName,
                ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityValue
            } Implements IExtPluginUiRegistry.AvailableAnchors
        Public ReadOnly Property AvailableChoiceAnchors As IReadOnlyCollection(Of String) =
            New String() {ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode} Implements IExtPluginUiRegistry.AvailableChoiceAnchors

        Public Function Register(extension As ExtPluginUiExtension) As IDisposable Implements IExtPluginUiRegistry.Register
            Extensions.Add(extension)
            Return New NoopDisposable()
        End Function

        Public Function RegisterChoice(extension As ExtPluginUiChoiceExtension) As IDisposable Implements IExtPluginUiRegistry.RegisterChoice
            ChoiceExtensions.Add(extension)
            Return New NoopDisposable()
        End Function
    End Class

    Private NotInheritable Class FakePresetOverviewRegistry
        Implements IExtPluginPresetOverviewRegistry

        Public ReadOnly Property RowProviders As New List(Of ExtPluginPresetOverviewRowProvider)()

        Public Function RegisterRowProvider(
            provider As ExtPluginPresetOverviewRowProvider) As IDisposable Implements IExtPluginPresetOverviewRegistry.RegisterRowProvider

            RowProviders.Add(provider)
            Return New NoopDisposable()
        End Function
    End Class

    Private NotInheritable Class FakeCommandRegistry
        Implements IExtPluginCommandRegistry

        Public ReadOnly Property ParameterProviders As New List(Of ExtPluginCommandParameterProvider)()
        Public ReadOnly Property StepProviders As New List(Of ExtPluginCommandStepProvider)()

        Public Function RegisterParameterProvider(
            provider As ExtPluginCommandParameterProvider) As IDisposable Implements IExtPluginCommandRegistry.RegisterParameterProvider

            ParameterProviders.Add(provider)
            Return New NoopDisposable()
        End Function

        Public Function RegisterStepProvider(
            provider As ExtPluginCommandStepProvider) As IDisposable Implements IExtPluginCommandRegistry.RegisterStepProvider

            StepProviders.Add(provider)
            Return New NoopDisposable()
        End Function
    End Class

    Private NotInheritable Class FakePipelineRegistry
        Implements IExtPluginPipelineRegistry

        Public ReadOnly Property Handlers As New List(Of ExtPluginPipelineHandler)()
        Public ReadOnly Property AvailableStages As IReadOnlyCollection(Of String) =
            New String() {
                ExtFFmpegFreeUIPipelineStages.PresetAfterCapture,
                ExtFFmpegFreeUIPipelineStages.TaskBeforePrepare
            } Implements IExtPluginPipelineRegistry.AvailableStages

        Public Function Register(handler As ExtPluginPipelineHandler) As IDisposable Implements IExtPluginPipelineRegistry.Register
            Handlers.Add(handler)
            Return New NoopDisposable()
        End Function
    End Class

    Private NotInheritable Class FakeChoiceContext
        Implements IExtPluginUiChoiceContext

        Public ReadOnly Property PluginId As String = AbAv1Plugin.PluginId Implements IExtPluginUiChoiceContext.PluginId
        Public ReadOnly Property ExtensionId As String = "target-vmaf-choice" Implements IExtPluginUiChoiceContext.ExtensionId
        Public ReadOnly Property AnchorId As String = ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityMode Implements IExtPluginUiChoiceContext.AnchorId
        Public ReadOnly Property ChoiceId As String = AbAv1Plugin.QualityChoiceId Implements IExtPluginUiChoiceContext.ChoiceId
        Public ReadOnly Property SurfaceId As String = "test-surface" Implements IExtPluginUiChoiceContext.SurfaceId
        Public ReadOnly Property IsSelected As Boolean = True Implements IExtPluginUiChoiceContext.IsSelected
        Public Property StateJson As String = "{}" Implements IExtPluginUiChoiceContext.StateJson
        Public Property RefreshCount As Integer

        Public Sub RequestParameterRefresh() Implements IExtPluginUiChoiceContext.RequestParameterRefresh
            RefreshCount += 1
        End Sub
    End Class

    Private NotInheritable Class NoopDisposable
        Implements IDisposable

        Public Sub Dispose() Implements IDisposable.Dispose
        End Sub
    End Class

    Private NotInheritable Class FakeUiContext
        Implements IExtPluginUiContext, IExtParameterPanelProvider

        Public ReadOnly Property PluginId As String = AbAv1Plugin.PluginId Implements IExtPluginUiContext.PluginId
        Public ReadOnly Property ExtensionId As String = "test.settings" Implements IExtPluginUiContext.ExtensionId
        Public ReadOnly Property AnchorId As String = ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityAfterGlobal Implements IExtPluginUiContext.AnchorId
        Public ReadOnly Property SurfaceId As String = "test-surface" Implements IExtPluginUiContext.SurfaceId
        Public ReadOnly Property AnchorControl As Control = New Panel() Implements IExtPluginUiContext.AnchorControl
        Public ReadOnly Property ContainerControl As Control = New Panel() Implements IExtPluginUiContext.ContainerControl
        Public ReadOnly Property NativeValue As New TextBox With {.Text = "31"}
        Public ReadOnly Property NativeMetric As New ComboBox With {.Text = "-crf"}
        Public ReadOnly Property Surface As New TestParameterPanel With {.CurrentPreset = CreateMinimalPresetJson()}
        Public Property StateJson As String = "{}" Implements IExtPluginUiContext.StateJson
        Public Event StateRestored As EventHandler Implements IExtPluginUiContext.StateRestored
        Public Property RefreshCount As Integer

        Public ReadOnly Property ParameterPanel As IExtParameterPanel Implements IExtParameterPanelProvider.ParameterPanel
            Get
                Return Surface
            End Get
        End Property

        Public Function GetAnchorControl(anchorId As String) As Control Implements IExtPluginUiContext.GetAnchorControl
            Select Case anchorId
                Case ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityValue
                    Return NativeValue
                Case ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityParameterName
                    Return NativeMetric
                Case Else
                    Return Nothing
            End Select
        End Function

        Public Sub RequestParameterRefresh() Implements IExtPluginUiContext.RequestParameterRefresh
            RefreshCount += 1
        End Sub

        Public Sub Restore(json As String)
            StateJson = json
            RaiseEvent StateRestored(Me, EventArgs.Empty)
        End Sub
    End Class

End Module
