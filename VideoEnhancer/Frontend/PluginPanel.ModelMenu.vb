Imports System
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Linq
Imports System.Reflection
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI

Namespace videoenhancer
    Public Partial Class PluginPanel
        ' SDK v2.7 的普通弹出菜单不提供逐项悬停说明及子菜单定位，模型菜单沿用两级交互。
        Private _modelMenu As ModernContextMenu
        Private _modelPopup As ModelMenuPopup
        Private Const MinimumMenuItemHeight As Integer = 22

        Private Shared Sub ConfigureModelMenu(menu As ModernContextMenu, anchor As ModernComboBox,
                                              backdrop As PopupBackdropMode, reserveIconColumn As Boolean)
            Dim dark = anchor.ForeColor.GetBrightness() > 0.5F
            ' 两级菜单都沿用当前下拉框的毛玻璃。BackColor 用作回退，BackColor1 不遮盖模糊画面。
            menu.BackColor = Color.FromArgb(255, anchor.DropDownBackColor)
            menu.BackColor1 = Color.Transparent
            Select Case backdrop
                Case PopupBackdropMode.Auto
                    menu.BackdropMode = ModernContextMenu.BackdropModeEnum.Auto
                Case PopupBackdropMode.Image
                    menu.BackdropImage = anchor.DropDownBackdropImage
                    menu.BackdropMode = ModernContextMenu.BackdropModeEnum.Image
                Case Else
                    menu.BackdropMode = ModernContextMenu.BackdropModeEnum.None
            End Select
            menu.BackdropTintColor = anchor.DropDownBackdropTintColor
            menu.BackdropBlurRadius = anchor.DropDownBackdropBlurRadius
            menu.BackdropBlurPasses = anchor.DropDownBackdropBlurPasses
            menu.BackdropDownsampleFactor = anchor.DropDownBackdropDownsampleFactor
            menu.BackdropNoiseOpacity = anchor.DropDownBackdropNoiseOpacity
            menu.BackdropNoiseScale = anchor.DropDownBackdropNoiseScale
            menu.BorderColor = anchor.DropDownBorderColor
            menu.BorderSize = anchor.DropDownBorderSize
            menu.CornerRadius = anchor.DropDownBorderRadius
            menu.DescriptionForeColor = Color.Orange
            menu.MenuForeColor = anchor.ForeColor
            menu.CheckMarkColor = anchor.ForeColor
            menu.HoverBackColor = anchor.DropDownHoverColor
            menu.PressedBackColor = anchor.DropDownPressedColor
            menu.HoverRadius = anchor.DropDownHoverRadius
            menu.ArrowColor = If(dark, Color.Gainsboro, anchor.ForeColor)
            menu.ItemHeight = 28
            ' 一级显示架构，只有二级模型项预留勾选标记。
            menu.IconSize = If(reserveIconColumn, 24, 0)
            menu.ItemPadding = New Padding(10, 0, 10, 0)
            menu.MenuPadding = New Padding(10)
            menu.SeparatorColor = menu.BorderColor
            menu.SeparatorHeight = 20
            menu.SubMenuHorizontalOffset = 0
        End Sub

        Private Shared Function MenuRowSpace(menu As ModernContextMenu, available As Integer, scale As Double) As Integer
            Dim frame = menu.MenuPadding.Vertical + menu.BorderSize * 2
            ' 内边距和两条边框各自按像素取整。
            Return Math.Max(0, available - CInt(Math.Ceiling(frame * scale)) - 2)
        End Function

        Private Shared Sub FitMenuHeight(menu As ModernContextMenu, available As Integer, scale As Double)
            If menu.Items.Count = 0 Then Return
            Dim pixelsPerRow = MenuRowSpace(menu, available, scale) \ menu.Items.Count
            Dim height = CInt(Math.Floor(pixelsPerRow / scale))
            menu.ItemHeight = Math.Max(MinimumMenuItemHeight, Math.Min(menu.ItemHeight, height))
        End Sub

        Private Function BuildModelMenu(anchor As ModernComboBox, catalog As List(Of ModelCatalogItem),
                                        interpolation As Boolean,
                                        tooltips As Dictionary(Of ModernContextMenu.ModernMenuItem, String)) As ModernContextMenu
            Dim root As New ModernContextMenu()
            Try
                ' 下拉框默认是 Auto，页面未启用毛玻璃时仍可能如此。每次展开按 SDK 实际背景决定两级菜单的模式。
                Dim backdrop = If(_pageUpscale.EffectiveMode = ExtBackdropMode.Inherit,
                                  anchor.DropDownBackdropMode, PopupBackdropMode.None)
                ConfigureModelMenu(root, anchor, backdrop, reserveIconColumn:=False)
                Dim selectedId = If(interpolation, _config.InterpModel, _config.Model)
                Dim scale = CDbl(GlobalOptions.LayoutOf(anchor).Scale)
                Dim available = MenuRowSpace(root, Screen.FromControl(anchor).WorkingArea.Height, scale)
                ' 保持最小可读行高。过长的架构分组拆成多个同级入口。
                Dim capacity = Math.Max(1, available \ CInt(Math.Ceiling(MinimumMenuItemHeight * scale)))
                For Each group In catalog.GroupBy(AddressOf ModelDescriptionProvider.ModelArchitectureGroup, StringComparer.OrdinalIgnoreCase).
                        OrderBy(Function(g) g.Key, StringComparer.CurrentCultureIgnoreCase)
                    Dim entries = group.OrderBy(Function(item) item.DisplayName, StringComparer.CurrentCultureIgnoreCase).
                        ThenBy(Function(item) item.Id, StringComparer.OrdinalIgnoreCase).
                        Select(Function(item) (Model:=item, Label:=If(String.IsNullOrWhiteSpace(item.DisplayName), item.Id,
                            ModelDescriptionProvider.ModelDisplayText(item, interpolation)))).ToArray()
                    Dim duplicates = entries.GroupBy(Function(item) item.Label, StringComparer.OrdinalIgnoreCase).
                        Where(Function(g) g.Count() > 1).Select(Function(g) g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    Dim pages = entries.Chunk(capacity).ToArray()
                    For pageIndex = 0 To pages.Length - 1
                        Dim title = If(pages.Length = 1, group.Key, $"{group.Key}  {pageIndex + 1}/{pages.Length}")
                        Dim submenu As New ModernContextMenu()
                        root.Items.Add(New ModernContextMenu.ModernMenuItem(title) With {.SubMenu = submenu, .CloseOnClick = False})
                        ConfigureModelMenu(submenu, anchor, backdrop, reserveIconColumn:=True)
                        For Each entry In pages(pageIndex)
                            Dim model = entry.Model
                            Dim label = If(duplicates.Contains(entry.Label), entry.Label & " · " & model.Id, entry.Label)
                            Dim child As New ModernContextMenu.ModernMenuItem(label) With {
                                .Checked = String.Equals(model.Id, selectedId, StringComparison.OrdinalIgnoreCase),
                                .CloseOnClick = True, .ToggleCheckOnClick = False
                            }
                            AddHandler child.Click,
                                Sub()
                                    If Not IsDisposed AndAlso Not Disposing AndAlso catalog.Contains(model) Then
                                        SaveModelSelection(model.Id, interpolation)
                                    End If
                                End Sub
                            tooltips(child) = ModelDescriptionProvider.ModelTooltipText(model, interpolation)
                            submenu.Items.Add(child)
                        Next
                    Next
                Next
                Return root
            Catch
                DisposeModelMenu(root)
                Throw
            End Try
        End Function

        Private Sub ShowModelMenu(anchor As ModernComboBox, catalog As List(Of ModelCatalogItem), interpolation As Boolean)
            If IsDisposed OrElse Disposing OrElse anchor.IsDisposed OrElse catalog.Count = 0 Then Return
            CloseModelMenu()
            Try
                Dim tooltips As New Dictionary(Of ModernContextMenu.ModernMenuItem, String)()
                Dim root = BuildModelMenu(anchor, catalog, interpolation, tooltips)
                _modelMenu = root
                Dim origin As New Point(0, anchor.DeviceLayout.Height + 2)
                Dim area = Screen.FromControl(anchor).WorkingArea
                Dim scale = CDbl(GlobalOptions.LayoutOf(anchor).Scale)
                ' 根菜单优先用锚点下方的空间，子菜单可用整个工作区。
                FitMenuHeight(root, area.Bottom - anchor.PointToScreen(origin).Y, scale)
                For Each item In root.Items
                    FitMenuHeight(item.SubMenu, area.Height, scale)
                Next
                AddHandler root.MenuClosed, Sub() OnModelMenuClosed(root)
                root.Show(anchor, origin)
                If _modelMenu Is root Then _modelPopup = ModelMenuPopup.Attach(root, tooltips)
            Catch ex As Exception
                CloseModelMenu()
                If Not IsDisposed AndAlso Not Disposing Then ShowStatus("无法打开模型菜单。" & ex.Message, True)
            End Try
        End Sub

        Private Sub OnModelMenuClosed(root As ModernContextMenu)
            If _modelMenu IsNot root Then Return
            _modelPopup?.Dispose()
            _modelPopup = Nothing
            ' 等菜单完成当前点击事件再释放组件。若句柄正在重建，下次打开菜单或卸载页面时会清理。
            If Not IsHandleCreated OrElse IsDisposed OrElse Disposing Then Return
            Try
                BeginInvoke(Sub()
                                If _modelMenu Is root Then CloseModelMenu()
                            End Sub)
            Catch ex As InvalidOperationException
            End Try
        End Sub

        Private Sub CloseModelMenu()
            Dim root = _modelMenu
            _modelMenu = Nothing
            _modelPopup?.Dispose()
            _modelPopup = Nothing
            If root IsNot Nothing Then DisposeModelMenu(root)
        End Sub

        Private Shared Sub DisposeModelMenu(root As ModernContextMenu)
            ' 每个子菜单均为独立组件。先结束动画，避免关闭后的回调访问已经释放的弹窗。
            Dim children = root.Items.Select(Function(item) item.SubMenu).Where(Function(menu) menu IsNot Nothing).ToArray()
            root.AnimationDuration = 0
            For Each child In children
                child.AnimationDuration = 0
            Next
            Try
                root.Dispose()
            Finally
                For Each child In children
                    child.Dispose()
                Next
            End Try
        End Sub

        ' LakeUI 5.x 不公开子菜单展开事件和行边界。仅在这里读取弹窗信息。
        ' 如果宿主的字段名或类型变化，保留原生菜单、勾选、分页和点击，不接管弹窗位置或提示。
        Private NotInheritable Class ModelMenuPopup
            Implements IDisposable

            Private Const Flags As BindingFlags = BindingFlags.NonPublic Or BindingFlags.Instance
            Private Shared ReadOnly RootField As FieldInfo = FindField(GetType(ModernContextMenu), "当前弹出窗口")
            Private Shared ReadOnly ChildField As FieldInfo = FindField(RootField?.FieldType, "子菜单弹窗")
            Private Shared ReadOnly MenuField As FieldInfo = FindField(RootField?.FieldType, "菜单")
            Private Shared ReadOnly AreasField As FieldInfo = FindField(RootField?.FieldType, "项目区域列表")

            Private ReadOnly _parent As Form
            Private ReadOnly _tooltips As Dictionary(Of ModernContextMenu.ModernMenuItem, String)
            Private ReadOnly _timer As New Timer With {.Interval = 100}
            Private ReadOnly _style As FloatingToolTipStyle
            Private _child As Form
            Private _pending As Boolean
            Private _disposed As Boolean
            Private _hoveredItem As ModernContextMenu.ModernMenuItem
            Private _hoverStart As Long
            Private _tip As FloatingToolTipForm

            Public Shared Function Attach(root As ModernContextMenu,
                                          tooltips As Dictionary(Of ModernContextMenu.ModernMenuItem, String)) As ModelMenuPopup
                If RootField Is Nothing OrElse ChildField Is Nothing OrElse MenuField Is Nothing OrElse AreasField Is Nothing Then Return Nothing
                Dim popup = ReadField(Of Form)(RootField, root)
                If popup Is Nothing OrElse popup.IsDisposed Then Return Nothing
                Return New ModelMenuPopup(popup, tooltips)
            End Function

            Private Shared Function FindField(owner As Type, name As String) As FieldInfo
                Try
                    Return owner?.GetField(name, Flags)
                Catch ex As Exception When TypeOf ex Is AmbiguousMatchException OrElse TypeOf ex Is System.Security.SecurityException
                    Return Nothing
                End Try
            End Function

            Private Shared Function ReadField(Of T As Class)(field As FieldInfo, instance As Object) As T
                If Not field.DeclaringType.IsInstanceOfType(instance) Then Return Nothing
                Try
                    Return TryCast(field.GetValue(instance), T)
                Catch ex As Exception When TypeOf ex Is MemberAccessException OrElse TypeOf ex Is TargetException OrElse
                    TypeOf ex Is ArgumentException OrElse TypeOf ex Is System.Security.SecurityException
                    Return Nothing
                End Try
            End Function

            Private Sub New(parent As Form, tooltips As Dictionary(Of ModernContextMenu.ModernMenuItem, String))
                _parent = parent
                _tooltips = tooltips
                _style = New FloatingToolTipStyle With {
                    .Font = New Font("Microsoft YaHei UI", 9.0F, FontStyle.Regular),
                    .BackColor = Color.FromArgb(245, 36, 36, 36),
                    .ForeColor = Color.Silver,
                    .BorderColor = Color.FromArgb(80, 220, 220, 220),
                    .BorderSize = 1, .BorderRadius = 10,
                    .Padding = New Padding(12, 10, 12, 10), .MaxWidth = 360
                }
                AddHandler _parent.MouseMove, AddressOf Schedule
                AddHandler _timer.Tick, AddressOf OnTimerTick
                _timer.Start()
            End Sub

            Private Sub Schedule(sender As Object, e As EventArgs)
                If _disposed OrElse _pending OrElse _parent.Disposing OrElse Not _parent.IsHandleCreated Then Return
                If sender Is _parent AndAlso _child IsNot Nothing AndAlso Not _child.IsDisposed Then Return
                ' 首次悬停在 MouseMove 返回后才创建子窗。切换分组时等待旧子窗释放。
                _pending = True
                Try
                    _parent.BeginInvoke(New Action(AddressOf PositionChild))
                Catch ex As InvalidOperationException
                    _pending = False
                End Try
            End Sub

            Private Sub PositionChild()
                _pending = False
                If _disposed OrElse _parent.IsDisposed OrElse Not _parent.Visible Then Return
                Dim child = ReadField(Of Form)(ChildField, _parent)
                If child Is Nothing OrElse child.IsDisposed OrElse child Is _child Then Return
                Dim menu = ReadField(Of ModernContextMenu)(MenuField, _parent)
                Dim submenu = ReadField(Of ModernContextMenu)(MenuField, child)
                Dim rows = ReadField(Of IReadOnlyList(Of Rectangle))(AreasField, _parent)
                Dim items = ReadField(Of IReadOnlyList(Of Rectangle))(AreasField, child)
                If menu Is Nothing OrElse submenu Is Nothing OrElse rows Is Nothing OrElse items Is Nothing OrElse items.Count = 0 Then Return

                If _child IsNot Nothing Then RemoveHandler _child.Disposed, AddressOf Schedule
                _child = child
                AddHandler child.Disposed, AddressOf Schedule
                _hoveredItem = Nothing
                _tip?.Dispose()
                _tip = Nothing
                For index = 0 To Math.Min(menu.Items.Count, rows.Count) - 1
                    If menu.Items(index).SubMenu IsNot submenu Then Continue For
                    Dim row = _parent.RectangleToScreen(rows(index))
                    Dim area = Screen.FromRectangle(row).WorkingArea
                    ' 子菜单首项与父项对齐，贴近下沿时只上移越界的部分，以便横向移入。
                    Dim top = Math.Clamp(row.Top - items(0).Top, area.Top, Math.Max(area.Top, area.Bottom - child.Height))
                    Dim rightSpace = area.Right - _parent.Right
                    Dim leftSpace = _parent.Left - area.Left
                    Dim left = If(rightSpace >= child.Width OrElse rightSpace >= leftSpace,
                                  _parent.Right, _parent.Left - child.Width)
                    left = Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - child.Width))
                    child.Location = New Point(left, top)
                    Return
                Next
            End Sub

            Private Function HoveredModel(ByRef bounds As Rectangle) As ModernContextMenu.ModernMenuItem
                If _child Is Nothing OrElse _child.IsDisposed OrElse Not _child.Visible Then Return Nothing
                Dim cursorPoint = Cursor.Position
                If Not _child.Bounds.Contains(cursorPoint) Then Return Nothing
                Dim menu = ReadField(Of ModernContextMenu)(MenuField, _child)
                Dim areas = ReadField(Of IReadOnlyList(Of Rectangle))(AreasField, _child)
                If menu Is Nothing OrElse areas Is Nothing Then Return Nothing
                Dim point = _child.PointToClient(cursorPoint)
                For i = 0 To Math.Min(menu.Items.Count, areas.Count) - 1
                    If areas(i).Contains(point) Then
                        bounds = areas(i)
                        Return menu.Items(i)
                    End If
                Next
                Return Nothing
            End Function

            Private Sub OnTimerTick(sender As Object, e As EventArgs)
                If _disposed Then Return
                If _parent.IsDisposed OrElse Not _parent.Visible Then
                    Dispose()
                    Return
                End If
                Try
                    ' 同时覆盖键盘展开及鼠标快速划过多个分组的情况。
                    PositionChild()
                    Dim bounds As Rectangle
                    Dim item = HoveredModel(bounds)
                    If item IsNot _hoveredItem Then
                        _hoveredItem = item
                        _hoverStart = Environment.TickCount64
                        If _tip IsNot Nothing AndAlso Not _tip.IsDisposed Then _tip.Hide()
                        Return
                    End If
                    If item Is Nothing OrElse Environment.TickCount64 - _hoverStart < 350 Then Return
                    If _tip IsNot Nothing AndAlso Not _tip.IsDisposed AndAlso _tip.Visible Then Return
                    Dim text As String = Nothing
                    If Not _tooltips.TryGetValue(item, text) OrElse String.IsNullOrWhiteSpace(text) Then Return
                    Dim row = _child.RectangleToScreen(bounds)
                    Dim area = Screen.FromRectangle(row).WorkingArea
                    Dim right = area.Right - row.Right >= CInt(380 * GlobalOptions.LayoutOf(_child).Scale)
                    Dim side = If(right, FloatingToolTipSide.Right, FloatingToolTipSide.Left)
                    Dim anchor As New Point(If(right, row.Right, row.Left), row.Top + Math.Max(1, row.Height \ 2))
                    If _tip Is Nothing OrElse _tip.IsDisposed Then _tip = New FloatingToolTipForm(_child)
                    _tip.ShowTip(text, anchor, _style, 8, side)
                Catch ex As InvalidOperationException
                    ' 切换子菜单时弹窗或提示的句柄可能已经被销毁。
                    _hoveredItem = Nothing
                End Try
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                If _disposed Then Return
                _disposed = True
                RemoveHandler _parent.MouseMove, AddressOf Schedule
                If _child IsNot Nothing Then RemoveHandler _child.Disposed, AddressOf Schedule
                _timer.Stop()
                RemoveHandler _timer.Tick, AddressOf OnTimerTick
                _timer.Dispose()
                _tip?.Dispose()
                _style.Font.Dispose()
            End Sub
        End Class
    End Class
End Namespace
