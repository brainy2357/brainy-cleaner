using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace BrainyCleaner.Core;

public enum StartMode { Automatic, DelayedAutomatic, Manual, Disabled, Unknown }

public sealed record ServiceItem(string Name, string DisplayName, bool Running, string Status, StartMode Start, string Publisher, string Description, bool IsProtected, StartMode? Original = null)
{
    public bool IsMicrosoft => Services.IsMicrosoftPublisher(Publisher);
    public string? Caution => AssistiveTech.Caution([Name, DisplayName, Publisher], Description);
}

public static class Services
{
    /// <summary>멈추면 부팅, 로그인, 네트워크, 보안, 소리, 한글 입력이 망가질 수 있는 서비스. 소리는 화면낭독기 사용자에게 필수다.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "VaultSvc", "KeyIso", "EventLog", "EventSystem", "PlugPlay", "Power", "ProfSvc",
        "UserManager", "Schedule", "gpsvc", "Winmgmt", "BrokerInfrastructure", "SystemEventsBroker", "CoreMessagingRegistrar", "StateRepository",
        "TimeBrokerSvc", "AppXSvc", "ClipSVC", "AppReadiness", "TrustedInstaller", "msiserver", "sppsvc", "CryptSvc", "ShellHWDetection", "DeviceInstall", "hidserv",
        "BFE", "mpssvc", "WinDefend", "WdNisSvc", "MDCoreSvc", "Sense", "SecurityHealthService", "wscsvc", "webthreatdefsvc",
        "nsi", "Dhcp", "Dnscache", "NlaSvc", "netprofm", "Netman", "Wcmsvc", "WlanSvc", "WwanSvc", "LanmanWorkstation", "iphlpsvc",
        "Audiosrv", "AudioEndpointBuilder", "TabletInputService", "TextInputManagementService", "camsvc", "DispBrokerDesktopSvc",
        // Appinfo가 꺼지면 관리자 권한 프로그램이 열리지 않아 이 프로그램으로 되돌릴 수도 없다.
        "Appinfo", "WinHttpAutoProxySvc", "bthserv", "BTAGService", "BthAvctpSvc",
    };

    public static bool IsMicrosoftPublisher(string publisher) => publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    /// <summary>필수 서비스와 마이크로소프트 서비스는 보기만 한다.</summary>
    public static bool IsReadOnly(string name)
    {
        if (Protected.Contains(name)) return true;
        var publisher = PublisherOf(name);
        if (publisher.Length > 0) return IsMicrosoftPublisher(publisher);
        // 제작사를 읽지 못했는데 윈도우 폴더에 있으면 윈도우의 것으로 본다.
        using var k = Reg.Open(Reg.Hklm, @"SYSTEM\CurrentControlSet\Services\" + name);
        var exe = Environment.ExpandEnvironmentVariables(CommandLine.Split(k?.Str("ImagePath")).Exe);
        return exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static List<ServiceItem> List(BackupStore? store = null)
    {
        var changed = store?.LoadServices() ?? [];
        var list = new List<ServiceItem>();
        foreach (var s in ServiceController.GetServices())
            using (s)
            {
                try
                {
                    using var k = Reg.Open(Reg.Hklm, @"SYSTEM\CurrentControlSet\Services\" + s.ServiceName);
                    if (k is null || (k.Int("Type") & 0x80) != 0) continue; // 로그인마다 새로 생기는 사용자별 복제 서비스
                    list.Add(new(s.ServiceName, s.DisplayName, s.Status == ServiceControllerStatus.Running, StatusText(s.Status), ReadStart(s.ServiceName),
                        PublisherOf(s.ServiceName), Resolve(k.Str("Description")), IsReadOnly(s.ServiceName), changed.TryGetValue(s.ServiceName, out var o) ? o : null));
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } // 조회 도중 사라진 서비스
            }
        return list.OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string StatusText(ServiceControllerStatus s) => s switch
    {
        ServiceControllerStatus.Running => "실행 중", ServiceControllerStatus.Stopped => "중지됨", ServiceControllerStatus.Paused => "일시 중지됨",
        ServiceControllerStatus.StartPending => "시작하는 중", ServiceControllerStatus.StopPending => "중지하는 중", _ => "바뀌는 중",
    };

    public static string StartText(StartMode m) => m switch
    {
        StartMode.Automatic => "자동", StartMode.DelayedAutomatic => "자동, 지연된 시작", StartMode.Manual => "수동", StartMode.Disabled => "사용 안 함", _ => "알 수 없음",
    };

    public static StartMode ReadStart(string name)
    {
        using var k = Reg.Open(Reg.Hklm, @"SYSTEM\CurrentControlSet\Services\" + name);
        return k?.GetValue("Start") switch
        {
            2 => k.Int("DelayedAutostart") == 1 ? StartMode.DelayedAutomatic : StartMode.Automatic,
            3 => StartMode.Manual, 4 => StartMode.Disabled, _ => StartMode.Unknown,
        };
    }

    private static string PublisherOf(string name)
    {
        try
        {
            using var k = Reg.Open(Reg.Hklm, @"SYSTEM\CurrentControlSet\Services\" + name);
            var exe = CommandLine.Split(k?.Str("ImagePath")).Exe;
            if (Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
            {
                using var p = Reg.Open(Reg.Hklm, @"SYSTEM\CurrentControlSet\Services\" + name + @"\Parameters");
                exe = p?.Str("ServiceDll") ?? k?.Str("ServiceDll") ?? exe;
            }
            exe = Environment.ExpandEnvironmentVariables(exe);
            return File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? "" : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    private static string Resolve(string? text)
    {
        if (text is null || !text.StartsWith('@')) return text ?? "";
        var buf = new char[2048];
        return SHLoadIndirectString(text, buf, buf.Length, 0) == 0 ? new string(buf, 0, Math.Max(0, Array.IndexOf(buf, '\0'))) : "";
    }

    /// <summary>이 서비스를 멈추면 함께 멈추는, 지금 실행 중인 서비스들.</summary>
    public static List<(string Name, string DisplayName)> RunningDependents(string name) => Dependents(name, d => d.Status != ServiceControllerStatus.Stopped);

    /// <summary>이 서비스를 끄면 다음부터 시작하지 못하는 서비스들. 이미 꺼 둔 것은 뺀다.</summary>
    public static List<(string Name, string DisplayName)> EnabledDependents(string name) => Dependents(name, d => ReadStart(d.ServiceName) != StartMode.Disabled);

    private static List<(string Name, string DisplayName)> Dependents(string name, Func<ServiceController, bool> take)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Visit(ServiceController s)
        {
            foreach (var d in s.DependentServices)
                using (d)
                    if (take(d) && found.TryAdd(d.ServiceName, d.DisplayName)) Visit(d);
        }
        using var sc = new ServiceController(name);
        Visit(sc);
        return found.Select(p => (p.Key, p.Value)).ToList();
    }

    public static void Stop(string name)
    {
        Guard(name);
        foreach (var d in RunningDependents(name)) Guard(d.Name);
        using var s = new ServiceController(name);
        s.Stop();
        s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
    }

    public static void Start(string name)
    {
        Guard(name);
        using var s = new ServiceController(name);
        s.Start();
        s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }

    public static void SetStart(string name, StartMode mode, BackupStore store)
    {
        Guard(name);
        if (mode == StartMode.Unknown) throw new ArgumentException("알 수 없는 시작 유형입니다.");
        var original = ReadStart(name);
        if (mode == StartMode.Disabled) foreach (var d in EnabledDependents(name)) Guard(d.Name);
        if (original == StartMode.Unknown) throw new InvalidOperationException("이 서비스는 시작 유형을 바꿀 수 없습니다.");
        store.RememberService(name, original);
        Apply(name, mode);
    }

    public static void RestoreStart(string name, BackupStore store)
    {
        if (!store.LoadServices().TryGetValue(name, out var mode)) throw new InvalidOperationException("Brainy Cleaner에서 바꾼 기록이 없는 서비스입니다.");
        // 예전 버전에서 바꾼 마이크로소프트 서비스도 되돌릴 수 있어야 하므로 보호 여부를 보지 않는다.
        Apply(name, mode);
        store.ForgetService(name);
    }

    private static void Guard(string name)
    {
        if (IsReadOnly(name)) throw new InvalidOperationException($"{name}은(는) 윈도우에 필요한 서비스이거나 마이크로소프트 서비스라서 바꿀 수 없습니다.");
    }

    private static void Apply(string name, StartMode mode)
    {
        const uint noChange = 0xFFFFFFFF;
        var scm = OpenSCManager(null, null, 1);
        if (scm == 0) throw new Win32Exception();
        try
        {
            var svc = OpenService(scm, name, 2);
            if (svc == 0) throw new Win32Exception();
            try
            {
                var start = mode switch { StartMode.Manual => 3u, StartMode.Disabled => 4u, _ => 2u };
                if (!ChangeServiceConfig(svc, noChange, start, noChange, null, null, 0, null, null, null, null)) throw new Win32Exception();
                using var k = Reg.Open(Reg.Hklm, @"SYSTEM\CurrentControlSet\Services\" + name);
                if (start == 2 && (k?.Int("DelayedAutostart") == 1) != (mode == StartMode.DelayedAutomatic))
                {
                    var delayed = mode == StartMode.DelayedAutomatic ? 1 : 0;
                    if (!ChangeServiceConfig2(svc, 3, ref delayed)) throw new Win32Exception();
                }
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenSCManagerW")]
    private static extern nint OpenSCManager(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenServiceW")]
    private static extern nint OpenService(nint scm, string name, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ChangeServiceConfigW")]
    private static extern bool ChangeServiceConfig(nint svc, uint type, uint start, uint error, string? path, string? group, nint tag, string? deps, string? user, string? pw, string? display);
    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "ChangeServiceConfig2W")]
    private static extern bool ChangeServiceConfig2(nint svc, uint level, ref int info);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint h);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, [Out] char[] buf, int len, nint reserved);
}
