using System.Diagnostics;
using BrainyCleaner.Core;

namespace BrainyCleaner.App;

public sealed class TempPage : ToolPage
{
    public TempPage(MainForm s) : base(s, "임시 파일과 브라우저", "필요 없는 파일을 찾아 지웁니다. 먼저 검사한 뒤 지울 항목을 스페이스 키로 선택하세요. 브라우저 항목은 그 브라우저를 닫아야 지울 수 있습니다.", "정리할 항목", true)
    {
        Columns(("항목", 260), ("크기", 220), ("설명", 700));
        AddButton("검사(&S)", Reload);
        AddButton("선택한 항목 정리(&D)", Clean);
    }

    protected override void OnFirstShown() => Fill(TempCleaner.Categories, c => [c.Name, "검사 전", c.Description], c => c.DefaultChecked);

    private static string SizeText(TempScan r) => (r.Files == 0 ? "없음" : $"{Format.Bytes(r.Bytes)}, {r.Files:N0}개") + (r.Blocked ? ", 브라우저 실행 중" : "");

    public override async void Reload() =>
        await Shell.Run("검사하는 중입니다.", ct => TempCleaner.Categories.Select(c => (c, r: TempCleaner.Scan(c, ct))).ToDictionary(x => x.c, x => x.r), r =>
        {
            foreach (ListViewItem i in List.Items) i.SubItems[1].Text = SizeText(r[(TempCategory)i.Tag!]);
            var sel = Checked<TempCategory>().Select(c => r[c]).ToList();
            FocusMain();
            Shell.Say($"검사를 마쳤습니다. 선택한 항목은 모두 {Format.Bytes(sel.Sum(x => x.Bytes))}입니다.");
        });

    private async void Clean()
    {
        if (Shell.Busy) { Shell.Say("다른 작업이 진행 중입니다."); return; }
        if (!NeedChecked<TempCategory>(out var items)) return;
        if (!Shell.Confirm($"다음 {items.Count}개 항목의 파일을 지울까요? 되돌릴 수 없습니다.\n\n" + string.Join("\n", items.Select(i => i.Name)))) return;
        await Shell.Run("정리하는 중입니다.", ct => items.Select(c => (c, r: TempCleaner.Clean(c, ct))).ToList(), r =>
        {
            foreach (ListViewItem i in List.Items)
                if (r.Any(x => ReferenceEquals(x.c, i.Tag))) i.SubItems[1].Text = "정리함";
            var msg = $"파일 {r.Sum(x => x.r.Files):N0}개, {Format.Bytes(r.Sum(x => x.r.Bytes))}를 정리했습니다.";
            Shell.Say(msg);
            var skipped = r.Sum(x => x.r.Skipped);
            if (skipped > 0) msg += $"\n사용 중이거나 지울 수 없는 파일 {skipped:N0}개는 남겨 두었습니다.";
            var blocked = r.Where(x => x.r.Blocked).Select(x => x.c).ToList();
            foreach (ListViewItem i in List.Items) if (blocked.Contains((TempCategory)i.Tag!)) i.SubItems[1].Text = "브라우저 실행 중이라 건너뜀";
            if (blocked.Count > 0) msg += "\n\n브라우저가 실행 중이라 건너뛴 항목:\n" + string.Join("\n", blocked.Select(c => c.Name)) + "\n브라우저를 완전히 닫고 다시 정리해 주세요.";
            Shell.Info(msg);
            FocusMain();
        });
    }
}

public sealed class RegistryPage : ToolPage
{
    public RegistryPage(MainForm s) : base(s, "레지스트리 정리", "이미 없어진 파일을 가리키는 항목만 찾습니다. 지우기 전에 자동으로 백업하며, 복원과 정보 탭에서 되돌릴 수 있습니다.", "레지스트리 항목", true)
    {
        Columns(("이름", 260), ("종류", 280), ("없는 파일", 420), ("레지스트리 위치", 700));
        AddButton("검사(&S)", Reload);
        AddButton("선택한 항목 정리(&D)", Clean);
    }

    private void Show(List<RegIssue> r) => Fill(r, i => [i.Title, i.Category, i.MissingTarget, i.FullPath], _ => true);

    public override async void Reload() => await Shell.Run("레지스트리를 검사하는 중입니다.", RegistryCleaner.Scan, r =>
    {
        Show(r);
        FocusMain();
        Shell.Say(r.Count == 0 ? "정리할 항목이 없습니다." : $"정리할 항목 {r.Count}개를 찾았습니다. 모두 선택되어 있습니다.");
    });

    private async void Clean()
    {
        if (Shell.Busy) { Shell.Say("다른 작업이 진행 중입니다."); return; }
        if (!NeedChecked<RegIssue>(out var items)) return;
        if (!Shell.Confirm($"선택한 레지스트리 항목 {items.Count}개를 백업한 뒤 지울까요?")) return;
        await Shell.Run("백업하고 정리하는 중입니다.", _ => (r: RegistryCleaner.Clean(items, Shell.Store), left: RegistryCleaner.Scan()), x =>
        {
            Show(x.left);
            var msg = $"레지스트리 항목 {x.r.Deleted}개를 정리했습니다.";
            Shell.Say(msg);
            Shell.Info(msg + (x.r.BackupFile is null ? "" : "\n문제가 생기면 복원과 정보 탭에서 되돌릴 수 있습니다.") + FailureText(x.r.Failures));
            FocusMain();
        });
    }
}

public sealed class LargeFilesPage : ToolPage
{
    private static readonly (string Text, long Mb)[] Sizes = [("100MB 이상", 100), ("500MB 이상", 500), ("1GB 이상", 1024), ("5GB 이상", 5120)];
    private readonly TextBox _folder = new() { Width = 420, AccessibleName = "찾을 위치" };
    private readonly ComboBox _size;

    public LargeFilesPage(MainForm s) : base(s, "큰 파일 찾기", "용량이 큰 파일을 최대 500개까지 큰 순서로 보여 줍니다. 윈도우와 프로그램이 쓰는 폴더는 제외합니다. 선택한 파일은 휴지통으로 보냅니다.", "큰 파일", true)
    {
        _folder.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddField("찾을 위치(&L):", _folder);
        var browse = new Button { Text = "폴더 고르기(&B)", AutoSize = true, TabIndex = Filters.Controls.Count };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = _folder.Text, Description = "큰 파일을 찾을 폴더를 고르세요", UseDescriptionForTitle = true };
            if (d.ShowDialog(Shell) == DialogResult.OK) _folder.Text = d.SelectedPath;
        };
        Filters.Controls.Add(browse);
        _size = AddCombo("크기(&Z):", 150, Sizes.Select(x => (object)x.Text).ToArray());
        Columns(("파일 이름", 320), ("크기", 110), ("수정한 날짜", 140), ("폴더", 700));
        AddButton("찾기(&S)", Reload);
        AddButton("폴더 열기(&O)", OpenFolder);
        AddButton("휴지통으로 보내기(&D)", Recycle);
    }

    public override async void Reload()
    {
        var root = _folder.Text.Trim();
        if (!Directory.Exists(root)) { Shell.Info("찾을 위치가 없는 폴더입니다. 다시 입력해 주세요."); _folder.Focus(); return; }
        if (LargeFiles.IsExcluded(root)) { Shell.Info("윈도우나 프로그램이 쓰는 폴더라서 찾지 않습니다. 다른 폴더를 골라 주세요."); _folder.Focus(); return; }
        var min = Sizes[_size.SelectedIndex].Mb * 1024 * 1024;
        await Shell.Run("큰 파일을 찾는 중입니다. 시간이 걸릴 수 있습니다. 취소는 Esc 키입니다.", ct => LargeFiles.Find(Path.GetFullPath(root), min, ct), r =>
        {
            Fill(r, f => [Path.GetFileName(f.Path), Format.Bytes(f.Bytes), f.Modified.ToString("yyyy-MM-dd"), Path.GetDirectoryName(f.Path) ?? ""]);
            FocusMain();
            Shell.Say(r.Count == 0 ? "조건에 맞는 큰 파일이 없습니다." : $"큰 파일 {r.Count}개, 모두 {Format.Bytes(r.Sum(f => f.Bytes))}를 찾았습니다.");
        });
    }

    private void OpenFolder()
    {
        if (Need<LargeFile>(out var f))
            using (Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{f.Path}\"")) { }
    }

    private void Recycle()
    {
        if (Shell.Busy) { Shell.Say("다른 작업이 진행 중입니다."); return; }
        if (!NeedChecked<LargeFile>(out var items)) return;
        if (!Shell.Confirm($"파일 {items.Count}개, {Format.Bytes(items.Sum(f => f.Bytes))}를 휴지통으로 보낼까요?\n클라우드와 동기화되는 폴더의 파일은 클라우드에서도 지워질 수 있습니다.\n\n"
            + string.Join("\n", items.Take(10).Select(f => Path.GetFileName(f.Path))) + (items.Count > 10 ? $"\n그 밖에 {items.Count - 10}개" : ""))) return;
        // 셸 작업은 필요하면 자체 확인창을 띄우므로 화면 스레드에서 실행한다.
        var gone = items.Where(f => LargeFiles.Recycle(f.Path, Shell.Handle)).ToHashSet();
        foreach (var i in List.Items.Cast<ListViewItem>().Where(i => gone.Contains((LargeFile)i.Tag!)).ToList()) i.Remove();
        var msg = $"파일 {gone.Count}개를 처리했습니다." + (gone.Count < items.Count ? $" {items.Count - gone.Count}개는 사용 중이거나 취소되어 남아 있습니다." : " 디스크 공간은 휴지통을 비워야 늘어납니다.");
        Shell.Say(msg);
        Shell.Info(msg);
        FocusMain();
    }
}
