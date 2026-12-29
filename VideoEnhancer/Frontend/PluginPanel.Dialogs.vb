Imports System
Imports System.Collections.Generic
Imports System.Windows.Forms
Imports LakeUI

Namespace videoenhancer
    Public Partial Class PluginPanel
        ' SDK 的弹出菜单不含模态提示和独立窗体外观服务。
        Friend Shared Function ShowConfirm(owner As IWin32Window, prompt As String, title As String,
                                           Optional defaultYes As Boolean = False) As Boolean
            Dim buttons As New List(Of ExMsgBoxModule.ExMsgBoxButton)()
            If defaultYes Then
                buttons.Add(New ExMsgBoxModule.ExMsgBoxButton("是", True))
                buttons.Add(New ExMsgBoxModule.ExMsgBoxButton("否", False))
            Else
                buttons.Add(New ExMsgBoxModule.ExMsgBoxButton("否", False))
                buttons.Add(New ExMsgBoxModule.ExMsgBoxButton("是", True))
            End If
            Dim result = ExMsgBoxModule.ExMsgBox(prompt, buttons, title, 0, owner)
            Return result = If(defaultYes, 0, 1)
        End Function

        Friend Shared Sub ShowInfo(owner As IWin32Window, prompt As String, title As String)
            Dim buttons As New List(Of ExMsgBoxModule.ExMsgBoxButton) From {
                New ExMsgBoxModule.ExMsgBoxButton("确定", True)
            }
            ExMsgBoxModule.ExMsgBox(prompt, buttons, title, 0, owner)
        End Sub

        Private Function ShowPluginDialog(dialog As Form) As DialogResult
            Dim chrome As ThisIsYourWindow = Nothing
            Dim ancestor As Control = View
            While ancestor IsNot Nothing
                Dim window = TryCast(ancestor, Form)
                If window IsNot Nothing AndAlso ThisIsYourWindow.TryGetAttached(window, chrome) Then Exit While
                ancestor = ancestor.Parent
            End While
            If chrome Is Nothing Then Return dialog.ShowDialog(View)
            ' 等独立窗口创建句柄、确定 DPI 后再附着主窗体的外观。
            Dim attach As EventHandler = Sub() chrome.Attach(dialog)
            AddHandler dialog.Load, attach
            Try
                Return dialog.ShowDialog(View)
            Finally
                RemoveHandler dialog.Load, attach
                chrome.Detach(dialog)
            End Try
        End Function

        Private Function AskBackendAction(label As String) As Integer
            Dim buttons As New List(Of ExMsgBoxModule.ExMsgBoxButton) From {
                New ExMsgBoxModule.ExMsgBoxButton("重试", True),
                New ExMsgBoxModule.ExMsgBoxButton("结束进程", False),
                New ExMsgBoxModule.ExMsgBoxButton("取消", False)
            }
            Return ExMsgBoxModule.ExMsgBox(label & " 正在占用本插件后端。", buttons, "后端被占用", 0, View)
        End Function
    End Class
End Namespace
