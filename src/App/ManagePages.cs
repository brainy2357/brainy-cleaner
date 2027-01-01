using System.Diagnostics;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class ProgramsPage : ToolPage
{
    private List<InstalledProgram> _all = [];
    private readonly TextBox _search = new() { Width = 260, AccessibleName = "이름 또는 제작사 검색" };
    private readonly ComboBox _sort;

    public ProgramsPage(ShellForm s) : base(s, "프로그램 제거", "설치된 프로그램을 골라 그 프로그램의 제거 도구를 실행합니다. 마이크로소프트 스토어 앱은 표시하지 않습니다.", "설치된 프로그램", false)
    {
        AddField("검색(&F):", _search);
        _sort = AddCombo("정렬(&O):", 170, "이름순", "크기순", "최근 설치순");
        _search.TextChanged += (_, _) => { ShowRows(); NoteCount(CountText()); };
        _sort.SelectedIndexChanged += (_, _) => ShowRows();
        Columns(("이름", 380), ("크기", 110), ("설치한 날짜", 140), ("버전", 150), ("제작사", 260));
        AddButton("제거(&U)", Uninstall);
        AddWindowButton("남은 정보 정리(&L)", s => new RegistryPage(s));
        AddButton("새로 고침(&R)", Reload);
        List.ItemActivate += (_, _) => Uninstall();
    }

    protected override void OnFirstShown() => Reload();

    public override void Reload() => Load(Programs.List, r => { _all = r; ShowRows(); Tell(CountText()); });

    private string CountText() => List.Items.Count == _all.Count ? $"설치된 프로그램 {_all.Count}개를 찾았습니다." : $"설치된 프로그램 {_all.Count}개 중 검색에 맞는 {List.Items.Count}개를 표시합니다.";

    private void ShowRows()
    {
        var q = _search.Text.Trim();
        var rows = _all.Where(p => p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || p.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        rows = _sort.SelectedIndex switch { 1 => rows.OrderByDescending(p => p.SizeBytes), 2 => rows.OrderByDescending(p => p.Installed), _ => rows };
        Fill(rows, p => [p.Name, p.SizeBytes > 0 ? Format.Bytes(p.SizeBytes) : "알 수 없음", p.Installed?.ToString("yyyy-MM-dd") ?? "알 수 없음", p.Version, p.Publisher], key: Key);
    }

    private static object Key(InstalledProgram p) => (p.Hive, p.KeyPath);

    private async void Uninstall()
    {
        if (Shell.Occupied()) return;
        if (!Need<InstalledProgram>(out var p)) return;
        if (!p.CanRemove) { Shell.Info($"{p.Name}은(는) 제거 도구를 제공하지 않는 프로그램입니다."); return; }
        if (CommandLine.ForUninstall(p.UninstallString) is not { } cmd)
        { Shell.Info($"{p.Name}의 제거 명령을 확인할 수 없어 실행하지 않았습니다. 윈도우 설정의 설치된 앱에서 제거해 주세요."); return; }
        if (PathProbe.Check(cmd.Exe) == Presence.Missing)
        { Shell.Info($"{p.Name}의 제거 도구 파일이 없습니다. 이미 지워진 프로그램이라면 남은 정보 정리 단추로 그 정보를 지울 수 있습니다."); return; }
        if (!Caution(p.Name, p.Caution, "제거하면")) return;
        // 사용자용 제거 명령은 관리자가 아니어도 고칠 수 있는 곳에 적혀 있으므로 관리자 권한을 주지 않는다.
        var asUser = p.Hive == Reg.Hkcu && !Shell.OtherUser;
        if (!Shell.Confirm($"{p.Name}의 제거 도구를 실행할까요?{(asUser ? " 이 계정에만 설치된 프로그램이라 관리자 권한 없이 실행합니다." : "")}\n\n실행할 명령: {cmd.Exe} {cmd.Args}")) return;
        await Launch(p, cmd, asUser);
    }

    private async Task Launch(InstalledProgram p, Command cmd, bool asUser)
    {
        await Run($"{p.Name}의 제거 도구가 열렸습니다. 제거가 끝나면 결과를 알려 드립니다. 기다리지 않으려면 Esc 키를 누르세요.", ct =>
        {
            var folder = Path.GetDirectoryName(cmd.Exe) ?? "";
            Process? started;
            try { started = asUser ? UserLauncher.Start(cmd.Exe, cmd.Args, folder) : Process.Start(new ProcessStartInfo(cmd.Exe, cmd.Args) { UseShellExecute = true, WorkingDirectory = folder }); }
            catch (IOException e) when (asUser) { return (removed: false, all: null, refused: ErrorText.Of(e)); }
            using var proc = started;
            proc?.WaitForExitAsync(ct).GetAwaiter().GetResult();
            // 일부 제거 도구는 사본을 실행하고 자신은 먼저 끝나므로 잠시 더 확인한다.
            for (var i = 0; i < 10 && Programs.StillInstalled(p); i++) ct.WaitHandle.WaitOne(500);
            return (removed: !Programs.StillInstalled(p), all: (List<InstalledProgram>?)Programs.List(), refused: (string?)null);
        }, async r =>
        {
            if (r.all is not { } all)
            {
                Note("제거 도구를 실행하지 않았습니다.");
                if (Shell.Confirm($"{p.Name}의 제거 도구를 일반 권한으로 실행하지 못했습니다.\n{r.refused}\n\n관리자 권한으로 실행할까요? 믿을 수 있는 프로그램일 때만 \"예\"를 고르세요.\n\n실행할 명령: {cmd.Exe} {cmd.Args}")) await Launch(p, cmd, false);
                else FocusMain();
                return;
            }
            // 결과 창을 읽는 도중에 목록 알림이 끼어들지 않도록 목록을 먼저 바꾼다.
            DropLoads(); _all = all; ShowRows();
            Report(r.removed ? $"{p.Name}을(를) 제거했습니다." : $"{p.Name}이(가) 아직 목록에 있습니다. 제거 도구가 열려 있다면 마친 뒤 F5 키로 새로 고쳐 주세요.");
            FocusMain();
        }, "더 기다리지 않습니다. 제거 도구는 계속 열려 있을 수 있습니다. 마친 뒤 F5 키로 새로 고쳐 주세요.");
    }
}

public sealed class StartupPage : ToolPage
{
    public StartupPage(ShellForm s) : base(s, "시작 프로그램", "윈도우를 켤 때 함께 실행되는 프로그램을 켜고 끕니다. 항목을 지우지 않으므로 언제든 다시 켤 수 있습니다.", "시작 프로그램", false)
    {
        Columns(("이름", 280), ("상태", 110), ("위치", 230), ("명령", 700));
        AddButton("사용(&E)", () => Set(true));
        AddButton("사용 안 함(&X)", () => Set(false));
        AddButton("새로 고침(&R)", Reload);
    }

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(Startup.List, r =>
    {
        Fill(r, i => [i.Name, i.Enabled ? "사용" : "사용 안 함", i.Location, i.Command], key: i => (i.Location, i.ApprovedName));
        Tell($"시작 프로그램 {r.Count}개 중 {r.Count(i => i.Enabled)}개를 사용 중입니다.");
    });

    private void Set(bool on)
    {
        if (!Need<StartupItem>(out var i)) return;
        if (i.Enabled == on) { Say($"{i.Name}은(는) 이미 {(on ? "사용" : "사용 안 함")} 상태입니다."); return; }
        if (!on && !Caution(i.Name, i.Caution, "끄면 다음에 컴퓨터를 켤 때부터")) return;
        try { Startup.SetEnabled(i, on); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Shell.Error("바꾸지 못했습니다.\n" + ErrorText.Of(e)); return; }
        var row = List.SelectedItems[0];
        row.Tag = i with { Enabled = on };
        row.SubItems[1].Text = on ? "사용" : "사용 안 함";
        Say($"{i.Name}을(를) {(on ? "사용하도록" : "사용하지 않도록")} 바꿨습니다. 다음에 컴퓨터를 켤 때 적용됩니다.");
        FocusMain();
    }
}

public sealed class ServicesPage : ToolPage
{
    private List<ServiceItem> _all = [];
    private readonly TextBox _search = new() { Width = 260, AccessibleName = "서비스 검색" };
    private readonly CheckBox _hide = new() { Text = "마이크로소프트 서비스 숨기기(&H)", Checked = true, AutoSize = true, Margin = new Padding(12, 6, 3, 3) };

    public ServicesPage(ShellForm s) : base(s, "서비스", "뒤에서 실행되는 서비스를 관리합니다. 마이크로소프트 서비스와 윈도우에 필요한 서비스는 보기만 할 수 있습니다. 잘 모르는 서비스는 그대로 두세요.", "서비스", false)
    {
        AddField("검색(&F):", _search);
        _hide.TabIndex = Filters.Controls.Count;
        Filters.Controls.Add(_hide);
        _search.TextChanged += (_, _) => { ShowRows(); NoteCount($"서비스 {List.Items.Count}개를 표시합니다."); };
        _hide.CheckedChanged += (_, _) => { ShowRows(); Say($"서비스 {List.Items.Count}개를 표시합니다."); };
        Columns(("이름", 320), ("상태", 110), ("시작 유형", 170), ("바꾸기", 200), ("제작사", 200), ("설명", 700));
        AddButton("시작(&S)", () => Act(false));
        AddButton("중지(&P)", () => Act(true));
        AddButton("시작 유형 바꾸기(&T)", ChangeStart);
        AddButton("원래 시작 유형으로(&B)", RestoreStart);
        AddButton("새로 고침(&R)", Reload);
    }

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(() => Services.List(Shell.Store), r => { _all = r; ShowRows(); Tell($"서비스 {List.Items.Count}개를 표시합니다."); });

    private void ShowRows()
    {
        var q = _search.Text.Trim();
        Fill(_all.Where(x => (!_hide.Checked || !x.IsMicrosoft || x.Original is not null) && (x.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase) || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase))),
            x => [x.DisplayName, x.Status, Services.StartText(x.Start), (x.IsProtected ? "보기만 가능" : "가능") + (x.Original is { } o ? ", 원래 " + Services.StartText(o) : ""), x.Publisher, x.Description], key: x => x.Name);
    }

    private bool Allowed(ServiceItem x)
    {
        if (!x.IsProtected) return true;
        Shell.Info($"{x.DisplayName}은(는) 마이크로소프트 서비스이거나 윈도우에 필요한 서비스라서 보기만 할 수 있습니다.");
        return false;
    }

    private bool WarnReader(ServiceItem x) => Caution(x.DisplayName, x.Caution, "바꾸면");

    private async void Act(bool stop)
    {
        if (Shell.Occupied()) return;
        if (!Need<ServiceItem>(out var x)) return;
        if (!Allowed(x)) return;
        if (stop)
        {
            if (!WarnReader(x)) return;
            List<(string Name, string DisplayName)> deps;
            try { deps = Services.RunningDependents(x.Name); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { Shell.Error("서비스 정보를 읽지 못했습니다.\n" + ErrorText.Of(e)); return; }
            if (deps.FirstOrDefault(d => Services.IsReadOnly(d.Name)) is { Name: not null } d)
            { Shell.Info($"{x.DisplayName}을(를) 멈추면 꼭 필요한 {d.DisplayName} 서비스도 멈추므로 중지할 수 없습니다."); return; }
            if (!Shell.Confirm($"{x.DisplayName} 서비스를 중지할까요?" + (deps.Count == 0 ? "" : "\n\n함께 중지되는 서비스:\n" + string.Join("\n", deps.Select(y => y.DisplayName))))) return;
        }
        var verb = stop ? "중지" : "시작";
        await Run($"{x.DisplayName} 서비스를 {verb}하는 중입니다.", () => { if (stop) Services.Stop(x.Name); else Services.Start(x.Name); return Services.List(Shell.Store); },
            r => Done(r, $"{x.DisplayName} 서비스를 {verb}했습니다."));
    }

    private async void ChangeStart()
    {
        if (Shell.Occupied()) return;
        if (!Need<ServiceItem>(out var x) || !Allowed(x)) return;
        if (x.Start == StartMode.Unknown) { Shell.Info("이 서비스는 시작 유형을 바꿀 수 없습니다."); return; }
        if (StartModeDialog.Ask(Shell, x) is not { } mode || mode == x.Start) return;
        if (mode is StartMode.Disabled or StartMode.Manual && !WarnReader(x)) return;
        if (mode == StartMode.Disabled && !ConfirmDisable(x)) return;
        await Run("시작 유형을 바꾸는 중입니다.", () => { Services.SetStart(x.Name, mode, Shell.Store); return Services.List(Shell.Store); },
            r => Done(r, $"{x.DisplayName}의 시작 유형을 {Services.StartText(mode)}(으)로 바꿨습니다."));
    }

    /// <summary>끄면 다음 부팅부터 함께 시작하지 못하는 서비스를 미리 알린다.</summary>
    private bool ConfirmDisable(ServiceItem x)
    {
        List<(string Name, string DisplayName)> deps;
        try { deps = Services.EnabledDependents(x.Name); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { Shell.Error("서비스 정보를 읽지 못했습니다.\n" + ErrorText.Of(e)); return false; }
        if (deps.FirstOrDefault(d => Services.IsReadOnly(d.Name)) is { Name: not null } must)
        { Shell.Info($"{x.DisplayName}을(를) 끄면 윈도우에 필요한 {must.DisplayName} 서비스도 시작하지 못하므로 바꿀 수 없습니다."); return false; }
        return deps.Count == 0 || Shell.Confirm($"{x.DisplayName}을(를) 끄면 다음 서비스도 시작하지 못합니다. 계속할까요?\n\n" + string.Join("\n", deps.Select(d => d.DisplayName)));
    }

    private async void RestoreStart()
    {
        if (Shell.Occupied()) return;
        if (!Need<ServiceItem>(out var x)) return;
        await Run("시작 유형을 되돌리는 중입니다.", () => { Services.RestoreStart(x.Name, Shell.Store); return Services.List(Shell.Store); },
            r => Done(r, $"{x.DisplayName}의 시작 유형을 원래대로 되돌렸습니다."));
    }

    private void Done(List<ServiceItem> r, string msg) { DropLoads(); _all = r; ShowRows(); FocusMain(); Say(msg); }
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
    private static readonly Schedule Default = new(Frequency.Weekly, DayOfWeek.Monday, 1, 12, Scheduling.Allowed.Where(c => c.DefaultChecked).Select(c => c.Id).ToArray());
    private readonly ComboBox _freq, _week, _day, _hour;
    private string _saved = "";

    public SchedulePage(ShellForm s) : base(s, "예약 정리", "정한 때에 선택한 항목을 자동으로 정리합니다. 컴퓨터가 꺼져 있었다면 다음에 로그인한 뒤 실행합니다. 방문 기록과 휴지통은 예약할 수 없습니다. 예약을 켜면 Program Files에 프로그램 사본을 하나 만듭니다.", "예약할 정리 항목", true)
    {
        _freq = AddCombo("주기(&F):", 110, "매일", "매주", "매월");
        _week = AddCombo("요일(&W):", 120, Enum.GetValues<DayOfWeek>().Select(d => (object)Schedule.WeekdayText(d)).ToArray());
        _day = AddCombo("날짜(&M):", 100, Enumerable.Range(1, 28).Select(d => (object)$"{d}일").ToArray());
        _hour = AddCombo("시각(&I):", 130, Enumerable.Range(0, 24).Select(h => (object)Schedule.HourText(h)).ToArray());
        _freq.SelectedIndexChanged += (_, _) => { _week.Enabled = _freq.SelectedIndex == 1; _day.Enabled = _freq.SelectedIndex == 2; };
        Columns(("항목", 280), ("설명", 800));
        AddButton("예약 저장(&E)", Save);
        AddButton("예약 끄기(&X)", Off);
        AddButton("실행 기록 보기(&V)", Log);
    }

    protected override void OnFirstShown()
    {
        Fill(Scheduling.Allowed, c => [c.Name, c.Description]);
        Show(Default);
        Read(false);
    }

    private void Show(Schedule s)
    {
        _freq.SelectedIndex = (int)s.Frequency; _week.SelectedIndex = (int)s.Weekday; _day.SelectedIndex = s.DayOfMonth - 1; _hour.SelectedIndex = s.Hour;
        foreach (ListViewItem i in List.Items) i.Checked = s.Categories.Contains(((TempCategory)i.Tag!).Id);
        _saved = Entered();
    }

    /// <summary>지금 화면에 고른 값. 저장한 값과 달라졌는지 비교하는 데 쓴다.</summary>
    private string Entered() => string.Join("|", _freq.SelectedIndex, _week.Enabled ? _week.SelectedIndex : -1, _day.Enabled ? _day.SelectedIndex : -1, _hour.SelectedIndex, string.Join(",", Checked<TempCategory>().Select(c => c.Id)));

    private bool Unsaved => Entered() != _saved;

    public override bool CanClose() => !Unsaved || Shell.Confirm("바꾼 예약 설정을 아직 저장하지 않았습니다. 저장하지 않고 닫을까요?");

    public override void Reload()
    {
        if (Shell.Occupied()) return;
        if (Unsaved && !Shell.Confirm("바꾼 예약 설정을 아직 저장하지 않았습니다. 바꾼 값을 버리고 저장된 예약을 다시 읽을까요?")) return;
        var discard = Unsaved;
        _saved = Entered();
        Read(discard);
    }

    /// <summary>저장된 예약이 없으면 고른 값을 그대로 둔다. discard면 사용자가 버리겠다고 했으므로 기본값으로 돌린다.</summary>
    private void Read(bool discard) => Load(() => (s: Shell.Store.LoadSchedule(), on: Scheduling.Exists()), r =>
    {
        // 읽는 동안 사용자가 값을 바꿨으면 그대로 둔다.
        if (!Unsaved && (r.s ?? (discard ? Default : null)) is { } s) Show(s);
        Tell(r.s is not null && r.on ? $"예약이 켜져 있습니다. {r.s.Describe()}에 정리합니다." : "예약이 꺼져 있습니다.");
    });

    private async void Save()
    {
        if (Shell.Occupied()) return;
        if (Shell.OtherUser) { Shell.Info("로그인한 계정과 다른 관리자 계정으로 실행되어 예약을 만들 수 없습니다."); return; }
        if (!NeedChecked<TempCategory>(out var items)) return;
        var s = new Schedule((Frequency)_freq.SelectedIndex, (DayOfWeek)_week.SelectedIndex, _day.SelectedIndex + 1, _hour.SelectedIndex, items.Select(i => i.Id).ToArray());
        if (!Shell.Confirm($"{s.Describe()}에 다음 항목을 묻지 않고 정리하도록 예약할까요?\n\n" + string.Join("\n", items.Select(i => i.Name)))) return;
        await Run("예약을 저장하는 중입니다.", () => { Scheduling.Enable(s, Shell.Store, Environment.ProcessPath!); return true; }, _ =>
        {
            DropLoads(); _saved = Entered();
            Report($"예약했습니다. {s.Describe()}에 정리합니다.");
        });
    }

    private async void Off()
    {
        if (Shell.Occupied() || !Shell.Confirm("예약 정리를 끌까요?")) return;
        await Run("예약을 끄는 중입니다.", () => { Scheduling.Disable(Shell.Store); return true; }, _ => { DropLoads(); _saved = Entered(); Report("예약을 껐습니다."); });
    }

    private void Log()
    {
        string text;
        try { text = File.Exists(Shell.Store.ScheduleLog) ? "최근 실행 기록입니다.\n\n" + string.Join("\n", File.ReadLines(Shell.Store.ScheduleLog).Take(10)) : "아직 실행 기록이 없습니다."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Shell.Error("실행 기록을 읽지 못했습니다. 다른 프로그램이 기록 파일을 쓰고 있을 수 있습니다.\n" + ErrorText.Of(e)); return; }
        Shell.Info(text);
    }
}

public sealed class RestorePage : ToolPage
{
    public RestorePage(ShellForm s) : base(s, "레지스트리 백업", "레지스트리를 정리할 때 만든 백업입니다. 문제가 생겼다면 백업을 골라 되돌리세요.", "레지스트리 백업", false)
    {
        Columns(("백업한 때", 260), ("항목", 150), ("계정", 170), ("파일", 700));
        AddButton("되돌리기(&B)", Restore);
        AddButton("새로 고침(&R)", Reload);
        List.ItemActivate += (_, _) => Restore();
    }

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(Shell.Store.List, r =>
    {
        Fill(r, b => [b.Created.ToString("yyyy년 M월 d일 HH시 mm분 ss초"), b.Items is { } n ? $"{n}개" : $"레지스트리 키 {b.Keys}개", Account(b), b.File], key: b => b.File);
        Tell(r.Count == 0 ? "아직 백업이 없습니다." : $"백업 {r.Count}개가 있습니다.");
    });

    private static string Account(BackupInfo b) => !b.PerUser ? "모든 계정" : b.User is null ? "알 수 없음" : b.BelongsToOther ? "다른 계정" : "지금 계정";

    private async void Restore()
    {
        if (Shell.Occupied()) return;
        if (!Need<BackupInfo>(out var b)) return;
        if (b.BelongsToOther) { Shell.Info("다른 계정에서 만든 백업이고, 그 계정에만 속한 항목이 들어 있습니다. 여기서 되돌리면 지금 계정에 들어가므로 되돌리지 않습니다. 백업을 만든 계정으로 로그인해 이 프로그램을 실행한 뒤 되돌려 주세요."); return; }
        var unsure = b.PerUser && b.User is null ? "\n\n예전 버전에서 만든 백업이라 어느 계정의 것인지 적혀 있지 않습니다. 다른 계정에서 만들었다면 그 항목이 지금 계정에 들어갑니다. 이 계정에서 만든 백업일 때만 \"예\"를 고르세요." : "";
        if (!Shell.Confirm($"{b.Created:yyyy년 M월 d일 HH시 mm분}에 지운 레지스트리 항목을 되돌릴까요?{unsure}")) return;
        await Run("되돌리는 중입니다.", () =>
        {
            try { BackupStore.Restore(b.File); return null; }
            catch (IOException e) { return ErrorText.Of(e); }
        }, error =>
        {
            MarkChanged(); // 실패해도 일부는 되돌아왔을 수 있으므로 앞 창의 목록을 새로 읽게 한다.
            Report(error ?? "레지스트리를 되돌렸습니다.", error is null ? null : "\n일부 항목은 되돌아왔을 수 있습니다. 이 창을 닫으면 목록을 다시 검사합니다.");
            FocusMain();
        });
    }
}
