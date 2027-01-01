using System.Diagnostics;

namespace BrainyCleaner.App;

/// <summary>화면에 보이는 이름과 버전. 버전은 Directory.Build.props의 Version에서 온다.</summary>
internal static class AppInfo
{
    public const string Name = "Brainy Cleaner";
    public static string Title => $"{Name} {Application.ProductVersion}"; // ProductVersion은 AssemblyInformationalVersion을 읽는다.
}

internal static class Explorer
{
    /// <summary>탐색기에서 그 파일이 있는 폴더를 열고 파일을 선택한다.</summary>
    public static void Select(string file)
    {
        using (Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{file}\"")) { }
    }
}
