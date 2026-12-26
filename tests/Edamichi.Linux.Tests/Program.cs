// Linux・macOS 版の画面のテスト: 本物の git のリポジトリを一時フォルダに作り、ウィンドウのボタン・メニュー・ダイアログを操作して、
// git の状態がその通りに変わったかを確かめる。画面は Avalonia.Headless なので、ディスプレイのない環境でも動く。
// 使い方: dotnet run --project tests/Edamichi.Linux.Tests -c Release [-- 画像を保存するフォルダ] [--part 1/3]
//   --part i/n: 全体を n 個に分けた i 番目だけを実行する (同時に走らせて早く終わらせるため)
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Edamichi;
using Edamichi.Git;
using Edamichi.Linux;
using Edamichi.Linux.Views;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Console.OutputEncoding = Encoding.UTF8;
AppEnv.TestMode = true;
Loc.Init("ja");
Terms.English = false;
int part = 1, parts = 1, caseNo = 0;
var partArg = Array.IndexOf(args, "--part");
if (partArg >= 0)
{
    var p = args[partArg + 1].Split('/').Select(int.Parse).ToArray();
    (part, parts) = (p[0], p[1]);
    args = args.Where((_, i) => i != partArg && i != partArg + 1).ToArray();
}
var shots = args.Length > 0 ? Path.GetFullPath(args[0]) : null;
if (shots != null) Directory.CreateDirectory(shots);

var work = Path.Combine(Path.GetTempPath(), "edamichi-ui-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(work);
// 実行する人の git の設定に左右されないように
var config = Path.Combine(work, "gitconfig");
File.WriteAllText(config, "[user]\n\tname = Test\n\temail = test@example.com\n[core]\n\tautocrlf = false\n[init]\n\tdefaultBranch = main\n");
Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");

int failed = 0;
using (var session = HeadlessUnitTestSession.StartNew(typeof(TestApp)))
    // 画面のスレッドの外で待つ: await だと続き (Dispose) が画面のスレッドで動き、自分自身の終了を待って止まることがある (Linux・macOS)
    await Task.Run(() => session.Dispatch(async () => { await RunAsync(); return 0; }, CancellationToken.None).GetAwaiter().GetResult());
try
{
    foreach (var f in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
    Directory.Delete(work, true);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
Console.WriteLine(failed == 0 ? "\nすべて成功" : $"\n失敗 {failed} 件");
return failed == 0 ? 0 : 1;

async Task RunAsync()
{
    var w = new MainWindow();
    w.Show();

    await Case("行・ハンク単位のステージと破棄", async () =>
    {
        var g = NewRepo("hunks");
        var lines = Enumerable.Range(1, 30).Select(i => $"line {i}").ToArray();
        g.Write("a.txt", lines); g.Commit("1");
        lines[1] = "changed 2"; lines[2] = "changed 3"; lines[25] = "changed 26";
        g.Write("a.txt", lines);
        await Open(w, g, changes: true);
        await Until(() => Buttons(w, "ハンクをステージ").Count == 2, "ハンクが 2 つ出る");
        Click(Buttons(w, "ハンクをステージ")[1]);
        await Idle(w);
        Check(g.Git("diff", "--cached").Contains("+changed 26") && !g.Git("diff", "--cached").Contains("+changed 2\n"), "2 つ目のハンクだけをステージ");

        // 1 行だけ選んでステージ
        await Until(() => Buttons(w, "ハンクをステージ").Count == 1, "残りのハンクが 1 つになる");
        var list = DiffList(w);
        list.SelectedItems!.Clear();
        foreach (var l in list.Items.OfType<DiffLine>().Where(l => l.Text is "line 2" or "changed 2")) list.SelectedItems.Add(l);
        Shot(w, "changes-lines");
        await Press(w, "選択行をステージ");
        await Idle(w);
        var cached = g.Git("diff", "--cached");
        Check(cached.Contains("+changed 2\n") && !cached.Contains("changed 3"), "選んだ行だけをステージ");

        // 残りのハンクを破棄: 確認で「キャンセル」なら変えない
        await Until(() => Buttons(w, "ハンクを破棄").Count == 1, "破棄のボタンが出る");
        await Press(w, "ハンクを破棄");
        (await NextDialog(w)).CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle(w);
        Check(g.Read("a.txt").Contains("changed 3"), "確認でキャンセルすると破棄しない");
        await Press(w, "ハンクを破棄");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(!g.Read("a.txt").Contains("changed 3") && g.Read("a.txt").Contains("changed 2"), "ハンクを破棄しても、ステージした変更は残る");
        // ステージ済みのハンクを戻す
        await Until(() => Buttons(w, "ハンクを戻す").Count > 0, "ステージ済みの差分が出る");
        int before = Buttons(w, "ハンクを戻す").Count;
        await Press(w, "ハンクを戻す");
        await Idle(w);
        Check(before == 2 && !g.Git("diff", "--cached").Contains("changed 2\n") && g.Git("diff", "--cached").Contains("changed 26"), "ステージ済みのハンクを 1 つ戻す");
    });

    await Case("ファイルの破棄 (複数選択・新規ファイル)", async () =>
    {
        var g = NewRepo("discard");
        g.Write("a.txt", "1"); g.Write("b.txt", "1"); g.Commit("1");
        g.Write("a.txt", "2"); g.Write("b.txt", "2"); g.Write("new.txt", "n");
        await Open(w, g, changes: true);
        var list = Lists(w).First(l => l.IsEffectivelyVisible && l.Items.OfType<FileItem>().Any(f => !f.Staged));
        list.SelectedItems!.Clear();
        foreach (var f in list.Items.OfType<FileItem>().Where(f => f.Path != "b.txt")) list.SelectedItems.Add(f);
        await MenuClick(list, "変更を破棄…");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Read("a.txt").Trim() == "1" && !File.Exists(g.Full("new.txt")) && g.Read("b.txt").Trim() == "2", "選んだファイルだけを破棄し、新規ファイルは消える");
    });

    await Case("コンフリクトの解決 (マージ)", async () =>
    {
        var g = NewRepo("conflict");
        g.Write("a.txt", "top", "base", "bottom"); g.Write("b.txt", "base"); g.Write("gone.txt", "base"); g.Commit("base");
        g.Git("checkout", "-q", "-b", "other");
        g.Write("a.txt", "top", "theirs", "bottom"); g.Write("b.txt", "theirs"); g.Write("gone.txt", "theirs"); g.Commit("theirs");
        g.Git("checkout", "-q", "main");
        g.Write("a.txt", "top", "ours", "bottom"); g.Write("b.txt", "ours"); File.Delete(g.Full("gone.txt")); g.Commit("ours");
        await Open(w, g);
        await MenuClick(SideRow(w, "other"), "'other' を 'main' にマージ…");
        var d = await NextDialog(w);
        await Until(() => d.OkButton.IsEnabled && Texts(d).Any(t => t.Contains("予測")), "コンフリクトの予測が出る");
        d.Accept();
        await Until(() => Visible<ConflictPanel>(w) != null && w.IsIdle, "失敗のメッセージではなく、解決の画面が開く");
        Check(w.OwnedWindows.Count == 0, "メッセージのダイアログは出さない");
        await Until(() => Buttons(w, "両方 (自分 → 相手)").Count == 1, "ブロックのボタンが出る");
        Shot(w, "conflict");
        // 未解決のまま「解決済み」にしようとしたら確認する
        Click(Visible<ConflictPanel>(w)!.ResolvedButton);
        (await NextDialog(w)).CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle(w);
        Check(g.Git("ls-files", "-u").Contains("a.txt"), "印が残ったファイルは、確認でキャンセルするとステージしない");
        await Press(w, "両方 (自分 → 相手)");
        await Idle(w);
        Check(g.Read("a.txt") == "top\nours\ntheirs\nbottom\n", "両方を残す");
        Click(Visible<ConflictPanel>(w)!.ResolvedButton);
        await Until(() => w.IsIdle && Texts(w).Any(t => t.StartsWith("⚠", StringComparison.Ordinal) && t.EndsWith("b.txt", StringComparison.Ordinal)), "次のコンフリクトのファイルへ進む");
        await Press(w, "ファイル全体を相手の内容に");
        await Until(() => w.IsIdle && Buttons(w, "ファイルを削除").Count == 1, "変更 / 削除のコンフリクトは、残すか削除するかを選ぶ");
        Shot(w, "conflict-delete");
        await Press(w, "ファイルを削除");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Git("ls-files", "-u") == "" && g.Read("b.txt").Trim() == "theirs" && !File.Exists(g.Full("gone.txt")), "すべて解決した");
        await Press(w, "マージをコミット");
        await Idle(w);
        Check(g.Git("rev-list", "--parents", "-1", "HEAD").Trim().Split(' ').Length == 3 && g.Git("status", "--porcelain") == "", "マージのコミットができる");
        Check(Visible<ConflictPanel>(w) == null, "解決の画面が閉じる");
    });

    await Case("コンフリクトの中止 (リベース)", async () =>
    {
        var g = NewRepo("rebase");
        g.Write("a.txt", "base"); g.Commit("base");
        g.Git("checkout", "-q", "-b", "topic"); g.Write("a.txt", "topic"); g.Commit("topic");
        g.Git("checkout", "-q", "main"); g.Write("a.txt", "main"); g.Commit("main");
        g.Git("checkout", "-q", "topic");
        var tip = g.Head();
        g.TryGit("rebase", "main");
        await Open(w, g, changes: true);
        Check(Texts(w).Any(t => t.Contains("自分 = ") && t.Contains("付け替え先")) && Texts(w).Any(t => t.Contains("入れ替わります")), "リベースでは「自分」「相手」の意味を説明する");
        await Press(w, "中止");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Head() == tip && g.Git("branch", "--show-current").Trim() == "topic", "中止すると元に戻る");
    });

    await Case("スタッシュ", async () =>
    {
        var g = NewRepo("stash");
        g.Write("a.txt", "1"); g.Commit("1");
        g.Write("a.txt", "2"); g.Write("new.txt", "n");
        await Open(w, g);
        await Press(w, "スタッシュ");
        var d = await NextDialog(w);
        d.GetVisualDescendants().OfType<TextBox>().First().Text = "作業途中";
        d.Accept();
        await Idle(w);
        Check(g.Git("status", "--porcelain") == "" && g.Git("stash", "list").Contains("作業途中"), "変更 (新規ファイルも) を退避");
        // ほかのツールで別のスタッシュが積まれて番号がずれても、選んだものを適用する
        var row = SideRow(w, "On main: 作業途中");
        g.Write("a.txt", "3"); g.Git("stash", "push", "-q", "-m", "あとから");
        await MenuClick(row, "適用して削除 (ポップ)");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Read("a.txt").Trim() == "2" && File.Exists(g.Full("new.txt")) && g.Git("stash", "list").Contains("あとから") && !g.Git("stash", "list").Contains("作業途中"),
            "番号がずれていても、選んだスタッシュを取り出す");
        await MenuClick(SideRow(w, "On main: あとから"), "削除…");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Git("stash", "list") == "", "スタッシュを削除");
    });

    await Case("ブランチとタグ", async () =>
    {
        var g = NewRepo("branches", remote: true);
        g.Write("a.txt", "1"); g.Commit("1"); g.Git("push", "-q", "-u", "origin", "main");
        await Open(w, g);
        await Press(w, "ブランチ");
        var d = await NextDialog(w);
        var box = d.GetVisualDescendants().OfType<TextBox>().First();
        box.Text = "bad name"; d.Accept();
        Check(d.IsVisible && Texts(d).Any(t => t.Contains("使用できない文字")), "使えない名前は、説明を出して閉じない");
        Shot(d, "new-branch");
        box.Text = "feature/a_b"; d.Accept();
        await Idle(w);
        Check(g.Git("branch", "--show-current").Trim() == "feature/a_b", "ブランチを作って切り替える");
        g.Write("a.txt", "2"); g.Commit("2"); g.Git("push", "-q", "-u", "origin", "feature/a_b"); g.Write("a.txt", "3"); g.Commit("3"); g.Git("checkout", "-q", "main");
        await w.RefreshAllAsync();
        await MenuClick(SideRow(w, "feature/a_b"), "名前を変更…");
        d = await NextDialog(w);
        d.GetVisualDescendants().OfType<TextBox>().First().Text = "renamed"; d.Accept();
        await Idle(w);
        Check(g.Git("branch", "--list", "renamed").Contains("renamed"), "名前を変更");
        // マージしていないので、-D にしないと消えない
        await MenuClick(SideRow(w, "renamed"), "削除…");
        (await NextDialog(w)).Accept();
        await Until(() => w.OwnedWindows.OfType<Dialog>().Any(x => !x.CancelButton.IsVisible), "消せない理由を出す");
        w.OwnedWindows.OfType<Dialog>().Single().Accept();
        await Idle(w);
        Check(g.Git("branch", "--list", "renamed").Contains("renamed"), "マージしていないブランチは、そのままでは消えない");
        await MenuClick(SideRow(w, "renamed"), "削除…");
        d = await NextDialog(w);
        foreach (var c in d.GetVisualDescendants().OfType<CheckBox>()) c.IsChecked = true;
        d.Accept();
        await Idle(w);
        Check(g.Git("branch", "-a", "--list", "*renamed*", "*a_b*").Trim() == "" && g.Git("ls-remote", "--heads", "origin").Trim().EndsWith("refs/heads/main", StringComparison.Ordinal), "ローカルとリモートの両方を削除");

        await MenuClick(CommitRow(w, "1"), "タグを作成…");
        d = await NextDialog(w);
        var boxes = d.GetVisualDescendants().OfType<TextBox>().ToList();
        boxes[0].Text = "v1"; boxes[1].Text = "最初の版";
        d.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
        d.Accept();
        await Until(() => w.IsIdle && g.TryGit("ls-remote", "--tags", "origin").Contains("refs/tags/v1"), "タグをプッシュ");
        Check(g.Git("cat-file", "-t", "v1").Trim() == "tag", "メッセージを書くと注釈付きタグ");
        await MenuClick(SideRow(w, "v1"), "削除…");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Git("tag") == "", "タグを削除");
    });

    await Case("変更があって切り替えられないとき", async () =>
    {
        foreach (var (how, name) in new[] { (0, "スタッシュして切り替え"), (2, "破棄して切り替え") })
        {
            var g = NewRepo("blocked" + how);
            g.Write("a.txt", "1"); g.Commit("1");
            g.Git("checkout", "-q", "-b", "other"); g.Write("a.txt", "2"); g.Commit("2"); g.Git("checkout", "-q", "main");
            g.Write("a.txt", "local"); g.Write("build.log", "x");
            await Open(w, g);
            await MenuClick(SideRow(w, "other"), "チェックアウト");
            var d = await NextDialog(w);
            d.GetVisualDescendants().OfType<RadioButton>().ElementAt(how).IsChecked = true;
            if (how == 0) Shot(d, "checkout-blocked");
            d.Accept();
            if (how == 2) (await NextDialog(w, d)).Accept();
            await Until(() => w.IsIdle && g.Git("branch", "--show-current").Trim() == "other", name);
            await Idle(w);
            Check(g.Read("a.txt").Trim() == "2" && File.Exists(g.Full("build.log")) && g.Git("stash", "list").Contains("切り替え前の変更") == (how == 0), name + ": 関係のない新規ファイルはそのまま");
        }
    });

    await Case("取り消し・リセット・チェリーピック", async () =>
    {
        var g = NewRepo("undo");
        g.Write("a.txt", "1"); g.Commit("one"); g.Write("a.txt", "2"); g.Commit("two"); g.Write("b.txt", "3"); g.Commit("three");
        g.Git("checkout", "-q", "-b", "pick", "HEAD~2"); g.Write("c.txt", "c"); g.Commit("picked"); g.Git("checkout", "-q", "main");
        await Open(w, g);
        var tip = g.Head();
        await MenuClick(CommitRow(w, "two"), "リバート (打ち消しコミットを作成)…");
        var d = await NextDialog(w);
        await Until(() => d.OkButton.IsEnabled, "取り消しの図を読み込む");
        d.Accept();
        await Idle(w);
        Check(g.Read("a.txt").Trim() == "1" && File.Exists(g.Full("b.txt")) && g.Git("rev-parse", "HEAD~1").Trim() == tip, "リバート: 打ち消すコミットを足す");

        // 手元だけのコミットなので、リセットがおすすめとして選ばれる。変更は残る
        await MenuClick(CommitRow(w, "three"), "このコミットを取り消す… (リバート / リセットを比べて選ぶ)");
        d = await NextDialog(w);
        await Until(() => d.OkButton.IsEnabled, "取り消しの図を読み込む");
        Check((d.OkButton.Content as string)?.Contains("リセット") == true, "プッシュしていなければリセットがおすすめ");
        Shot(d, "undo");
        d.Accept();
        await Idle(w);
        Check(g.Git("log", "-1", "--format=%s").Trim() == "two" && File.Exists(g.Full("b.txt")) && g.Read("a.txt").Trim() == "1", "リセット (mixed): コミットは外れ、変更は残る");

        g.Git("stash", "push", "-q", "-u"); g.Git("stash", "drop", "-q");
        await w.RefreshAllAsync();
        await MenuClick(CommitRow(w, "picked"), "チェリーピック");
        await Until(() => w.IsIdle && File.Exists(g.Full("c.txt")), "チェリーピック");
        g.Write("a.txt", "dirty");
        await w.RefreshAllAsync();
        await MenuClick(CommitRow(w, "one"), "'main' をここまでリセット", "hard — 変更をすべて破棄");
        d = await NextDialog(w);
        d.Accept();
        var confirm = await NextDialog(w, d);
        Check(Texts(confirm).Any(t => t.Contains("すべて失われます")), "hard でローカルの変更が消えるときは、もう一度確認する");
        confirm.Accept();
        await Idle(w);
        Check(g.Git("log", "-1", "--format=%s").Trim() == "one" && g.Read("a.txt").Trim() == "1", "リセット (hard)");
    });

    w.Close();
}

// ---- 画面の操作

async Task Case(string name, Func<Task> body)
{
    if (caseNo++ % parts != part - 1) return;
    Console.WriteLine("\n" + name);
    var sw = Stopwatch.StartNew();
    try { await body(); }
    catch (Exception ex) { failed++; Console.WriteLine("  NG  " + ex.Message + "\n" + ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Program.cs"))); }
    Console.WriteLine($"  ({sw.ElapsedMilliseconds} ms)");
}

void Check(bool ok, string what)
{
    if (!ok) failed++;
    Console.WriteLine((ok ? "  OK  " : "  NG  ") + what);
}

async Task Until(Func<bool> done, string what)
{
    for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < 10000; await Task.Delay(15))
        if (done()) return;
    throw new TimeoutException("待っても変わらない: " + what);
}

async Task Idle(MainWindow w)
{
    await Task.Delay(30);
    await Until(() => w.IsIdle && w.OwnedWindows.Count == 0, "操作が終わる");
    await Task.Delay(60);   // 差分の表示
}

async Task Open(MainWindow w, TestRepo g, bool changes = false)
{
    foreach (var d in w.OwnedWindows.ToList()) d.Close();
    await w.OpenFromOsAsync(g.Root);
    var nav = Lists(w).First(l => l.ItemCount == 2 && l.Items[0]?.GetType().Name == "NavItem");
    nav.SelectedIndex = changes ? 0 : 1;
    await Idle(w);
}

async Task<Dialog> NextDialog(MainWindow w, Dialog? after = null)
{
    await Until(() => w.OwnedWindows.OfType<Dialog>().Any(d => d != after && d.IsVisible), "ダイアログが開く");
    await Task.Delay(30);
    return w.OwnedWindows.OfType<Dialog>().First(d => d != after && d.IsVisible);
}

async Task MenuClick(Control target, params string[] path)
{
    target.RaiseEvent(new ContextRequestedEventArgs());
    await Task.Delay(20);
    IEnumerable<object?> items = MainWindow.LastMenu!.Items;
    MenuItem? hit = null;
    foreach (var header in path)
    {
        hit = items.OfType<MenuItem>().FirstOrDefault(m => (m.Header as TextBlock)?.Text == header)
              ?? throw new InvalidOperationException($"メニューに「{header}」がない: " + string.Join(" / ", items.OfType<MenuItem>().Select(m => (m.Header as TextBlock)?.Text)));
        items = hit.Items;
    }
    if (!hit!.IsEnabled) throw new InvalidOperationException($"「{path[^1]}」が使えない");
    MainWindow.LastMenu.Close();
    hit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    await Task.Delay(20);
}

void Shot(TopLevel w, string name)
{
    if (shots == null) return;
    using var bmp = w.CaptureRenderedFrame();
    bmp?.Save(Path.Combine(shots, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
}

// 表示されたばかりのボタンは、次に画面が組み直されるまで中身がないので、出るまで待ってから押す
async Task Press(MainWindow w, string text)
{
    await Until(() => Buttons(w, text).Count > 0, $"「{text}」のボタンが出る");
    Click(Buttons(w, text)[0]);
}

static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
static IEnumerable<string> Texts(Visual root) => root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? t.Inlines?.Text ?? "");
static List<Button> Buttons(Visual root, string text) => root.GetVisualDescendants().OfType<Button>()
    .Where(b => b.IsEffectivelyVisible && (b.Content as string == text || Texts(b).Any(t => t == text))).ToList();
static T? Visible<T>(Visual root) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.IsEffectivelyVisible);
static IEnumerable<ListBox> Lists(Visual root) => root.GetVisualDescendants().OfType<ListBox>();
static ListBox DiffList(Visual root) => Lists(root).First(l => l.IsEffectivelyVisible && l.Items.OfType<DiffLine>().Any());
static Control SideRow(Visual root, string text) => Row(root, text, "SideItem");
static Control CommitRow(Visual root, string subject) => Row(root, subject, "CommitInfo");
static Control Row(Visual root, string text, string itemType) => root.GetVisualDescendants().OfType<ListBoxItem>()
    .Where(i => i.DataContext?.GetType().Name == itemType && Texts(i).Contains(text)).Select(i => (Control)i.Presenter!.Child!).FirstOrDefault()
    ?? throw new InvalidOperationException($"行がない: {text}");

TestRepo NewRepo(string name, bool remote = false)
{
    var g = new TestRepo(Path.Combine(work, name));
    g.Git("init", "-q", "-b", "main");
    if (remote)
    {
        g.Git("init", "-q", "--bare", "-b", "main", g.Root + ".git");
        g.Git("remote", "add", "origin", g.Root + ".git");
    }
    return g;
}

/// <summary>テスト用のリポジトリ。</summary>
internal sealed class TestRepo
{
    public TestRepo(string root) { Root = root; Directory.CreateDirectory(root); }
    public string Root { get; }
    public string Full(string path) => Path.Combine(Root, path);
    public void Write(string path, params string[] lines) => File.WriteAllText(Full(path), string.Join("\n", lines) + "\n");
    public string Read(string path) => File.ReadAllText(Full(path));
    public void Commit(string message) { Git("add", "-A"); Git("commit", "-q", "-m", message); }
    public string Head() => Git("rev-parse", "HEAD").Trim();

    public string TryGit(params string[] args) => Run(args).Out;
    public string Git(params string[] args)
    {
        var (code, stdout, stderr) = Run(args);
        return code == 0 ? stdout : throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
    }

    private (int Code, string Out, string Err) Run(string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdout, err.Result);
    }
}

internal static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => Edamichi.Linux.Program.BuildAvaloniaApp()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
