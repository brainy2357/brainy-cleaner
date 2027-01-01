using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class StatusPage : ToolPage
{
    private List<RunningApp> _all = [];
    private readonly TextBox _summary;
    private readonly ComboBox _sort;
    private readonly CheckBox _hide = new() { Text = "종료할 수 없는 프로그램 숨기기(&H)", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };

    public StatusPage(MainForm s) : base(s, "PC 상태", "PC 상태를 글로 요약하고, 메모리와 CPU를 많이 쓰는 프로그램을 보여 줍니다. 화면낭독기, 윈도우 필수 프로그램, 서비스는 종료할 수 없습니다.", "실행 중인 프로그램", false)
    {
        _summary = AddSummary("PC 상태 요약", 6);
        _sort = AddCombo("정렬(&O):", 170, "메모리 많은 순", "CPU 많은 순");
        _hide.TabIndex = Filters.Controls.Count;
        Filters.Controls.Add(_hide);
        _sort.SelectedIndexChanged += (_, _) => ShowRows();
        _hide.CheckedChanged += (_, _) => { ShowRows(); Say($"프로그램 {List.Items.Count}개를 표시합니다."); };
        Columns(("이름", 320), ("메모리", 110), ("CPU", 80), ("종료", 260), ("프로세스", 90), ("파일", 700));
        AddButton("요약 읽기(&I)", () => { if (_summary.TextLength > 0) Shell.Info(_summary.Text); else Say("아직 상태를 읽는 중입니다."); });
        AddButton("프로그램 종료(&K)", End);
        AddButton("새로 고침(&R)", Reload);
        AddButton("새 버전 확인(&Y)", () => s.CheckUpdates(false));
        var auto = new CheckBox { Text = "시작할 때 새 버전 확인(&W)", AutoSize = true, Margin = new Padding(12, 6, 3, 3), Checked = s.Store.ChecksUpdates, TabIndex = Filters.Controls.Count };
        Filters.Controls.Add(auto);
        auto.Click += (_, _) =>
        {
            try { s.Store.ChecksUpdates = auto.Checked; Say(auto.Checked ? "시작할 때 새 버전을 확인합니다." : "시작할 때 새 버전을 확인하지 않습니다."); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { auto.Checked = !auto.Checked; s.Error("설정을 저장하지 못했습니다.\n" + ErrorText.Of(e)); }
        };
    }

    protected override void OnFirstShown() => Reload();

    public override void Reload() => Load(() => (s: PcStatus.Read(), a: RunningApps.List()), r =>
    {
        _summary.Lines = r.s.Describe(DateTime.Now);
        _all = r.a;
        ShowRows();
        Tell($"{_summary.Lines[0]} 실행 중인 프로그램 {r.a.Count}개를 찾았습니다.");
    });

    private void ShowRows()
    {
        var rows = _all.Where(a => !_hide.Checked || a.Blocked is null);
        Fill(_sort.SelectedIndex == 1 ? rows.OrderByDescending(a => a.Cpu).ThenByDescending(a => a.Memory) : rows.OrderByDescending(a => a.Memory),
            a => [a.Name, Format.Bytes(a.Memory), $"{a.Cpu:0.#}%", a.Blocked is null ? "가능" : "불가, " + a.Blocked, $"{a.Processes.Count}개", a.Path], key: a => (a.Path, a.Name));
    }

    private async void End()
    {
        if (Shell.Occupied()) return;
        if (!Need<RunningApp>(out var a)) return;
        if (a.Blocked is not null) { Shell.Info($"{a.Name}은(는) 종료할 수 없습니다. 이유: {a.Blocked}."); return; }
        if (!Caution(a.Name, a.Caution, "종료하면")) return;
        if (!Shell.Confirm($"{a.Name}을(를) 종료할까요? 먼저 창을 닫도록 요청합니다. 작업하던 내용이 있으면 저장한 뒤 종료하세요."
            + (a.Processes.Count > 1 ? $"\n\n같은 파일({Path.GetFileName(a.Path)})로 실행 중인 프로세스 {a.Processes.Count}개가 모두 종료됩니다. 여러 앱이 함께 쓰는 프로그램이면 그 앱들도 영향을 받습니다." : ""))) return;
        // 번호가 다시 쓰이거나 스스로 재시작하는 프로그램이 있으므로, 결과는 목록을 새로 읽어 판단한다.
        await Run($"{a.Name}을(를) 종료하는 중입니다.", ct => (asked: RunningApps.Close(a, TimeSpan.FromSeconds(5), ct), list: RunningApps.List(ct)), async x =>
        {
            var r = x.list;
            Show(r);
            if (Same(r, a) is not { } left) { Finish($"{a.Name}을(를) 종료했습니다."); return; }
            if (left.Blocked is not null) { Finish($"{a.Name}을(를) 종료하지 못했습니다."); return; }
            if (!Shell.Confirm((x.asked ? $"{a.Name}이(가) 아직 실행 중입니다. 저장할지 묻는 창이 열려 있을 수 있습니다."
                : $"{a.Name}에는 닫아 달라고 요청할 수 있는 창이 없습니다. 창 없이 뒤에서 실행 중이거나, 다른 안내창이 먼저 열려 있을 수 있습니다.") + "\n\n강제로 종료할까요? 저장하지 않은 내용은 사라집니다."))
            { Say("강제로 종료하지 않았습니다."); FocusMain(); return; }
            await Run($"{a.Name}을(를) 강제로 종료하는 중입니다.", () => { RunningApps.Kill(left); return RunningApps.List(); }, r2 =>
            {
                Show(r2);
                Finish(Same(r2, a) is null ? $"{a.Name}을(를) 강제로 종료했습니다." : $"{a.Name}이(가) 여전히 실행 중입니다. 종료를 막거나 스스로 다시 시작하는 프로그램일 수 있습니다.");
            });
        }, "더 기다리지 않습니다. 닫아 달라고 이미 요청했다면 잠시 뒤 종료될 수 있습니다.");
    }

    private static RunningApp? Same(List<RunningApp> list, RunningApp a) => list.FirstOrDefault(x => x.Path.Equals(a.Path, StringComparison.OrdinalIgnoreCase));
    private void Show(List<RunningApp> r) { DropLoads(); _all = r; ShowRows(); }
    private void Finish(string msg) { Report(msg); FocusMain(); }
}

public sealed class TuningPage : ToolPage
{
    private readonly TextBox _summary;
    private const string OtherMode = "지금 설정 그대로";
    private readonly ComboBox _power, _battery;
    private PowerModes? _now;
    private bool? _onBattery; // 지금 쓰는 쪽만 바꿀 수 있는 윈도우 10에서만 값이 있다.
    private bool _read;

    public TuningPage(ShellForm s) : base(s, "성능 설정", "전원 모드와 시각 효과를 바꾸고 윈도우의 드라이브 최적화를 실행합니다. 전원 모드와 시각 효과는 처음 바꾸기 전의 설정으로 되돌릴 수 있습니다.", "드라이브", false)
    {
        _summary = AddSummary("현재 성능 설정", 4);
        var modes = PowerMode.Choices.Select(c => (object)c.Name).ToArray();
        _power = AddCombo("전원 연결 시 전원 모드(&M):", 190, modes);
        _battery = AddCombo("배터리 사용 시 전원 모드(&I):", 190, modes);
        // 읽기 전이나 지원하지 않는 PC에서 첫 번째 모드가 지금 설정처럼 보이지 않게 비워 둔다.
        _power.SelectedIndex = _battery.SelectedIndex = -1;
        _power.Enabled = _battery.Enabled = false;
        Columns(("드라이브", 130), ("종류", 110), ("남은 공간", 240), ("이름", 260), ("파일 시스템", 120));
        AddButton("전원 모드 적용(&C)", SetPower);
        AddButton("시각 효과 줄이기(&J)", Reduce);
        AddButton("원래 설정으로(&B)", Restore);
        AddButton("드라이브 최적화(&Z)", Optimize);
        AddButton("새로 고침(&R)", Reload);
    }

    private sealed record State(PowerModes? Power, bool Balanced, Dictionary<string, bool> Effects, TuningOriginal Original, List<OptimizableDrive> Drives, bool? OnBattery);
    private State Read() => new(PowerMode.Read(), PowerMode.UsesBalancedPlan(), VisualEffects.Read(), Shell.Store.LoadTuning(), DriveOptimizer.List(), PowerMode.Current?.OnBattery());

    protected override void OnFirstShown() => Reload();
    public override void Reload() => Load(Read, r => { Show(r); Tell(_summary.Lines[0]); });

    private static string Side(bool battery) => battery ? "배터리 사용 시" : "전원 연결 시";
    private static string PowerText(PowerModes p) => p.PluggedIn == p.Battery ? PowerMode.NameOf(p.PluggedIn) : $"전원 연결 시 {PowerMode.NameOf(p.PluggedIn)}, 배터리 사용 시 {PowerMode.NameOf(p.Battery)}";

    /// <summary>지금 값을 고른다. 세 가지에 없는 값이면 다른 모드로 잘못 보이지 않게 "지금 설정 그대로"를 더한다.</summary>
    private static void Pick(ComboBox c, Guid id)
    {
        c.Items.Remove(OtherMode);
        var i = PowerMode.Choices.ToList().FindIndex(x => x.Id == id);
        c.SelectedIndex = i >= 0 ? i : c.Items.Add(OtherMode);
    }

    private static Guid Picked(ComboBox c, Guid now) => c.SelectedIndex < PowerMode.Choices.Count ? PowerMode.Choices[c.SelectedIndex].Id : now;

    public static string Originals(TuningOriginal o)
    {
        var all = new[]
        {
            o.Power is { } p ? $"전원 모드({PowerText(p)})" : null, o.PluggedInOnly is { } a ? $"{Side(false)} 전원 모드({PowerMode.NameOf(a)})" : null,
            o.BatteryOnly is { } b ? $"{Side(true)} 전원 모드({PowerMode.NameOf(b)})" : null, o.Effects is null ? null : "시각 효과",
        }.Where(x => x is not null).ToList();
        return all.Count == 0 ? "없음." : string.Join(", ", all) + ".";
    }

    private void Show(State r)
    {
        DropLoads();
        _summary.Lines =
        [
            "전원 모드: " + (r.Power is null ? "이 PC에서는 지원하지 않습니다." : (r.OnBattery is { } b ? $"{Side(b)} {PowerMode.NameOf(r.Power.PluggedIn)}" : PowerText(r.Power)) + "." + (r.Balanced ? "" : " 전원 관리 옵션이 균형 조정이 아니라서 적용되지 않는 상태입니다.") + (r.OnBattery is { } side ? $" {Side(!side)}의 모드는 {(side ? "전원을 연결한" : "전원을 뽑은")} 뒤에 바꿀 수 있습니다." : "")),
            $"시각 효과: {r.Effects.Count}가지 중 {r.Effects.Count(e => e.Value)}가지 사용.",
            "되돌릴 설정: " + Originals(r.Original),
        ];
        _power.Enabled = r.Power is not null && r.OnBattery != true;
        _battery.Enabled = r.Power is not null && r.OnBattery != false;
        _now = r.Power;
        _onBattery = r.OnBattery;
        _read = true;
        if (r.Power is { } now) 
        {
            // 지금 읽을 수 없는 쪽은 비워 둔다.
            if (_power.Enabled) Pick(_power, now.PluggedIn); else _power.SelectedIndex = -1;
            if (_battery.Enabled) Pick(_battery, now.Battery); else _battery.SelectedIndex = -1;
        }
        else _power.SelectedIndex = _battery.SelectedIndex = -1;
        Fill(r.Drives, d => [d.Name + " 드라이브", DriveOptimizer.KindText(d.Kind), $"{Format.Bytes(d.Total)} 중 {Format.Bytes(d.Free)}", d.Label, d.Format], key: d => d.Name);
    }

    private async void SetPower()
    {
        if (Shell.Occupied()) return;
        if (!_read) { Shell.Info("전원 모드를 아직 읽지 못했습니다. 잠시 뒤 다시 하거나 F5 키로 새로 고쳐 주세요."); return; }
        if (_now is not { } now) { Shell.Info("이 PC는 전원 모드를 지원하지 않습니다."); return; }
        if (_onBattery is { } battery) { SetOne(Picked(battery ? _battery : _power, now.PluggedIn), battery); return; }
        var want = new PowerModes(Picked(_power, now.PluggedIn), Picked(_battery, now.Battery));
        if (!Shell.Confirm($"전원 모드를 다음과 같이 바꿀까요?\n\n전원 연결 시: {PowerMode.NameOf(want.PluggedIn)}\n배터리 사용 시: {PowerMode.NameOf(want.Battery)}")) return;
        await Run("전원 모드를 바꾸는 중입니다.", () =>
        {
            NeedBalanced();
            Tuning.SetPower(want, Shell.Store);
            return Read();
        }, r => { Show(r); Report($"전원 모드를 바꿨습니다. {PowerText(want)}."); FocusMain(); });
    }

    private static void NeedBalanced()
    {
        if (!PowerMode.UsesBalancedPlan()) throw new InvalidOperationException("전원 모드는 제어판의 전원 관리 옵션이 \"균형 조정\"일 때만 쓸 수 있습니다. 지금 옵션은 그대로 두었습니다.");
    }

    private async void SetOne(Guid want, bool battery)
    {
        if (!Shell.Confirm($"{Side(battery)} 전원 모드를 {PowerMode.NameOf(want)}(으)로 바꿀까요?\n\n이 윈도우에서는 지금 쓰는 쪽의 모드만 바꿀 수 있습니다.")) return;
        await Run("전원 모드를 바꾸는 중입니다.", () => { NeedBalanced(); Tuning.SetCurrentPower(PowerMode.Current!, want, battery, Shell.Store); return Read(); },
            r => { Show(r); Report($"{Side(battery)} 전원 모드를 {PowerMode.NameOf(want)}(으)로 바꿨습니다."); FocusMain(); });
    }

    private bool WrongUser()
    {
        if (!Shell.OtherUser) return false;
        Shell.Info("로그인한 계정과 다른 관리자 계정으로 실행되어 시각 효과를 바꿀 수 없습니다.");
        return true;
    }

    private async void Reduce()
    {
        if (Shell.Occupied() || WrongUser() || !Shell.Confirm("창과 메뉴의 애니메이션과 그림자를 끌까요? 원래 설정으로 단추로 되돌릴 수 있습니다.")) return;
        await Run("시각 효과를 줄이는 중입니다.", () => { Tuning.ReduceEffects(Shell.Store); return Read(); }, r => { Show(r); Report("시각 효과를 줄였습니다."); FocusMain(); });
    }

    private async void Restore()
    {
        // 시각 효과는 로그인한 사용자의 것이라 다른 계정으로 실행했을 때는 전원 모드만 되돌린다.
        await Run("원래 설정으로 되돌리는 중입니다.", () => (x: Tuning.Restore(Shell.Store, !Shell.OtherUser, PowerMode.Current, PowerMode.UsesBalancedPlan()), state: Read()), r =>
        {
            Show(r.state);
            var (done, failed) = r.x;
            Report(done.Count > 0 ? string.Join("와 ", done) + "를 바꾸기 전 설정으로 되돌렸습니다." : failed.Count > 0 ? "되돌리지 못했습니다." : "되돌릴 설정이 없습니다.", FailureText(failed));
            FocusMain();
        });
    }

    private async void Optimize()
    {
        if (Shell.Occupied()) return;
        if (!Need<OptimizableDrive>(out var d)) return;
        var how = d.Kind switch { MediaKind.Hdd => "HDD라서 조각 모음을 하며, 몇 시간이 걸릴 수 있습니다.", MediaKind.Ssd => "SSD라서 빈 공간을 정리하며, 보통 금방 끝납니다.", _ => "종류를 알 수 없어 윈도우가 알맞은 방법을 고릅니다." };
        if (!Shell.Confirm($"{d.Name} 드라이브를 윈도우 기본 기능으로 최적화할까요?\n{how}\n노트북은 전원을 연결하세요. 윈도우가 주기적으로 자동 실행하므로 자주 할 필요는 없습니다.")) return;
        await Run($"{d.Name} 드라이브를 최적화하는 중입니다. 취소는 Esc 키입니다.", ct => { DriveOptimizer.Run(d.Name, ct); return Read(); },
            r => { Show(r); Report($"{d.Name} 드라이브 최적화를 마쳤습니다."); FocusMain(); },
            "최적화를 취소했습니다. 윈도우가 하던 작업을 마무리하느라 잠시 더 걸릴 수 있습니다.");
    }
}
