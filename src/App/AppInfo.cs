namespace BrainyCleaner.App;

/// <summary>화면에 보이는 이름과 버전. 버전은 Directory.Build.props의 Version에서 온다.</summary>
internal static class AppInfo
{
    public const string Name = "Brainy Cleaner";
    public static string Title => $"{Name} {Application.ProductVersion}"; // ProductVersion은 AssemblyInformationalVersion을 읽는다.
}
