Imports System.Drawing
Imports System.Windows.Forms
Imports LakeUI

''' <summary>
''' 将 ab-av1 环境状态放在原生“质量值”输入框右侧，不参与宿主 Dock 布局。
''' </summary>
Friend NotInheritable Class QualityValueStatusAdornment
    Implements IDisposable

    Friend Const StatusControlName As String = "AbAv1QualityValueStatus"
    Private Const LogicalGap As Integer = 10
    Private Const NativeInfoIconReserve As Integer = 28

    Private ReadOnly _qualityValue As Control
    Private ReadOnly _hostRow As Control
    Private ReadOnly _status As HtmlColorLabel
    Private ReadOnly _sampleButton As ModernButton
    Private ReadOnly _uiScaleChangedHandler As EventHandler
    Private _active As Boolean
    Private _disposed As Boolean

    Public Sub New(qualityValue As Control, status As HtmlColorLabel,
                   Optional sampleButton As ModernButton = Nothing)
        If status Is Nothing Then Throw New ArgumentNullException(NameOf(status))
        _qualityValue = qualityValue
        _hostRow = qualityValue?.Parent
        _status = status
        _sampleButton = sampleButton
        _status.Anchor = AnchorStyles.Top Or AnchorStyles.Left Or AnchorStyles.Right
        _status.BackColor1 = Color.Transparent
        _status.Dock = DockStyle.None
        _status.TabStop = False
        _status.TextAlign = HtmlColorLabel.TextAlignEnum.MiddleLeft
        _status.Visible = False

        If _qualityValue Is Nothing OrElse _hostRow Is Nothing Then Return

        _hostRow.Controls.Add(_status)
        If _sampleButton IsNot Nothing Then
            _sampleButton.Dock = DockStyle.None
            _hostRow.Controls.Add(_sampleButton)
            _sampleButton.BringToFront()
        End If
        _status.BringToFront()
        _uiScaleChangedHandler = Sub(sender, e) UpdateBounds()
        AddHandler _hostRow.Layout, AddressOf HostLayoutChanged
        AddHandler _qualityValue.LocationChanged, AddressOf QualityValueBoundsChanged
        AddHandler _qualityValue.SizeChanged, AddressOf QualityValueBoundsChanged
        AddHandler GlobalOptions.UIScaleChanged, _uiScaleChangedHandler
        UpdateBounds()
    End Sub

    Friend ReadOnly Property IsAttached As Boolean
        Get
            Return _status.Parent Is _hostRow AndAlso _hostRow IsNot Nothing
        End Get
    End Property

    Public Sub SetActive(active As Boolean)
        If _disposed Then Return
        _active = active
        UpdateBounds()
        _status.Visible = active AndAlso IsAttached
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        If _disposed Then Return
        _disposed = True

        RemoveHandler GlobalOptions.UIScaleChanged, _uiScaleChangedHandler
        If _hostRow IsNot Nothing AndAlso Not _hostRow.IsDisposed Then
            RemoveHandler _hostRow.Layout, AddressOf HostLayoutChanged
        End If
        If _qualityValue IsNot Nothing AndAlso Not _qualityValue.IsDisposed Then
            RemoveHandler _qualityValue.LocationChanged, AddressOf QualityValueBoundsChanged
            RemoveHandler _qualityValue.SizeChanged, AddressOf QualityValueBoundsChanged
        End If
        If _status.Parent IsNot Nothing AndAlso Not _status.Parent.IsDisposed Then
            _status.Parent.Controls.Remove(_status)
        End If
        If Not _status.IsDisposed Then _status.Dispose()
        If _sampleButton IsNot Nothing Then
            _sampleButton.Parent?.Controls.Remove(_sampleButton)
            _sampleButton.Dispose()
        End If
    End Sub

    Private Sub HostLayoutChanged(sender As Object, e As LayoutEventArgs)
        UpdateBounds()
    End Sub

    Private Sub QualityValueBoundsChanged(sender As Object, e As EventArgs)
        UpdateBounds()
    End Sub

    Private Sub UpdateBounds()
        If _disposed OrElse
           _qualityValue Is Nothing OrElse
           _qualityValue.IsDisposed OrElse
           _hostRow Is Nothing OrElse
           _hostRow.IsDisposed Then Return

        Dim scale = ResolveScale(_qualityValue)
        Dim gap = Math.Max(1, CInt(Math.Round(LogicalGap * scale)))
        Dim infoReserve = If(HasNativeInfoIconSibling(), CInt(Math.Round(NativeInfoIconReserve * scale)), 0)
        Dim left = _qualityValue.Right + gap + infoReserve
        Dim right = _hostRow.ClientSize.Width - _hostRow.Padding.Right
        If _sampleButton IsNot Nothing Then
            Dim buttonWidth = Math.Min(Math.Max(0, right - left), CInt(Math.Round(108 * scale)))
            _sampleButton.DeviceLayout.SetBounds(left, _qualityValue.Top, buttonWidth, _qualityValue.Height)
            left += buttonWidth + gap
        End If
        _status.DeviceLayout.SetBounds(left, _qualityValue.Top, Math.Max(0, right - left), _qualityValue.Height)
        If _active Then _status.BringToFront()
    End Sub

    Private Function HasNativeInfoIconSibling() As Boolean
        If _hostRow Is Nothing OrElse _hostRow.IsDisposed Then Return False
        For Each child As Control In _hostRow.Controls
            If child Is _status OrElse child Is _sampleButton OrElse Not child.Visible Then Continue For
            Dim label = TryCast(child, HtmlColorLabel)
            If label IsNot Nothing AndAlso
               label.Dock = DockStyle.Fill AndAlso
               Not String.IsNullOrWhiteSpace(label.ToolTipText) Then
                Return True
            End If
        Next
        Return False
    End Function

    Private Shared Function ResolveScale(control As Control) As Double
        Dim layoutScale = CDbl(GlobalOptions.LayoutOf(control).Scale)
        Dim fallbackScale = If(control.IsHandleCreated,
                               (control.DeviceDpi / 96.0R) * CDbl(GlobalOptions.UIScale),
                               CDbl(GlobalOptions.UIScale))
        Return Math.Max(0.25R, Math.Max(layoutScale, fallbackScale))
    End Function

End Class
