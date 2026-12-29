Imports System
Imports System.Drawing
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk
Imports LakeUI

Namespace videoenhancer
    Public Partial Class PluginPanel
        ' v2.7 未提供数值输入框。主题标签仍由 SDK 创建，只有数值框及容纳它的行使用 LakeUI。
        Private _numRtxHdrContrast, _numRtxHdrSaturation, _numRtxHdrMiddleGray, _numRtxHdrMaxLuminance As ModernNumericUpDown
        Private _syncingRtxHdrParameters As Boolean

        Private Sub BuildHdrNumericFields(section As IExtSection)
            _numRtxHdrContrast = CreateIntegerBox(0, 200, _config.RtxHdrContrast)
            _numRtxHdrSaturation = CreateIntegerBox(0, 200, _config.RtxHdrSaturation)
            _numRtxHdrMiddleGray = CreateIntegerBox(10, 100, _config.RtxHdrMiddleGray)
            _numRtxHdrMaxLuminance = CreateIntegerBox(400, 2000, _config.RtxHdrMaxLuminance, 10)
            AddNumericPair(section, _pageUpscale, _cmbRtxHdrMode, "对比度 (0–200)", _numRtxHdrContrast, "饱和度 (0–200)", _numRtxHdrSaturation)
            AddNumericPair(section, _pageUpscale, _cmbRtxHdrMode, "中灰度 (10–100)", _numRtxHdrMiddleGray, "最大亮度 (400–2000 nit)", _numRtxHdrMaxLuminance)
            For Each editor In {_numRtxHdrContrast, _numRtxHdrSaturation, _numRtxHdrMiddleGray, _numRtxHdrMaxLuminance}
                AddHandler editor.ValueChanged, AddressOf OnHdrNumberChanged
            Next
        End Sub

        Private Sub OnHdrNumberChanged(sender As Object, e As EventArgs)
            If _syncingRtxHdrParameters OrElse IsDisposed OrElse Disposing Then Return
            _config.RtxHdrContrast = PluginConfig.ClampRtxHdrContrast(CInt(_numRtxHdrContrast.Value))
            _config.RtxHdrSaturation = PluginConfig.ClampRtxHdrSaturation(CInt(_numRtxHdrSaturation.Value))
            _config.RtxHdrMiddleGray = PluginConfig.ClampRtxHdrMiddleGray(CInt(_numRtxHdrMiddleGray.Value))
            _config.RtxHdrMaxLuminance = PluginConfig.ClampRtxHdrMaxLuminance(CInt(_numRtxHdrMaxLuminance.Value))
            _config.Save()
        End Sub

        Private Sub SyncRtxHdrNumericControls()
            ' SDK 静默作用域不包含自定义控件。载入预设时单独禁止回写。
            _syncingRtxHdrParameters = True
            Try
                _numRtxHdrContrast.Value = PluginConfig.ClampRtxHdrContrast(_config.RtxHdrContrast)
                _numRtxHdrSaturation.Value = PluginConfig.ClampRtxHdrSaturation(_config.RtxHdrSaturation)
                _numRtxHdrMiddleGray.Value = PluginConfig.ClampRtxHdrMiddleGray(_config.RtxHdrMiddleGray)
                _numRtxHdrMaxLuminance.Value = PluginConfig.ClampRtxHdrMaxLuminance(_config.RtxHdrMaxLuminance)
            Finally
                _syncingRtxHdrParameters = False
            End Try
        End Sub

        ' 模型能力可逐级调整，保留箭头、方向键与滚轮步进。只有 HDR 参数需要锁定步进。
        Private Shared Function CreateModelIntegerBox(maximum As Integer, value As Integer) As ModernNumericUpDown
            Return New ModernNumericUpDown With {
                .AutoSize = False, .Size = New Size(150, 32), .Editable = True, .DecimalPlaces = 0,
                .Maximum = maximum, .Minimum = 1, .Value = Math.Clamp(value, 1, maximum), .Increment = 1,
                .BackColor = Color.Transparent, .BackColor1 = Color.FromArgb(40, 220, 220, 220),
                .BorderColor = Color.Transparent, .BorderColorFocus = Color.FromArgb(80, 220, 220, 220),
                .BorderSize = 0, .BorderRadius = 10
            }
        End Function

        Private Shared Function CreateIntegerBox(minimum As Integer, maximum As Integer, value As Integer,
                                                 Optional increment As Integer = 1) As ModernNumericUpDown
            Return New IntegerBox With {
                .AutoSize = False, .Size = New Size(200, 32), .Editable = True, .DecimalPlaces = 0,
                .Maximum = maximum, .Minimum = minimum, .Value = Math.Clamp(value, minimum, maximum), .Increment = increment,
                .ButtonAreaWidth = 1, .DividerSize = 0,
                .ButtonBackColor1 = Color.Transparent, .ButtonBackColor2 = Color.Transparent,
                .HoverButtonBackColor1 = Color.Transparent, .HoverButtonBackColor2 = Color.Transparent,
                .PressedButtonBackColor1 = Color.Transparent, .PressedButtonBackColor2 = Color.Transparent,
                .ArrowColor = Color.Transparent, .HoverArrowColor = Color.Transparent, .PressedArrowColor = Color.Transparent,
                .Padding = New Padding(10, 0, 10, 0), .TextAlign = ModernNumericUpDown.TextAlignMode.Left,
                .BackColor = Color.Transparent, .BackColor1 = Color.FromArgb(40, 220, 220, 220),
                .BorderColor = Color.Transparent, .BorderColorFocus = Color.FromArgb(80, 220, 220, 220),
                .BorderSize = 0, .BorderRadius = 10
            }
        End Function

        Private Sub AddNumericPair(section As IExtSection, viewport As IExtPage, reference As IExtControl,
                                   firstCaption As String, first As ModernNumericUpDown,
                                   secondCaption As String, second As ModernNumericUpDown)
            Dim row As New NumericPairPanel(section.Control)
            Dim prefix As New ExtLabelOptions With {.ForeColor = Color.Orange}
            row.AddField(_ui.CreateLabel(firstCaption, prefix).Control, first, viewport.Control, reference.Control)
            row.AddField(_ui.CreateLabel(secondCaption, prefix).Control, second, viewport.Control, reference.Control)
            section.AddCustomControl(row)
        End Sub

        Private NotInheritable Class NumericPairPanel
            Inherits ModernPanel

            Public Sub New(source As Control)
                BackgroundSource = source
                BackColor = Color.Transparent
                BackColor1 = Color.Transparent
                BorderSize = 0
                BorderRadius = 0
                LayoutMode = LayoutModeEnum.Absolute
                ScrollBarMode = ScrollMode.None
                TransparentRenderMode = TransparentRenderModeEnum.SkipWhenFullyTransparent
            End Sub

            Public Sub AddField(caption As Control, editor As ModernNumericUpDown, viewport As Control, reference As Control)
                If TypeOf editor Is IntegerBox Then
                    Dim wheel As New ParameterWheelRouter(editor, viewport)
                End If
                editor.BackgroundSource = Me
                Dim applyTheme As Action =
                    Sub()
                        If editor.IsDisposed OrElse editor.Disposing OrElse reference.IsDisposed Then Return
                        ' 数值和光标跟随同一区域的 SDK 输入框，不继承橙色前缀。
                        editor.Font = reference.Font
                        editor.ForeColor = reference.ForeColor
                        editor.CaretColor = reference.ForeColor
                        If TypeOf reference Is ModernComboBox Then
                            editor.BackColor1 = DirectCast(reference, ModernComboBox).BackColor1
                        ElseIf TypeOf reference Is ModernTextBox Then
                            editor.BackColor1 = DirectCast(reference, ModernTextBox).BackColor1
                        End If
                    End Sub
                AddHandler reference.FontChanged, Sub() applyTheme()
                AddHandler reference.ForeColorChanged,
                    Sub()
                        If editor.IsHandleCreated AndAlso Not editor.Disposing Then editor.BeginInvoke(applyTheme)
                    End Sub
                AddHandler editor.HandleCreated, Sub() applyTheme()
                applyTheme()
                Controls.Add(caption)
                Controls.Add(editor)
            End Sub

            Public Overrides Function GetPreferredSize(proposedSize As Size) As Size
                Return New Size(proposedSize.Width, ArrangeFields(proposedSize.Width, False))
            End Function

            Protected Overrides Sub OnLayout(levent As LayoutEventArgs)
                MyBase.OnLayout(levent)
                If Controls.Count = 4 Then ArrangeFields(DeviceLayout.ClientSize.Width, True)
            End Sub

            ' SDK 分区用设备像素询问首选高度。宽度不足时每组独占一行，极窄时标题放到数值上方。
            Private Function ArrangeFields(width As Integer, apply As Boolean) As Integer
                If Controls.Count <> 4 Then Return 32
                Dim scale = D3D_D2DInterop.GetCurrentDpiScale(Me)
                Dim gap = CInt(10 * scale)
                Dim line = CInt(32 * scale)
                Dim captionWidth = 0
                For i = 0 To 2 Step 2
                    Dim caption = Controls(i)
                    Dim size = D3D_TextInterop.MeasureText(caption.Text, caption.Font, New Size(Integer.MaxValue, Integer.MaxValue),
                        TextFormatFlags.NoPrefix Or TextFormatFlags.SingleLine Or TextFormatFlags.NoPadding, scale)
                    captionWidth = Math.Max(captionWidth, size.Width + CInt(4 * scale))
                    line = Math.Max(line, size.Height + gap)
                Next
                Dim minimum = captionWidth + gap + CInt(84 * scale)
                Dim columns = If(width >= 2 * minimum + gap, 2, 1)
                Dim fieldWidth = Math.Max(0, (width - (columns - 1) * gap) \ columns)
                Dim stacked = fieldWidth < minimum
                Dim fieldHeight = If(stacked, 2 * line, line)
                If apply Then
                    For i = 0 To 1
                        Dim x = (i Mod columns) * (fieldWidth + gap)
                        Dim y = (i \ columns) * (fieldHeight + gap)
                        Dim offset = If(stacked, 0, captionWidth + gap)
                        Controls(2 * i).SetBounds(x, y, If(stacked, fieldWidth, captionWidth), line)
                        Controls(2 * i + 1).SetBounds(x + offset, y + If(stacked, line, 0), fieldWidth - offset, line)
                    Next
                End If
                Return If(columns = 2, fieldHeight, 2 * fieldHeight + gap)
            End Function
        End Class

        ' 只允许直接输入整数，禁用方向键和隐藏按钮步进。滚轮由 ParameterWheelRouter 转给页面。
        Private NotInheritable Class IntegerBox
            Inherits ModernNumericUpDown

            Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
                Select Case e.KeyCode
                    Case Keys.Up, Keys.Down, Keys.PageUp, Keys.PageDown
                        e.Handled = True
                        Return
                End Select
                MyBase.OnKeyDown(e)
            End Sub

            Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
                If e.Button = MouseButtons.Left AndAlso e.X >= Math.Max(0, DeviceLayout.ClientSize.Width - 6) Then
                    Focus()
                    Return
                End If
                MyBase.OnMouseDown(e)
            End Sub

            ' 数字框由窄变宽时重置左对齐文本的滚动偏移，防止四位亮度的首位被裁掉。
            Protected Overrides Sub OnSizeChanged(e As EventArgs)
                ResetViewportDuringLayout(Sub() MyBase.OnSizeChanged(e))
            End Sub

            Protected Overrides Sub OnFontChanged(e As EventArgs)
                ResetViewportDuringLayout(Sub() MyBase.OnFontChanged(e))
            End Sub

            Private Sub ResetViewportDuringLayout(action As Action)
                Dim original = TextAlign
                If original = TextAlignMode.Left Then TextAlign = TextAlignMode.Center
                Try
                    action()
                Finally
                    If original = TextAlignMode.Left Then TextAlign = original
                End Try
            End Sub
        End Class
    End Class
End Namespace
