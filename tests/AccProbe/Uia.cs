using System.Runtime.InteropServices;

/// <summary>내레이터가 쓰는 네이티브 UI 자동화로 창의 모든 하위 요소를 적는다. 관리형 UIA는 WinForms 창 클래스를 처리하지 못할 수 있어 쓰지 않는다.</summary>
internal static class Uia
{
    private const int ControlType = 30003, Name = 30005, HasSelectionItem = 30036, HasToggle = 30041, IsSelected = 30079, ToggleState = 30086;

    private static readonly Dictionary<int, string> Types = new()
    {
        [50000] = "Button", [50002] = "CheckBox", [50003] = "ComboBox", [50004] = "Edit", [50007] = "ListItem", [50008] = "List",
        [50018] = "Tab", [50019] = "TabItem", [50020] = "Text", [50025] = "Custom", [50026] = "Group", [50028] = "DataGrid", [50029] = "DataItem",
        [50032] = "Window", [50033] = "Pane", [50034] = "Header", [50035] = "HeaderItem", [50036] = "Table",
    };

    public static void Dump(nint hwnd)
    {
        var uia = (IUIAutomation)new CUIAutomation();
        var root = uia.ElementFromHandle(hwnd);
        Console.WriteLine("    root " + Describe(root));
        var all = root.FindAll(4, uia.CreateTrueCondition()); // 4 = 모든 하위 요소
        for (var i = 0; i < all.Length(); i++) Console.WriteLine("    " + Describe(all.GetElement(i)));
    }

    private static string Describe(IUIAutomationElement e)
    {
        object? Get(int id) { try { return e.GetCurrentPropertyValue(id); } catch (COMException x) { return "!" + x.HResult.ToString("x"); } }
        var type = Get(ControlType);
        var text = $"{(type is int n && Types.TryGetValue(n, out var s) ? s : type)} '{Get(Name)}'";
        if (Get(HasToggle) is true) text += Get(ToggleState) switch { 0 => " toggle=Off", 1 => " toggle=On", var v => " toggle=" + v };
        if (Get(HasSelectionItem) is true) text += " selected=" + Get(IsSelected);
        return text;
    }

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class CUIAutomation;

    // 아래 인터페이스는 UIAutomationClient.h의 메서드 순서를 그대로 따른다. _로 시작하는 것은 자리만 채운다.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void _CompareElements(); void _CompareRuntimeIds(); void _GetRootElement();
        IUIAutomationElement ElementFromHandle(nint hwnd);
        void _ElementFromPoint(); void _GetFocusedElement(); void _GetRootElementBuildCache(); void _ElementFromHandleBuildCache();
        void _ElementFromPointBuildCache(); void _GetFocusedElementBuildCache(); void _CreateTreeWalker(); void _ControlViewWalker();
        void _ContentViewWalker(); void _RawViewWalker(); void _RawViewCondition(); void _ControlViewCondition(); void _ContentViewCondition();
        void _CreateCacheRequest();
        [return: MarshalAs(UnmanagedType.IUnknown)] object CreateTrueCondition();
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void _SetFocus(); void _GetRuntimeId(); void _FindFirst();
        IUIAutomationElementArray FindAll(int scope, [MarshalAs(UnmanagedType.IUnknown)] object condition);
        void _FindFirstBuildCache(); void _FindAllBuildCache(); void _BuildUpdatedCache();
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValue(int id);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length();
        IUIAutomationElement GetElement(int index);
    }
}