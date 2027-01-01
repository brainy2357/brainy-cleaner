using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BrainyCleaner.Core;

public sealed record PowerModes(Guid PluggedIn, Guid Battery);

/// <summary>윈도우 10은 전원 연결과 배터리의 모드를 따로 기억하지만, 지금 쓰는 쪽만 읽고 바꿀 수 있다.</summary>
public sealed record CurrentPower(Func<bool> OnBattery, Func<Guid> Get, Action<Guid> Set);

/// <summary>윈도우 설정의 "전원 모드"와 같은 값을 바꾼다. 윈도우 11은 공개된 함수를, 윈도우 10은 같은 일을 하는 예전 함수를 쓴다.</summary>
public static class PowerMode
{
    public static readonly IReadOnlyList<(Guid Id, string Name)> Choices =
    [
        (new("961cc777-2547-4f9d-8174-7d86181b8a7a"), "최고 전원 효율성"),
        (Guid.Empty, "균형"),
        (new("ded574b5-45a0-4f42-8737-46345c09c238"), "최고 성능"),
    ];
    private static readonly Guid BalancedPlan = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    public static string NameOf(Guid id) => Choices.FirstOrDefault(c => c.Id == id).Name ?? "윈도우의 다른 모드";

    /// <summary>전원 모드를 지원하지 않는 PC에서는 null.</summary>
    public static PowerModes? Read()
    {
        try { return GetAc(out var ac) == 0 && GetDc(out var dc) == 0 ? new(ac, dc) : null; }
        catch (EntryPointNotFoundException) { }
        try { return GetOverlay(out var o) == 0 ? new(o, o) : null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    /// <summary>전원 연결과 배터리를 따로 정할 수 있는지. 윈도우 10은 하나뿐이다.</summary>
    public static bool HasSeparateModes { get; } = CanRead();
    private static bool CanRead() { try { return GetAc(out _) == 0; } catch (EntryPointNotFoundException) { return false; } }

    /// <summary>전원 모드는 전원 관리 옵션이 "균형 조정"일 때만 적용된다.</summary>
    public static bool UsesBalancedPlan()
    {
        if (PowerGetActiveScheme(0, out var p) != 0) return false;
        try { return Marshal.PtrToStructure<Guid>(p) == BalancedPlan; } finally { LocalFree(p); }
    }

    public static bool IsChoice(Guid id) => Choices.Any(c => c.Id == id);

    /// <summary>값을 가리지 않는다. 윈도우에는 세 가지 말고 다른 모드도 있어, 원래 값으로 되돌릴 때 필요하다.</summary>
    public static void Set(PowerModes m)
    {
        Guid ac = m.PluggedIn, dc = m.Battery;
        Check(SetAc(ref ac)); Check(SetDc(ref dc));
    }

    /// <summary>윈도우 10의 방식. 윈도우 11처럼 따로 정할 수 있거나 아예 지원하지 않으면 null.</summary>
    public static CurrentPower? Current { get; } = HasSeparateModes || Read() is null ? null
        : new(() => GetSystemPowerStatus(out var s) && s.AcLine == 0, () => { Check(GetOverlay(out var o)); return o; }, id => Check(SetOverlay(id)));

    [StructLayout(LayoutKind.Sequential)] private struct POWERSTATUS { public byte AcLine, BatteryFlag, BatteryPercent, SystemFlag; public int LifeTime, FullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out POWERSTATUS s);

    private static void Check(uint code) { if (code != 0) throw new Win32Exception((int)code); }

    [DllImport("powrprof.dll", EntryPoint = "PowerGetUserConfiguredACPowerMode")] private static extern uint GetAc(out Guid id);
    [DllImport("powrprof.dll", EntryPoint = "PowerGetUserConfiguredDCPowerMode")] private static extern uint GetDc(out Guid id);
    [DllImport("powrprof.dll", EntryPoint = "PowerSetUserConfiguredACPowerMode")] private static extern uint SetAc(ref Guid id);
    [DllImport("powrprof.dll", EntryPoint = "PowerSetUserConfiguredDCPowerMode")] private static extern uint SetDc(ref Guid id);
    [DllImport("powrprof.dll", EntryPoint = "PowerGetEffectiveOverlayScheme")] private static extern uint GetOverlay(out Guid id);
    [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")] private static extern uint SetOverlay(Guid id);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(nint root, out nint id);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint p);
}

/// <summary>애니메이션과 그림자를 윈도우의 공식 함수로 켜고 끈다. 글자를 매끄럽게 하는 설정처럼 읽기에 영향을 주는 것은 건드리지 않는다.</summary>
public static class VisualEffects
{
    // 읽는 번호. 쓰는 번호는 하나 크다.
    private static readonly Dictionary<string, uint> Flags = new()
    {
        ["ClientAnimation"] = 0x1042, ["Menu"] = 0x1002, ["ComboBox"] = 0x1004, ["ListScroll"] = 0x1006, ["MenuFade"] = 0x1012,
        ["SelectionFade"] = 0x1014, ["ToolTip"] = 0x1016, ["DropShadow"] = 0x1024,
    };
    private const string Minimize = "Minimize";

    public static Dictionary<string, bool> Read()
    {
        var d = new Dictionary<string, bool>();
        foreach (var (name, get) in Flags) if (GetFlag(get, 0, out var on, 0)) d[name] = on != 0;
        var a = new ANIMATIONINFO { Size = 8 };
        if (Animation(0x48, 8, ref a, 0)) d[Minimize] = a.Animate != 0;
        return d;
    }

    /// <summary>값이 실제로 달라지는 것만 바꾼다.</summary>
    public static void Apply(IReadOnlyDictionary<string, bool> want)
    {
        const uint saveAndTell = 3;
        var now = Read();
        foreach (var (name, on) in want)
        {
            if (now.TryGetValue(name, out var old) && old == on) continue;
            var a = new ANIMATIONINFO { Size = 8, Animate = on ? 1 : 0 };
            var ok = name == Minimize ? Animation(0x49, 8, ref a, saveAndTell) : !Flags.TryGetValue(name, out var get) || SetFlag(get + 1, 0, on ? 1 : 0, saveAndTell);
            if (!ok) throw new Win32Exception();
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct ANIMATIONINFO { public int Size, Animate; }
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SystemParametersInfoW")] private static extern bool GetFlag(uint action, uint p, out int value, uint flags);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SystemParametersInfoW")] private static extern bool SetFlag(uint action, uint p, nint value, uint flags);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SystemParametersInfoW")] private static extern bool Animation(uint action, uint p, ref ANIMATIONINFO a, uint flags);
}

/// <summary>처음 바꾸기 전의 값. 바꾼 적이 없으면 null이다.</summary>
public sealed record TuningOriginal(PowerModes? Power, Dictionary<string, bool>? Effects)
{
    // 지금 쓰는 쪽만 바꿀 수 있는 윈도우 10에서 쓴다.
    public Guid? PluggedInOnly { get; init; }
    public Guid? BatteryOnly { get; init; }
}

public static class Tuning
{
    public static void SetPower(PowerModes want, BackupStore store)
    {
        var now = PowerMode.Read() ?? throw new InvalidOperationException("이 PC는 전원 모드를 지원하지 않습니다.");
        if (!PowerMode.IsChoice(want.PluggedIn) && want.PluggedIn != now.PluggedIn || !PowerMode.IsChoice(want.Battery) && want.Battery != now.Battery) throw new ArgumentException("알 수 없는 전원 모드입니다.");
        var o = store.LoadTuning();
        if (o.Power is null) store.SaveTuning(o with { Power = now }); // 기록에 실패하면 바꾸지 않는다.
        PowerMode.Set(want);
    }

    /// <summary>윈도우 10에서 지금 쓰는 쪽의 전원 모드만 바꾼다. 확인받은 뒤에 전원을 꽂거나 뽑았으면 바꾸지 않는다.</summary>
    public static void SetCurrentPower(CurrentPower power, Guid want, bool battery, BackupStore store)
    {
        if (power.OnBattery() != battery) throw new InvalidOperationException("그사이 전원 연결이 바뀌어 전원 모드를 바꾸지 않았습니다. F5 키로 새로 고친 뒤 다시 해 주세요.");
        var now = power.Get();
        if (!PowerMode.IsChoice(want) && want != now) throw new ArgumentException("알 수 없는 전원 모드입니다.");
        var o = store.LoadTuning();
        if ((battery ? o.BatteryOnly : o.PluggedInOnly) is null) store.SaveTuning(battery ? o with { BatteryOnly = now } : o with { PluggedInOnly = now });
        power.Set(want);
    }

    public static void ReduceEffects(BackupStore store)
    {
        var now = VisualEffects.Read();
        var o = store.LoadTuning();
        if (o.Effects is null) store.SaveTuning(o with { Effects = now });
        VisualEffects.Apply(now.ToDictionary(x => x.Key, _ => false));
    }

    /// <summary>바꾼 것을 되돌린다. 하나가 실패해도 나머지는 되돌리고, 실패한 것의 기록은 남겨 다시 시도할 수 있게 한다. balanced가 false면 윈도우가 전원 모드를 적용하지 않으므로 되돌렸다고 하지 않는다.</summary>
    public static (List<string> Done, List<string> Failed) Restore(BackupStore store, bool effects = true, CurrentPower? current = null, bool balanced = true)
    {
        var o = store.LoadTuning();
        List<string> done = [], failed = [];
        void Try(string name, Action restore, Func<TuningOriginal, TuningOriginal> forget)
        {
            try { restore(); store.SaveTuning(o = forget(o)); done.Add(name); }
            catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException or EntryPointNotFoundException) { failed.Add($"{name}: {ErrorText.Of(e)}"); }
        }
        if (!balanced)
        {
            if (o.Power is not null || o.PluggedInOnly is not null || o.BatteryOnly is not null)
                failed.Add("전원 모드: 제어판의 전원 관리 옵션이 \"균형 조정\"일 때만 되돌릴 수 있습니다. 원래 값은 그대로 적어 두었으니, 옵션을 바꾼 뒤 다시 눌러 주세요.");
            current = null;
        }
        else if (o.Power is { } p) Try("전원 모드", () => PowerMode.Set(p), x => x with { Power = null });
        if (current is not null)
        {
            var battery = current.OnBattery();
            if ((battery ? o.BatteryOnly : o.PluggedInOnly) is { } one) Try("전원 모드", () => current.Set(one), x => battery ? x with { BatteryOnly = null } : x with { PluggedInOnly = null });
            if ((battery ? o.PluggedInOnly : o.BatteryOnly) is not null)
                failed.Add(battery ? "전원을 연결했을 때의 전원 모드: 전원을 연결한 뒤 다시 되돌려 주세요." : "배터리로 쓸 때의 전원 모드: 전원을 뽑은 뒤 다시 되돌려 주세요.");
        }
        if (effects && o.Effects is { } e) Try("시각 효과", () => VisualEffects.Apply(e), x => x with { Effects = null });
        return (done, failed);
    }
}

public enum MediaKind { Unknown, Ssd, Hdd }
public sealed record OptimizableDrive(string Name, string Label, string Format, MediaKind Kind, long Free, long Total);

public static class DriveOptimizer
{
    public static List<OptimizableDrive> List()
    {
        var list = new List<OptimizableDrive>();
        foreach (var d in DriveInfo.GetDrives())
            try
            {
                if (d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat.ToUpperInvariant() is "NTFS" or "REFS")
                    list.Add(new(d.Name[..1], d.VolumeLabel, d.DriveFormat, KindOf(d.Name[..1]), d.AvailableFreeSpace, d.TotalSize));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    public static string KindText(MediaKind k) => k switch { MediaKind.Ssd => "SSD", MediaKind.Hdd => "HDD", _ => "알 수 없음" };

    /// <summary>윈도우의 defrag에 맡긴다. /O는 SSD와 HDD에 각각 맞는 방법을 윈도우가 고르게 한다.</summary>
    public static void Run(string drive, CancellationToken ct)
    {
        if (drive.Length != 1 || !char.IsAsciiLetter(drive[0])) throw new ArgumentException(drive);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "defrag.exe")) { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(drive + ":"); psi.ArgumentList.Add("/O");
        using var p = Process.Start(psi) ?? throw new IOException("윈도우 드라이브 최적화 도구를 실행하지 못했습니다.");
        try { p.WaitForExitAsync(ct).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { if (!p.HasExited) p.Kill(); throw; }
        if (p.ExitCode != 0)
            throw new IOException($"윈도우가 {drive} 드라이브를 최적화하지 못했습니다. 다른 최적화가 진행 중이거나 디스크 검사가 필요할 수 있습니다. (종료 코드 {p.ExitCode})");
    }

    /// <summary>원판을 돌려 찾아가는 장치인지 묻는다. 대답하지 않는 장치는 "알 수 없음"으로 둔다.</summary>
    private static MediaKind KindOf(string drive)
    {
        using var h = CreateFile($@"\\.\{drive}:", 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid) return MediaKind.Unknown;
        var query = new int[] { 7, 0, 0 }; // StorageDeviceSeekPenaltyProperty, PropertyStandardQuery
        var answer = new byte[12];
        return DeviceIoControl(h, 0x2D1400, query, 12, answer, 12, out var got, 0) && got >= 9 ? answer[8] != 0 ? MediaKind.Hdd : MediaKind.Ssd : MediaKind.Unknown;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, int[] input, int inLen, [Out] byte[] output, int outLen, out int got, nint overlapped);
}
