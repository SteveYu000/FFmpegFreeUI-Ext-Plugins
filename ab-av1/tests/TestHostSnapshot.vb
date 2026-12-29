Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk

' 每个面板拥有独立的未保存预设和子页，返回时保留队列，卸载时释放页面。
Friend NotInheritable Class TestParameterPanel
    Implements IExtParameterPanel

    Public Property CurrentPreset As String
    Public Property CaptureCount As Integer
    Public Property Detail As TestSubPage

    Public Function CapturePresetJson() As String Implements IExtParameterPanel.CapturePresetJson
        CaptureCount += 1
        Return CurrentPreset
    End Function

    Public Function CreateSubPage(createPage As Func(Of Control)) As IExtParameterSubPage Implements IExtParameterPanel.CreateSubPage
        Detail = New TestSubPage(createPage)
        Return Detail
    End Function
End Class

Friend NotInheritable Class TestSubPage
    Implements IExtParameterSubPage

    Private ReadOnly _createPage As Func(Of Control)
    Private _current As Boolean
    Public Property View As Control
    Public Property IsDisposed As Boolean

    Public Sub New(createPage As Func(Of Control))
        _createPage = createPage
    End Sub

    Public ReadOnly Property IsCurrent As Boolean Implements IExtParameterSubPage.IsCurrent
        Get
            Return _current
        End Get
    End Property

    Public Sub Show() Implements IExtParameterSubPage.Show
        ObjectDisposedException.ThrowIf(IsDisposed, Me)
        If View Is Nothing Then
            View = _createPage()
            If View.Parent IsNot Nothing Then Throw New InvalidOperationException("子页必须由宿主挂载。")
        End If
        View.Visible = True
        _current = True
    End Sub

    Public Sub Back() Implements IExtParameterSubPage.Back
        If Not _current Then Return
        _current = False
        View.Visible = False
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        Back()
        IsDisposed = True
        View?.Dispose()
    End Sub
End Class
