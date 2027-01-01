using System.Runtime.InteropServices;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains(Scheduling.Switch))
        {
            try { Scheduling.RunNow(new BackupStore()); return 0; }
            catch (Exception) { return 1; } // 화면 없이 도는 작업이라 창을 띄우지 않는다. 결과는 작업 스케줄러에 남는다.
        }
        using var mutex = new Mutex(true, @"Local\BrainyCleaner", out var first);
        Setup();
        if (!first) { MessageBox.Show("Brainy Cleaner가 이미 실행 중입니다. Alt+Tab으로 창을 찾아 주세요.", "Brainy Cleaner"); return 0; }
        try { Application.Run(new MainForm(new BackupStore(), SignedInUserDiffers(), new Updates())); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("백업 폴더를 준비하지 못해 시작할 수 없습니다.\n" + e.Message, "Brainy Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        return 0;
    }

    public static void Setup()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetDefaultFont(new Font("맑은 고딕", 11F)); // 윈도우의 "텍스트 크기" 설정이 여기에 곱해진다.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show("예상하지 못한 문제가 생겼습니다. 하던 작업은 끝나지 않았을 수 있습니다.\n" + e.Exception.Message, "Brainy Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    /// <summary>표준 계정에서 다른 관리자 암호로 실행하면 "현재 사용자"가 관리자 계정으로 바뀐다.</summary>
    private static bool SignedInUserDiffers()
    {
        if (!WTSQuerySessionInformation(0, -1, 5, out var p, out _)) return false;
        try { return Marshal.PtrToStringUni(p) is { Length: > 0 } u && !u.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase); }
        finally { WTSFreeMemory(p); }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "WTSQuerySessionInformationW")]
    private static extern bool WTSQuerySessionInformation(nint server, int session, int info, out nint buffer, out int bytes);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint p);
}
