using System.Windows.Forms.Automation;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class MainForm : Form
{
    private readonly NativeTabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TextBox _status = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "상태" };
    private readonly Button _cancel = new() { Text = "취소(&Q)", AutoSize = true, Enabled = false };
    private CancellationTokenSource? _work;

    public BackupStore Store { get; }
    public bool OtherUser { get; }
    public bool Busy => _work is not null;
    public IEnumerable<ToolPage> Pages => _tabs.TabPages.Cast<ToolPage>();

    public MainForm(BackupStore store, bool otherUser)
    {
        Store = store; OtherUser = otherUser;
        Text = AppInfo.Title;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        ClientSize = new Size(1000, 680);
        MinimumSize = new Size(640, 480);

        _tabs.TabPages.AddRange([new TempPage(this), new RegistryPage(this), new ProgramsPage(this), new StartupPage(this),
            new ServicesPage(this), new LargeFilesPage(this), new SchedulePage(this), new RestorePage(this)]);
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            Current.Activate();
            // 본문에서 Ctrl+Tab으로 옮겨도 초점을 탭에 두어 탭 이름이 읽히게 한다.
            if (IsHandleCreated) BeginInvoke(() => { if (!_tabs.Focused) _tabs.Focus(); });
        };

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(6), TabIndex = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(new Label { Text = "상태:", AutoSize = true, Anchor = AnchorStyles.Left });
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_cancel);
        _cancel.Click += (_, _) => _work?.Cancel();
        _tabs.TabIndex = 0;
        Controls.Add(_tabs);
        Controls.Add(bottom);

        Shown += (_, _) =>
        {
            _tabs.Focus();
            Current.Activate();
            Say("준비됐습니다. 좌우 화살표로 기능을 고르고 Tab 키로 들어가세요. 도움말은 F1입니다.");
            if (OtherUser)
                Info("로그인한 계정과 다른 관리자 계정으로 실행되었습니다. 임시 파일, 브라우저, 현재 사용자 항목은 그 관리자 계정의 것이 표시되며, 예약 정리는 쓸 수 없습니다.");
        };
        FormClosing += (_, e) =>
        {
            if (!Busy) return;
            e.Cancel = true;
            Info("작업이 진행 중입니다. 작업이 끝나거나 취소된 뒤에 닫아 주세요.");
        };
    }

    public ToolPage Current => (ToolPage)_tabs.SelectedTab!;

    /// <summary>상태 칸에 쓰고, 지원하는 화면낭독기에는 바로 알린다. 못 알아듣는 화면낭독기는 상태 칸에서 읽을 수 있다.</summary>
    public void Say(string text)
    {
        _status.Text = text;
        _status.AccessibilityObject.RaiseAutomationNotification(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text);
    }

    // 안내창 제목에는 버전을 넣지 않는다. 화면낭독기가 창마다 버전을 읽지 않게 하기 위해서다.
    public void Info(string text) => MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
    public void Error(string text) => MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);

    /// <summary>기본 단추는 항상 "아니요"다. Enter를 잘못 눌러도 지워지지 않는다.</summary>
    public bool Confirm(string text) =>
        MessageBox.Show(this, text, AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    /// <summary>한 번에 하나의 작업만 실행한다. 단추를 비활성화하지 않아 초점이 사라지지 않는다.</summary>
    public async Task Run<T>(string message, Func<CancellationToken, T> work, Action<T> done)
    {
        if (Busy) { Say("다른 작업이 진행 중입니다. 끝난 뒤에 다시 시도해 주세요. 취소는 Esc 키입니다."); return; }
        using var cts = new CancellationTokenSource();
        _work = cts;
        _cancel.Enabled = true;
        Say(message);
        T result = default!;
        Exception? error = null;
        try { result = await Task.Run(() => work(cts.Token)); }
        catch (Exception e) { error = e; }
        if (_cancel.Focused) Current.FocusMain();
        _cancel.Enabled = false;
        _work = null;
        if (error is OperationCanceledException) Say("취소했습니다. 이미 처리한 항목은 그대로입니다.");
        else if (error is not null) { Say("작업하지 못했습니다. " + error.Message); Error("작업하지 못했습니다.\n" + error.Message); }
        else done(result);
    }

    public void GoTo(int index)
    {
        _tabs.SelectedIndex = index;
        _tabs.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Escape && Busy) { _work!.Cancel(); return true; }
        if (key == Keys.F1) { HelpText.Show(this); return true; }
        if (key == Keys.F5) { Current.Reload(); return true; }
        if (key == Keys.F6) { if (_status.Focused) Current.FocusMain(); else _status.Focus(); return true; }
        if ((key & Keys.Modifiers) == Keys.Control && (key & Keys.KeyCode) is >= Keys.D1 and <= Keys.D8)
        {
            GoTo((key & Keys.KeyCode) - Keys.D1);
            return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }
}

internal static class HelpText
{
    private static readonly string Body = $"""
        {AppInfo.Title} 도움말

        [단축키]
        Ctrl+1부터 Ctrl+8: 기능 탭으로 바로 이동
        Ctrl+Tab: 다음 탭
        F5: 지금 탭을 다시 검사하거나 새로 고침
        F6: 상태 칸과 목록 사이를 이동
        스페이스: 목록에서 항목 선택 또는 해제
        메뉴 키 또는 Shift+F10: 목록에서 할 수 있는 작업
        Esc: 진행 중인 작업 취소
        F1: 이 도움말
        단추 이름 뒤의 영문자는 Alt와 함께 누르면 바로 실행됩니다.

        [안전 장치]
        지우기 전에 항상 확인하며, 확인창의 기본 단추는 "아니요"입니다.
        레지스트리는 백업한 뒤에만 지웁니다. "복원과 정보" 탭에서 되돌릴 수 있습니다.
        시작 프로그램은 지우지 않고 켜고 끄기만 합니다.
        윈도우에 꼭 필요한 서비스는 바꿀 수 없습니다. 소리와 한글 입력 서비스도 포함됩니다.
        화면낭독기로 보이는 항목을 끄거나 제거하려 하면 따로 경고합니다.
        큰 파일은 휴지통으로 보냅니다.

        [되돌릴 수 없는 작업]
        임시 파일, 브라우저 캐시와 방문 기록, 휴지통 비우기, 프로그램 제거는 되돌릴 수 없습니다.
        """;

    public static void Show(IWin32Window owner)
    {
        using var f = new Form { Text = AppInfo.Title + " 도움말", ClientSize = new Size(700, 560), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false };
        var box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Text = Body.ReplaceLineEndings(), AccessibleName = "도움말 내용" };
        var close = new Button { Text = "닫기", AutoSize = true, DialogResult = DialogResult.OK, Dock = DockStyle.Bottom };
        f.Controls.Add(box);
        f.Controls.Add(close);
        f.CancelButton = close;
        f.Shown += (_, _) => { box.Focus(); box.Select(0, 0); };
        f.ShowDialog(owner);
    }
}
