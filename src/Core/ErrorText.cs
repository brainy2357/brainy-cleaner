using System.ComponentModel;

namespace BrainyCleaner.Core;

/// <summary>.NET이 만드는 오류 문구는 영어라서, 자주 나오는 것은 한국어나 윈도우가 주는 문구로 바꾼다.</summary>
public static class ErrorText
{
    public static string Of(Exception e) => e switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "권한이 없어 접근하지 못했습니다.",
        System.ServiceProcess.TimeoutException => "30초 안에 끝나지 않았습니다. 잠시 뒤 새로 고침해 상태를 확인해 주세요.",
        System.Net.Http.HttpRequestException { StatusCode: { } c } => $"GitHub가 요청을 처리하지 못했습니다. (응답 번호 {(int)c}) 잠시 뒤 다시 시도해 주세요.",
        System.Net.Http.HttpRequestException or System.Net.Http.HttpIOException => "GitHub에 연결하지 못했습니다. 인터넷 연결을 확인해 주세요.",
        System.Text.Json.JsonException => "Brainy Cleaner가 저장해 둔 설정 파일이 손상되어 읽지 못했습니다.",
        InvalidOperationException { InnerException: Win32Exception w } => w.Message, // ServiceController가 윈도우 오류를 감싼 것
        // 0x8007로 시작하면 윈도우 오류 번호가 들어 있다. 이 프로그램이 직접 만든 IOException은 여기에 해당하지 않는다.
        IOException io when (io.HResult & 0xFFFF0000) == 0x80070000 => new Win32Exception(io.HResult & 0xFFFF).Message,
        _ => e.Message,
    };
}
