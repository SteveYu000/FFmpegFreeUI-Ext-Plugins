Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Text.Json
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports VideoEnhancer

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private _btnTestedModelSources As IExtButton
        Private _btnPickImportFile As IExtButton
        Private _btnPickImportFolder As IExtButton
        Private _btnImportModel As IExtButton
        Private _importSource As IExtTextBox
        Private _lblImportStatus As IExtLabel
        Private _importModelList As IExtTable
        Private _userModelContextMenu As IExtPopupMenu
        Private _userModels As New Dictionary(Of String, UserModelItem)(StringComparer.Ordinal)
        Private _modelImportBusy As Boolean
        Private _userModelsLoading As Boolean
        Private _reloadUserModels As Boolean

        Private Sub BuildOfficialImporterPage()
            Dim root = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(20)})
            Dim heading = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            heading.Add(_ui.CreateLabel("模型导入", New ExtLabelOptions With {
                .FontSizeInPoints = 13, .ToolTip = "导入前会预检架构、用途、倍率与后端能力。"}))
            heading.Add(_ui.CreateLabel("从作者发布页下载权重，预检后导入 models\User",
                New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}), 1, New ExtLayoutItemOptions With {.MinimumWidth = 200})
            _btnTestedModelSources = _ui.CreateButton("实测模型来源")
            AddHandler _btnTestedModelSources.Click, AddressOf OnTestedModelSourcesClick
            Dim buttonLayout As New ExtLayoutItemOptions With {.MinimumWidth = 148, .VerticalAlignment = ExtLayoutAlignment.Center}
            heading.Add(_btnTestedModelSources, options:=buttonLayout)
            root.Add(heading)

            Dim sourceRow = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            _btnPickImportFile = _ui.CreateButton("选择模型或压缩包")
            _btnPickImportFolder = _ui.CreateButton("选择模型文件夹")
            AddHandler _btnPickImportFile.Click, AddressOf OnPickImportFile
            AddHandler _btnPickImportFolder.Click, AddressOf OnPickImportFolder
            sourceRow.Add(_btnPickImportFile, options:=buttonLayout)
            sourceRow.Add(_btnPickImportFolder, options:=buttonLayout)
            _importSource = _ui.CreateTextBox(New ExtTextBoxOptions With {
                .ReadOnly = True, .Placeholder = "尚未选择，也可以拖入文件、文件夹或压缩包"})
            sourceRow.Add(_importSource, 1, New ExtLayoutItemOptions With {.MinimumWidth = 240})
            root.Add(sourceRow)
            root.Add(_ui.CreateLabel("支持格式　PTH / PT / PKL / CKPT / SAFETENSORS / ONNX / NCNN PARAM+BIN / ZIP / 7Z" &
                Environment.NewLine & "补帧仅接受能识别为 RIFE、GMFSS 或 GIMM 的权重。双击用户模型可修正能力，选中后按 Delete 或右键可删除。",
                New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}))

            _importModelList = _ui.CreateTable(New ExtTableColumn() {
                New ExtTableColumn("用户模型（双击修正 / Delete 删除）", 210, Fill:=True), New ExtTableColumn("架构", 150),
                New ExtTableColumn("用途", 110), New ExtTableColumn("原生倍率", 80),
                New ExtTableColumn("后端", 210), New ExtTableColumn("格式", 100)
            })
            ' SDK 管理数据、选择与列宽。原生表格另有滚动、拖动及行间距选项。
            Dim nativeList = TryCast(_importModelList.Control, LakeUI.UltraDetailListView)
            If nativeList IsNot Nothing Then
                nativeList.AllowSmoothScroll = True
                nativeList.AllowColumnResize = True
                nativeList.AllowDragReorder = False
                nativeList.HeaderHeight = 36
                nativeList.ItemPadding = New Padding(10, 5, 8, 5)
                nativeList.ItemSpacing = 2
                nativeList.ContentPadding = New Padding(0, 4, 0, 4)
            End If
            AddHandler _importModelList.RowDoubleClick, AddressOf OnImportModelDoubleClick
            AddHandler _importModelList.Control.KeyDown, AddressOf OnImportModelListKeyDown
            AddHandler _importModelList.Control.PreviewKeyDown, AddressOf OnImportModelListPreviewKeyDown
            AddHandler _importModelList.Control.MouseDown, AddressOf OnImportModelListMouseDown
            root.Add(_importModelList, 1, New ExtLayoutItemOptions With {.MinimumHeight = 150})

            Dim actions = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            _lblImportStatus = _ui.CreateLabel("等待选择模型…", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            actions.Add(_lblImportStatus, 1, New ExtLayoutItemOptions With {.MinimumWidth = 180})
            _btnImportModel = _ui.CreateButton("预检并导入模型", New ExtButtonOptions With {.Tone = ExtControlTone.Success})
            AddHandler _btnImportModel.Click, AddressOf OnImportModelClick
            actions.Add(_btnImportModel, options:=buttonLayout)
            root.Add(actions)
            _pageImporter.SetLayout(root)
            For Each target In New IExtControl() {_pageImporter, root, sourceRow, _importSource, _importModelList}
                target.Control.AllowDrop = True
                AddHandler target.Control.DragEnter, AddressOf OnModelImportDragEnter
                AddHandler target.Control.DragDrop, AddressOf OnModelImportDragDrop
            Next
        End Sub

        Private Sub SetImportStatus(text As String, tone As ExtControlTone)
            _lblImportStatus.Tone = tone
            _lblImportStatus.Text = text
        End Sub

        Private Shared Function BuildTestedModelMenu(openPage As Action(Of String)) As IReadOnlyList(Of ExtPopupMenuItem)
            ' 只列出能直接导入的发布文件。用户选择后打开作者页面，不在加载面板时联网。
            Dim sources As (Group As String, Title As String, Url As String)() = {
                ("2× 动画超分 · ONNX", "StarSample V2 Lite · 快速清理",
                 "https://github.com/Derpiesaurus/models/releases/tag/v2.0_Lite"),
                ("2× 动画超分 · ONNX", "StarSample V2 · 线稿与色块",
                 "https://github.com/Derpiesaurus/models/releases/tag/v2.0"),
                ("2× 动画超分 · ONNX", "StarSample V2 HQ · 精细发丝",
                 "https://github.com/Derpiesaurus/models/releases/tag/v2.0_HQ"),
                ("2× 动画超分 · ONNX", "Adore · 暗部降噪",
                 "https://github.com/renarchi/Re-SISR/releases/tag/Adore"),
                ("2× 动画超分 · ONNX", "Fallin Soft / Strong · 渐变与轮廓",
                 "https://github.com/renarchi/Re-SISR/releases/tag/Fallin"),
                ("1× 画面修复", "StarSample V2 NS · 修正色渗 · ONNX",
                 "https://github.com/Derpiesaurus/models/releases/tag/v2.0_NS"),
                ("1× 画面修复", "StarSample V2 Lite NS · 暗场降噪 · ONNX",
                 "https://github.com/Derpiesaurus/models/releases/tag/v2.0_Lite_NS"),
                ("1× 画面修复", "Archivist · 清理老片横纹和彩噪 · PTH",
                 "https://github.com/Loganavter/Archivist-Project-Denoiser/releases/tag/v1.0"),
                ("2× / 4× 超分 · CUDA", "AnimeSharpV4 / Fast · 2× 眼线和发梢",
                 "https://github.com/Kim2091/Kim2091-Models/releases/tag/2x-AnimeSharpV4"),
                ("2× / 4× 超分 · CUDA", "90s Sonic Small · 2× 手绘线条",
                 "https://openmodeldb.info/models/2x-90s-Sonic"),
                ("2× / 4× 超分 · CUDA", "90s Sonic Large · 2× 背景笔触",
                 "https://openmodeldb.info/models/2x-90s-Sonic-LG"),
                ("2× / 4× 超分 · CUDA", "UltraSharp V2 · 4× 插画纹理",
                 "https://huggingface.co/Kim2091/UltraSharpV2"),
                ("连续画面 · FlashVSR", "FlashVSR 1.1 · 选择整套模型文件夹",
                 "https://huggingface.co/JunhaoZhuang/FlashVSR-v1.1/tree/2aa7e1f3ab50e743537d1eca243fb0bff442b336")
            }
            Dim menu As New List(Of ExtPopupMenuItem)()
            For Each category In sources.GroupBy(Function(source) source.Group)
                Dim choices As New List(Of ExtPopupMenuItem)()
                For Each source In category
                    Dim url = source.Url
                    choices.Add(New ExtPopupMenuItem(source.Title, Sub() openPage(url)))
                Next
                menu.Add(If(choices.Count = 1, choices(0), New ExtPopupMenuItem(category.Key) With {.Children = choices}))
            Next
            Return menu
        End Function

        Private Sub OnTestedModelSourcesClick(sender As Object, e As EventArgs)
            CloseUserModelContextMenu()
            _userModelContextMenu = _ui.CreatePopupMenu(BuildTestedModelMenu(
                Sub(url)
                    Dim target = TutorialLinkTarget(url)
                    If target Is Nothing Then Return
                    Try
                        Process.Start(New ProcessStartInfo(target) With {.UseShellExecute = True})
                    Catch ex As Exception
                        SetImportStatus("无法打开模型页面，请检查默认浏览器。", ExtControlTone.Danger)
                    End Try
                End Sub))
            _userModelContextMenu.ShowBelow(_btnTestedModelSources)
        End Sub

        Private Async Sub LoadUserModels()
            If IsDisposed OrElse Disposing Then Return
            If _userModelsLoading Then
                ' 用户切页或导入完成时，正在执行的请求可能读到更改前的目录。
                _reloadUserModels = True
                Return
            End If
            _userModelsLoading = True
            _importModelList.Enabled = False
            Try
                If _userModels.Count = 0 Then ShowImportModelMessage("正在读取用户模型能力清单…")
                Dim models = Await ModelCatalogClient.RunUserModelListAsync(_modelLifetime.Token)
                If IsDisposed OrElse Disposing OrElse _reloadUserModels Then Return
                ApplyUserModelCatalog(models)
            Catch ex As Exception When IsDisposed OrElse Disposing
                Return
            Catch ex As Exception
                ShowImportModelMessage("能力清单读取失败：" & ex.Message)
            Finally
                _userModelsLoading = False
                If _reloadUserModels Then
                    _reloadUserModels = False
                    LoadUserModels()
                ElseIf Not IsDisposed AndAlso Not Disposing Then
                    _importModelList.Enabled = True
                End If
            End Try
        End Sub

        Private Sub ApplyUserModelCatalog(models As List(Of UserModelItem))
            If models.Count = 0 Then
                ShowImportModelMessage("尚未导入用户模型，可从上方选择文件、文件夹或压缩包")
                Return
            End If
            Dim rows As New List(Of ExtTableRow)()
            For Each model In models
                rows.Add(New ExtTableRow(model.Id, New String() {
                    model.DisplayName, model.Architecture, DisplayUserModelPurpose(model),
                    If(model.Scale > 0, model.Scale.ToString() & "x", "-"),
                    String.Join(" / ", model.Backends), model.Format.ToUpperInvariant()
                }) With {.CellTones = New Dictionary(Of Integer, ExtControlTone) From {{4, ExtControlTone.Primary}}})
            Next
            _userModels = models.ToDictionary(Function(model) model.Id, StringComparer.Ordinal)
            _importModelList.SetRows(rows)
        End Sub

        Private Sub ShowImportModelMessage(message As String)
            _userModels.Clear()
            _importModelList.SetRows(New ExtTableRow() {
                New ExtTableRow("message", New String() {"", "", "", "", "", ""}) With {
                    .Details = New ExtTableDetail() {New ExtTableDetail(message, ExtControlTone.Secondary)}
                }
            })
        End Sub

        Private Shared Function DisplayUserModelPurpose(model As UserModelItem) As String
            Select Case model.Task.ToLowerInvariant()
                Case "interpolation" : Return "补帧"
                Case "restoration" : Return "修复"
                Case Else : Return If(model.Purpose.Equals("Restoration", StringComparison.OrdinalIgnoreCase), "修复", "超分")
            End Select
        End Function

        Private Sub OnImportModelDoubleClick(sender As Object, e As ExtTableRowEventArgs)
            If _modelImportBusy Then Return
            Dim model As UserModelItem = Nothing
            If _userModels.TryGetValue(e.Row.Key, model) Then ShowUserModelCapabilityEditor(model)
        End Sub

        Private Sub OnImportModelListPreviewKeyDown(sender As Object, e As PreviewKeyDownEventArgs)
            If e.KeyCode = Keys.Delete Then e.IsInputKey = True
        End Sub

        Private Sub OnImportModelListKeyDown(sender As Object, e As KeyEventArgs)
            If e.KeyCode <> Keys.Delete OrElse e.Modifiers <> Keys.None Then Return
            e.Handled = True
            e.SuppressKeyPress = True
            Dim key = _importModelList.SelectedKeys.FirstOrDefault()
            Dim model As UserModelItem = Nothing
            If key IsNot Nothing AndAlso _userModels.TryGetValue(key, model) Then DeleteUserModelWithConfirmation(model)
        End Sub

        Private Sub OnImportModelListMouseDown(sender As Object, e As MouseEventArgs)
            If e.Button <> MouseButtons.Right OrElse _modelImportBusy Then Return
            CloseUserModelContextMenu()
            Dim row = _importModelList.HitTest(e.Location)
            Dim model As UserModelItem = Nothing
            If row Is Nothing OrElse Not _userModels.TryGetValue(row.Key, model) Then Return
            _importModelList.SelectedKeys = New String() {row.Key}
            Dim items As New List(Of ExtPopupMenuItem)()
            If Not String.Equals(model.Task, "interpolation", StringComparison.OrdinalIgnoreCase) Then
                items.Add(New ExtPopupMenuItem("重新检测原生能力…", Sub() ReinspectUserModel(model)))
            End If
            items.Add(New ExtPopupMenuItem("删除用户模型", Sub() DeleteUserModelWithConfirmation(model)))
            _userModelContextMenu = _ui.CreatePopupMenu(items)
            _userModelContextMenu.ShowAt(_importModelList, e.Location)
        End Sub

        Private Sub CloseUserModelContextMenu()
            _userModelContextMenu?.Dispose()
            _userModelContextMenu = Nothing
        End Sub

        Private Async Sub ReinspectUserModel(model As UserModelItem)
            If model Is Nothing OrElse _modelImportBusy Then Return
            If VideoEnhancer.EnhancementTaskRegistry.HasActiveTasks Then
                SetImportStatus("AI 任务运行时不能重新检测模型。", ExtControlTone.Warning)
                Return
            End If
            _modelImportBusy = True
            SetImportStatus("正在重新检测权重原生能力…", ExtControlTone.Primary)
            Try
                Dim detected = Await ReadUserModelInspectionAsync(model)
                If IsDisposed OrElse Disposing Then Return
                Dim differences = "架构：" & model.Architecture & " → " & detected.Architecture & Environment.NewLine &
                    "原生倍率：" & model.Scale.ToString() & "x → " & detected.Scale.ToString() & "x" & Environment.NewLine &
                    "输入尺寸倍数：" & model.InputMultiple.ToString() & " → " & detected.InputMultiple.ToString() & Environment.NewLine &
                    "用途：" & model.Purpose & " → " & detected.Purpose & Environment.NewLine &
                    "后端：" & String.Join(" / ", model.Backends) & " → " & String.Join(" / ", detected.Backends)
                SetImportStatus("重新检测完成，现有清单尚未修改", ExtControlTone.Success)
                If ShowConfirm(View, differences & Environment.NewLine & Environment.NewLine &
                    "是否将检测值载入修正窗口？点击保存后才写入清单。", "重新检测结果", defaultYes:=False) Then
                    ShowUserModelCapabilityEditor(detected)
                End If
            Catch ex As Exception When IsDisposed OrElse Disposing
                Return
            Catch ex As Exception
                SetImportStatus("重新检测失败：" & ex.Message, ExtControlTone.Danger)
            Finally
                _modelImportBusy = False
            End Try
        End Sub

        Private Async Function ReadUserModelInspectionAsync(model As UserModelItem) As Task(Of UserModelItem)
            Dim request = New BackendRequest(BackendAction.InspectUpscaleModel) With {
                .Path = Path.Combine(PluginConfig.ApplicationRoot, "models", model.RelativePath)
            }
            Dim line = Await ModelCatalogClient.ReadResultAsync(request, 180000, _modelLifetime.Token, "{"c)
            Dim detected = JsonSerializer.Deserialize(Of UserModelItem)(line, New JsonSerializerOptions With {.PropertyNameCaseInsensitive = True})
            detected.Id = model.Id
            detected.DisplayName = model.DisplayName
            detected.RelativePath = model.RelativePath
            detected.Task = model.Task
            detected.Sha256 = model.Sha256
            detected.Size = model.Size
            detected.ImportedAtUtc = model.ImportedAtUtc
            Return detected
        End Function

        Private Async Sub DeleteUserModelWithConfirmation(model As UserModelItem)
            If model Is Nothing OrElse _modelImportBusy Then Return
            If VideoEnhancer.EnhancementTaskRegistry.HasActiveTasks Then
                SetImportStatus("AI 任务运行时不能移除模型。", ExtControlTone.Warning)
                Return
            End If
            Dim question = "确定删除用户模型“" & model.DisplayName & "”？" & Environment.NewLine &
                "将删除 models\User 中的安装文件或目录及能力清单记录。" & Environment.NewLine &
                "删除后无法通过本页恢复。" & Environment.NewLine & Environment.NewLine &
                "路径：" & model.RelativePath
            If Not ShowConfirm(View, question, "删除用户模型", defaultYes:=False) Then Return

            _modelImportBusy = True
            SetImportStatus("正在删除用户模型…", ExtControlTone.Primary)
            Try
                Dim request As New BackendRequest(BackendAction.DeleteUserModel) With {.ModelId = model.Id}
                Await ModelCatalogClient.ReadResultAsync(request, 30000, _modelLifetime.Token, "{"c)
                If IsDisposed OrElse Disposing Then Return
                RefreshModels()
                LoadUserModels()
                SetImportStatus("已删除用户模型，并刷新工作台模型列表", ExtControlTone.Success)
                ShowStatus("已删除用户模型：" & model.DisplayName, False)
            Catch ex As Exception When IsDisposed OrElse Disposing
                Return
            Catch ex As Exception
                SetImportStatus("删除失败：" & ex.Message, ExtControlTone.Danger)
                ShowStatus("用户模型删除失败：" & ex.Message, True)
            Finally
                _modelImportBusy = False
            End Try
        End Sub

        Private Sub ShowUserModelCapabilityEditor(model As UserModelItem)
            Using dialog As New Form With {
                .Text = "修正模型能力 - " & model.DisplayName, .AutoScaleMode = AutoScaleMode.None,
                .StartPosition = FormStartPosition.CenterParent, .MinimizeBox = False, .ShowInTaskbar = False
            }
                Dim page = _ui.CreatePage(New ExtPageOptions With {.AccessibleName = dialog.Text})
                dialog.Controls.Add(page.Control)
                Dim area = Screen.FromControl(View).WorkingArea.Size
                dialog.ClientSize = View.LogicalToDeviceUnits(New Size(820, 660))
                dialog.Size = New Size(Math.Min(dialog.Width, area.Width), Math.Min(dialog.Height, area.Height))

                ' 只读多行框保留完整路径和校验值，可选择复制。
                Dim details = _ui.CreateSection("模型信息")
                Dim fileBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.ReadOnly = True, .Multiline = True, .PreferredLineCount = 2})
                Dim hashBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.ReadOnly = True, .Multiline = True, .PreferredLineCount = 2})
                fileBox.Text = model.RelativePath
                hashBox.Text = model.Format.ToUpperInvariant() & "  ·  " & model.Sha256
                details.AddEditor(fileBox, New ExtFieldOptions With {.Caption = "模型文件"})
                details.AddEditor(hashBox, New ExtFieldOptions With {.Caption = "格式 / SHA-256"})
                Dim sizeRequirement = If(model.MinimumSize > 0, "最小 " & model.MinimumSize.ToString() & " px", "无额外最小值") &
                    If(model.Square, "，要求正方形", "") & If(String.IsNullOrWhiteSpace(model.Tiling), "", "，切片 " & model.Tiling)
                details.AddLabel(_ui.CreateLabel("任务类别（只读）  " & DisplayUserModelPurpose(model) & "  [" & model.Task & "]" &
                    Environment.NewLine & "其他尺寸要求（只读）  " & sizeRequirement))
                page.AddSection(details)

                Dim hint = "此处修正模型原生能力，目标输出倍率请在 AI 增强页设置。"
                If Not model.Task.Equals("interpolation", StringComparison.OrdinalIgnoreCase) Then
                    hint &= "可右键模型选择「重新检测原生能力」核对权重。"
                End If
                Dim correction = _ui.CreateSection("模型原生能力", New ExtSectionOptions With {.Description = hint})
                Dim architectureBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.PrefixText = "架构", .PrefixForeColor = System.Drawing.Color.Orange})
                Dim purposeBox = _ui.CreateTextBox(New ExtTextBoxOptions With {.PrefixText = "用途", .PrefixForeColor = System.Drawing.Color.Orange})
                architectureBox.Text = model.Architecture
                purposeBox.Text = model.Purpose
                Dim identity = correction.AddFieldGroup()
                identity.AddField(architectureBox, New ExtFieldOptions With {.Width = ExtFieldWidth.Fill})
                identity.AddField(purposeBox, New ExtFieldOptions With {.Width = ExtFieldWidth.Fill})

                Dim variableScale = Not model.Task.Equals("interpolation", StringComparison.OrdinalIgnoreCase) AndAlso
                                    Not model.Task.Equals("restoration", StringComparison.OrdinalIgnoreCase)
                Dim scaleBox = CreateModelIntegerBox(16, If(variableScale, model.Scale, 1))
                scaleBox.Enabled = variableScale
                Dim multipleBox = CreateModelIntegerBox(1024, model.InputMultiple)
                AddNumericPair(correction, page, architectureBox, "原生倍率", scaleBox, "输入尺寸倍数", multipleBox)

                Dim backendChecks As New List(Of IExtCheckBox)()
                Dim backendRow = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
                backendRow.Add(_ui.CreateLabel("可用后端"))
                For Each backendName In New String() {"ncnn", "cuda", "tensorrt", "onnx", "flashvsr", "basicvsrpp"}
                    Dim check = _ui.CreateCheckBox(backendName, New ExtCheckBoxOptions With {
                        .Checked = model.Backends.Contains(backendName, StringComparer.OrdinalIgnoreCase)})
                    backendChecks.Add(check)
                    backendRow.Add(check)
                Next
                correction.AddLayout(backendRow)
                Dim buttons = _ui.CreateHorizontalLayout()
                Dim saveButton = _ui.CreateButton("保存修正", New ExtButtonOptions With {.Tone = ExtControlTone.Success})
                Dim cancelButton = _ui.CreateButton("取消")
                buttons.AddStretch()
                buttons.Add(saveButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 130})
                buttons.Add(cancelButton, options:=New ExtLayoutItemOptions With {.MinimumWidth = 100})
                correction.AddLayout(buttons)
                page.AddSection(correction)

                Dim saving = False
                AddHandler dialog.FormClosing, Sub(sender, args)
                                                   If saving AndAlso args.CloseReason = CloseReason.UserClosing Then args.Cancel = True
                                               End Sub
                AddHandler cancelButton.Click, Sub() dialog.DialogResult = DialogResult.Cancel
                AddHandler saveButton.Click,
                    Async Sub()
                        If saving OrElse IsDisposed Then Return
                        Dim selectedBackends = backendChecks.Where(Function(check) check.Checked).Select(Function(check) check.Text).ToArray()
                        Dim request As New BackendRequest(BackendAction.UpdateUserModel) With {
                            .ModelId = model.Id,
                            .Capabilities = New UserModelCapabilities(architectureBox.Text, purposeBox.Text, CInt(scaleBox.Value),
                                CInt(multipleBox.Value), selectedBackends)
                        }
                        saving = True
                        correction.Enabled = False
                        saveButton.Text = "保存中…"
                        Try
                            Await ModelCatalogClient.ReadResultAsync(request, 30000, _modelLifetime.Token)
                        Catch ex As Exception
                            If Not dialog.IsDisposed AndAlso Not IsDisposed Then ShowInfo(dialog, ex.Message, "能力修正失败")
                            Return
                        Finally
                            saving = False
                            If Not dialog.IsDisposed Then
                                correction.Enabled = True
                                saveButton.Text = "保存修正"
                            End If
                        End Try
                        If Not dialog.IsDisposed Then dialog.DialogResult = DialogResult.OK
                    End Sub
                If ShowPluginDialog(dialog) = DialogResult.OK AndAlso Not IsDisposed Then
                    LoadUserModels()
                    RefreshModels()
                    SetImportStatus("已保存能力修正，并刷新工作台模型列表", ExtControlTone.Success)
                End If
            End Using
        End Sub

        Private Sub OnPickImportFile(sender As Object, e As EventArgs)
            If _modelImportBusy Then Return
            Using dialog As New OpenFileDialog With {
                .Title = "选择要预检并导入的模型",
                .Filter = "支持的模型|*.pth;*.pt;*.pkl;*.ckpt;*.safetensors;*.onnx;*.param;*.bin;*.zip;*.7z;*.tar;*.gz;*.bz2;*.xz;*.zst;*.tgz;*.txz;*.tbz2;*.tzst|所有文件|*.*",
                .CheckFileExists = True,
                .Multiselect = False
            }
                If dialog.ShowDialog(View) = DialogResult.OK Then SetImportSource(dialog.FileName)
            End Using
        End Sub

        Private Sub OnPickImportFolder(sender As Object, e As EventArgs)
            If _modelImportBusy Then Return
            Using dialog As New FolderBrowserDialog With {.Description = "选择模型文件夹或 NCNN param/bin 目录"}
                If dialog.ShowDialog(View) = DialogResult.OK Then SetImportSource(dialog.SelectedPath)
            End Using
        End Sub

        Private Sub OnModelImportDragEnter(sender As Object, e As DragEventArgs)
            If Not _modelImportBusy AndAlso e.Data IsNot Nothing AndAlso e.Data.GetDataPresent(DataFormats.FileDrop) Then
                e.Effect = DragDropEffects.Copy
            Else
                e.Effect = DragDropEffects.None
            End If
        End Sub

        Private Sub OnModelImportDragDrop(sender As Object, e As DragEventArgs)
            If _modelImportBusy Then Return
            Dim paths = TryCast(If(e.Data Is Nothing, Nothing, e.Data.GetData(DataFormats.FileDrop)), String())
            If paths IsNot Nothing AndAlso paths.Length > 0 Then SetImportSource(paths(0))
        End Sub

        Private Sub SetImportSource(path As String)
            _importSource.Text = If(path, "").Trim()
            SetImportStatus("准备进行元数据与兼容性预检", ExtControlTone.Secondary)
        End Sub

        Private Async Sub OnImportModelClick(sender As Object, e As EventArgs)
            If _modelImportBusy Then Return
            If String.IsNullOrWhiteSpace(_importSource.Text) Then
                SetImportStatus("请先选择要导入的模型、文件夹或压缩包", ExtControlTone.Warning)
                Return
            End If
            _modelImportBusy = True
            _btnImportModel.Text = "正在预检并导入…"
            SetImportStatus("正在安全读取模型元数据并验证能力…", ExtControlTone.Primary)
            Try
                Dim request = New BackendRequest(BackendAction.ImportModels) With {.Path = _importSource.Text}
                Using job = BackendServiceJob.Start(request, _modelLifetime.Token)
                    Dim stdoutTask = job.Output.ReadToEndAsync()
                    Dim stderrTask = job.Error.ReadToEndAsync()
                    Await job.WaitAsync()
                    Dim stdout = Await stdoutTask
                    Dim stderr = Await stderrTask
                    If IsDisposed OrElse Disposing Then Return
                    ' 返回码 2 仍可能包含已安装的模型，需同时报告成功数量和首个失败项。
                    If job.ResultCode <> 0 AndAlso job.ResultCode <> 2 Then
                        Throw New InvalidOperationException(LastNonEmptyLine(If(String.IsNullOrWhiteSpace(stderr), stdout, stderr)))
                    End If
                    Dim jsonLine = stdout.Split(Convert.ToChar(10)).LastOrDefault(Function(line) line.Trim().StartsWith("["c))
                    If String.IsNullOrWhiteSpace(jsonLine) Then Throw New InvalidOperationException(LastNonEmptyLine(stderr))
                    Dim results = JsonSerializer.Deserialize(Of List(Of ModelImportResponse))(jsonLine,
                        New JsonSerializerOptions With {.PropertyNameCaseInsensitive = True})
                    If results Is Nothing OrElse results.Count = 0 Then Throw New InvalidOperationException("没有找到可导入的模型")
                    Dim succeeded = results.Where(Function(item) item.Success).Count()
                    If succeeded > 0 Then
                        RefreshModels()
                        LoadUserModels()
                    End If
                    If succeeded = results.Count Then
                        Dim first = results(0)
                        SetImportStatus("已导入 " & succeeded.ToString() & " 个模型：" & first.Architecture &
                            "，可用后端 " & String.Join(" / ", first.Backends), ExtControlTone.Success)
                        ShowStatus("模型已安装到 models\User，并刷新工作台模型列表", False)
                    Else
                        Dim failure = results.First(Function(item) Not item.Success)
                        Dim name = Path.GetFileName(failure.Source)
                        Dim summary = If(results.Count = 1, "预检未通过", $"已导入 {succeeded} 个，{results.Count - succeeded} 个失败")
                        Dim message = summary & "：" & If(String.IsNullOrEmpty(name), "", name & " · ") & failure.Error
                        SetImportStatus(message, ExtControlTone.Danger)
                        ShowStatus(message, True)
                    End If
                End Using
            Catch ex As Exception When IsDisposed OrElse Disposing
                Return
            Catch ex As Exception
                SetImportStatus("导入失败：" & ex.Message, ExtControlTone.Danger)
                ShowStatus("模型导入失败：" & ex.Message, True)
            Finally
                _modelImportBusy = False
                If Not IsDisposed AndAlso Not Disposing Then _btnImportModel.Text = "预检并导入模型"
            End Try
        End Sub
    End Class

End Namespace
