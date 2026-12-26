namespace BrainyCleaner.App;

/// <summary>모든 탭의 공통 틀: 설명, 조건, 목록, 단추 순서. 탭마다 순서가 같아 위치를 외우기 쉽다.</summary>
public abstract class ToolPage : TabPage
{
    protected MainForm Shell { get; }
    protected CheckedListView List { get; } = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true, TabIndex = 1 };
    protected FlowLayoutPanel Filters { get; } = new() { Dock = DockStyle.Top, AutoSize = true, TabIndex = 0 };
    private readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, TabIndex = 2 };
    private readonly ContextMenuStrip _menu = new();
    private bool _activated;

    protected ToolPage(MainForm shell, string title, string description, string listName, bool checks)
    {
        Shell = shell;
        Text = title;
        AccessibleDescription = description;
        Padding = new Padding(8);
        UseVisualStyleBackColor = true;
        List.AccessibleName = listName;
        List.CheckBoxes = checks;
        List.ContextMenuStrip = _menu;
        var label = new Label { Text = description, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        // 창보다 긴 설명은 줄을 바꾼다.
        SizeChanged += (_, _) => label.MaximumSize = new Size(Math.Max(100, ClientSize.Width - 16), 0);
        Controls.Add(List);
        Controls.Add(Filters);
        Controls.Add(label);
        Controls.Add(_buttons);
        if (checks)
        {
            AddButton("모두 선택(&A)", () => CheckAll(true));
            AddButton("모두 해제(&N)", () => CheckAll(false));
        }
    }

    protected void Columns(params (string Name, int Width)[] cols)
    {
        foreach (var (n, w) in cols) List.Columns.Add(n, w);
    }

    protected Button AddButton(string text, Action action)
    {
        var b = new Button { Text = text, AutoSize = true, TabIndex = _buttons.Controls.Count };
        b.Click += (_, _) => action();
        _buttons.Controls.Add(b);
        _menu.Items.Add(text, null, (_, _) => action());
        return b;
    }

    protected ComboBox AddCombo(string label, int width, params object[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, AccessibleName = Plain(label) };
        c.Items.AddRange(items);
        AddField(label, c);
        c.SelectedIndex = 0;
        return c;
    }

    protected void AddField(string label, Control c)
    {
        Filters.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 0), TabIndex = Filters.Controls.Count });
        c.TabIndex = Filters.Controls.Count;
        Filters.Controls.Add(c);
    }

    protected static string Plain(string label)
    {
        var i = label.IndexOf('(');
        return (i < 0 ? label : label[..i]).TrimEnd(':', ' ');
    }

    private void CheckAll(bool on)
    {
        foreach (ListViewItem i in List.Items) i.Checked = on;
        Shell.Say(on ? $"{List.Items.Count}개 항목을 모두 선택했습니다." : "선택을 모두 해제했습니다.");
    }

    protected void Fill<T>(IEnumerable<T> rows, Func<T, string[]> text, Func<T, bool>? check = null) where T : notnull
    {
        var keep = Selected<object>() is { } ? List.SelectedIndices[0] : 0;
        List.BeginUpdate();
        List.Items.Clear();
        List.Items.AddRange(rows.Select(r => new ListViewItem(text(r)) { Tag = r, Checked = check?.Invoke(r) ?? false }).ToArray());
        List.EndUpdate();
        if (List.Items.Count == 0) return;
        var item = List.Items[Math.Min(keep, List.Items.Count - 1)];
        item.Selected = item.Focused = true;
        item.EnsureVisible();
    }

    protected T? Selected<T>() where T : class => List.SelectedItems.Count > 0 ? List.SelectedItems[0].Tag as T : null;
    protected List<T> Checked<T>() where T : class => List.CheckedItems.Cast<ListViewItem>().Select(i => (T)i.Tag!).ToList();

    protected bool Need<T>(out T item) where T : class
    {
        item = Selected<T>()!;
        if (item is not null) return true;
        Shell.Info("먼저 목록에서 항목을 고르세요.");
        return false;
    }

    protected bool NeedChecked<T>(out List<T> items) where T : class
    {
        items = Checked<T>();
        if (items.Count > 0) return true;
        Shell.Info("선택한 항목이 없습니다. 목록에서 스페이스 키로 항목을 선택하세요.");
        return false;
    }

    /// <summary>탭을 처음 열 때 한 번만 목록을 채운다. 초점은 옮기지 않는다.</summary>
    public void Activate()
    {
        if (_activated) return;
        _activated = true;
        OnFirstShown();
    }

    protected virtual void OnFirstShown() { }
    public virtual void FocusMain() => List.Focus();
    public abstract void Reload();

    /// <summary>가벼운 목록 읽기. 다른 작업과 겹쳐도 된다.</summary>
    protected async void Load<T>(Func<T> read, Action<T> show)
    {
        try
        {
            var data = await Task.Run(read);
            if (!IsDisposed) show(data);
        }
        catch (Exception e) { if (!IsDisposed) Shell.Say("목록을 읽지 못했습니다. " + e.Message); }
    }

    protected static string FailureText(IReadOnlyList<string> f) =>
        f.Count == 0 ? "" : $"\n\n처리하지 못한 항목 {f.Count}개:\n" + string.Join("\n", f.Take(8)) + (f.Count > 8 ? "\n그 밖에 더 있습니다." : "");
}
