Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk

''' <summary>每个质量页有自己的样本编码子页，导航与未保存的预设快照由宿主管理。</summary>
Friend NotInheritable Class SampleEncodePageHost
    Implements IDisposable

    Private ReadOnly _context As IExtPluginUiContext
    Private ReadOnly _ui As IExtPluginControlFactory
    Private ReadOnly _panel As IExtParameterPanel
    Private _navigation As IExtParameterSubPage
    Private _page As SampleEncodePanel
    Private _disposed As Boolean

    Public Sub New(context As IExtPluginUiContext, ui As IExtPluginControlFactory)
        _context = context
        _ui = ui
        _panel = context.GetParameterPanel()
    End Sub

    Friend ReadOnly Property Page As SampleEncodePanel
        Get
            Return _page
        End Get
    End Property

    Public Sub Open()
        If _disposed Then Return
        If _panel Is Nothing Then
            Throw New NotSupportedException("当前宿主未提供 Ext v2.7 参数面板子页和预设快照接口。")
        End If
        ' 返回会保留队列。宿主若单独销毁了视图，对应的子页句柄也已失效。
        If _page IsNot Nothing AndAlso _page.IsDisposed Then
            _navigation?.Dispose()
            _navigation = Nothing
            _page = Nothing
        End If
        If _navigation Is Nothing Then _navigation = _panel.CreateSubPage(AddressOf CreatePage)
        _page?.RefreshFromHost()
        _navigation.Show()
    End Sub

    Private Function CreatePage() As Control
        Dim state = AbAv1PluginState.Deserialize(_context.StateJson)
        Dim nativeCrf = If(state.Enabled, String.Empty,
                           _context.GetAnchorControl(ExtFFmpegFreeUIUiAnchors.ParametersVideoQualityValue)?.Text)
        _page = New SampleEncodePanel(_ui, AddressOf _panel.CapturePresetJson, AddressOf Back, state, nativeCrf)
        Return _page.View
    End Function

    Public Sub Back()
        If Not _disposed Then _navigation?.Back()
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        If _disposed Then Return
        _disposed = True
        _navigation?.Dispose()
        _page?.Dispose()
        _navigation = Nothing
        _page = Nothing
    End Sub
End Class
