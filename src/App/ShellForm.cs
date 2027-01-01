using System.Windows.Forms.Automation;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

/// <summary>기능을 담는 창의 공통 틀: 상태 칸, 취소 단추, 알림, 한 번에 하나만 도는 작업.</summary>
public abstract class ShellForm : Form
{
    private readonly TextBox _status = new StatusBox { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "상태" };
    private readonly Button _cancel = new() { Text = "취소(&Q)", AutoSize = true, Enabled = false };
    private CancellationTokenSource? _work;
    private ToolPage? _owner;
    private Control? _before;
    private bool _sized, _stoppable;

    public BackupStore Store { get; }
    public bool OtherUser { get; }
    public bool Busy => _work is not null;
    public abstract ToolPage Current { get; }
    /// <summary>지금 탭 이름을 읽고 있을 수 있는지. 그렇다면 묻지 않은 안내로 끊지 않는다.</summary>
    public virtual bool OnTab => false;

    protected ShellForm(BackupStore store, bool otherUser)
    {
        Store = store; OtherUser = otherUser;
        KeyPreview = true;
        FormClosing += (_, e) =>
        {
            if (!Busy) return;
            // 윈도우를 끄거나 다시 시작하는 것은 막지 않는다. 제거 도구가 재부팅을 요청하는 일이 많다.
            if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) { _work!.Cancel(); return; }
            e.Cancel = true;
            Info("작업이 진행 중입니다. 작업이 끝나거나 취소된 뒤에 닫아 주세요.");
        };
    }

    /// <summary>본문을 채운 뒤에 불러야 상태 칸이 맨 아래에 놓인다.</summary>
    protected void AddStatusBar()
    {
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(6), TabIndex = 1, AccessibleName = "상태 영역" }; // 이름이 없으면 윈도우가 바로 앞 화면의 설명문을 이름으로 붙인다.
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(new Label { Text = "상태:", AutoSize = true, Anchor = AnchorStyles.Left });
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_cancel);
        _cancel.Click += (_, _) => RequestCancel();
        _status.Leave += (_, _) => _before = null;
        Controls.Add(bottom);
        PageChanged();
    }

    /// <summary>창 크기를 글자 크기에 맞춘다. 화면 배율이나 윈도우의 텍스트 크기를 키워도 목록이 가려지지 않게 하되, 화면보다 커지지는 않게 한다.</summary>
    protected void SetSizes(int width, int height)
    {
        var screen = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1024, 720);
        Size = Fit(width, height, screen);
        MinimumSize = Fit(MinWidth, MinHeight, screen);
        _sized = true;
    }

    // 요약 칸과 단추가 많은 탭에서도 목록이 네 줄 넘게 보이는 크기
    private const int MinWidth = 640, MinHeight = 560;

    private Size Fit(int w, int h, Size screen) => Fit(this, w, h, screen);

    /// <summary>화면 배율과 글자 크기에 맞춘 창 크기. 화면보다 커지지 않는다.</summary>
    public static Size Fit(Control c, int w, int h, Size screen)
    {
        var scale = c.DeviceDpi / 96f * c.Font.SizeInPoints / 11f;
        return new(Math.Min((int)(w * scale), screen.Width), Math.Min((int)(h * scale), screen.Height));
    }

    /// <summary>지금 있는 모니터에 맞춰 가장 작은 크기를 다시 정하고, 창이 화면보다 크면 줄인다.</summary>
    protected void FitToScreen(Size screen)
    {
        if (!_sized || WindowState == FormWindowState.Minimized) return;
        var min = Fit(MinWidth, MinHeight, screen);
        if (MinimumSize != min) MinimumSize = min;
        // 마우스로 끄는 중에는 크기를 바꾸지 않는다. 놓으면 OnResizeEnd에서 다시 부른다.
        if (WindowState == FormWindowState.Normal && MouseButtons == MouseButtons.None && (Width > screen.Width || Height > screen.Height))
            Size = new(Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
    }

    private void FitSoon()
    {
        if (_sized && IsHandleCreated) BeginInvoke(() => FitToScreen(Screen.FromControl(this).WorkingArea.Size));
    }

    protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); FitSoon(); }
    protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); FitSoon(); }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); FitSoon(); }
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x7E) FitSoon(); // WM_DISPLAYCHANGE: 해상도가 바뀌었다.
    }

    // 상태 칸은 하나지만 안내는 화면마다 따로 기억한다. 탭을 옮기면 그 탭의 안내로 바뀐다.
    private readonly Dictionary<ToolPage, (string Text, bool Loading)> _notes = [];
    private string _elsewhere = "", _reminder = "";

    private void SetNote(ToolPage page, string text, bool loading = false)
    {
        _notes[page] = (text, loading);
        if (page == Current) ShowNote();
    }

    private void ShowNote()
    {
        var text = _notes.TryGetValue(Current, out var n) ? n.Text : "준비됐습니다.";
        if (Busy && _owner != Current) text += $" {_owner!.Title} 탭에서 시작한 작업이 진행 중입니다.";
        else if (_elsewhere.Length > 0) text += " " + _elsewhere;
        if (_reminder.Length > 0) text += " " + _reminder;
        if (_status.Text != text) _status.Text = text;
    }

    /// <summary>화면을 바꾼 뒤에 부른다. 상태 칸의 이름과 내용을 그 화면의 것으로 바꾼다.</summary>
    protected void PageChanged()
    {
        _status.AccessibleName = Current.Title + (Current.Title.EndsWith("상태") ? " 탭 상태" : " 상태");
        _elsewhere = _reminder = "";
        ShowNote();
    }

    /// <summary>지금 보는 화면의 안내가 아니면 어느 화면의 것인지 앞에 붙인다.</summary>
    private string Label(ToolPage page, string text) => page == Current ? text : $"{page.Title}: {text}";

    /// <summary>그 화면이 작업 중이거나 목록을 읽는 중인지. 이때는 선택이나 검색의 안내로 진행 안내를 덮어쓰지 않는다.</summary>
    public bool Working(ToolPage page) => _owner == page || (_notes.TryGetValue(page, out var n) && n.Loading);

    /// <summary>알림 없이 그 화면의 안내로만 남긴다.</summary>
    public void Note(ToolPage page, string text) => SetNote(page, text);

    /// <summary>목록을 읽는 중이라는 안내. 다 읽으면 그 화면이 EndLoading으로 지운다.</summary>
    public void BeginLoading(ToolPage page, string text, bool speak)
    {
        if (speak) Say(page, text);
        SetNote(page, text, true);
    }

    /// <summary>그 화면의 안내가 아직 읽는 중일 때만 지운다.</summary>
    public void EndLoading(ToolPage page) { if (_notes.TryGetValue(page, out var n) && n.Loading) SetNote(page, "준비됐습니다."); }

    /// <summary>그 화면에서 시작한 작업이 진행 중인지.</summary>
    public bool JobOn(ToolPage page) => Busy && _owner == page;

    /// <summary>안내를 남기고, 지원하는 화면낭독기에는 바로 알린다. 그 화면의 작업이 진행 중이면 진행 안내를 지우지 않고 뒤에 붙인다. 못 알아듣는 화면낭독기는 상태 칸에서 읽을 수 있다.</summary>
    public void Say(ToolPage page, string text)
    {
        if (JobOn(page)) { if (page == Current) Remind(text); else Speak(Label(page, text)); return; }
        Announce(page, text);
    }

    private void Announce(ToolPage page, string text)
    {
        _elsewhere = page == Current ? "" : Label(page, text);
        SetNote(page, text);
        ShowNote();
        Speak(Label(page, text));
    }

    private void Speak(string text) => _status.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text);

    /// <summary>작업 중에 누른 키에 대한 답. 상태 칸의 진행 안내를 지우지 않고 그 뒤에 붙인다. 작업이 끝나거나 탭을 옮기면 없어진다.</summary>
    private void Remind(string text) { _reminder = text; ShowNote(); Speak(text); }

    /// <summary>다른 작업이 진행 중이면 그렇다고 알리고 true.</summary>
    public bool Occupied()
    {
        if (!Busy) return false;
        Remind("다른 작업이 진행 중입니다. 끝난 뒤에 다시 시도해 주세요." + (_stoppable ? " 취소는 Esc 키입니다." : ""));
        return true;
    }

    /// <summary>취소를 요청한다. 도중에 멈출 수 없는 작업이면 그렇다고 알린다. 바로 멈추면 결과만 알리고, 시간이 걸리면 취소하는 중이라고 먼저 알린다.</summary>
    private async void RequestCancel()
    {
        if (_work is not { } work) return;
        if (!_stoppable) { Remind("이 작업은 도중에 멈출 수 없습니다. 끝날 때까지 기다려 주세요."); return; }
        work.Cancel();
        await Task.Delay(400);
        if (_work == work) Remind("취소하는 중입니다. 지금 처리하던 것만 마치고 멈춥니다.");
    }
    public void Say(string text) => Say(Current, text);

    /// <summary>결과를 안내창으로 알린다. 상태 칸에도 남기지만 알림은 보내지 않아 같은 말을 두 번 읽지 않는다.</summary>
    public void Report(ToolPage page, string text, string? more = null)
    {
        SetNote(page, text);
        Info(Label(page, text) + more);
    }

    // 안내창 제목에는 버전을 넣지 않는다. 화면낭독기가 창마다 버전을 읽지 않게 하기 위해서다.
    public void Info(string text) => MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
    public void Error(string text) => MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);

    /// <summary>기본 단추는 항상 "아니요"다. Enter를 잘못 눌러도 지워지지 않는다.</summary>
    public bool Confirm(string text) =>
        MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    /// <summary>한 번에 하나의 작업만 실행한다. 단추를 비활성화하지 않아 초점이 사라지지 않는다.</summary>
    public Task Run<T>(ToolPage page, string message, Func<CancellationToken, T> work, Action<T> done, string canceled = "취소했습니다.") => Run(page, message, work, done, canceled, true);

    /// <summary>도중에 멈출 수 없는 작업. Esc를 누르면 기다려 달라고 알린다.</summary>
    public Task Run<T>(ToolPage page, string message, Func<T> work, Action<T> done) => Run(page, message, _ => work(), done, "", false);

    private async Task Run<T>(ToolPage page, string message, Func<CancellationToken, T> work, Action<T> done, string canceled, bool stoppable)
    {
        if (Occupied()) return;
        using var cts = new CancellationTokenSource();
        _work = cts;
        _owner = page;
        _reminder = "";
        _stoppable = _cancel.Enabled = stoppable;
        Announce(page, message);
        T result = default!;
        Exception? error = null;
        try { result = await Task.Run(() => work(cts.Token)); }
        catch (Exception e) { error = e; }
        if (_cancel.Focused) Current.FocusMain();
        _cancel.Enabled = false;
        _work = null;
        _owner = null;
        _reminder = "";
        ShowNote();
        ShowProblems();
        if (error is OperationCanceledException) Say(page, canceled);
        else if (error is not null) { SetNote(page, "작업하지 못했습니다. " + ErrorText.Of(error)); Error(Label(page, "작업하지 못했습니다.\n" + ErrorText.Of(error))); }
        else done(result);
    }

    /// <summary>저장해 둔 기록에 생긴 문제를 한 번만 알린다. 다른 안내창이 떠 있으면 다음 기회로 미룬다.</summary>
    public void ShowProblems() { while (CanFocus && Store.TakeProblem() is { } p) Info(p); }

    /// <summary>상태 칸으로 갔다가, 다시 누르면 있던 자리로 돌아온다. Tab 키로 상태 칸에 왔다면 목록으로 간다.</summary>
    private void ToggleStatus()
    {
        if (!_status.Focused) { var from = ActiveControl; _status.Focus(); _before = from; return; }
        if (_before is { Visible: true, Enabled: true } back) back.Focus(); else Current.FocusMain();
    }

    /// <summary>기능 하나를 별도 창으로 연다. 그 창에서 무언가를 바꿨으면 true.</summary>
    public bool Open(Func<ShellForm, ToolPage> page)
    {
        if (Occupied()) return false;
        using var w = new ToolWindow(this, page);
        w.ShowDialog(this);
        return w.Current.Changed;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Escape && Busy) { RequestCancel(); return true; }
        if (key == Keys.F1) { HelpText.Show(this); return true; }
        if (key == Keys.F5) { Current.Reload(); return true; }
        if (key == Keys.F6) { ToggleStatus(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }
}

/// <summary>예약 설정이나 레지스트리 정리처럼 가끔 쓰는 기능을 담는 창. Esc로 닫는다.</summary>
public sealed class ToolWindow : ShellForm
{
    public override ToolPage Current { get; }

    public ToolWindow(ShellForm owner, Func<ShellForm, ToolPage> page) : base(owner.Store, owner.OtherUser)
    {
        Current = page(this);
        Text = $"{Current.Title} - {AppInfo.Title}";
        AccessibleDescription = Current.Description;
        StartPosition = FormStartPosition.CenterParent;
        SetSizes(900, 640);
        ShowInTaskbar = false; MinimizeBox = false;
        Controls.Add(Current.Body);
        AddStatusBar();
        Shown += (_, _) => { Current.FocusMain(); Current.Activate(); };
        FormClosing += (_, e) => { if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && !Current.CanClose()) e.Cancel = true; };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        // 펼친 콤보 상자에서는 Esc가 목록만 접어야 한다.
        if (key == Keys.Escape && !Busy && !Current.HasOpenList) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }
}
