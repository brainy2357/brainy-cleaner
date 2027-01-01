using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace BrainyCleaner.Core;

/// <summary>
/// 관리자 권한으로 도는 이 프로그램에서, 로그인한 사용자의 일반 권한으로 다른 프로그램을 실행한다.
/// 사용자용 제거 명령은 관리자가 아니어도 고칠 수 있는 곳에 적혀 있어, 관리자 권한으로 실행하면 다른 프로그램이 그 권한을 얻을 수 있다.
/// </summary>
public static class UserLauncher
{
    /// <summary>바탕 화면을 맡은 탐색기의 권한으로 실행한다. 이미 끝났으면 null. 할 수 없으면 IOException을 던지고, 관리자 권한으로 대신 실행하지 않는다.</summary>
    public static Process? Start(string exe, string args, string folder)
    {
        nint process = 0, token = 0, copy = 0;
        try
        {
            var shell = GetShellWindow();
            if (shell == 0 || GetWindowThreadProcessId(shell, out var id) == 0) throw new IOException("윈도우 탐색기가 실행 중이 아닙니다.");
            process = OpenProcess(QueryLimited, false, id);
            if (process == 0 || !OpenProcessToken(process, TokenQuery | TokenDuplicate | TokenAssignPrimary, out token)) throw Fail();
            using (var who = new WindowsIdentity(token))
            using (var me = WindowsIdentity.GetCurrent())
                if (who.User != me.User) throw new IOException("윈도우에 로그인한 계정이 다릅니다.");
            if (!DuplicateTokenEx(token, MaximumAllowed, 0, 2, 1, out copy)) throw Fail();
            _ = AllowSetForegroundWindow(-1); // 열린 창이 이 프로그램 뒤에 숨지 않게 한다.
            var si = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            var line = ($"\"{exe}\" {args}".TrimEnd() + "\0").ToCharArray();
            if (!CreateProcessWithToken(copy, 0, null, line, UnicodeEnvironment, 0, Directory.Exists(folder) ? folder : null, ref si, out var pi)) throw Fail();
            try { return Process.GetProcessById(pi.ProcessId); }
            catch (ArgumentException) { return null; }
            finally { CloseHandle(pi.Thread); CloseHandle(pi.Process); }
        }
        finally { foreach (var h in new[] { copy, token, process }) if (h != 0) CloseHandle(h); }
    }

    private static IOException Fail() => new(new Win32Exception(Marshal.GetLastPInvokeError()).Message);

    private const uint QueryLimited = 0x1000, TokenAssignPrimary = 1, TokenDuplicate = 2, TokenQuery = 8, MaximumAllowed = 0x2000000, UnicodeEnvironment = 0x400;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size; public nint Reserved, Desktop, Title; public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags; public short Show, Reserved2; public nint Reserved3, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(nint token, uint access, nint security, int level, int type, out nint copy);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessWithTokenW")]
    private static extern bool CreateProcessWithToken(nint token, uint logon, string? app, [In, Out] char[] line, uint flags, nint environment, string? folder, ref StartupInfo si, out ProcessInfo pi);
}
