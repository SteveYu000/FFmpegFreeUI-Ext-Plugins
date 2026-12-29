using FFmpegFreeUI.Ext.PluginSdk;

// 离线测试只模拟控件树、值和通知。实际尺寸、渲染及弹窗使用配套宿主验证。
internal sealed class FakeControlFactory : IExtPluginControlFactory
{
    public IExtPage CreatePage(ExtPageOptions? options = null) => new Page(options?.AccessibleName);
    internal static void SetPageBackdrop(IExtPage page, ExtBackdropMode effectiveMode) =>
        ((Page)page).EffectiveMode = effectiveMode;
    public IExtTabList CreateTabList() => new Tabs();
    public IExtSection CreateSection(string title, ExtSectionOptions? options = null) => new Section(title, options);
    public IExtBoxLayout CreateHorizontalLayout(ExtLayoutOptions? options = null) => new Layout(options);
    public IExtBoxLayout CreateVerticalLayout(ExtLayoutOptions? options = null) => new Layout(options);
    public IExtGridLayout CreateGridLayout(ExtLayoutOptions? options = null) => new Layout(options);
    public IExtLabel CreateLabel(string text, ExtLabelOptions? options = null) => new Caption(text, options);
    public IExtButton CreateButton(string text, ExtButtonOptions? options = null) => new ActionButton(text, options);
    public IExtCheckBox CreateCheckBox(string text, ExtCheckBoxOptions? options = null) => new Check(text, options);
    public IExtTextBox CreateTextBox(ExtTextBoxOptions? options = null) => new Input(options);
    public IExtTextViewer CreateTextViewer(ExtTextViewerOptions? options = null) => new Viewer(options);
    public IExtProgressBar CreateProgressBar(int maximum = 100) => new Progress(maximum);
    public IExtTable CreateTable(IReadOnlyList<ExtTableColumn> columns, ExtTableOptions? options = null)
        => new Table(columns, options?.MultiSelect == true);

    public IExtComboBox CreateComboBox(IReadOnlyList<string> items, ExtComboBoxOptions? options = null)
    {
        var combo = new Combo(options);
        combo.SetItems(items);
        return combo;
    }

    public IExtChoiceBox CreateChoiceBox(IReadOnlyList<ExtChoice> items, ExtComboBoxOptions? options = null)
    {
        if (options?.Editable == true) throw new ArgumentException(nameof(options));
        var choice = new Choice(options);
        choice.SetChoices(items);
        return choice;
    }

    private sealed class Surface : Panel
    {
        internal int SuppressionDepth;
    }

    private sealed class Scope(Surface surface) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (!_disposed) surface.SuppressionDepth--;
            _disposed = true;
        }
    }

    private abstract class Node : IExtControl, IExtValueNotificationScope
    {
        private readonly Surface _surface = new();
        public Control Control => _surface;
        public bool Enabled { get; set => _surface.Enabled = field = value; } = true;
        public bool Visible { get; set => _surface.Visible = field = value; } = true;

        protected T Attach<T>(T item) where T : IExtControl
        {
            if (item.Control.Parent != null) throw new InvalidOperationException("控件已经挂载");
            Control.Controls.Add(item.Control);
            return item;
        }

        public IDisposable SuppressValueNotifications()
        {
            _surface.SuppressionDepth++;
            return new Scope(_surface);
        }

        protected void Notify(EventHandler? handler)
        {
            for (Control? current = Control; current != null; current = current.Parent)
                if (current is Surface { SuppressionDepth: > 0 }) return;
            handler?.Invoke(this, EventArgs.Empty);
        }
    }

    private abstract class Backdrop : Node, IExtBackdropPanel
    {
        public ExtBackdropMode Mode { get; set; }
        public ExtBackdropMode EffectiveMode
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                BackgroundChanged?.Invoke(this, EventArgs.Empty);
            }
        } = ExtBackdropMode.Solid;
        public Color Color
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                BackgroundChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public event EventHandler? BackgroundChanged;
    }

    private sealed class Page : Backdrop, IExtPage
    {
        public Page(string? name) => Control.AccessibleName = name;
        public void AddLayout(IExtLayout layout) => Attach(layout);
        public void AddSection(IExtSection section) => Attach(section);
        public void SetLayout(IExtLayout layout) => Attach(layout).Control.Dock = DockStyle.Fill;
    }

    private sealed class Tabs : Backdrop, IExtTabList
    {
        public event EventHandler? SelectedIndexChanged;
        public void AddPage(string title, IExtPage page)
        {
            page.Control.AccessibleName = title;
            page.Control.Visible = false;
            Attach(page);
            if (SelectedIndex == -1) SelectedIndex = 0;
        }
        public int SelectedIndex
        {
            get;
            set
            {
                if ((uint)value >= Control.Controls.Count) throw new ArgumentOutOfRangeException(nameof(value));
                if (field == value) return;
                if (field >= 0) Control.Controls[field].Visible = false;
                field = value;
                Control.Controls[value].Visible = true;
                Notify(SelectedIndexChanged);
            }
        } = -1;
    }

    private sealed class Layout(ExtLayoutOptions? options) : Node, IExtBoxLayout, IExtGridLayout
    {
        public int Spacing { get; set; } = options?.Spacing ?? 10;
        public Padding Padding { get; set; } = options?.Padding ?? Padding.Empty;
        public void Add(IExtControl item, int stretch, ExtLayoutItemOptions? options) => Attach(item);
        public void Add(IExtControl item, int row, int column, int rowSpan, int columnSpan, ExtLayoutItemOptions? options) => Attach(item);
        public void AddStretch(int stretch) { }
        public void AddSpacing(int size) { }
        public void SetColumnStretch(int column, int stretch) { }
        public void SetRowStretch(int row, int stretch) { }
    }

    private sealed class Field : Node, IExtField
    {
        public Field(IExtEditor editor, ExtFieldOptions? options)
        {
            Editor = Attach(editor);
            Caption = options?.Caption;
            Description = options?.Description;
        }
        public IExtEditor Editor { get; }
        public string? Caption { get; set; }
        public string? Description { get; set; }
        public void AddLeadingAction(IExtButton button) => Attach(button);
        public void AddTrailingAction(IExtButton button) => Attach(button);
    }

    private sealed class Group : Node, IExtFieldGroup
    {
        public IExtField AddField(IExtEditor editor, ExtFieldOptions? options) => Attach(new Field(editor, options));
    }

    private sealed class Section(string title, ExtSectionOptions? options) : Node, IExtSection
    {
        public string Title { get; set; } = title;
        public string? Description { get; set; } = options?.Description;
        public string? Help { get; set; } = options?.Help;
        public IExtField AddEditor(IExtEditor editor, ExtFieldOptions? options) => Attach(new Field(editor, options));
        public IExtFieldGroup AddFieldGroup() => Attach(new Group());
        public void AddLayout(IExtLayout layout) => Attach(layout);
        public void AddLabel(IExtLabel label) => Attach(label);
        public void AddAction(IExtButton button) => Attach(button);
        public void AddCustomControl(Control control, int? preferredHeight) => Control.Controls.Add(control);
    }

    private abstract class TextNode(ExtTextAppearanceOptions? options) : Node, IExtTextAppearance
    {
        public Color? ForeColor { get; set; } = options?.ForeColor;
        public float? FontSizeInPoints { get; set; } = options?.FontSizeInPoints;
    }

    private sealed class Caption(string text, ExtLabelOptions? options) : TextNode(options), IExtLabel
    {
        public string Text { get; set; } = text;
        public string? ToolTip { get; set; } = options?.ToolTip;
        public HorizontalAlignment TextAlign { get; set; } = options?.TextAlign ?? HorizontalAlignment.Left;
        public ExtControlTone Tone { get; set; } = options?.Tone ?? ExtControlTone.Default;
    }

    private sealed class ActionButton(string text, ExtButtonOptions? options) : TextNode(options), IExtButton
    {
        public string Text { get; set; } = text;
        public ExtButtonStyle Style { get; } = options?.Style ?? ExtButtonStyle.Default;
        public ExtControlTone Tone { get; set; } = options?.Tone ?? ExtControlTone.Default;
        public event EventHandler? Click { add => Control.Click += value; remove => Control.Click -= value; }
    }

    private sealed class Check(string text, ExtCheckBoxOptions? options) : TextNode(options), IExtCheckBox
    {
        public string Text { get; set; } = text;
        public string? Description { get; set; } = options?.Description;
        public Color? DescriptionForeColor { get; set; } = options?.DescriptionForeColor;
        public event EventHandler? CheckedChanged;
        public bool Checked
        {
            get;
            set
            {
                if (value == field) return;
                field = value;
                Notify(CheckedChanged);
            }
        } = options?.Checked == true;
    }

    private sealed class Input(ExtTextBoxOptions? options) : TextNode(options), IExtTextBox
    {
        public bool Multiline { get; } = options?.Multiline == true;
        public bool ReadOnly { get; set; } = options?.ReadOnly == true;
        public string PrefixText { get; set; } = options?.PrefixText ?? "";
        public Color? PrefixForeColor { get; set; } = options?.PrefixForeColor;
        public string Placeholder { get; set; } = options?.Placeholder ?? "";
        public event EventHandler? TextChanged;
        public string Text
        {
            get;
            set
            {
                if (value == field) return;
                field = value;
                Notify(TextChanged);
            }
        } = "";
    }

    private sealed class Viewer(ExtTextViewerOptions? options) : TextNode(options), IExtTextViewer
    {
        public ExtTextViewerStyle Style { get; } = options?.Style ?? ExtTextViewerStyle.Plain;
        public string Text { get; set; } = "";
        public void AppendText(string text, bool? scrollToEnd) => Text += text;
        public void AppendLine(string text, bool? scrollToEnd) => Text += text + Environment.NewLine;
        public void SetOverview(IReadOnlyList<ExtOverviewLine> lines) => Text = string.Join(Environment.NewLine, lines.Select(line => line.Text));
        public void ScrollToTop() { }
        public void ScrollToBottom() { }
    }

    private sealed class Progress(int maximum) : Node, IExtProgressBar
    {
        public int Maximum { get; } = maximum;
        public int Value { get; set; }
    }

    private class Combo(ExtComboBoxOptions? options) : Node, IExtComboBox
    {
        private string _text = "";
        private int _index = -1;
        public bool Editable { get; } = options?.Editable == true;
        public string PrefixText { get; set; } = options?.PrefixText ?? "";
        public Color? PrefixForeColor { get; set; } = options?.PrefixForeColor;
        public string Placeholder { get; set; } = options?.Placeholder ?? "";
        public event EventHandler? TextChanged;
        public event EventHandler? SelectedIndexChanged;
        protected string[] Labels { get; set; } = [];
        public IReadOnlyList<string> Items => Labels;
        public string? SelectedItem => _index < 0 ? null : _text;
        public int SelectedIndex { get => _index; set => Select(value, ""); }
        public string Text
        {
            get => _text;
            set
            {
                int index = Array.IndexOf(Labels, value);
                if (index < 0 && !Editable && !string.IsNullOrEmpty(value)) throw new ArgumentException(nameof(value));
                Select(index, value ?? "");
            }
        }

        public virtual void SetItems(IReadOnlyList<string> items)
        {
            Labels = items.ToArray();
            int index = _index < 0 && _text.Length == 0 ? -1 : Array.IndexOf(Labels, _text);
            Select(index, Editable ? _text : "");
        }

        protected virtual bool CanSelect(int index) => true;
        protected virtual void ConfirmChoice() { }

        private void Select(int index, string freeText)
        {
            if (index < -1 || index >= Items.Count || (index >= 0 && !CanSelect(index)))
                throw new ArgumentOutOfRangeException(nameof(index));
            var previous = (Index: _index, Text: _text);
            _index = index;
            _text = index < 0 ? freeText : Items[index];
            if (previous.Text != _text) Notify(TextChanged);
            ConfirmChoice();
            if (previous.Index != _index) Notify(SelectedIndexChanged);
        }
    }

    private sealed class Choice(ExtComboBoxOptions? options) : Combo(options), IExtChoiceBox
    {
        private string? _confirmed;
        public event EventHandler? SelectedValueChanged;
        public IReadOnlyList<ExtChoice> Choices { get; private set; } = [];
        protected override bool CanSelect(int index) => Choices[index] is { Enabled: true, IsHeader: false };
        private string ValueAt(int index) => Choices[index].Value ?? Choices[index].Text;
        private int Find(string? value) => Enumerable.Range(0, Choices.Count)
            .FirstOrDefault(i => CanSelect(i) && ValueAt(i) == value, -1);
        public string? SelectedValue
        {
            get => SelectedIndex < 0 ? null : ValueAt(SelectedIndex);
            set
            {
                int index = Find(value);
                if (index < 0 && value != null) throw new ArgumentException(nameof(value));
                SelectedIndex = index;
            }
        }
        protected override void ConfirmChoice()
        {
            if (_confirmed == SelectedValue) return;
            _confirmed = SelectedValue;
            Notify(SelectedValueChanged);
        }
        public override void SetItems(IReadOnlyList<string> items) => SetChoices(items.Select(s => new ExtChoice(s)).ToArray());
        public void SetChoices(IReadOnlyList<ExtChoice> items)
        {
            var labels = new HashSet<string>();
            var values = new HashSet<string>();
            if (items.Any(i => string.IsNullOrWhiteSpace(i.Text) || !labels.Add(i.Text) ||
                               (!i.IsHeader && !values.Add(i.Value ?? i.Text)))) throw new ArgumentException(nameof(items));
            var previous = SelectedValue;
            Choices = items.ToArray();
            Labels = items.Select(i => i.Text).ToArray();
            SelectedIndex = Find(previous);
        }
    }

    private sealed class Table : Node, IExtTable
    {
        private readonly bool _multiSelect;
        public Table(IReadOnlyList<ExtTableColumn> columns, bool multiSelect)
        {
            Columns = columns.ToArray();
            _multiSelect = multiSelect;
            Control.DoubleClick += (_, _) =>
            {
                if (SelectedKeys.Count > 0)
                    RowDoubleClick?.Invoke(this, new(Rows.First(row => row.Key == SelectedKeys[0]), 0));
            };
        }
        public event EventHandler? SelectionChanged;
        public event EventHandler<ExtTableRowEventArgs>? RowDoubleClick;
        public IReadOnlyList<ExtTableColumn> Columns { get; }
        public IReadOnlyList<ExtTableRow> Rows { get; private set; } = [];
        public IReadOnlyList<string> SelectedKeys
        {
            get;
            set
            {
                var keys = value.ToHashSet();
                var ordered = Rows.Select(row => row.Key).Where(keys.Contains).ToArray();
                if (keys.Count != ordered.Length || (!_multiSelect && keys.Count > 1)) throw new ArgumentException(nameof(value));
                if (field.SequenceEqual(ordered)) return;
                field = ordered;
                Notify(SelectionChanged);
            }
        } = [];
        public void SetRows(IReadOnlyList<ExtTableRow> rows)
        {
            var keys = new HashSet<string>();
            if (rows.Any(row => string.IsNullOrWhiteSpace(row.Key) || !keys.Add(row.Key) || row.Cells.Count != Columns.Count))
                throw new ArgumentException(nameof(rows));
            Rows = rows.ToArray();
            SelectedKeys = SelectedKeys.Where(keys.Contains).ToArray();
        }
        public void UpdateRow(ExtTableRow row)
        {
            var copy = Rows.ToArray();
            int index = Array.FindIndex(copy, item => item.Key == row.Key);
            if (index < 0) throw new KeyNotFoundException(row.Key);
            copy[index] = row;
            SetRows(copy);
        }
    }
}
