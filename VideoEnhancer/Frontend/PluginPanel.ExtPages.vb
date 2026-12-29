Imports System
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Text.Json
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports VideoEnhancer

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private ReadOnly _parameterMode As Boolean
        Private _parameterContext As IExtPluginPageContext
        Private _homeTasks As IExtTable
        Private _homeSettings As IExtLabel
        Private _homeMessage As IExtLabel
        Private _btnCheckUpdates As IExtButton
        Private _btnZipUpdate As IExtButton
        Private _switchAutoCheckUpdates As IExtCheckBox
        Private _availableUpdate As UpdateManifest
        Private _switchSegmentedMode As IExtCheckBox
        Private _btnEditSegmented As IExtButton

        Friend Sub BindPresetContext(context As IExtPluginPageContext)
            _parameterContext = context
            AddHandler context.StateRestored, AddressOf OnPresetStateRestored
            EnhancementTaskRegistry.CurrentSettingsJson = context.StateJson
        End Sub

        Private Sub OnPresetStateRestored(sender As Object, e As EventArgs)
            RemoveHandler _config.Saved, AddressOf OnConfigurationSaved
            _config = PluginConfig.FromStateJson(_parameterContext.StateJson)
            AddHandler _config.Saved, AddressOf OnConfigurationSaved
            EnhancementTaskRegistry.CurrentSettingsJson = _parameterContext.StateJson
            _modelsLoaded = False
            _interpModelsLoaded = False
            RefreshUi()
            RefreshModels()
        End Sub

        ' 配置成功写入后再提交宿主快照，每次保存只通知一次。
        Private Sub OnConfigurationSaved(sender As Object, e As EventArgs)
            If _parameterContext Is Nothing Then Return
            _parameterContext.StateJson = EnhancementSettings.NormalizeJson(JsonSerializer.Serialize(_config))
            EnhancementTaskRegistry.CurrentSettingsJson = _parameterContext.StateJson
            _parameterContext.RequestParameterRefresh()
        End Sub

        Private Sub BuildHomePage()
            Dim root = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(20)})
            root.Add(_ui.CreateLabel("视频超分 · v" & PluginUpdater.CurrentVersion, New ExtLabelOptions With {.FontSizeInPoints = 13}))
            _homeSettings = _ui.CreateLabel("", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            root.Add(_homeSettings, options:=New ExtLayoutItemOptions With {.MinimumHeight = 52, .VerticalAlignment = ExtLayoutAlignment.Start})
            root.Add(_ui.CreateLabel("本插件任务队列（双击查看参数和后端命令）", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}))
            _homeTasks = _ui.CreateTable({
                New ExtTableColumn("输入文件", 180, Fill:=True), New ExtTableColumn("状态", 90),
                New ExtTableColumn("处理阶段", 160), New ExtTableColumn("输出文件", 220)
            })
            AddHandler _homeTasks.RowDoubleClick, AddressOf ShowHomeTaskDetails
            root.Add(_homeTasks, 1, New ExtLayoutItemOptions With {.MinimumHeight = 180})

            Dim actions = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            _btnCheckUpdates = _ui.CreateButton("检查插件更新")
            _btnZipUpdate = _ui.CreateButton("下载 ZIP 更新")
            _switchAutoCheckUpdates = _ui.CreateCheckBox("自动检查更新", New ExtCheckBoxOptions With {.Checked = _config.AutoCheckUpdates})
            AddHandler _switchAutoCheckUpdates.CheckedChanged,
                Sub()
                    If _config.AutoCheckUpdates = _switchAutoCheckUpdates.Checked Then Return
                    _config.AutoCheckUpdates = _switchAutoCheckUpdates.Checked
                    _config.Save()
                End Sub
            AddHandler _btnCheckUpdates.Click, AddressOf OnCheckUpdates
            AddHandler _btnZipUpdate.Click, AddressOf OnDownloadPluginUpdate
            actions.Add(_btnCheckUpdates, 36, New ExtLayoutItemOptions With {.MinimumWidth = 112})
            actions.Add(_btnZipUpdate, 36, New ExtLayoutItemOptions With {.MinimumWidth = 112})
            actions.Add(_switchAutoCheckUpdates, 28, New ExtLayoutItemOptions With {.MinimumWidth = 124})
            root.Add(actions)
            _homeMessage = _ui.CreateLabel("", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            root.Add(_homeMessage, options:=New ExtLayoutItemOptions With {.MinimumHeight = 38})
            _pageHome.SetLayout(root)
            AddHandler EnhancementTaskRegistry.Changed, AddressOf OnManagedTaskChanged
            AddHandler _pageHome.Control.VisibleChanged, Sub()
                                                            If _pageHome.Control.Visible Then RefreshHomeInformation()
                                                        End Sub
            RefreshHomeInformation()
        End Sub

        Private Sub OnManagedTaskChanged(sender As Object, e As EventArgs)
            If IsDisposed OrElse Not IsHandleCreated Then Return
            Try
                BeginInvoke(New Action(AddressOf RefreshHomeInformation))
            Catch ex As InvalidOperationException
            End Try
        End Sub

        Private Sub RefreshHomeInformation()
            If _parameterMode OrElse IsDisposed OrElse Disposing Then Return
            Try
                _homeSettings.Text = "当前参数：" & EnhancementSettings.FromJson(EnhancementTaskRegistry.CurrentSettingsJson).Summary()
            Catch ex As Exception
                _homeSettings.Text = "当前参数无法读取：" & ex.Message
            End Try
            If Not String.IsNullOrWhiteSpace(EnhancementTaskRegistry.CurrentParameterError) Then
                _homeSettings.Text &= Environment.NewLine & "参数检查：" & EnhancementTaskRegistry.CurrentParameterError
            End If
            Dim rows = EnhancementTaskRegistry.Snapshot().Select(
                Function(task) New ExtTableRow(task.TaskId, {
                    Path.GetFileName(task.InputPath), task.Status, task.Phase, task.OutputPath
                })).ToArray()
            _homeTasks.SetRows(rows)
        End Sub

        Private Sub ShowHomeTaskDetails(sender As Object, e As ExtTableRowEventArgs)
            Dim task = EnhancementTaskRegistry.Snapshot().FirstOrDefault(Function(item) item.TaskId = e.Row.Key)
            If task Is Nothing Then Return
            Using dialog As New Form With {
                .Text = "AI 任务参数 · " & Path.GetFileName(task.InputPath),
                .AutoScaleMode = AutoScaleMode.None, .ClientSize = View.LogicalToDeviceUnits(New Size(900, 680)),
                .StartPosition = FormStartPosition.CenterParent
            }
                Dim available = Screen.FromControl(View).WorkingArea.Size
                dialog.Size = New Size(Math.Min(dialog.Width, available.Width), Math.Min(dialog.Height, available.Height))
                Dim page = CreatePage(dialog.Text)
                Dim root = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(20)})
                Dim details = _ui.CreateTextBox(New ExtTextBoxOptions With {.Multiline = True, .ReadOnly = True})
                details.Text = task.Settings & Environment.NewLine & Environment.NewLine & task.BackendRequest
                root.Add(details, 1)
                page.SetLayout(root)
                dialog.Controls.Add(page.Control)
                ShowPluginDialog(dialog)
            End Using
        End Sub

        Private Sub OpenSegmentedEditor()
            Using editor As New Form With {.Text = "分段超分", .AutoScaleMode = AutoScaleMode.None,
                                           .StartPosition = FormStartPosition.CenterParent}
                Dim available = Screen.FromControl(View).WorkingArea.Size
                Dim desired = View.LogicalToDeviceUnits(New Size(1000, 760))
                Dim minimum = View.LogicalToDeviceUnits(New Size(760, 520))
                editor.MinimumSize = New Size(Math.Min(available.Width, minimum.Width), Math.Min(available.Height, minimum.Height))
                editor.ClientSize = desired
                editor.Size = New Size(Math.Min(available.Width, editor.Width), Math.Min(available.Height, editor.Height))
                Dim page = _pageSegmented.Control
                page.Dock = DockStyle.Fill
                editor.Controls.Add(page)
                AddHandler editor.Shown, Sub() ActivateSegmentedPage()
                Try
                    ShowPluginDialog(editor)
                Finally
                    ' 保留同一组编辑器和事件，下一次打开时按最新预设刷新文件列表。
                    editor.Controls.Remove(page)
                End Try
            End Using
        End Sub

        Private Function AddSegmentedEntry() As IExtBoxLayout
            _switchSegmentedMode = _ui.CreateCheckBox("分段超分", New ExtCheckBoxOptions With {
                .Style = ExtCheckBoxStyle.Master, .Checked = _config.SegmentedEnabled
            })
            AddHandler _switchSegmentedMode.CheckedChanged,
                Sub()
                    If _config.SegmentedEnabled = _switchSegmentedMode.Checked Then Return
                    _config.SegmentedEnabled = _switchSegmentedMode.Checked
                    _config.Save()
                    UpdateAdvancedControlState()
                    RefreshSegmentSelection()
                End Sub
            _btnEditSegmented = _ui.CreateButton("编辑分段方案")
            AddHandler _btnEditSegmented.Click, Sub() OpenSegmentedEditor()
            Dim row = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            row.Add(_switchSegmentedMode, options:=New ExtLayoutItemOptions With {.MinimumWidth = 116})
            row.Add(_ui.CreateLabel("将文件添加到准备文件列表后编辑", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}),
                    1, New ExtLayoutItemOptions With {.MinimumWidth = 210})
            row.Add(_btnEditSegmented, options:=New ExtLayoutItemOptions With {.MinimumWidth = 156})
            Return row
        End Function
    End Class
End Namespace
