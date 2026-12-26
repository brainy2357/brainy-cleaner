using System.Diagnostics;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class ProgramsPage : ToolPage
{
    private List<InstalledProgram> _all = [];
    private readonly TextBox _search = new() { Width = 260, AccessibleName = "이름 또는 제작사 검색" };
    private readonly ComboBox _sort;

    public ProgramsPage(MainForm s) : base(s, "프로그램 제거", "설치된 프로그램을 골라 그 프로그램의 제거 도구를 실행합니다. 마이크로소프트 스토어 앱은 표시하지 않습니다.", "설치된 프로그램", false)
    {
        AddField("검색(&F):", _search);
        _sort = AddCombo("정렬(&O):", 170, "이름순", "크기순", "최근 설치순");
        _search.TextChanged += (_, _) => ShowRows();
        _sort.SelectedIndexChanged += (_, _) => ShowRows();
        Columns(("이름", 380), ("크기", 110), ("설치한 날짜", 140), ("버전", 150), ("제작사", 260));
        AddButton("제거(&U)", Uninstall);
        AddButton("새로 고침(&R)", Reload);
        List.ItemActivate += (_, _) => Uninstall();
    }

    protected override void OnFirstShown() => Reload();

    public override void Reload() => Load(Programs.List, r => { _all = r; ShowRows(); if (Shell.Current == this) Shell.Say($"설치된 프로그램 {r.Count}개를 찾았습니다."); });

    private void ShowRows()
    {
        var q = _search.Text.Trim();
        var rows = _all.Where(p => p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || p.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        rows = _sort.SelectedIndex switch { 1 => rows.OrderByDescending(p => p.SizeBytes), 2 => rows.OrderByDescending(p => p.Installed), _ => rows };
        Fill(rows, p => [p.Name, p.SizeBytes > 0 ? Format.Bytes(p.SizeBytes) : "알 수 없음", p.Installed?.ToString("yyyy-MM-dd") ?? "알 수 없음", p.Version, p.Publisher]);
    }

    private async void Uninstall()
    {
        if (Shell.Busy) { Shell.Say("다른 작업이 진행 중입니다."); return; }
        if (!Need<InstalledProgram>(out var p)) return;
        if (!p.CanRemove) { Shell.Info($"{p.Name}은(는) 제거 도구를 제공하지 않는 프로그램입니다."); return; }
        if (CommandLine.ForUninstall(p.UninstallString) is not { } cmd)
        { Shell.Info($"{p.Name}의 제거 명령을 확인할 수 없어 실행하지 않았습니다. 윈도우 설정의 설치된 앱에서 제거해 주세요."); return; }
        if (PathProbe.Check(cmd.Exe) == Presence.Missing)
        { Shell.Info($"{p.Name}의 제거 도구 파일이 없습니다. 이미 지워진 프로그램이라면 레지스트리 정리 탭에서 남은 정보를 지울 수 있습니다."); return; }
        if (p.IsAssistiveTech && !Shell.Confirm($"경고: {p.Name}은(는) 화면낭독기로 보입니다. 제거하면 화면 내용을 들을 수 없게 될 수 있습니다. 그래도 계속할까요?")) return;
        if (!Shell.Confirm($"{p.Name}의 제거 도구를 실행할까요?\n\n실행할 명령: {cmd.Exe} {cmd.Args}")) return;

        await Shell.Run($"{p.Name}의 제거 도구가 열렸습니다. 제거가 끝나면 결과를 알려 드립니다. 기다리지 않으려면 Esc 키를 누르세요.", ct =>
        {
            var psi = new ProcessStartInfo(cmd.Exe, cmd.Args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(cmd.Exe) ?? "" };
            using var proc = Process.Start(psi);
            proc?.WaitForExitAsync(ct).GetAwaiter().GetResult();
            // 일부 제거 도구는 사본을 실행하고 자신은 먼저 끝나므로 잠시 더 확인한다.
            for (var i = 0; i < 10 && Programs.StillInstalled(p); i++) ct.WaitHandle.WaitOne(500);
            return !Programs.StillInstalled(p);
        }, removed =>
        {
            Reload();
            Shell.Info(removed ? $"{p.Name}을(를) 제거했습니다." : $"{p.Name}이(가) 아직 목록에 있습니다. 제거 도구가 열려 있다면 마친 뒤 F5 키로 새로 고쳐 주세요.");
            FocusMain();
        });
    }
}

public sealed class StartupPage : ToolPage
{
    public StartupPage(MainForm s) : base(s, "시작 프로그램", "윈도우를 켤 때 함께 실행되는 프로그램을 켜고 끕니다. 항목을 지우지 않으므로 언제든 다시 켤 수 있습니다.", "시작 프로그램", false)
    {
        Columns(("이름", 280), ("상태", 110), ("위치", 230), ("명령", 700));
        AddButton("사용(&E)", () => Set(true));
        AddButton("사용 안 함(&D)", () => Set(false));
        AddButton("새로 고침(&R)", Reload);
    }

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(Startup.List, r =>
    {
        Fill(r, i => [i.Name, i.Enabled ? "사용" : "사용 안 함", i.Location, i.Command]);
        if (Shell.Current == this) Shell.Say($"시작 프로그램 {r.Count}개 중 {r.Count(i => i.Enabled)}개를 사용 중입니다.");
    });

    private void Set(bool on)
    {
        if (!Need<StartupItem>(out var i)) return;
        if (i.Enabled == on) { Shell.Say($"{i.Name}은(는) 이미 {(on ? "사용" : "사용 안 함")} 상태입니다."); return; }
        if (!on && i.IsAssistiveTech && !Shell.Confirm($"경고: {i.Name}은(는) 화면낭독기로 보입니다. 끄면 다음에 컴퓨터를 켤 때 자동으로 시작되지 않습니다. 그래도 끌까요?")) return;
        try { Startup.SetEnabled(i, on); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Shell.Error("바꾸지 못했습니다.\n" + e.Message); return; }
        var row = List.SelectedItems[0];
        row.Tag = i with { Enabled = on };
        row.SubItems[1].Text = on ? "사용" : "사용 안 함";
        Shell.Say($"{i.Name}을(를) {(on ? "사용하도록" : "사용하지 않도록")} 바꿨습니다. 다음에 컴퓨터를 켤 때 적용됩니다.");
        FocusMain();
    }
}

public sealed class ServicesPage : ToolPage
{
    private List<ServiceItem> _all = [];
    private readonly TextBox _search = new() { Width = 260, AccessibleName = "서비스 검색" };
    private readonly CheckBox _hide = new() { Text = "마이크로소프트 서비스 숨기기(&H)", Checked = true, AutoSize = true, Margin = new Padding(12, 6, 3, 3) };

    public ServicesPage(MainForm s) : base(s, "서비스", "뒤에서 실행되는 서비스를 관리합니다. 윈도우에 꼭 필요한 서비스는 보호되어 바꿀 수 없습니다. 잘 모르는 서비스는 그대로 두세요.", "서비스", false)
    {
        AddField("검색(&F):", _search);
        _hide.TabIndex = Filters.Controls.Count;
        Filters.Controls.Add(_hide);
        _search.TextChanged += (_, _) => ShowRows();
        _hide.CheckedChanged += (_, _) => { ShowRows(); Shell.Say($"서비스 {List.Items.Count}개를 표시합니다."); };
        Columns(("이름", 320), ("상태", 110), ("시작 유형", 170), ("보호", 80), ("제작사", 200), ("설명", 700));
        AddButton("시작(&S)", () => Act(false));
        AddButton("중지(&P)", () => Act(true));
        AddButton("시작 유형 바꾸기(&T)", ChangeStart);
        AddButton("원래 시작 유형으로(&B)", RestoreStart);
        AddButton("새로 고침(&R)", Reload);
    }

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(Services.List, r => { _all = r; ShowRows(); if (Shell.Current == this) Shell.Say($"서비스 {List.Items.Count}개를 표시합니다."); });

    private void ShowRows()
    {
        var q = _search.Text.Trim();
        var keep = Selected<ServiceItem>()?.Name;
        Fill(_all.Where(x => (!_hide.Checked || !x.IsMicrosoft) && (x.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase) || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase))),
            x => [x.DisplayName, x.Status, Services.StartText(x.Start), x.IsProtected ? "보호됨" : "", x.Publisher, x.Description]);
        if (List.Items.Cast<ListViewItem>().FirstOrDefault(i => ((ServiceItem)i.Tag!).Name == keep) is { } row) row.Selected = row.Focused = true;
    }

    private bool Allowed(ServiceItem x)
    {
        if (!x.IsProtected) return true;
        Shell.Info($"{x.DisplayName}은(는) 윈도우에 꼭 필요한 서비스라서 바꿀 수 없습니다.");
        return false;
    }

    private bool WarnReader(ServiceItem x) => !x.IsAssistiveTech
        || Shell.Confirm($"경고: {x.DisplayName}은(는) 화면낭독기와 관련된 서비스로 보입니다. 바꾸면 화면 내용을 들을 수 없게 될 수 있습니다. 그래도 계속할까요?");

    private async void Act(bool stop)
    {
        if (Shell.Busy) { Shell.Say("다른 작업이 진행 중입니다."); return; }
        if (!Need<ServiceItem>(out var x)) return;
        if (stop)
        {
            if (!Allowed(x) || !WarnReader(x)) return;
            List<(string Name, string DisplayName)> deps;
            try { deps = Services.RunningDependents(x.Name); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { Shell.Error("서비스 정보를 읽지 못했습니다.\n" + e.Message); return; }
            if (deps.FirstOrDefault(d => Services.IsProtectedName(d.Name)) is { Name: not null } d)
            { Shell.Info($"{x.DisplayName}을(를) 멈추면 꼭 필요한 {d.DisplayName} 서비스도 멈추므로 중지할 수 없습니다."); return; }
            if (!Shell.Confirm($"{x.DisplayName} 서비스를 중지할까요?" + (deps.Count == 0 ? "" : "\n\n함께 중지되는 서비스:\n" + string.Join("\n", deps.Select(y => y.DisplayName))))) return;
        }
        var verb = stop ? "중지" : "시작";
        await Shell.Run($"{x.DisplayName} 서비스를 {verb}하는 중입니다.", _ => { if (stop) Services.Stop(x.Name); else Services.Start(x.Name); return Services.List(); },
            r => Done(r, $"{x.DisplayName} 서비스를 {verb}했습니다."));
    }

    private async void ChangeStart()
    {
        if (Shell.Busy) { Shell.Say("다른 작업이 진행 중입니다."); return; }
        if (!Need<ServiceItem>(out var x) || !Allowed(x)) return;
        if (x.Start == StartMode.Unknown) { Shell.Info("이 서비스는 시작 유형을 바꿀 수 없습니다."); return; }
        if (StartModeDialog.Ask(Shell, x) is not { } mode || mode == x.Start) return;
        if (mode is StartMode.Disabled or StartMode.Manual && !WarnReader(x)) return;
        await Shell.Run("시작 유형을 바꾸는 중입니다.", _ => { Services.SetStart(x.Name, mode, Shell.Store); return Services.List(); },
            r => Done(r, $"{x.DisplayName}의 시작 유형을 {Services.StartText(mode)}(으)로 바꿨습니다."));
    }

    private async void RestoreStart()
    {
        if (!Need<ServiceItem>(out var x)) return;
        await Shell.Run("시작 유형을 되돌리는 중입니다.", _ => { Services.RestoreStart(x.Name, Shell.Store); return Services.List(); },
            r => Done(r, $"{x.DisplayName}의 시작 유형을 원래대로 되돌렸습니다."));
    }

    private void Done(List<ServiceItem> r, string msg) { _all = r; ShowRows(); FocusMain(); Shell.Say(msg); }
}

internal static class StartModeDialog
{
    public static StartMode? Ask(IWin32Window owner, ServiceItem s)
    {
        StartMode[] modes = [StartMode.Automatic, StartMode.DelayedAutomatic, StartMode.Manual, StartMode.Disabled];
        using var f = new Form { Text = s.DisplayName + " 시작 유형", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12) };
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, AccessibleName = "시작 유형" };
        box.Items.AddRange(modes.Select(m => (object)Services.StartText(m)).ToArray());
        box.SelectedIndex = Math.Max(0, Array.IndexOf(modes, s.Start));
        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true };
        var no = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true };
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        p.Controls.AddRange([new Label { Text = "시작 유형(&T):", AutoSize = true }, box, ok, no]);
        f.Controls.Add(p);
        f.AcceptButton = ok; f.CancelButton = no;
        return f.ShowDialog(owner) == DialogResult.OK ? modes[box.SelectedIndex] : null;
    }
}

public sealed class SchedulePage : ToolPage
{
    private readonly ComboBox _freq, _week, _day, _hour;

    public SchedulePage(MainForm s) : base(s, "예약 정리", "정한 때에 선택한 항목을 자동으로 정리합니다. 컴퓨터가 꺼져 있었다면 다음에 로그인한 뒤 실행합니다. 예약을 켜면 Program Files에 프로그램 사본을 하나 만듭니다.", "예약할 정리 항목", true)
    {
        _freq = AddCombo("주기(&C):", 110, "매일", "매주", "매월");
        _week = AddCombo("요일(&W):", 120, Enum.GetValues<DayOfWeek>().Select(d => (object)Schedule.WeekdayText(d)).ToArray());
        _day = AddCombo("날짜(&M):", 100, Enumerable.Range(1, 28).Select(d => (object)$"{d}일").ToArray());
        _hour = AddCombo("시각(&I):", 130, Enumerable.Range(0, 24).Select(h => (object)Schedule.HourText(h)).ToArray());
        _freq.SelectedIndexChanged += (_, _) => { _week.Enabled = _freq.SelectedIndex == 1; _day.Enabled = _freq.SelectedIndex == 2; };
        _freq.SelectedIndex = 1; _week.SelectedIndex = 1; _hour.SelectedIndex = 12;
        Columns(("항목", 280), ("설명", 800));
        AddButton("예약 저장(&S)", Save);
        AddButton("예약 끄기(&D)", Off);
        AddButton("실행 기록 보기(&V)", Log);
    }

    protected override void OnFirstShown()
    {
        Fill(Scheduling.Allowed, c => [c.Name, c.Description], c => c.DefaultChecked);
        Reload();
    }

    public override void Reload() => Load(() => (s: Shell.Store.LoadSchedule(), on: Scheduling.Exists()), r =>
    {
        if (r.s is { } s)
        {
            _freq.SelectedIndex = (int)s.Frequency; _week.SelectedIndex = (int)s.Weekday; _day.SelectedIndex = s.DayOfMonth - 1; _hour.SelectedIndex = s.Hour;
            foreach (ListViewItem i in List.Items) i.Checked = s.Categories.Contains(((TempCategory)i.Tag!).Id);
        }
        if (Shell.Current == this) Shell.Say(r.s is not null && r.on ? $"예약이 켜져 있습니다. {r.s.Describe()}에 정리합니다." : "예약이 꺼져 있습니다.");
    });

    private async void Save()
    {
        if (Shell.OtherUser) { Shell.Info("로그인한 계정과 다른 관리자 계정으로 실행되어 예약을 만들 수 없습니다."); return; }
        if (!NeedChecked<TempCategory>(out var items)) return;
        var s = new Schedule((Frequency)_freq.SelectedIndex, (DayOfWeek)_week.SelectedIndex, _day.SelectedIndex + 1, _hour.SelectedIndex, items.Select(i => i.Id).ToArray());
        if (!Shell.Confirm($"{s.Describe()}에 다음 항목을 묻지 않고 정리하도록 예약할까요?\n\n" + string.Join("\n", items.Select(i => i.Name)))) return;
        await Shell.Run("예약을 저장하는 중입니다.", _ => { Scheduling.Enable(s, Shell.Store, Environment.ProcessPath!); return true; }, _ =>
        {
            Shell.Say($"예약했습니다. {s.Describe()}에 정리합니다.");
            Shell.Info($"예약했습니다. {s.Describe()}에 정리합니다.");
        });
    }

    private async void Off()
    {
        if (!Shell.Confirm("예약 정리를 끌까요?")) return;
        await Shell.Run("예약을 끄는 중입니다.", _ => { Scheduling.Disable(Shell.Store); return true; }, _ => { Shell.Say("예약을 껐습니다."); Shell.Info("예약을 껐습니다."); });
    }

    private void Log() => Shell.Info(File.Exists(Shell.Store.ScheduleLog)
        ? "최근 실행 기록입니다.\n\n" + string.Join("\n", File.ReadLines(Shell.Store.ScheduleLog).Take(10)) : "아직 실행 기록이 없습니다.");
}

public sealed class RestorePage : ToolPage
{
    public RestorePage(MainForm s) : base(s, "복원과 정보", $"레지스트리를 정리할 때 만든 백업입니다. 문제가 생겼다면 백업을 골라 되돌리세요. {AppInfo.Title}", "레지스트리 백업", false)
    {
        Columns(("백업한 때", 260), ("항목", 120), ("파일", 700));
        AddButton("복원(&E)", Restore);
        AddButton("새로 고침(&R)", Reload);
        AddButton("도움말(&H)", () => HelpText.Show(Shell));
        List.ItemActivate += (_, _) => Restore();
    }

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(Shell.Store.List, r =>
    {
        Fill(r, b => [b.Created.ToString("yyyy년 M월 d일 HH시 mm분 ss초"), $"{b.Entries}개", b.File]);
        if (Shell.Current == this) Shell.Say(r.Count == 0 ? "아직 백업이 없습니다." : $"백업 {r.Count}개가 있습니다.");
    });

    private async void Restore()
    {
        if (!Need<BackupInfo>(out var b)) return;
        if (!Shell.Confirm($"{b.Created:yyyy년 M월 d일 HH시 mm분}에 지운 레지스트리 항목을 되돌릴까요?")) return;
        await Shell.Run("복원하는 중입니다.", _ => { BackupStore.Restore(b.File); return true; }, _ => { Shell.Say("복원했습니다."); Shell.Info("레지스트리를 복원했습니다."); FocusMain(); });
    }
}
