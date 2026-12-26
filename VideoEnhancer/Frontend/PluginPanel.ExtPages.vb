Imports System
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Text.Json
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI
Imports VideoEnhancer

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private ReadOnly _parameterMode As Boolean
        Private _parameterContext As IExtPluginPageContext
        Private ReadOnly _pageHome As New SmoothScrollPanel()
        Private ReadOnly _homeTasks As New UltraDetailListView()
        Private ReadOnly _homeSettings As New LakeTextLabel()
        Private ReadOnly _homeMessage As New LakeTextLabel()
        Private ReadOnly _btnZipUpdate As New ModernButton()
        Private ReadOnly _switchAutoCheckUpdates As New ModernCheckBox()
        Private _availableUpdate As UpdateManifest
        Private ReadOnly _switchSegmentedMode As New ModernCheckBox()
        Private ReadOnly _btnEditSegmented As New ModernButton With {.Text = "编辑分段方案"}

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

        Private Sub SavePresetState()
            If _parameterContext Is Nothing Then Return
            _parameterContext.StateJson = EnhancementSettings.NormalizeJson(JsonSerializer.Serialize(_config))
            EnhancementTaskRegistry.CurrentSettingsJson = _parameterContext.StateJson
            _parameterContext.RequestParameterRefresh()
        End Sub

        Private Sub BuildHomePage()
            _pageHome.Dock = DockStyle.Fill
            _pageHome.LayoutMode = ModernPanel.LayoutModeEnum.Absolute
            _pageHome.AutoScroll = False
            _pageHome.ScrollBarMode = ModernPanel.ScrollMode.Vertical
            _pageHome.ScrollBarWidth = 8
            _pageHome.ScrollBarTrackColor = UiScrollTrack
            _pageHome.ScrollBarThumbColor = UiScrollThumb
            _pageHome.ScrollBarThumbHoverColor = UiScrollThumbHover
            Dim root As New ModernGridPanel With {.ColumnCount = 1, .RowCount = 6, .Padding = New Padding(20)}
            root.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
            For Each rowHeight As Integer In New Integer() {UiRowHeight, 64, 28}
                root.RowStyles.Add(New RowStyle(SizeType.Absolute, rowHeight))
            Next
            root.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
            root.RowStyles.Add(New RowStyle(SizeType.Absolute, 52))
            root.RowStyles.Add(New RowStyle(SizeType.Absolute, 48))
            root.AddAt(CreateOfficialSectionHeading("视频超分 · v" & PluginUpdater.CurrentVersion, ""), 0, 0)
            _homeSettings.Dock = DockStyle.Fill
            _homeSettings.Margin = Padding.Empty
            _homeSettings.ForeColor = UiTextSecondary
            root.AddAt(_homeSettings, 0, 1)
            root.AddAt(CreateOfficialCaption("本插件任务队列（双击查看参数和后端命令）"), 0, 2)
            ConfigureHomeList(_homeTasks)
            _homeTasks.Columns.AddRange(New UltraDetailListView.ListColumn() {
                New UltraDetailListView.ListColumn("输入文件", 220), New UltraDetailListView.ListColumn("状态", 90),
                New UltraDetailListView.ListColumn("处理阶段", 160), New UltraDetailListView.ListColumn("输出文件", 220)})
            ConfigureDpiListColumns(_homeTasks, 180)
            AddHandler _homeTasks.ItemDoubleClick, AddressOf ShowHomeTaskDetails
            root.AddAt(_homeTasks, 0, 3)
            Dim actions As New ModernGridPanel With {.ColumnCount = 3, .RowCount = 1}
            actions.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 36))
            actions.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 36))
            actions.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 28))
            actions.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
            _btnCheckUpdates.Text = "检查插件更新"
            _btnZipUpdate.Text = "下载 ZIP 更新"
            Dim buttons = New ModernButton() {_btnCheckUpdates, _btnZipUpdate}
            For index = 0 To buttons.Length - 1
                ConfigureSecondaryButton(buttons(index))
                buttons(index).Dock = DockStyle.Fill
                buttons(index).Margin = New Padding(0, 0, UiColumnGap, 0)
                actions.AddAt(buttons(index), index, 0)
            Next
            ConfigureOfficialCheckBox(_switchAutoCheckUpdates, "自动检查更新", Color.OliveDrab)
            _switchAutoCheckUpdates.Dock = DockStyle.Fill
            _switchAutoCheckUpdates.Margin = Padding.Empty
            _switchAutoCheckUpdates.Checked = _config.AutoCheckUpdates
            AddHandler _switchAutoCheckUpdates.CheckedChanged,
                Sub()
                    If _config.AutoCheckUpdates = _switchAutoCheckUpdates.Checked Then Return
                    _config.AutoCheckUpdates = _switchAutoCheckUpdates.Checked
                    _config.Save()
                End Sub
            actions.AddAt(_switchAutoCheckUpdates, 2, 0)
            AddHandler _btnCheckUpdates.Click, AddressOf OnCheckUpdates
            AddHandler _btnZipUpdate.Click, AddressOf OnDownloadPluginUpdate
            root.AddAt(actions, 0, 4, UiControlHeight)
            _homeMessage.Dock = DockStyle.Fill
            _homeMessage.Margin = Padding.Empty
            _homeMessage.ForeColor = UiTextSecondary
            root.AddAt(_homeMessage, 0, 5)
            _pageHome.Controls.Add(root)
            Dim arrange As Action = Sub()
                Dim height = Math.Max(root.ScaleY(480), _pageHome.DeviceLayout.ClientSize.Height)
                root.DeviceLayout.SetBounds(0, If(_pageHome.VerticalScrollOffset > 0, root.DeviceLayout.Top, 0),
                    Math.Max(0, _pageHome.DeviceLayout.ClientSize.Width - root.ScaleX(10)), height)
            End Sub
            AddHandler _pageHome.ClientSizeChanged, Sub() arrange()
            AddHandler _pageHome.Layout, Sub() arrange()
            arrange()
            AddHandler EnhancementTaskRegistry.Changed, AddressOf OnManagedTaskChanged
            AddHandler _pageHome.VisibleChanged, Sub()
                If _pageHome.Visible Then
                    RefreshHomeInformation()
                End If
            End Sub
            RefreshHomeInformation()
        End Sub

        Private Sub ConfigureHomeList(list As UltraDetailListView)
            list.Dock = DockStyle.Fill
            list.Margin = Padding.Empty
            list.MultiSelect = False
            list.HeaderHeight = 36
            ConfigureTransparentListAppearance(list)
        End Sub

        Private Sub OnManagedTaskChanged(sender As Object, e As EventArgs)
            If IsDisposed OrElse Not IsHandleCreated Then Return
            Try
                BeginInvoke(New Action(AddressOf RefreshHomeInformation))
            Catch ex As InvalidOperationException
            End Try
        End Sub

        Private Sub RefreshHomeInformation()
            If _parameterMode Then Return
            Try
                _homeSettings.Text = "当前参数：" & EnhancementSettings.FromJson(EnhancementTaskRegistry.CurrentSettingsJson).Summary()
            Catch ex As Exception
                _homeSettings.Text = "当前参数无法读取：" & ex.Message
            End Try
            If Not String.IsNullOrWhiteSpace(EnhancementTaskRegistry.CurrentParameterError) Then
                _homeSettings.Text &= Environment.NewLine & "参数检查：" & EnhancementTaskRegistry.CurrentParameterError
            End If
            _homeTasks.BeginUpdate()
            Try
                _homeTasks.Items.Clear()
                For Each task In EnhancementTaskRegistry.Snapshot()
                    Dim row As New UltraDetailListView.ListItem(New UltraDetailListView.ListSubItem() {
                        New UltraDetailListView.ListSubItem(Path.GetFileName(task.InputPath)),
                        New UltraDetailListView.ListSubItem(task.Status), New UltraDetailListView.ListSubItem(task.Phase),
                        New UltraDetailListView.ListSubItem(task.OutputPath)}) With {.Tag = task}
                    _homeTasks.Items.Add(row)
                Next
            Finally
                _homeTasks.EndUpdate()
            End Try
        End Sub

        Private Sub ShowHomeTaskDetails(sender As Object, e As UltraDetailListView.ListItemEventArgs)
            Dim task = TryCast(e.Item?.Tag, EnhancementTaskView)
            If task Is Nothing Then Return
            Using dialog As New Form With {
                .Text = "AI 任务参数 · " & Path.GetFileName(task.InputPath),
                .Size = New Size(900, 680),
                .StartPosition = FormStartPosition.CenterParent,
                .BackColor = UiCanvas,
                .ForeColor = UiText,
                .Padding = New Padding(20)
            }
                Dim text As New ModernTextBox With {
                    .AllowSmoothScroll = True,
                    .BackColor = Color.Transparent,
                    .BackColor1 = UiSurface,
                    .BorderColor = Color.Transparent,
                    .BorderColorFocus = UiSeparator,
                    .BorderRadius = UiCornerRadius,
                    .BorderSize = 0,
                    .CaretColor = UiCaret,
                    .Dock = DockStyle.Fill,
                    .Font = New Font("Consolas", 10),
                    .ForeColor = UiText,
                    .MultiLine = True,
                    .Padding = New Padding(10, 8, 10, 8),
                    .ReadOnly = True,
                    .SelectionColor = UiSurface,
                    .Text = task.Settings & Environment.NewLine & Environment.NewLine & task.BackendRequest,
                    .WordWrap = True
                }
                dialog.Controls.Add(text)
                dialog.ShowDialog(Me)
            End Using
        End Sub

        Private Function FindAncestorWindowChrome() As ThisIsYourWindow
            ' 参数页可能嵌在另一张 Form 中，沿父控件找到宿主已启用的 LakeUI 窗口背景。
            Dim current As Control = Me
            While current IsNot Nothing
                Dim window = TryCast(current, Form)
                Dim chrome As ThisIsYourWindow = Nothing
                If window IsNot Nothing AndAlso ThisIsYourWindow.TryGetAttached(window, chrome) Then Return chrome
                current = current.Parent
            End While
            Return Nothing
        End Function

        Private Sub OpenSegmentedEditor()
            Using editor As New Form With {.Text = "分段超分", .AutoScaleMode = AutoScaleMode.None,
                .StartPosition = FormStartPosition.CenterParent, .BackColor = UiCanvas, .Font = Font}
                editor.ClientSize = New Size(1000, 760)
                Dim surface As New ModernPanel With {.Dock = DockStyle.Fill, .BackColor1 = UiCanvas,
                    .LayoutMode = ModernPanel.LayoutModeEnum.Absolute, .BorderSize = 0,
                    .Padding = New Padding(20)}
                editor.Controls.Add(surface)
                _pageSegmented.Dock = DockStyle.Fill
                surface.Controls.Add(_pageSegmented)
                ' 页面已经随参数面板缩放，独立窗口只补上 DPI 差值，不再次缩放整棵控件树。
                Dim applyDpi As Action(Of Integer) = Sub(dpi)
                    Dim target = dpi / 96.0F
                    _pageSegmented.Scale(New SizeF(target / _segmentRoot.LayoutScale.Width, target / _segmentRoot.LayoutScale.Height))
                    SyncSegmentedRootBounds()
                End Sub
                Dim chrome = FindAncestorWindowChrome()
                AddHandler editor.Load,
                    Sub()
                        ' LakeUI 建立窗口句柄时已应用 UIScale，此时再按设备像素限制窗口大小。
                        Dim scale = (editor.DeviceDpi / 96.0F) * GlobalOptions.UIScale
                        Dim available = Screen.FromControl(Me).WorkingArea.Size
                        editor.MinimumSize = New Size(Math.Min(available.Width, CInt(760 * scale)),
                                                      Math.Min(available.Height, CInt(520 * scale)))
                        editor.ClientSize = New Size(CInt(1000 * scale), CInt(760 * scale))
                        editor.Size = New Size(Math.Min(available.Width, editor.Width), Math.Min(available.Height, editor.Height))
                        applyDpi(editor.DeviceDpi)
                        If chrome Is Nothing Then Return
                        ' 与宿主抽帧窗口共用已启用的窗口背景和样式，不更改全局背景设置。
                        chrome.Attach(editor)
                        surface.BackColor = Color.Transparent
                        surface.BackColor1 = Color.Transparent
                        surface.BackgroundSource = editor
                    End Sub
                AddHandler editor.DpiChanged, Sub(sender, e) applyDpi(e.DeviceDpiNew)
                BindScrollableGpuBackgroundSources(_pageSegmented, surface, True)
                AddHandler editor.Shown, Sub() ActivateSegmentedPage()
                Try
                    editor.ShowDialog(Me)
                Finally
                    surface.Controls.Remove(_pageSegmented)
                    BindScrollableGpuBackgroundSources(_pageSegmented, ModernPanel1, True)
                    If chrome IsNot Nothing Then chrome.Detach(editor)
                End Try
            End Using
        End Sub

        Private Sub AddSegmentedEntry(root As DpiLayoutPanel, top As Integer)
            ConfigureOfficialCheckBox(_switchSegmentedMode, "分段超分", Color.OliveDrab)
            _switchSegmentedMode.Dock = DockStyle.Fill
            _switchSegmentedMode.Margin = Padding.Empty
            _switchSegmentedMode.Checked = _config.SegmentedEnabled
            AddHandler _switchSegmentedMode.CheckedChanged, Sub()
                                                                If _config.SegmentedEnabled = _switchSegmentedMode.Checked Then Return
                                                                _config.SegmentedEnabled = _switchSegmentedMode.Checked
                                                                _config.Save()
                                                                UpdateAdvancedControlState()
                                                            End Sub
            Dim titleWidth = Math.Max(118, _switchSegmentedMode.BoxSize + _switchSegmentedMode.BoxTextSpacing +
                MeasureTextWidth96(_switchSegmentedMode.Text, _switchSegmentedMode.Font) + 8)
            Dim row As New ModernHorizontalPanel(CSng(titleWidth), CSng(UiColumnGap), -1.0F, CSng(UiColumnGap), 156.0F)
            ConfigureSecondaryButton(_btnEditSegmented)
            _btnEditSegmented.Margin = Padding.Empty
            AddHandler _btnEditSegmented.Click, Sub() OpenSegmentedEditor()
            Dim description = CreateOfficialCaption("将文件添加到准备文件列表后编辑")
            row.AddColumn(_switchSegmentedMode, 0)
            row.AddColumn(description, 2)
            row.AddColumn(_btnEditSegmented, 4)
            AddWorkbenchRow(root, row, top, UiControlHeight)
        End Sub
    End Class
End Namespace
