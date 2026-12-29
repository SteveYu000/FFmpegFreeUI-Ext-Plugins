Imports System
Imports System.Collections.Generic
Imports System.Drawing
Imports System.Linq
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI

Namespace videoenhancer
    Public Partial Class PluginPanel
        Private _picPreview As PixelPictureBox
        Private _cmbTask As IExtComboBox
        Private _cmbRate As IExtComboBox
        Private _lblPreviewStatus As IExtLabel
        Private ReadOnly _taskIds As New List(Of String)()
        Private _engine As PreviewEngine
        Private _lastPreviewImage As Image

        Private Sub BuildOfficialPreviewPage()
            Dim header = _ui.CreateVerticalLayout(New ExtLayoutOptions With {.Padding = New Padding(0, 0, 0, 10)})
            Dim heading = _ui.CreateHorizontalLayout()
            heading.Add(_ui.CreateLabel("实时预览", New ExtLabelOptions With {.FontSizeInPoints = 13}))
            heading.Add(_ui.CreateLabel("队列画面监看", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}),
                        1, New ExtLayoutItemOptions With {.VerticalAlignment = ExtLayoutAlignment.Center})
            header.Add(heading)
            _cmbTask = _ui.CreateComboBox(Array.Empty(Of String)(), New ExtComboBoxOptions With {
                .PrefixText = "预览任务", .Placeholder = "选择要预览的任务…"
            })
            _cmbRate = _ui.CreateComboBox({"0.5 秒", "1 秒", "2 秒", "3 秒", "关键帧模式"},
                                          New ExtComboBoxOptions With {.PrefixText = "刷新频率", .Placeholder = "切换频率…"})
            Dim taskWheel As New ParameterWheelRouter(_cmbTask.Control, _pagePreview.Control)
            Dim rateWheel As New ParameterWheelRouter(_cmbRate.Control, _pagePreview.Control)
            _cmbRate.SelectedIndex = 1
            AddHandler _cmbTask.SelectedIndexChanged, AddressOf OnTaskSelected
            AddHandler _cmbRate.SelectedIndexChanged, AddressOf OnRateSelected
            Dim inputs = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True})
            inputs.Add(_cmbTask, 1, New ExtLayoutItemOptions With {.MinimumWidth = 245})
            inputs.Add(_ui.CreateLabel("可查看处理中或已经完成的帧", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}),
                       options:=New ExtLayoutItemOptions With {.Width = 210, .VerticalAlignment = ExtLayoutAlignment.Center})
            header.Add(inputs)
            _lblPreviewStatus = _ui.CreateLabel("等待编码队列任务…", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary})
            header.Add(_lblPreviewStatus)
            _pagePreview.AddLayout(header)

            Dim footer = _ui.CreateHorizontalLayout(New ExtLayoutOptions With {.Wrap = True, .Padding = New Padding(0, 10, 0, 0)})
            footer.Add(_ui.CreateLabel("预览会跟随任务进度，慢速处理时短暂停顿属于正常现象。", New ExtLabelOptions With {.Tone = ExtControlTone.Secondary}),
                       1, New ExtLayoutItemOptions With {.MinimumWidth = 160, .VerticalAlignment = ExtLayoutAlignment.Center})
            footer.Add(_cmbRate, options:=New ExtLayoutItemOptions With {.Width = 210, .VerticalAlignment = ExtLayoutAlignment.Center})
            _pagePreview.AddLayout(footer)
            footer.Control.Dock = DockStyle.Bottom

            ' 按可用空间缩放画面，避免固定高度把刷新频率挤出页面。
            _picPreview = New PixelPictureBox With {
                .AccessibleName = "当前视频画面", .Dock = DockStyle.Fill, .ShowSelection = False, .TabStop = False,
                .BackColor = Color.Transparent, .BackColor1 = Color.FromArgb(40, 0, 0, 0),
                .BorderSize = 1, .BorderColor = Color.FromArgb(70, 150, 150, 150), .BackgroundSource = _pagePreview.Control
            }
            _pagePreview.Control.Controls.Add(_picPreview)
            _picPreview.BringToFront()
        End Sub

        Private Sub StartPreviewEngine()
            _engine = New PreviewEngine(_config, View) With {.PreviewVisible = False}
            AddHandler _engine.TasksChanged, AddressOf OnPreviewTasksChanged
            AddHandler _engine.FrameReady, AddressOf OnPreviewFrameReady
            AddHandler _engine.StatusChanged, AddressOf OnPreviewStatusChanged
            AddHandler _pagePreview.Control.VisibleChanged, Sub() UpdatePreviewVisibility()
            AddHandler View.VisibleChanged, Sub() UpdatePreviewVisibility()
            OnRateSelected(Nothing, EventArgs.Empty)
            UpdatePreviewVisibility()
            _engine.Start()
        End Sub

        Private Sub UpdatePreviewVisibility()
            If _engine Is Nothing OrElse IsDisposed OrElse Disposing Then Return
            Dim active = View.Visible AndAlso SelectedToolPage() Is _pagePreview AndAlso _pagePreview.Control.Visible
            If _engine.PreviewVisible <> active Then _engine.PreviewVisible = active
        End Sub

        Private Sub OnRateSelected(sender As Object, e As EventArgs)
            If _engine Is Nothing Then
                Return
            End If
            Select Case _cmbRate.SelectedIndex
                Case 0 : _engine.IntervalSeconds = 0.5
                Case 1 : _engine.IntervalSeconds = 1.0
                Case 2 : _engine.IntervalSeconds = 2.0
                Case 3 : _engine.IntervalSeconds = 3.0
                Case 4 : _engine.SetKeyframeMode(True)
            End Select
        End Sub

        Private Sub OnTaskSelected(sender As Object, e As EventArgs)
            If _engine Is Nothing Then
                Return
            End If
            Dim idx = _cmbTask.SelectedIndex
            If idx >= 0 AndAlso idx < _taskIds.Count Then
                _engine.SelectedTaskId = _taskIds(idx)
            End If
        End Sub

        Private Sub OnPreviewTasksChanged(sender As Object, tasks As List(Of PreviewTaskInfo))
            If IsDisposed Then Return
            Dim selected = _engine.SelectedTaskId
            Using _cmbTask.SuppressValueNotifications()
                _taskIds.Clear()
                _taskIds.AddRange(tasks.Select(Function(item) item.Id))
                _cmbTask.SetItems(tasks.Select(Function(item) item.ToString()).ToArray())
                _cmbTask.Placeholder = If(tasks.Count = 0, "暂无执行中的任务", "选择要预览的任务…")
                _cmbTask.SelectedIndex = If(tasks.Count = 0, -1, Math.Max(0, _taskIds.IndexOf(selected)))
            End Using
            If tasks.Count > 0 Then OnTaskSelected(sender, EventArgs.Empty)
        End Sub

        Private Sub OnPreviewFrameReady(sender As Object, image As Image)
            If image Is Nothing Then Return
            If IsDisposed OrElse _picPreview.IsDisposed Then
                PreviewPictureSource.Release(image)
                Return
            End If
            Try
                _picPreview.Source = PreviewPictureSource.Create(image)
                Dim previous = _lastPreviewImage
                _lastPreviewImage = image
                If previous IsNot image Then PreviewPictureSource.Release(previous)
            Catch ex As Exception
                If _lastPreviewImage IsNot image Then PreviewPictureSource.Release(image)
                OnPreviewStatusChanged(sender, "预览显示失败：" & ex.Message, True)
            End Try
        End Sub

        Private Sub OnPreviewStatusChanged(sender As Object, text As String, isError As Boolean)
            If IsDisposed Then Return
            _lblPreviewStatus.Tone = If(isError, ExtControlTone.Danger, ExtControlTone.Success)
            _lblPreviewStatus.Text = text
        End Sub

        Private Sub OnTabChanged(sender As Object, e As EventArgs)
            If IsDisposed OrElse Disposing Then Return
            UpdatePreviewVisibility()
            Dim page = SelectedToolPage()
            If page Is _pageDownloader Then
                LoadDownloadModels(False)
            ElseIf page Is _pageImporter Then
                LoadUserModels()
            ElseIf page Is _pageTutorial Then
                EnsureMarkdownPage(_pageTutorial)
            End If
        End Sub
    End Class
End Namespace
