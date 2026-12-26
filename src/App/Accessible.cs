using System.Runtime.InteropServices;
using Accessibility;

namespace BrainyCleaner.App;

/// <summary>
/// MSAA에는 윈도우 표준 탭의 정보를, UI 자동화에는 WinForms 제공자를 넘긴다.
/// WinForms의 MSAA 정보는 탭 본문을 첫 자식으로 끼워 넣어 자식 번호가 하나씩 밀리고, 센스리더가 탭 이름을 읽지 못한다.
/// UI 자동화까지 표준 정보로 넘기면 내레이터에 탭 안의 목록과 단추가 전달되지 않는다.
/// </summary>
public sealed class NativeTabControl : TabControl
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg != Std.WM_GETOBJECT || (int)(long)m.LParam == Std.UiaRootObjectId) { base.WndProc(ref m); return; }
        if ((int)(long)m.LParam == Std.OBJID_CLIENT && Std.Proxy(Handle, "SysTabControl32") is { } std) { m.Result = Std.Result(std, m.WParam); return; }
        DefWndProc(ref m);
    }
}

/// <summary>윈도우 표준 컨트롤의 MSAA 정보를 만들고 WM_GETOBJECT의 답으로 바꾼다.</summary>
internal static class Std
{
    public const int WM_GETOBJECT = 0x3D, OBJID_CLIENT = -4, UiaRootObjectId = -25;
    private static readonly Guid IidAccessible = new("618736e0-3c3d-11cf-810c-00aa00389b71");
    private static bool _unavailable;

    public static IAccessible? Proxy(nint hwnd, string cls)
    {
        if (_unavailable) return null;
        var iid = IidAccessible;
        try { return CreateStdAccessibleProxy(hwnd, cls, OBJID_CLIENT, ref iid, out var o) >= 0 ? o as IAccessible : null; }
        catch (Exception e) when (e is SEHException or EntryPointNotFoundException) { _unavailable = true; return null; } // Wine에는 이 함수가 없다.
    }

    public static nint Result(IAccessible acc, nint wParam)
    {
        var iid = IidAccessible;
        var p = Marshal.GetComInterfaceForObject(acc, typeof(IAccessible));
        try { return LresultFromObject(ref iid, wParam, p); }
        finally { Marshal.Release(p); }
    }

    [DllImport("oleacc.dll", EntryPoint = "CreateStdAccessibleProxyW", CharSet = CharSet.Unicode)]
    private static extern int CreateStdAccessibleProxy(nint hwnd, string cls, int objid, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? acc);
    [DllImport("oleacc.dll")]
    private static extern nint LresultFromObject(ref Guid iid, nint wParam, nint unk);
}

/// <summary>윈도우 표준 목록의 접근성 정보에 "체크 상자"와 "선택됨" 상태를 확실히 더해 준다.</summary>
public sealed class CheckedListView : ListView
{
    private ListAccessible? _acc;

    protected override void OnHandleDestroyed(EventArgs e) { _acc = null; base.OnHandleDestroyed(e); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg != Std.WM_GETOBJECT || (int)(long)m.LParam == Std.UiaRootObjectId) { base.WndProc(ref m); return; }
        if ((int)(long)m.LParam == Std.OBJID_CLIENT)
        {
            if (_acc is null && Std.Proxy(Handle, "SysListView32") is { } std) _acc = new ListAccessible(this, std);
            if (_acc is not null) { m.Result = Std.Result(_acc, m.WParam); return; }
        }
        DefWndProc(ref m);
    }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class ListAccessible(ListView list, IAccessible std) : IAccessible
{
    private const int ROLE_CHECKBUTTON = 0x2C, STATE_FOCUSED = 0x4, STATE_CHECKED = 0x10;
    private ListViewItem? Item(object child) => list.CheckBoxes && child is int i && i > 0 && i <= list.Items.Count ? list.Items[i - 1] : null;

    public object get_accRole(object child) => Item(child) is null ? std.get_accRole(child) : ROLE_CHECKBUTTON;
    public object get_accState(object child)
    {
        var s = std.get_accState(child);
        if (Item(child) is not { } item || s is not int n) return s;
        if (list.Focused && item.Focused) n |= STATE_FOCUSED;
        return item.Checked ? n | STATE_CHECKED : n & ~STATE_CHECKED;
    }
    public string? get_accName(object child) => child is int and 0 ? list.AccessibleName : std.get_accName(child);

    public object accParent => std.accParent;
    public int accChildCount => std.accChildCount;
    public object get_accChild(object child) => std.get_accChild(child);
    public string get_accValue(object child) => std.get_accValue(child);
    public string get_accDescription(object child) => std.get_accDescription(child);
    public string get_accHelp(object child) => std.get_accHelp(child);
    public int get_accHelpTopic(out string file, object child) => std.get_accHelpTopic(out file, child);
    public string get_accKeyboardShortcut(object child) => std.get_accKeyboardShortcut(child);
    public object accFocus => std.accFocus;
    public object accSelection => std.accSelection;
    public string get_accDefaultAction(object child) => std.get_accDefaultAction(child);
    public void accSelect(int flags, object child) => std.accSelect(flags, child);
    public void accLocation(out int l, out int t, out int w, out int h, object child) => std.accLocation(out l, out t, out w, out h, child);
    public object accNavigate(int dir, object start) => std.accNavigate(dir, start);
    public object accHitTest(int x, int y) => std.accHitTest(x, y);
    public void accDoDefaultAction(object child) => std.accDoDefaultAction(child);
    public void set_accName(object child, string name) => std.set_accName(child, name);
    public void set_accValue(object child, string value) => std.set_accValue(child, value);
}
