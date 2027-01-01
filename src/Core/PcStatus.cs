using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BrainyCleaner.Core;

public sealed record DriveSpace(string Name, long Free, long Total, string Label = "");
public sealed record PcStatus(long MemoryTotal, long MemoryFree, IReadOnlyList<DriveSpace> Drives, int StartupEnabled, int StartupTotal, DateTime LastBoot)
{
    public static PcStatus Read()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) throw new Win32Exception();
        var drives = new List<DriveSpace>();
        foreach (var d in DriveInfo.GetDrives())
            try { if (d.DriveType == DriveType.Fixed && d.IsReady) drives.Add(new(d.Name[..1], d.AvailableFreeSpace, d.TotalSize, d.VolumeLabel)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 잠긴 드라이브
        var startup = Startup.List();
        return new((long)m.ullTotalPhys, (long)m.ullAvailPhys, drives, startup.Count(s => s.Enabled), startup.Count, DateTime.Now.AddMilliseconds(-Environment.TickCount64));
    }

    /// <summary>한 줄에 한 가지씩, 화면낭독기로 듣기 좋은 문장으로 만든다.</summary>
    public string[] Describe(DateTime now)
    {
        var used = MemoryTotal - MemoryFree;
        var days = (now.Date - LastBoot.Date).Days;
        return
        [
            $"메모리: 전체 {Format.Bytes(MemoryTotal)} 중 {Format.Bytes(used)} 사용, {Percent(used, MemoryTotal)}퍼센트. 남은 메모리 {Format.Bytes(MemoryFree)}.",
            .. Drives.Select(d => $"{d.Name} 드라이브{(d.Label.Length > 0 ? ", " + d.Label : "")}: 전체 {Format.Bytes(d.Total)} 중 {Format.Bytes(d.Free)} 남음, {Percent(d.Free, d.Total)}퍼센트."
                + (d.Free * 10 < d.Total ? " 남은 공간이 적습니다." : "")),
            $"시작 프로그램: {StartupTotal}개 중 {StartupEnabled}개 사용.",
            $"마지막 재부팅: {LastBoot:yyyy년 M월 d일} {(LastBoot.Hour < 12 ? "오전" : "오후")} {(LastBoot.Hour % 12 == 0 ? 12 : LastBoot.Hour % 12)}시 {LastBoot.Minute}분, {(days <= 0 ? "오늘" : $"{days}일 전")}.",
        ];
    }

    private static long Percent(long part, long all) => all <= 0 ? 0 : (long)Math.Round(part * 100.0 / all);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}
