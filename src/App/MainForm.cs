using System.Diagnostics;
using System.Runtime.InteropServices;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class MainForm : ShellForm
{
    private readonly FlowLayoutPanel _strip = new() { Dock = DockStyle.Top, AutoSize = true, TabIndex = 0, Padding = new Padding(8, 8, 8, 0) };
    private readonly List<TabButton> _tabs = [];
    private int _shown;

    public IReadOnlyList<ToolPage> Pages { get; }
    public override ToolPage Current => Pages[_tabs.FindIndex(t => t.Checked)];
    public override bool OnTab => _tabs.Any(t => t.Focused);

    private readonly Updates? _updates;
    private bool _offered;

    /// <summary>켠 직후의 안내를 다 들을 수 있도록, 묻는 창은 이만큼 지난 뒤에 그리고 키를 쉬고 있을 때만 띄운다.</summary>
    internal static TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(12);
    private readonly Stopwatch _open = Stopwatch.StartNew();

    /// <summary>물어봐도 읽던 것을 끊지 않을 때까지 기다린다. 창이 닫혔으면 false.</summary>
    private async Task<bool> Settled()
    {
        while (!IsDisposed && (Busy || !CanFocus || ActiveForm != this || _open.Elapsed < Settle || Idle() < Settle / 2)) await Task.Delay(500);
        return !IsDisposed;
    }

    /// <summary>마지막으로 키나 마우스를 쓴 뒤 지난 시간.</summary>
    private static TimeSpan Idle()
    {
        var i = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.Time)) : TimeSpan.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public int Size; public uint Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput i);

    /// <summary>updates를 주지 않으면 인터넷에 접속하지 않는다.</summary>
    public MainForm(BackupStore store, bool otherUser, Updates? updates = null) : base(store, otherUser)
    {
        _updates = updates;
        Text = AppInfo.Title;
        StartPosition = FormStartPosition.CenterScreen;
        SetSizes(1000, 720);

        // 상태를 먼저 듣고, 자주 쓰는 정리를 하고, 주의가 필요한 설정은 뒤에 둔다.
        Pages = [new StatusPage(this), new TempPage(this), new LargeFilesPage(this), new ProgramsPage(this), new StartupPage(this), new ServicesPage(this), new TuningPage(this)];
        foreach (var p in Pages)
        {
            p.Body.AccessibleRole = AccessibleRole.PropertyPage;
            p.Body.AccessibleName = p.Title;
            p.Body.AccessibleDescription = p.Description;
            p.Body.Visible = false;
            var t = new TabButton(p.Title) { TabIndex = _tabs.Count };
            _tabs.Add(t);
            _strip.Controls.Add(t);
            Controls.Add(p.Body);
        }
        Controls.Add(_strip);
        _tabs[0].Checked = _tabs[0].TabStop = true;
        Pages[0].Body.Visible = true;
        // 화면을 바꾸고 목록을 읽는 일은 탭에 초점이 온 뒤로 미룬다. 탭 이름보다 먼저 나가는 알림이 없어야 한다.
        foreach (var t in _tabs) t.CheckedChanged += (_, _) => { if (t.Checked && IsHandleCreated) BeginInvoke(ShowPage); };
        AddStatusBar();

        Shown += async (_, _) =>
        {
            GoTo(0);
            Say("준비됐습니다. 좌우 화살표로 기능을 고르고 Tab 키로 들어가세요. 도움말은 F1입니다.");
            Current.Activate();
            if (OtherUser)
                Info("로그인한 계정과 다른 관리자 계정으로 실행되었습니다. 임시 파일, 브라우저, 현재 사용자 항목은 그 관리자 계정의 것이 표시되며, 예약 정리와 시각 효과 바꾸기는 쓸 수 없습니다.");
            else await OfferScheduleUpdate();
            if (!IsDisposed && Store.ChecksUpdates) CheckUpdates(true);
        };
    }

    /// <summary>예약은 Program Files의 사본으로 돌기 때문에, 새 버전을 받아도 예전 기준으로 정리한다. 사본이 다른 버전이면 바꿀지 묻는다.</summary>
    private async Task OfferScheduleUpdate()
    {
        Schedule? old;
        try { old = await Task.Run(() => Store.LoadSchedule() is { } s && Scheduling.Exists() && Scheduling.InstalledVersion != Application.ProductVersion ? s : null); }
        catch (Exception) { return; } // 확인하지 못해도 나머지 기능은 쓸 수 있다.
        if (old is null || !await Settled()) return;
        var s = Scheduling.Supported(old);
        if (s.Categories.Length == 0)
        {
            if (Confirm("켜 둔 예약 정리에 이번 버전이 지원하는 항목이 없습니다. 예약을 끌까요?\n아니요를 고르면 예전 버전이 예약대로 계속 정리합니다."))
                await Run(Current, "예약을 끄는 중입니다.", () => { Scheduling.Disable(Store); return true; }, _ => Report(Current, "예약을 껐습니다."));
            return;
        }
        var dropped = s.Categories.Length < old.Categories.Length ? "\n이번 버전에서 예약할 수 없는 항목은 빠집니다." : "";
        if (!Confirm($"예약 정리가 다른 버전의 프로그램({Scheduling.InstalledVersion ?? "없음"})으로 설정되어 있습니다. 지금 버전으로 바꿀까요?{dropped}")) return;
        await Run(Current, "예약을 새 버전으로 바꾸는 중입니다.", () => { Scheduling.Enable(s, Store, Environment.ProcessPath!); return true; }, _ => Report(Current, $"예약을 새 버전으로 바꿨습니다. {s.Describe()}에 정리합니다."));
    }

    /// <summary>새 버전이 있으면 내려받을지 묻는다. quiet는 시작할 때의 확인으로, 새 버전이 없거나 확인하지 못하면 아무 말도 하지 않는다.</summary>
    public async void CheckUpdates(bool quiet)
    {
        if (_updates is not { } updates) return;
        var current = Version.Parse(Application.ProductVersion);
        if (!quiet)
        {
            await Run(Pages[0], "새 버전을 확인하는 중입니다.", ct => updates.Check(current, ct).GetAwaiter().GetResult(),
                async n => { if (n is null) Report(Pages[0], $"새 버전이 없습니다. 지금 쓰는 버전은 {current}입니다."); else await Offer(updates, n, current); });
            return;
        }
        NewVersion? found;
        try { found = await Task.Run(() => updates.Check(current, CancellationToken.None)); }
        catch (Exception) { return; } // 인터넷이 없어도 나머지 기능은 쓸 수 있다.
        // 다른 창을 쓰고 있거나 작업 중이면 끼어들지 않고 기다린다.
        if (found?.Version.ToString() == Store.SkippedVersion) return;
        if (found is not null && await Settled() && !_offered) await Offer(updates, found, current, true);
    }

    private async Task Offer(Updates updates, NewVersion n, Version current, bool starting = false)
    {
        _offered = true; // 시작할 때의 확인이 기다리는 동안 직접 확인했으면 두 번 묻지 않는다.
        var news = $"새 버전 {n.Version}이(가) 나왔습니다. 지금 쓰는 버전은 {current}입니다.";
        if (OtherUser || n.Url is null)
        {
            // 다른 계정의 다운로드 폴더에 받으면 사용자가 찾을 수 없다.
            Info($"{news}\n\n아래 배포 페이지에서 내려받아 주세요.\n{Updates.Page}");
            return;
        }
        if (!Confirm($"{news}\n\n{Format.Bytes(n.Bytes)}를 다운로드 폴더에 지금 내려받을까요? 지금 쓰는 파일은 그대로 둡니다."))
        {
            if (starting && !Confirm($"다음에 켤 때도 {n.Version} 버전을 알려 드릴까요?\n아니요를 고르면 더 새로운 버전이 나올 때까지 켤 때 묻지 않습니다. \"새 버전 확인\" 단추로는 언제든 내려받을 수 있습니다."))
                Store.SkippedVersion = n.Version.ToString();
            return;
        }
        var progress = new Progress<int>(p => Note(Pages[0], $"새 버전을 내려받는 중입니다. {p}퍼센트."));
        await Run(Pages[0], "새 버전을 내려받는 중입니다. 취소는 Esc 키입니다.", ct => updates.Download(n, Updates.DownloadsFolder(), progress, ct).GetAwaiter().GetResult(), file =>
        {
            Note(Pages[0], $"새 버전을 내려받았습니다. {file}");
            if (Confirm($"새 버전을 내려받았고, GitHub에 등록된 파일과 같은 것을 확인했습니다.\n\n{file}\n\n이 프로그램을 닫고 파일이 있는 폴더를 열까요? 폴더에서 새 파일을 실행하면 됩니다."))
            {
                Explorer.Select(file);
                Close();
            }
        }, "내려받기를 취소했습니다. 받던 파일은 지웠습니다.");
    }

    private void ShowPage()
    {
        var i = Pages.ToList().IndexOf(Current);
        if (i != _shown)
        {
            Pages[i].Body.Visible = true;
            Pages[_shown].Body.Visible = false;
            _shown = i;
            PageChanged();
        }
        Current.Activate();
    }

    /// <summary>탭을 고르고 초점을 그 탭에 둔다. 먼저 고른 뒤 초점을 옮겨야 초점 알림이 "선택됨" 상태로 한 번만 나간다.</summary>
    public void GoTo(int index)
    {
        _tabs[index].Checked = true;
        _tabs[index].Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        var now = _tabs.FindIndex(t => t.Checked); var n = _tabs.Count;
        int? to = key switch
        {
            Keys.Control | Keys.Tab or Keys.Control | Keys.PageDown => now + 1,
            Keys.Control | Keys.Shift | Keys.Tab or Keys.Control | Keys.PageUp => now - 1,
            >= (Keys.Control | Keys.D1) and <= (Keys.Control | Keys.D9) when (int)(key & Keys.KeyCode) - (int)Keys.D1 < n => (int)(key & Keys.KeyCode) - (int)Keys.D1,
            Keys.Right when OnTab => now + 1,
            Keys.Left when OnTab => now - 1,
            Keys.Home when OnTab => 0,
            Keys.End when OnTab => n - 1,
            Keys.Up or Keys.Down when OnTab => now, // 라디오 단추는 위아래로도 옮겨지지만 탭은 좌우로만 옮긴다.
            _ => null,
        };
        if (to is not { } i) return base.ProcessCmdKey(ref msg, key);
        GoTo((i + n) % n);
        return true;
    }
}

internal static class HelpText
{
    private static readonly string Body = $"""
        {AppInfo.Title} 도움말

        [단축키]
        Ctrl+1부터 Ctrl+7: 기능 탭으로 바로 이동
        좌우 화살표: 탭에서 이전 탭이나 다음 탭으로 이동. Home과 End는 첫 탭과 마지막 탭
        Ctrl+Tab: 다음 탭
        F5: 지금 탭을 다시 검사하거나 새로 고침
        F6: 지금 탭의 상태 칸으로 이동. 다시 누르면 있던 자리로 돌아옴
        스페이스: 목록에서 항목 선택 또는 해제
        메뉴 키 또는 Shift+F10: 목록에서 할 수 있는 작업
        Esc: 진행 중인 작업 취소. 도중에 멈출 수 없는 작업이면 그렇다고 알립니다. 작업이 없으면 예약 정리 같은 별도 창 닫기. 저장하지 않은 예약 설정이 있으면 먼저 묻습니다.
        F1: 이 도움말
        단추 이름 뒤의 영문자는 Alt와 함께 누르면 바로 실행됩니다.
        같은 뜻의 단추는 어느 탭에서나 같은 키입니다. Alt+R은 검사와 새로 고침, Alt+D는 정리, Alt+B는 되돌리기입니다.

        [기능이 있는 곳]
        예약 정리: "임시 파일과 브라우저" 탭의 "예약 설정" 단추
        레지스트리 정리: "프로그램 제거" 탭의 "남은 정보 정리" 단추. 백업에서 되돌리는 단추도 그 창에 있습니다.

        [새 버전 확인]
        프로그램을 켤 때 GitHub에 접속해 새 버전이 있는지 확인하고, 있으면 켠 뒤 잠시 지나 키를 쉬고 있을 때 내려받을지 묻습니다. 받지 않겠다고 한 버전은 다시 알리지 않게 할 수 있습니다. 내려받은 파일은 직접 실행하며, 저절로 바뀌지 않습니다.
        "PC 상태" 탭의 "시작할 때 새 버전 확인"을 해제하면 켤 때 접속하지 않습니다. "새 버전 확인" 단추로 언제든 직접 확인할 수 있습니다.

        [안전 장치]
        지우기 전에 항상 확인하며, 확인창의 기본 단추는 "아니요"입니다.
        레지스트리는 백업한 뒤에만 지웁니다. "프로그램 제거" 탭의 "남은 정보 정리" 창에서 되돌릴 수 있습니다.
        시작 프로그램은 지우지 않고 켜고 끄기만 합니다.
        마이크로소프트 서비스와 윈도우에 필요한 서비스는 보기만 할 수 있습니다.
        화면낭독기, 소리, 음성, 점자, 블루투스와 관련되어 보이는 항목을 끄거나 제거하려 하면 따로 경고합니다.
        실행 중인 프로그램을 종료할 때 화면낭독기와 윈도우 필수 프로그램은 막습니다.
        전원 모드와 시각 효과는 "성능 설정" 탭에서 원래대로 되돌릴 수 있습니다.
        큰 파일은 휴지통으로 보냅니다. 다른 계정의 개인 폴더는 찾지 않습니다.
        이 계정에만 설치된 프로그램의 제거 도구는 관리자 권한 없이 실행합니다.

        [되돌릴 수 없는 작업]
        임시 파일, 브라우저 캐시와 방문 기록, 휴지통 비우기, 프로그램 제거는 되돌릴 수 없습니다.
        브라우저에서 동기화를 켰다면 방문 기록이 계정이나 다른 기기에 남아 있다가 다시 나타날 수 있습니다.
        프로그램을 강제로 종료하면 저장하지 않은 내용이 사라집니다.
        """;

    public static void Show(IWin32Window owner) => TextDialog.Show(owner, AppInfo.Title + " 도움말", "도움말 내용", Body.ReplaceLineEndings());
}

/// <summary>줄 단위로 읽을 수 있는 긴 글 창.</summary>
internal static class TextDialog
{
    public static void Show(IWin32Window owner, string title, string name, string text)
    {
        using var f = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false };
        if (owner is Control c) f.ClientSize = ShellForm.Fit(c, 700, 560, Screen.FromControl(c).WorkingArea.Size - new Size(40, 80)); // 제목 표시줄과 테두리 몫을 뺀다.
        var box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, MaxLength = 0, Text = text, AccessibleName = name };
        var close = new Button { Text = "닫기", AutoSize = true, DialogResult = DialogResult.OK, Dock = DockStyle.Bottom };
        f.Controls.Add(box);
        f.Controls.Add(close);
        f.CancelButton = close;
        f.Shown += (_, _) => { box.Select(0, 0); box.Focus(); };
        f.ShowDialog(owner);
    }
}
