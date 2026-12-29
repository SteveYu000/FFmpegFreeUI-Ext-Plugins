Imports System.Drawing
Imports System.IO
Imports System.Reflection
Imports System.Runtime.Loader
Imports System.Windows.Forms
Imports FFmpegFreeUI.Ext.PluginSdk

' 默认只模拟插件使用的 SDK 行为。指定宿主目录时，记录实际工厂创建的同一批接口，以便复用断言。
Friend NotInheritable Class TestControlFactory
    Implements IExtPluginControlFactory

    Private Shared ReadOnly Host As New Lazy(Of IExtPluginControlFactory)(AddressOf LoadHost)
    Private ReadOnly _real As IExtPluginControlFactory = Host.Value
    Private ReadOnly _created As New List(Of IExtControl)
    Public ReadOnly Property Controls As IReadOnlyList(Of IExtControl) = _created
    Public ReadOnly Property IsReal As Boolean = _real IsNot Nothing

    Private Shared Function LoadHost() As IExtPluginControlFactory
        Dim directory = Environment.GetEnvironmentVariable("AB_AV1_TEST_HOST")
        If String.IsNullOrWhiteSpace(directory) Then Return Nothing
        directory = Path.GetFullPath(directory)
        Dim context As New AssemblyLoadContext("AB-AV1 tests")
        ' SDK 和框架留在默认上下文，以保证类型身份一致。
        AddHandler context.Resolving,
            Function(loader, name)
                Dim fileName = Path.Combine(directory, name.Name & ".dll")
                Return If(File.Exists(fileName), loader.LoadFromAssemblyPath(fileName), Nothing)
            End Function
        Dim assembly = context.LoadFromAssemblyPath(Path.Combine(directory, "FFmpegFreeUI.Ext.PluginHost.dll"))
        Dim factoryType = assembly.GetType("FFmpegFreeUI.Ext主题控件工厂", throwOnError:=True)
        Return DirectCast(Activator.CreateInstance(factoryType, nonPublic:=True), IExtPluginControlFactory)
    End Function

    Private Function Record(Of T As IExtControl)(item As T) As T
        _created.Add(item)
        Return item
    End Function

    Public Function CreatePage(Optional options As ExtPageOptions = Nothing) As IExtPage Implements IExtPluginControlFactory.CreatePage
        Return Record(If(_real?.CreatePage(options), New TestPage()))
    End Function

    Public Function CreateSection(title As String, Optional options As ExtSectionOptions = Nothing) As IExtSection Implements IExtPluginControlFactory.CreateSection
        If Not IsReal Then Throw New NotSupportedException()
        Return Record(_real.CreateSection(title, options))
    End Function

    Public Function CreateVerticalLayout(Optional options As ExtLayoutOptions = Nothing) As IExtBoxLayout Implements IExtPluginControlFactory.CreateVerticalLayout
        Return Record(If(_real?.CreateVerticalLayout(options), New TestBox()))
    End Function

    Public Function CreateHorizontalLayout(Optional options As ExtLayoutOptions = Nothing) As IExtBoxLayout Implements IExtPluginControlFactory.CreateHorizontalLayout
        Return Record(If(_real?.CreateHorizontalLayout(options), New TestBox()))
    End Function

    Public Function CreateGridLayout(Optional options As ExtLayoutOptions = Nothing) As IExtGridLayout Implements IExtPluginControlFactory.CreateGridLayout
        Return Record(If(_real?.CreateGridLayout(options), New TestGrid()))
    End Function

    Public Function CreateButton(text As String, Optional options As ExtButtonOptions = Nothing) As IExtButton Implements IExtPluginControlFactory.CreateButton
        Return Record(If(_real?.CreateButton(text, options), New TestButton(text, If(options, New ExtButtonOptions()))))
    End Function

    Public Function CreateLabel(text As String, Optional options As ExtLabelOptions = Nothing) As IExtLabel Implements IExtPluginControlFactory.CreateLabel
        Return Record(If(_real?.CreateLabel(text, options), New TestLabel With {
            .Text = text, .Tone = If(options?.Tone, ExtControlTone.Default),
            .TextAlign = If(options?.TextAlign, HorizontalAlignment.Left), .ToolTip = options?.ToolTip}))
    End Function

    Public Function CreateTextBox(Optional options As ExtTextBoxOptions = Nothing) As IExtTextBox Implements IExtPluginControlFactory.CreateTextBox
        Return Record(If(_real?.CreateTextBox(options), New TestTextBox With {
            .Placeholder = options?.Placeholder, .PrefixText = options?.PrefixText, .PrefixForeColor = options?.PrefixForeColor}))
    End Function

    Public Function CreateComboBox(items As IReadOnlyList(Of String), Optional options As ExtComboBoxOptions = Nothing) As IExtComboBox Implements IExtPluginControlFactory.CreateComboBox
        Return Record(If(_real?.CreateComboBox(items, options), New TestComboBox(items, If(options, New ExtComboBoxOptions()))))
    End Function

    Public Function CreateCheckBox(text As String, Optional options As ExtCheckBoxOptions = Nothing) As IExtCheckBox Implements IExtPluginControlFactory.CreateCheckBox
        Return Record(If(_real?.CreateCheckBox(text, options), New TestCheckBox With {
            .Text = text, .Checked = If(options?.Checked, False), .Description = options?.Description}))
    End Function

    Public Function CreateTable(columns As IReadOnlyList(Of ExtTableColumn), Optional options As ExtTableOptions = Nothing) As IExtTable Implements IExtPluginControlFactory.CreateTable
        Return Record(If(_real?.CreateTable(columns, options), New TestTable(columns)))
    End Function

    Public Function CreateTextViewer(Optional options As ExtTextViewerOptions = Nothing) As IExtTextViewer Implements IExtPluginControlFactory.CreateTextViewer
        Return Record(If(_real?.CreateTextViewer(options), New TestViewer()))
    End Function

    Public Function CreateProgressRing(Optional diameter As Integer = 24) As IExtProgressRing Implements IExtPluginControlFactory.CreateProgressRing
        Return Record(If(_real?.CreateProgressRing(diameter), New TestRing(diameter)))
    End Function

    Public Function CreatePopupMenu(items As IReadOnlyList(Of ExtPopupMenuItem)) As IExtPopupMenu Implements IExtPluginControlFactory.CreatePopupMenu
        Return If(_real?.CreatePopupMenu(items), New TestMenu())
    End Function

    Public Function CreateChoiceBox(items As IReadOnlyList(Of ExtChoice), Optional options As ExtComboBoxOptions = Nothing) As IExtChoiceBox Implements IExtPluginControlFactory.CreateChoiceBox
        Throw New NotSupportedException()
    End Function
    Public Function CreateListBox(items As IReadOnlyList(Of String), Optional height As Integer = 180) As IExtListBox Implements IExtPluginControlFactory.CreateListBox
        Throw New NotSupportedException()
    End Function
    Public Function CreateSlider(Optional minimum As Double = 0, Optional maximum As Double = 100, Optional [step] As Double = 1) As IExtSlider Implements IExtPluginControlFactory.CreateSlider
        Throw New NotSupportedException()
    End Function
    Public Function CreateSwitch(Optional isChecked As Boolean = False) As IExtSwitch Implements IExtPluginControlFactory.CreateSwitch
        Throw New NotSupportedException()
    End Function
    Public Function CreateProgressBar(Optional maximum As Integer = 100) As IExtProgressBar Implements IExtPluginControlFactory.CreateProgressBar
        Throw New NotSupportedException()
    End Function
    Public Function CreateTabList() As IExtTabList Implements IExtPluginControlFactory.CreateTabList
        Throw New NotSupportedException()
    End Function

    ' 保留实际的 WinForms 父子关系，模拟显隐、禁用、句柄创建、事件和释放，不模拟像素排版。
    Private MustInherit Class TestControl
        Implements IExtControl, IExtValueNotificationScope

        Public ReadOnly Property Control As Control = New Panel() Implements IExtControl.Control
        Private _parent As TestControl
        Private _suppression As Integer

        Public Property Visible As Boolean Implements IExtControl.Visible
            Get
                Return Control.Visible
            End Get
            Set(value As Boolean)
                Control.Visible = value
            End Set
        End Property

        Public Property Enabled As Boolean Implements IExtControl.Enabled
            Get
                Return Control.Enabled
            End Get
            Set(value As Boolean)
                Control.Enabled = value
            End Set
        End Property

        Protected Sub Attach(item As IExtControl)
            DirectCast(item, TestControl)._parent = Me
            Control.Controls.Add(item.Control)
        End Sub

        Protected ReadOnly Property Muted As Boolean
            Get
                Return _suppression > 0 OrElse (_parent IsNot Nothing AndAlso _parent.Muted)
            End Get
        End Property

        Public Function SuppressValueNotifications() As IDisposable Implements IExtValueNotificationScope.SuppressValueNotifications
            Return New Silence(Me)
        End Function

        Private NotInheritable Class Silence
            Implements IDisposable
            Private _owner As TestControl
            Public Sub New(owner As TestControl)
                _owner = owner
                owner._suppression += 1
            End Sub
            Public Sub Dispose() Implements IDisposable.Dispose
                If _owner Is Nothing Then Return
                _owner._suppression -= 1
                _owner = Nothing
            End Sub
        End Class
    End Class

    Private Class TestPage
        Inherits TestControl
        Implements IExtPage
        Public Property Mode As ExtBackdropMode Implements IExtBackdropPanel.Mode
        Public Property Color As Color Implements IExtBackdropPanel.Color
        Public ReadOnly Property EffectiveMode As ExtBackdropMode Implements IExtBackdropPanel.EffectiveMode
        Public Event BackgroundChanged As EventHandler Implements IExtBackdropPanel.BackgroundChanged
        Public Sub AddSection(section As IExtSection) Implements IExtPage.AddSection
            Attach(section)
        End Sub
        Public Sub SetLayout(layout As IExtLayout) Implements IExtPage.SetLayout, IExtPage.AddLayout
            Attach(layout)
        End Sub
    End Class

    Private MustInherit Class TestLayout
        Inherits TestControl
        Implements IExtLayout
        Public Property Spacing As Integer Implements IExtLayout.Spacing
        Public Property Padding As Padding Implements IExtLayout.Padding
    End Class

    Private Class TestBox
        Inherits TestLayout
        Implements IExtBoxLayout
        Public Sub Add(item As IExtControl, Optional stretch As Integer = 0, Optional options As ExtLayoutItemOptions = Nothing) Implements IExtBoxLayout.Add
            Attach(item)
        End Sub
        Public Sub AddStretch(Optional stretch As Integer = 1) Implements IExtBoxLayout.AddStretch
        End Sub
        Public Sub AddSpacing(size As Integer) Implements IExtBoxLayout.AddSpacing
        End Sub
    End Class

    Private Class TestGrid
        Inherits TestLayout
        Implements IExtGridLayout
        Public Sub Add(item As IExtControl, row As Integer, column As Integer, Optional rowSpan As Integer = 1, Optional columnSpan As Integer = 1,
                       Optional options As ExtLayoutItemOptions = Nothing) Implements IExtGridLayout.Add
            Attach(item)
        End Sub
        Public Sub SetStretch(index As Integer, stretch As Integer) Implements IExtGridLayout.SetColumnStretch, IExtGridLayout.SetRowStretch
        End Sub
    End Class

    Private MustInherit Class TestTextControl
        Inherits TestControl
        Implements IExtTextAppearance
        Public Property FontSizeInPoints As Single? Implements IExtTextAppearance.FontSizeInPoints
        Public Property ForeColor As Color? Implements IExtTextAppearance.ForeColor
    End Class

    Private Class TestButton
        Inherits TestTextControl
        Implements IExtButton
        Public Sub New(text As String, options As ExtButtonOptions)
            Me.Text = text
            Style = options.Style
            Tone = options.Tone
            AddHandler Control.Click, Sub() RaiseEvent Click(Me, EventArgs.Empty)
        End Sub
        Public Property Text As String Implements IExtButton.Text
        Public ReadOnly Property Style As ExtButtonStyle Implements IExtButton.Style
        Public Property Tone As ExtControlTone Implements IExtButton.Tone
        Public Event Click As EventHandler Implements IExtButton.Click
    End Class

    Private Class TestLabel
        Inherits TestTextControl
        Implements IExtLabel
        Public Property Text As String Implements IExtLabel.Text
        Public Property Tone As ExtControlTone Implements IExtLabel.Tone
        Public Property ToolTip As String Implements IExtLabel.ToolTip
        Public Property TextAlign As HorizontalAlignment Implements IExtLabel.TextAlign
    End Class

    Private Class TestTextBox
        Inherits TestTextControl
        Implements IExtTextBox
        Public Property PrefixText As String Implements IExtTextBox.PrefixText
        Public Property PrefixForeColor As Color? Implements IExtInputAppearance.PrefixForeColor
        Public Property Placeholder As String Implements IExtTextBox.Placeholder
        Public ReadOnly Property Multiline As Boolean Implements IExtTextBox.Multiline
        Public Property [ReadOnly] As Boolean Implements IExtTextBox.ReadOnly
        Public Event TextChanged As EventHandler Implements IExtTextBox.TextChanged
        Public Property Text As String Implements IExtTextBox.Text
            Get
                Return Control.Text
            End Get
            Set(value As String)
                If Control.Text = value Then Return
                Control.Text = value
                If Not Muted Then RaiseEvent TextChanged(Me, EventArgs.Empty)
            End Set
        End Property
    End Class

    Private Class TestComboBox
        Inherits TestControl
        Implements IExtComboBox
        Public Sub New(items As IReadOnlyList(Of String), options As ExtComboBoxOptions)
            Editable = options.Editable
            PrefixText = options.PrefixText
            PrefixForeColor = options.PrefixForeColor
            Placeholder = options.Placeholder
            SetItems(items)
        End Sub
        Private _options As String()
        Public ReadOnly Property Editable As Boolean Implements IExtComboBox.Editable
        Public Property PrefixText As String Implements IExtComboBox.PrefixText
        Public Property PrefixForeColor As Color? Implements IExtInputAppearance.PrefixForeColor
        Public Property Placeholder As String Implements IExtComboBox.Placeholder
        Public Event TextChanged As EventHandler Implements IExtComboBox.TextChanged
        Public Event SelectedIndexChanged As EventHandler Implements IExtComboBox.SelectedIndexChanged
        Public ReadOnly Property Items As IReadOnlyList(Of String) Implements IExtComboBox.Items
            Get
                Return _options
            End Get
        End Property
        Public Sub SetItems(items As IReadOnlyList(Of String)) Implements IExtComboBox.SetItems
            _options = items.ToArray()
            If Not Editable AndAlso SelectedIndex < 0 Then Text = ""
        End Sub
        Public Property Text As String Implements IExtComboBox.Text
            Get
                Return Control.Text
            End Get
            Set(value As String)
                If Control.Text = value Then Return
                If Not Editable AndAlso value <> "" AndAlso Not _options.Contains(value) Then Throw New ArgumentException(NameOf(value))
                Dim previous = SelectedIndex
                Control.Text = value
                If Muted Then Return
                RaiseEvent TextChanged(Me, EventArgs.Empty)
                If previous <> SelectedIndex Then RaiseEvent SelectedIndexChanged(Me, EventArgs.Empty)
            End Set
        End Property
        Public Property SelectedIndex As Integer Implements IExtComboBox.SelectedIndex
            Get
                Return Array.IndexOf(_options, Text)
            End Get
            Set(value As Integer)
                Text = If(value = -1, "", _options(value))
            End Set
        End Property
        Public ReadOnly Property SelectedItem As String Implements IExtComboBox.SelectedItem
            Get
                Return If(SelectedIndex = -1, Nothing, Text)
            End Get
        End Property
    End Class

    Private Class TestCheckBox
        Inherits TestTextControl
        Implements IExtCheckBox
        Private _value As Boolean
        Public Property Text As String Implements IExtCheckBox.Text
        Public Property Description As String Implements IExtCheckBox.Description
        Public Property DescriptionForeColor As Color? Implements IExtCheckBox.DescriptionForeColor
        Public Event CheckedChanged As EventHandler Implements IExtCheckBox.CheckedChanged
        Public Property Checked As Boolean Implements IExtCheckBox.Checked
            Get
                Return _value
            End Get
            Set(value As Boolean)
                If _value = value Then Return
                _value = value
                If Not Muted Then RaiseEvent CheckedChanged(Me, EventArgs.Empty)
            End Set
        End Property
    End Class

    Private Class TestTable
        Inherits TestControl
        Implements IExtTable
        Private ReadOnly _data As New List(Of ExtTableRow)
        Private _selection As String() = {}
        Public Sub New(columns As IReadOnlyList(Of ExtTableColumn))
            Me.Columns = columns
        End Sub
        Public ReadOnly Property Columns As IReadOnlyList(Of ExtTableColumn) Implements IExtTable.Columns
        Public ReadOnly Property Rows As IReadOnlyList(Of ExtTableRow) = _data Implements IExtTable.Rows
        Public Event SelectionChanged As EventHandler Implements IExtTable.SelectionChanged
        Public Event RowDoubleClick As EventHandler(Of ExtTableRowEventArgs) Implements IExtTable.RowDoubleClick
        Public Function HitTest(location As Point) As ExtTableRow Implements IExtTable.HitTest
            Return Nothing
        End Function
        Public Property SelectedKeys As IReadOnlyList(Of String) Implements IExtTable.SelectedKeys
            Get
                Return _selection
            End Get
            Set(value As IReadOnlyList(Of String))
                Dim selected = _data.Select(Function(row) row.Key).Where(Function(key) value.Contains(key)).ToArray()
                If _selection.SequenceEqual(selected) Then Return
                _selection = selected
                If Not Muted Then RaiseEvent SelectionChanged(Me, EventArgs.Empty)
            End Set
        End Property
        Public Sub SetRows(rows As IReadOnlyList(Of ExtTableRow)) Implements IExtTable.SetRows
            _data.Clear()
            _data.AddRange(rows)
            SelectedKeys = _selection
        End Sub
        Public Sub UpdateRow(row As ExtTableRow) Implements IExtTable.UpdateRow
            Dim index = _data.FindIndex(Function(old) old.Key = row.Key)
            If index < 0 Then Throw New KeyNotFoundException(row.Key)
            _data(index) = row
        End Sub
    End Class

    Private Class TestViewer
        Inherits TestTextControl
        Implements IExtTextViewer
        Public ReadOnly Property Style As ExtTextViewerStyle Implements IExtTextViewer.Style
        Public Property Text As String Implements IExtTextViewer.Text
        Public Sub AppendText(value As String, Optional scrollToEnd As Boolean? = Nothing) Implements IExtTextViewer.AppendText
            Text &= value
        End Sub
        Public Sub AppendLine(value As String, Optional scrollToEnd As Boolean? = Nothing) Implements IExtTextViewer.AppendLine
            Text &= value & Environment.NewLine
        End Sub
        Public Sub SetOverview(lines As IReadOnlyList(Of ExtOverviewLine)) Implements IExtTextViewer.SetOverview
            Text = String.Join(Environment.NewLine, lines.Select(Function(line) line.Text))
        End Sub
        Public Sub Scroll() Implements IExtTextViewer.ScrollToTop, IExtTextViewer.ScrollToBottom
        End Sub
    End Class

    Private Class TestRing
        Inherits TestControl
        Implements IExtProgressRing
        Public Sub New(diameter As Integer)
            Me.Diameter = diameter
        End Sub
        Public ReadOnly Property Diameter As Integer Implements IExtProgressRing.Diameter
        Public Property IsRunning As Boolean Implements IExtProgressRing.IsRunning
    End Class

    Private Class TestMenu
        Implements IExtPopupMenu
        Public Sub ShowBelow(anchor As IExtControl) Implements IExtPopupMenu.ShowBelow
        End Sub
        Public Sub ShowAt(anchor As IExtControl, location As Point) Implements IExtPopupMenu.ShowAt
        End Sub
        Public Sub Close() Implements IExtPopupMenu.Close, IDisposable.Dispose
        End Sub
    End Class
End Class
