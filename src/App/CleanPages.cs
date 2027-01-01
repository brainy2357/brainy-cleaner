using System.Diagnostics;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class TempPage : ToolPage
{
    private readonly Dictionary<TempCategory, long> _sizes = []; // 마지막으로 잰 크기. 정리한 항목은 다시 재야 하므로 뺀다.

    protected override string? SelectionText()
    {
        if (_sizes.Count == 0) return null;
        var sel = Checked<TempCategory>();
        return sel.Count == 0 ? "선택한 항목이 없습니다." : $"선택한 항목 {sel.Count}개, 모두 {Format.Bytes(sel.Sum(c => _sizes.GetValueOrDefault(c)))}입니다."
            + (sel.Count(c => !_sizes.ContainsKey(c)) is > 0 and var n ? $" {n}개는 정리한 뒤라 다시 검사해야 크기를 알 수 있습니다." : "");
    }

    public TempPage(ShellForm s) : base(s, "임시 파일과 브라우저", "필요 없는 파일을 찾아 지웁니다. 지울 항목을 스페이스 키로 선택하세요. 지우기 전에 크기를 다시 확인해 보여 줍니다. 브라우저 항목은 그 브라우저를 닫아야 지울 수 있습니다.", "정리할 항목", true)
    {
        Columns(("항목", 260), ("크기", 220), ("설명", 700));
        AddButton("검사(&R)", Reload);
        AddButton("지울 파일 보기(&V)", Preview);
        AddButton("선택한 항목 정리(&D)", Clean);
        AddWindowButton("예약 설정(&G)", s => new SchedulePage(s));
        AddButton("윈도우 저장소 설정(&W)", () =>
        {
            try { using (Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true })) { } }
            catch (System.ComponentModel.Win32Exception e) { Shell.Error("윈도우 저장소 설정을 열지 못했습니다.\n" + ErrorText.Of(e)); }
        });
    }

    // 되돌릴 수 없는 개인 자료를 한꺼번에 고르는 실수를 막는다.
    protected override bool PickedByHand(object item) => item is TempCategory { IsHistory: true } or TempCategory { IsRecycleBin: true };
    protected override string PickedByHandText => "방문 기록과 휴지통은 빼고 골랐습니다. 지우려면 스페이스 키로 따로 선택하세요.";

    private async void Preview()
    {
        if (Shell.Occupied()) return;
        if (!Need<TempCategory>(out var c)) return;
        if (c.IsRecycleBin) { Shell.Info("휴지통에 있는 파일은 바탕 화면의 휴지통을 열어 확인하세요."); return; }
        const int max = 1000;
        await Run($"{c.Name}에서 지울 파일을 찾는 중입니다.", ct => (total: TempCleaner.Scan(c, ct), files: TempCleaner.Preview(c, max, ct)), r =>
        {
            if (r.files.Count == 0) { Report(r.total.Skipped.Count > 0 ? $"{c.Name}을(를) 검사하지 못했습니다." : $"{c.Name}에는 지울 파일이 없습니다.", SkipNote(r.total.Skipped)); return; }
            var head = $"{c.Name}: 파일 {r.total.Files:N0}개, {Format.Bytes(r.total.Bytes)}." + (r.total.Files > max ? $" 큰 파일부터 {max:N0}개만 보여 줍니다." : " 큰 파일부터 보여 줍니다.");
            TextDialog.Show(Shell, c.Name + "에서 지울 파일", "지울 파일 목록", string.Join("\r\n", r.files.Select(f => $"{Path.GetFileName(f.Path)}, {Format.Bytes(f.Bytes)}, {Path.GetDirectoryName(f.Path)}").Prepend(head + SkipNote(r.total.Skipped).ReplaceLineEndings() + (r.total.Skipped.Count > 0 ? "\r\n" : ""))));
            FocusMain();
        });
    }

    protected override void OnFirstShown() => Fill(TempCleaner.Categories, c => [c.Name, "검사 전", c.Description], c => c.DefaultChecked);

    private static string SizeText(TempScan r) => r.Files == 0 && r.Skipped.Count > 0 ? "검사하지 않음" : (r.Files == 0 ? "없음" : $"{Format.Bytes(r.Bytes)}, {r.Files:N0}개") + (r.Blocked ? ", 브라우저 실행 중" : "");

    private static string SkipNote(IEnumerable<string> folders)
    {
        var all = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Count == 0 ? "" : "\n\n다른 위치로 연결되어 있거나 읽을 권한이 없어 안전을 위해 검사하지 않은 폴더:\n" + string.Join("\n", all.Take(5)) + (all.Count > 5 ? $"\n그 밖에 {all.Count - 5}개" : "");
    }

    public override async void Reload() =>
        await Run("검사하는 중입니다.", ct => TempCleaner.Categories.Select(c => (c, r: TempCleaner.Scan(c, ct))).ToDictionary(x => x.c, x => x.r), r =>
        {
            foreach (ListViewItem i in List.Items) i.SubItems[1].Text = SizeText(r[(TempCategory)i.Tag!]);
            foreach (var (c, x) in r) _sizes[c] = x.Bytes;
            var sel = Checked<TempCategory>().Select(c => r[c]).ToList();
            FocusMain();
            var note = SkipNote(r.Values.SelectMany(x => x.Skipped));
            var msg = $"검사를 마쳤습니다. 선택한 항목은 모두 {Format.Bytes(sel.Sum(x => x.Bytes))}입니다.";
            if (note.Length > 0) Report(msg, note); else Say(msg);
        });

    private async void Clean()
    {
        if (Shell.Occupied()) return;
        if (!NeedChecked<TempCategory>(out var items)) return;
        // 확인창에는 항상 방금 잰 개수와 크기를 보여 준다.
        await Run("지울 파일을 확인하는 중입니다.", ct => items.Select(c => (c, r: TempCleaner.Scan(c, ct))).ToList(), async scan =>
        {
            foreach (ListViewItem i in List.Items)
                if (scan.FirstOrDefault(x => ReferenceEquals(x.c, i.Tag)) is { r: { } r }) i.SubItems[1].Text = SizeText(r);
            if (_sizes.Count > 0) foreach (var (c, r) in scan) _sizes[c] = r.Bytes;
            var ready = scan.Where(x => x.r.Files > 0 && !x.r.Blocked).ToList();
            var blocked = scan.Where(x => x.r.Blocked).Select(x => x.c.Name).ToList();
            var note = blocked.Count == 0 ? "" : "\n\n브라우저가 실행 중이라 건너뛰는 항목:\n" + string.Join("\n", blocked) + "\n" + CloseBrowser;
            note += SkipNote(scan.SelectMany(x => x.r.Skipped));
            if (ready.Count == 0) { Report("선택한 항목에는 지금 지울 파일이 없습니다.", note); FocusMain(); return; }
            if (!Shell.Confirm($"파일 {ready.Sum(x => x.r.Files):N0}개, {Format.Bytes(ready.Sum(x => x.r.Bytes))}를 지울까요? 되돌릴 수 없습니다.\n\n" + string.Join("\n", ready.Select(x => $"{x.c.Name}: {SizeText(x.r)}"))
                + note + "\n\n파일 이름은 \"지울 파일 보기\" 단추로 확인할 수 있습니다.")) { FocusMain(); return; }
            await Delete(ready.Select(x => x.c).ToList());
        });
    }

    private const string CloseBrowser = "브라우저 창을 닫아도 계속 나오면, 브라우저 설정에서 백그라운드 실행을 끄고 다시 해 보세요.";

    private async Task Delete(List<TempCategory> items)
    {
        await Run("정리하는 중입니다. 취소는 Esc 키입니다.", ct =>
        {
            // 도중에 취소해도 그때까지 한 일을 목록에 나타낸다.
            var ended = new List<(TempCategory c, TempResult r)>();
            foreach (var c in items)
                try { ct.ThrowIfCancellationRequested(); ended.Add((c, TempCleaner.Clean(c, ct))); }
                catch (OperationCanceledException) { return (ended, stopped: c); }
            return (ended, stopped: (TempCategory?)null);
        }, x =>
        {
            var r = x.ended;
            foreach (ListViewItem i in List.Items)
                if (r.FirstOrDefault(x => ReferenceEquals(x.c, i.Tag)) is { r: { } one }) i.SubItems[1].Text = one.Blocked ? "브라우저 실행 중이라 건너뜀" : one.Skipped > 0 ? $"정리함, {one.Skipped:N0}개 남음" : "정리함";
            foreach (var (c, one) in r) if (!one.Blocked) _sizes.Remove(c);
            if (x.stopped is { } half)
            {
                // 멈춘 항목은 일부만 지웠을 수 있으므로 크기를 다시 재야 한다.
                foreach (ListViewItem i in List.Items) if (ReferenceEquals(i.Tag, half)) i.SubItems[1].Text = "취소함, 일부만 지웠을 수 있음";
                _sizes.Remove(half);
            }
            var msg = (x.stopped is null ? "" : $"취소했습니다. {x.stopped.Name}에서 멈췄으며, 그 항목은 일부만 지웠을 수 있습니다. 그 전까지 ") + $"파일 {r.Sum(x => x.r.Files):N0}개, {Format.Bytes(r.Sum(x => x.r.Bytes))}를 정리했습니다.";
            var more = "";
            var skipped = r.Sum(x => x.r.Skipped);
            if (skipped > 0) more += $"\n사용 중이거나 지울 수 없는 파일 {skipped:N0}개는 남겨 두었습니다.";
            var blocked = r.Where(x => x.r.Blocked).Select(x => x.c.Name).ToList();
            if (blocked.Count > 0) more += "\n\n그사이 브라우저가 실행되어 건너뛴 항목:\n" + string.Join("\n", blocked) + "\n" + CloseBrowser;
            Report(msg, more);
            FocusMain();
        });
    }
}

public sealed class RegistryPage : ToolPage
{
    public RegistryPage(ShellForm s) : base(s, "레지스트리 정리", "없어진 프로그램의 제거 정보와 시작 등록만 찾습니다. 지울 항목을 스페이스 키로 선택하세요. 지우기 전에 자동으로 백업하며, 백업에서 되돌리기 단추로 되돌릴 수 있습니다.", "레지스트리 항목", true)
    {
        Columns(("이름", 260), ("종류", 280), ("없는 파일", 420), ("레지스트리 위치", 700));
        AddButton("검사(&R)", Reload);
        AddButton("선택한 항목 정리(&D)", Clean);
        AddWindowButton("백업에서 되돌리기(&B)", s => new RestorePage(s));
    }

    protected override void OnFirstShown() => Reload();

    protected override string? SelectionText() => $"정리할 항목 {List.Items.Count}개 중 {List.CheckedItems.Count}개를 선택했습니다.";

    private void Show(List<RegIssue> r) => Fill(r, i => [i.Title, i.Category, i.MissingTarget, i.FullPath]);

    public override async void Reload() => await Run("레지스트리를 검사하는 중입니다.", RegistryCleaner.Scan, r =>
    {
        Show(r);
        FocusMain();
        Say(r.Count == 0 ? "정리할 항목이 없습니다." : $"정리할 항목 {r.Count}개를 찾았습니다. 지울 항목을 스페이스 키로 선택하세요.");
    });

    private async void Clean()
    {
        if (Shell.Occupied()) return;
        if (!NeedChecked<RegIssue>(out var items)) return;
        if (!Shell.Confirm($"선택한 레지스트리 항목 {items.Count}개를 백업한 뒤 지울까요?\n\n" + string.Join("\n", items.Take(10).Select(i => $"{i.Title}, {i.Category}")) + (items.Count > 10 ? $"\n그 밖에 {items.Count - 10}개" : ""))) return;
        await Run("백업하고 정리하는 중입니다.", () => (r: RegistryCleaner.Clean(items, Shell.Store), left: RegistryCleaner.Scan()), x =>
        {
            Show(x.left);
            if (x.r.Deleted > 0) MarkChanged();
            var msg = $"레지스트리 항목 {x.r.Deleted}개를 정리했습니다.";
            Report(msg, (x.r.BackupFile is null ? "" : "\n문제가 생기면 백업에서 되돌리기 단추로 되돌릴 수 있습니다.") + FailureText(x.r.Failures));
            FocusMain();
        });
    }
}

public sealed class LargeFilesPage : ToolPage
{
    private static readonly (string Text, long Mb)[] Sizes = [("100MB 이상", 100), ("500MB 이상", 500), ("1GB 이상", 1024), ("5GB 이상", 5120)];
    private readonly TextBox _folder = new() { Width = 420, AccessibleName = "찾을 위치" };
    private readonly ComboBox _size;

    public LargeFilesPage(ShellForm s) : base(s, "큰 파일 찾기", "용량이 큰 파일을 최대 500개까지 큰 순서로 보여 줍니다. 윈도우와 프로그램이 쓰는 폴더, 다른 계정의 개인 폴더는 제외합니다. 선택한 파일은 휴지통으로 보냅니다.", "큰 파일", true)
    {
        _folder.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddField("찾을 위치(&L):", _folder);
        var browse = new Button { Text = "폴더 고르기(&G)", AutoSize = true, TabIndex = Filters.Controls.Count };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = _folder.Text, Description = "큰 파일을 찾을 폴더를 고르세요", UseDescriptionForTitle = true };
            if (d.ShowDialog(Shell) == DialogResult.OK) _folder.Text = d.SelectedPath;
        };
        Filters.Controls.Add(browse);
        _size = AddCombo("크기(&M):", 150, Sizes.Select(x => (object)x.Text).ToArray());
        Columns(("파일 이름", 320), ("크기", 110), ("수정한 날짜", 140), ("폴더", 700));
        AddButton("찾기(&R)", Reload);
        AddButton("폴더 열기(&V)", OpenFolder);
        AddButton("휴지통으로 보내기(&D)", Recycle);
    }

    public override async void Reload()
    {
        if (Shell.Occupied()) return;
        if (LargeFiles.FullRoot(_folder.Text) is not { } root) { Shell.Info("찾을 위치를 C:\\나 D:\\사진처럼 드라이브부터 입력해 주세요."); _folder.Focus(); return; }
        _folder.Text = root; // 실제로 찾는 위치를 보여 준다.
        if (!Directory.Exists(root)) { Shell.Info("찾을 위치가 없는 폴더입니다. 다시 입력해 주세요."); _folder.Focus(); return; }
        if (LargeFiles.IsExcluded(root, Programs.InstallFolders())) { Shell.Info("윈도우나 프로그램이 쓰는 폴더라서 찾지 않습니다. 다른 폴더를 골라 주세요."); _folder.Focus(); return; }
        if (LargeFiles.OtherAccount(root, LargeFiles.OtherProfiles()) is { } other && !Shell.Confirm($"다른 계정({Path.GetFileName(other)})의 개인 폴더입니다. 그 사람의 파일이 목록에 나옵니다. 그래도 찾을까요?")) { _folder.Focus(); return; }
        var min = Sizes[_size.SelectedIndex].Mb * 1024 * 1024;
        await Run("큰 파일을 찾는 중입니다. 시간이 걸릴 수 있습니다. 취소는 Esc 키입니다.", ct => LargeFiles.Find(root, min, ct), x =>
        {
            var r = x.Files;
            Fill(r, f => [Path.GetFileName(f.Path), Format.Bytes(f.Bytes), f.Modified.ToString("yyyy-MM-dd"), Path.GetDirectoryName(f.Path) ?? ""]);
            FocusMain();
            Say((r.Count == 0 ? "조건에 맞는 큰 파일이 없습니다." : $"큰 파일 {r.Count}개, 모두 {Format.Bytes(r.Sum(f => f.Bytes))}를 찾았습니다.") + Skipped(x));
        });
    }

    private static string Skipped(LargeScan x) =>
        (x.OtherAccounts.Count > 0 ? $" 다른 계정의 개인 폴더 {x.OtherAccounts.Count}곳은 찾지 않았습니다." : "") + (x.Unreadable.Count > 0 ? $" 읽을 수 없는 폴더 {x.Unreadable.Count}곳은 건너뛰었습니다." : "");

    protected override string? SelectionText() => Checked<LargeFile>() is { Count: > 0 } sel ? $"큰 파일 {List.Items.Count}개 중 {sel.Count}개, {Format.Bytes(sel.Sum(f => f.Bytes))}를 선택했습니다." : $"큰 파일 {List.Items.Count}개 중 선택한 파일이 없습니다.";

    private void OpenFolder()
    {
        if (Need<LargeFile>(out var f))
            Explorer.Select(f.Path);
    }

    /// <summary>이름이 같은 파일이 여러 곳에 있을 수 있으므로 폴더도 함께 보여 준다.</summary>
    private static string Where(LargeFile f) => $"{Path.GetFileName(f.Path)}, 폴더 {Path.GetDirectoryName(f.Path)}";

    private async void Recycle()
    {
        if (Shell.Occupied()) return;
        if (!NeedChecked<LargeFile>(out var items)) return;
        var programs = items.Where(f => LargeFiles.NearProgram(f.Path)).ToList();
        if (programs.Count > 0 && !Shell.Confirm($"경고: 선택한 파일 중 {programs.Count}개는 프로그램이나 게임의 폴더에 있습니다. 지우면 그 프로그램이 실행되지 않을 수 있습니다. 그래도 계속할까요?\n\n"
            + string.Join("\n", programs.Take(10).Select(Where)) + (programs.Count > 10 ? $"\n그 밖에 {programs.Count - 10}개" : ""))) return;
        if (!Shell.Confirm($"파일 {items.Count}개, {Format.Bytes(items.Sum(f => f.Bytes))}를 휴지통으로 보낼까요?\n클라우드와 동기화되는 폴더의 파일은 클라우드에서도 지워질 수 있습니다.\n\n"
            + string.Join("\n", items.Take(10).Select(Where)) + (items.Count > 10 ? $"\n그 밖에 {items.Count - 10}개" : ""))) return;
        var owner = Shell.Handle;
        var progress = new Progress<int>(n => Note($"휴지통으로 보내는 중입니다. {items.Count}개 중 {n}개를 처리했습니다."));
        await Run("휴지통으로 보내는 중입니다. 취소는 Esc 키입니다.", ct => (x: LargeFiles.RecycleAll(items.Select(f => f.Path).ToList(), owner, progress, ct), stopped: ct.IsCancellationRequested), r =>
        {
            var gone = r.x.Gone.Concat(r.x.Missing).ToHashSet();
            foreach (var i in List.Items.Cast<ListViewItem>().Where(i => gone.Contains(((LargeFile)i.Tag!).Path)).ToList()) i.Remove();
            var left = items.Count - gone.Count;
            Report((r.stopped && left > 0 ? "취소했습니다. " : "") + $"파일 {r.x.Gone.Count}개를 처리했습니다." + (r.x.Missing.Count > 0 ? $" {r.x.Missing.Count}개는 이미 없어진 파일이라 목록에서 뺐습니다." : "") + (left > 0 ? $" {left}개는 사용 중이거나 취소되어 남아 있습니다." : r.x.Gone.Count > 0 ? " 디스크 공간은 휴지통을 비워야 늘어납니다." : ""));
            FocusMain();
        });
    }
}
