Imports System.Drawing
Imports FFmpegFreeUI.Ext.PluginSdk

' 质量页和样本页共用输入样式，SDK 会在切换主题时转换前缀颜色。
Friend Module ScoreEditors
    Friend ReadOnly PrefixColor As Color = Color.Orange

    Friend Function CreateMetric(ui As IExtPluginControlFactory) As IExtComboBox
        Return ui.CreateComboBox({"VMAF", "XPSNR"}, New ExtComboBoxOptions With {
            .PrefixText = "评分指标", .PrefixForeColor = PrefixColor, .Placeholder = "选择评分指标"
        })
    End Function

    Friend Function CreateModel(ui As IExtPluginControlFactory) As IExtComboBox
        Return ui.CreateComboBox({"Auto"}, New ExtComboBoxOptions With {
            .PrefixText = "VMAF 模型", .PrefixForeColor = PrefixColor, .Editable = True, .Placeholder = "Auto"
        })
    End Function

    Friend Function CreateInput(ui As IExtPluginControlFactory, prefix As String, placeholder As String) As IExtTextBox
        Dim editor = ui.CreateTextBox(New ExtTextBoxOptions With {
            .PrefixText = prefix, .PrefixForeColor = PrefixColor, .Placeholder = placeholder
        })
        editor.Control.AccessibleName = prefix
        Return editor
    End Function
End Module
