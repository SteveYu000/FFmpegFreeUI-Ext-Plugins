Imports System
Imports System.Collections.Generic
Imports System.Drawing
Imports System.IO
Imports System.Linq
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI
Imports VideoEnhancer

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private _installedModels As UltraDetailListView
        Private _installedModelMessage As IExtLabel
        Private _btnRefreshInstalledModels As IExtButton
        Private _btnRemoveInstalledModel As IExtButton
        Private _loadingInstalledModels As Boolean

        Private Sub BuildModelManagementPage()
            Dim header = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {
                .Wrap = True, .Padding = New Padding(0, 0, 0, 10)})
            Dim title = _ui.CreateLabel("已安装模型", New ExtLabelOptions With {.FontSizeInPoints = 13, .ForeColor = Color.Silver})
            _btnRefreshInstalledModels = _ui.CreateButton("刷新模型")
            _btnRemoveInstalledModel = _ui.CreateButton("移除所选模型", New ExtButtonOptions With {.Tone = ExtControlTone.Danger})
            _btnRemoveInstalledModel.Enabled = False
            header.Add(title, 1, New ExtLayoutItemOptions With {.MinimumWidth = 120})
            header.Add(_btnRefreshInstalledModels, options:=New ExtLayoutItemOptions With {.MinimumWidth = 118})
            header.Add(_btnRemoveInstalledModel, options:=New ExtLayoutItemOptions With {.MinimumWidth = 126})
            AddHandler _btnRefreshInstalledModels.Click, Sub() RefreshInstalledModels()
            AddHandler _btnRemoveInstalledModel.Click, AddressOf RemoveInstalledModel
            _pageModelManagement.AddLayout(header)

            Dim footer = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(0, 10, 0, 0)})
            _installedModelMessage = _ui.CreateLabel("", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            footer.Add(_installedModelMessage, options:=New ExtLayoutItemOptions With {.MinimumHeight = 28})
            _pageModelManagement.AddLayout(footer)
            footer.Control.Dock = DockStyle.Bottom

            ' SDK 2.7 的表格没有原生分组。让列表直接占据页头和状态栏之间的区域。
            Dim page = _pageModelManagement.Control
            _installedModels = New UltraDetailListView With {
                .AccessibleName = "已安装模型列表", .Dock = DockStyle.Fill, .Margin = Padding.Empty,
                .MultiSelect = False, .AllowSmoothScroll = True, .BackColor = Color.Transparent,
                .BackgroundSource = page, .BorderColor = Color.Transparent, .BorderSize = 0, .BorderRadius = 10,
                .HeaderBackColor = Color.Transparent, .HeaderBorderWidth = 2, .HeaderHeight = 36,
                .ItemPadding = New Padding(10, 5, 8, 5), .ItemCornerRadius = 10,
                .GroupHeight = 38, .ScrollBarWidth = 8
            }
            _installedModels.Columns.AddRange(New UltraDetailListView.ListColumn() {
                New UltraDetailListView.ListColumn("模型", 320),
                New UltraDetailListView.ListColumn("支持后端", 180),
                New UltraDetailListView.ListColumn("位置", 400)
            })
            page.Controls.Add(_installedModels)
            _installedModels.BringToFront()
            ConfigureInstalledListTheme(_installedModels, title.Control, _installedModelMessage.Control)
            ConfigureInstalledListColumns(_installedModels)
            AddHandler _installedModels.SelectedIndexChanged, Sub() UpdateRemoveInstalledModelButton()
            AddHandler page.ParentChanged, AddressOf OnModelManagementShown
            AddHandler page.VisibleChanged, AddressOf OnModelManagementShown
        End Sub

        Private Sub ConfigureInstalledListTheme(list As UltraDetailListView, title As Control, message As Control)
            ' 沿用首页 SDK 表格的底色和 SDK 标签的文字色。原生分组标题需单独处理。
            Dim table = TryCast(_homeTasks.Control, UltraDetailListView)
            Dim applyTheme As Action =
                Sub()
                    If list.IsDisposed OrElse list.Disposing OrElse title.IsDisposed Then Return
                    Dim dark = title.ForeColor.GetBrightness() > 0.5F
                    Dim tint = If(dark, Color.FromArgb(220, 220, 220), Color.Black)
                    Dim surface = Color.FromArgb(40, tint)
                    list.Font = message.Font
                    list.BackgroundColor = If(table Is Nothing OrElse table.IsDisposed, surface, table.BackgroundColor)
                    list.HeaderForeColor = If(dark, Color.DarkGray, Color.DimGray)
                    list.HeaderBorderColor = surface
                    list.ItemForeColor = title.ForeColor
                    list.ItemHoverBackColor = Color.FromArgb(60, tint)
                    list.ItemSelectedBackColor = surface
                    list.GroupBackColor = Color.FromArgb(70, If(dark, Color.Black, Color.White))
                    list.GroupForeColor = title.ForeColor
                    list.GroupBorderColor = surface
                    list.ScrollBarTrackColor = Color.FromArgb(20, tint)
                    list.ScrollBarThumbColor = surface
                    list.ScrollBarThumbHoverColor = Color.FromArgb(120, tint)
                    list.SelectionRectFillColor = surface
                    list.SelectionRectBorderColor = Color.FromArgb(80, tint)
                End Sub
            ' HtmlColorLabel 在新颜色写入前就会触发 ForeColorChanged。等这一轮主题更新结束再读取。
            AddHandler title.ForeColorChanged,
                Sub()
                    If list.IsHandleCreated AndAlso Not list.Disposing Then list.BeginInvoke(applyTheme)
                End Sub
            AddHandler list.HandleCreated, Sub() applyTheme()
            AddHandler list.VisibleChanged, Sub()
                                                If list.Visible Then applyTheme()
                                            End Sub
            AddHandler message.FontChanged, Sub() applyTheme()
            applyTheme()
        End Sub

        Private Shared Sub ConfigureInstalledListColumns(list As UltraDetailListView)
            ' 列宽使用设备像素。保留用户拖动后的列宽，首列使用剩余空间。
            Dim lastScale = 1.0R
            Dim arranging = False
            Dim arrange As EventHandler =
                Sub(sender, e)
                    If arranging OrElse list.IsDisposed OrElse list.Disposing Then Return
                    Dim scale = CDbl(D3D_D2DInterop.GetCurrentDpiScale(list))
                    If scale <= 0 Then Return
                    arranging = True
                    list.BeginUpdate()
                    Try
                        Dim space = list.DeviceLayout.ClientSize.Width - list.DeviceLayout.Padding.Horizontal -
                            CInt((list.ScrollBarWidth + 10) * scale)
                        For i = 1 To list.Columns.Count - 1
                            If Math.Abs(scale - lastScale) > 0.001R Then
                                list.Columns(i).Width = CInt(list.Columns(i).Width * scale / lastScale)
                            End If
                            space -= list.Columns(i).Width
                        Next
                        lastScale = scale
                        list.Columns(0).Width = Math.Max(CInt(180 * scale), space)
                    Finally
                        list.EndUpdate()
                        arranging = False
                    End Try
                End Sub
            AddHandler list.HandleCreated, arrange
            AddHandler list.ClientSizeChanged, arrange
            AddHandler list.DpiChangedAfterParent, arrange
            AddHandler GlobalOptions.UIScaleChanged, arrange
            AddHandler list.Disposed, Sub() RemoveHandler GlobalOptions.UIScaleChanged, arrange
            arrange(list, EventArgs.Empty)
        End Sub

        Private Sub OnModelManagementShown(sender As Object, e As EventArgs)
            Dim page = _pageModelManagement.Control
            If page.Parent IsNot Nothing AndAlso page.Visible Then RefreshInstalledModels()
        End Sub

        Private Async Sub RefreshInstalledModels()
            If _loadingInstalledModels OrElse IsDisposed OrElse Disposing Then Return
            _loadingInstalledModels = True
            _btnRefreshInstalledModels.Enabled = False
            _btnRemoveInstalledModel.Enabled = False
            SetInstalledModelMessage("正在读取已安装模型…", False)
            Try
                Dim catalog = Await Task.Run(Function() ModelCatalogClient.RunInstalledModelCatalog())
                If IsDisposed OrElse Disposing Then Return
                ApplyInstalledModelCatalog(catalog)
            Catch ex As Exception
                If Not IsDisposed AndAlso Not Disposing Then SetInstalledModelMessage("读取模型失败：" & ex.Message, True)
            Finally
                _loadingInstalledModels = False
                If Not IsDisposed AndAlso Not Disposing Then
                    _btnRefreshInstalledModels.Enabled = True
                    UpdateRemoveInstalledModelButton()
                End If
            End Try
        End Sub

        Private Shared Function InstalledModelGroup(entry As ModelCatalogItem) As String
            Dim taskName = If(String.Equals(entry.Task, "interpolation", StringComparison.OrdinalIgnoreCase), "视频补帧", "视频超分")
            Return taskName & " · " & ModelDescriptionProvider.ModelArchitectureGroup(entry)
        End Function

        Private Sub ApplyInstalledModelCatalog(catalog As List(Of ModelCatalogItem))
            Dim selectedPath = TryCast(_installedModels.SelectedItems.FirstOrDefault()?.Tag, ModelCatalogItem)?.RelativePath
            Dim collapsed = _installedModels.Groups.Where(Function(group) group.IsCollapsed).
                Select(Function(group) group.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
            _installedModels.BeginUpdate()
            Try
                _installedModels.ClearSelection()
                _installedModels.Items.Clear()
                _installedModels.Groups.Clear()
                For Each group In catalog.GroupBy(AddressOf InstalledModelGroup, StringComparer.OrdinalIgnoreCase).
                    OrderBy(Function(entries) entries.Key, StringComparer.CurrentCultureIgnoreCase)
                    _installedModels.Groups.Add(New UltraDetailListView.ListGroup(group.Key, group.Key & "  ·  " & group.Count() & " 个模型") With {
                        .IsCollapsed = collapsed.Contains(group.Key)
                    })
                    For Each entry In group.OrderBy(Function(item) item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                        Dim interpolation = String.Equals(entry.Task, "interpolation", StringComparison.OrdinalIgnoreCase)
                        Dim row As New UltraDetailListView.ListItem(New UltraDetailListView.ListSubItem() {
                            New UltraDetailListView.ListSubItem(ModelDescriptionProvider.ModelDisplayText(entry, interpolation)),
                            New UltraDetailListView.ListSubItem(String.Join(" / ", entry.Backends.Select(AddressOf ModelDescriptionProvider.BackendDisplayName))),
                            New UltraDetailListView.ListSubItem(entry.RelativePath)
                        }) With {.GroupName = group.Key, .Tag = entry}
                        ' 显示索引包含分组标题和已展开的行。直接按路径还原项，避免折叠时错选。
                        row.Selected = String.Equals(entry.RelativePath, selectedPath, StringComparison.OrdinalIgnoreCase)
                        _installedModels.Items.Add(row)
                    Next
                Next
            Finally
                _installedModels.EndUpdate()
            End Try
            UpdateRemoveInstalledModelButton()
            SetInstalledModelMessage(If(catalog.Count = 0, "尚未安装模型，可前往模型下载或模型导入。",
                "已安装 " & catalog.Count & " 个模型"), False)
        End Sub

        Private Sub UpdateRemoveInstalledModelButton()
            _btnRemoveInstalledModel.Enabled = Not _loadingInstalledModels AndAlso _installedModels.SelectedItem IsNot Nothing
        End Sub

        Private Sub SetInstalledModelMessage(message As String, isError As Boolean)
            _installedModelMessage.Text = message
            _installedModelMessage.Tone = If(isError, ExtControlTone.Danger, ExtControlTone.Secondary)
        End Sub

        Private Sub RemoveInstalledModel(sender As Object, e As EventArgs)
            Dim selected = _installedModels.SelectedItem
            Dim entry = TryCast(selected?.Tag, ModelCatalogItem)
            If _loadingInstalledModels OrElse entry Is Nothing Then Return
            If EnhancementTaskRegistry.HasActiveTasks Then
                SetInstalledModelMessage("增强任务运行时不能移除模型。", True)
                Return
            End If
            Try
                Dim root = Path.GetFullPath(Path.Combine(PluginConfig.ApplicationRoot, "models"))
                Dim modelPath = Path.GetFullPath(Path.Combine(root, entry.RelativePath))
                If Not modelPath.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) & Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) Then
                    Throw New InvalidOperationException("模型路径超出插件目录")
                End If
                If Not ShowConfirm(View, "移除模型：" & entry.DisplayName & "？" & Environment.NewLine & entry.RelativePath, "模型管理") Then Return
                BackendServices.RemoveInstalledModel(modelPath)
                _installedModels.Items.Remove(selected)
                RefreshModels()
                RefreshInstalledModels()
            Catch ex As Exception
                SetInstalledModelMessage("移除模型失败：" & ex.Message, True)
            End Try
        End Sub
    End Class
End Namespace
