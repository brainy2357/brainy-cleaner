using BrainyCleaner.Core;

namespace BrainyCleaner.App;

/// <summary>모든 기능의 공통 틀: 설명, 조건, 목록, 단추 순서. 탭마다 순서가 같아 위치를 외우기 쉽다.</summary>
public abstract class ToolPage
{
    /// <summary>화면을 담는 컨트롤.</summary>
    public Control Body { get; } = new Panel { Dock = DockStyle.Fill, TabIndex = 1, Padding = new Padding(8) };
    public string Title { get; }
    public string Description { get; }
    /// <summary>다른 화면의 목록에 영향을 주는 일을 했는지.</summary>
    public bool Changed => _changed;
    protected void MarkChanged() => _changed = true;
    protected ShellForm Shell { get; }
    protected CheckedListView List { get; } = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true, TabIndex = 2 };
    protected FlowLayoutPanel Filters { get; } = new() { Dock = DockStyle.Top, AutoSize = true, TabIndex = 1, AccessibleName = "조건" };
    private readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, TabIndex = 3, AccessibleName = "단추" };
    private readonly ContextMenuStrip _menu = new();
    private bool _activated, _opening, _changed;
    private int _loads;
    private bool _quiet, _filling;

    protected ToolPage(ShellForm shell, string title, string description, string listName, bool checks)
    {
        Shell = shell;
        Title = title;
        Description = description;
        List.AccessibleName = listName;
        List.CheckBoxes = checks;
        List.ContextMenuStrip = _menu;
        List.ItemChecked += (_, _) => { if (!_filling && SelectionText() is { } s) NoteCount(s); };
        List.Enter += (_, _) => FocusSelected();
        List.GotFocus += (_, _) => FocusSelected();
        var label = new Label { Text = description, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        // 창보다 긴 설명은 줄을 바꾼다.
        Body.SizeChanged += (_, _) => label.MaximumSize = new Size(Math.Max(100, Body.ClientSize.Width - 16), 0);
        Body.Controls.AddRange([List, Filters, label, _buttons]);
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

    /// <summary>줄 단위로 읽을 수 있는 요약 칸을 설명과 조건 사이에 넣는다.</summary>
    protected TextBox AddSummary(string name, int lines)
    {
        var box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Top, AccessibleName = name, TabIndex = 0 };
        void Fit() => box.Height = box.Font.Height * lines + 8;
        box.FontChanged += (_, _) => Fit();
        Fit();
        Body.Controls.Add(box);
        Body.Controls.SetChildIndex(box, Body.Controls.IndexOf(Filters) + 1);
        return box;
    }

    /// <summary>화면을 듣는 데 필요한 것이면 한 번 더 묻는다. 계속해도 되면 true.</summary>
    protected bool Caution(string name, string? what, string action) => what is null
        || Shell.Confirm($"경고: {name}은(는) {what}와 관련된 것으로 보입니다. {action} 화면 내용을 들을 수 없게 될 수 있습니다. 그래도 계속할까요?");

    /// <summary>별도 창을 여는 단추. 창을 닫으면 초점이 이 단추로 돌아온다. 그 창에서 바꾼 것이 있을 때만 이 목록을 새로 읽는다.</summary>
    protected void AddWindowButton(string text, Func<ShellForm, ToolPage> page)
    {
        Button b = null!;
        b = AddButton(text, () => { b.Focus(); if (Shell.Open(page)) { MarkChanged(); Reload(); } });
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

    /// <summary>이 화면의 안내. 결과가 나왔을 때 다른 탭에 있으면 어느 탭의 것인지 함께 알린다.</summary>
    protected void Say(string text) => Shell.Say(this, text);
    protected void Note(string text) => Shell.Note(this, text);
    /// <summary>검색이나 선택을 바꿨을 때의 개수와 크기. 상태 칸에만 쓴다.</summary>
    protected void NoteCount(string text) { if (!Shell.Working(this)) Note(text); }
    protected void Report(string text, string? more = null) => Shell.Report(this, text, more);
    protected Task Run<T>(string message, Func<CancellationToken, T> work, Action<T> done, string canceled = "취소했습니다.") => Shell.Run(this, message, work, done, canceled);
    /// <summary>도중에 멈출 수 없는 작업.</summary>
    protected Task Run<T>(string message, Func<T> work, Action<T> done) => Shell.Run(this, message, work, done);

    /// <summary>선택을 바꿨을 때 상태 칸에 남길 말. null이면 남기지 않는다.</summary>
    protected virtual string? SelectionText() => null;

    /// <summary>"모두 선택"으로 고르지 않을 항목. 하나씩 직접 골라야 한다.</summary>
    protected virtual bool PickedByHand(object item) => false;
    protected virtual string PickedByHandText => "";

    private void CheckAll(bool on)
    {
        var left = 0; var count = 0;
        _filling = true;
        try
        {
            foreach (ListViewItem i in List.Items)
                if (on && !i.Checked && PickedByHand(i.Tag!)) left++; else { i.Checked = on; count++; }
        }
        finally { _filling = false; }
        Say((!on ? "선택을 모두 해제했습니다." : left == 0 ? $"{count}개 항목을 모두 선택했습니다." : $"{count}개 항목을 선택했습니다. {PickedByHandText}") + (on && SelectionText() is { } s ? " " + s : ""));
    }

    /// <summary>key를 주면 정렬이나 순서가 바뀌어도 고른 항목을 그대로 고른다. 그 항목이 없어졌으면 가까운 줄을 고른다.</summary>
    protected void Fill<T>(IEnumerable<T> rows, Func<T, string[]> text, Func<T, bool>? check = null, Func<T, object>? key = null) where T : class
    {
        var old = Selected<T>();
        var keep = old is null ? 0 : List.SelectedIndices[0];
        _filling = true;
        List.BeginUpdate();
        List.Items.Clear();
        List.Items.AddRange(rows.Select(r => new ListViewItem(text(r)) { Tag = r, Checked = check?.Invoke(r) ?? false }).ToArray());
        List.EndUpdate();
        _filling = false;
        if (List.Items.Count == 0) return;
        var item = (old is null || key is null ? null : List.Items.Cast<ListViewItem>().FirstOrDefault(i => key((T)i.Tag!).Equals(key(old)))) ?? List.Items[Math.Min(keep, List.Items.Count - 1)];
        item.Selected = true;
        // 초점 표시를 주면 윈도우가 목록으로 초점이 옮겨졌다고 알린다. 초점이 다른 곳에 있을 때는 목록에 들어올 때까지 미룬다.
        if (List.Focused) item.Focused = true;
        item.EnsureVisible();
    }

    private void FocusSelected() { if (List.SelectedItems.Count > 0 && !List.SelectedItems[0].Focused) List.SelectedItems[0].Focused = true; }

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
        _activated = _opening = true;
        OnFirstShown();
        _opening = false;
    }

    protected virtual void OnFirstShown() { }
    public virtual void FocusMain() => List.Focus();
    public abstract void Reload();
    /// <summary>별도 창을 닫아도 되는지. 저장하지 않은 것이 있으면 묻는다.</summary>
    public virtual bool CanClose() => true;

    /// <summary>콤보 상자를 펼쳐 둔 상태인지.</summary>
    public bool HasOpenList => Filters.Controls.OfType<ComboBox>().Any(c => c.DroppedDown);

    /// <summary>읽는 중이던 목록을 버린다. 방금 한 작업의 결과를 그 전에 읽은 목록이 덮어쓰지 않게 한다.</summary>
    protected void DropLoads() => _loads++;

    /// <summary>가벼운 목록 읽기. 다른 작업과 겹쳐도 된다. 직접 새로 고쳤을 때는 시작했다고 알린다.</summary>
    protected async void Load<T>(Func<T> read, Action<T> show)
    {
        // 이 화면의 작업이 끝나면 목록도 새로 바뀐다. 도중에 다시 읽으면 진행 안내가 지워진다.
        if (!_opening && Shell.JobOn(this)) { Shell.Occupied(); return; }
        var mine = ++_loads; var opening = _opening;
        Shell.BeginLoading(this, _opening ? "읽는 중입니다." : "새로 고치는 중입니다.", !_opening);
        try
        {
            var data = await Task.Run(read);
            if (Body.IsDisposed || mine != _loads) return;
            // 탭을 처음 열 때의 안내는 탭 이름을 읽는 중에 나오므로 상태 칸에만 쓴다.
            _quiet = opening && Shell.OnTab;
            try { show(data); } finally { _quiet = false; }
        }
        catch (Exception e)
        {
            if (Body.IsDisposed || mine != _loads) return;
            Tell("목록을 읽지 못했습니다. " + ErrorText.Of(e));
        }
        Shell.EndLoading(this);
        Shell.ShowProblems();
    }

    /// <summary>목록을 다 읽었을 때의 안내. 이 탭의 상태 칸에는 항상 남긴다. 다른 탭에 있거나 안내창이 떠 있으면 읽던 것을 끊지 않도록 소리로는 알리지 않는다.</summary>
    protected void Tell(string text)
    {
        if (Shell.JobOn(this)) return; // 읽는 사이에 작업을 시작했으면 진행 안내를 남긴다.
        if (Shell.Current == this && Shell.CanFocus && !_quiet) Say(text); else Note(text);
    }

    protected static string FailureText(IReadOnlyList<string> f) =>
        f.Count == 0 ? "" : $"\n\n처리하지 못한 항목 {f.Count}개:\n" + string.Join("\n", f.Take(8)) + (f.Count > 8 ? "\n그 밖에 더 있습니다." : "");
}
