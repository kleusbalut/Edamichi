// Linux・macOS 版の画面のテスト: 本物の git のリポジトリを一時フォルダに作り、ウィンドウのボタン・メニュー・ダイアログを操作して、
// git の状態がその通りに変わったかを確かめる。画面は Avalonia.Headless なので、ディスプレイのない環境でも動く。
// 使い方: dotnet run --project tests/Edamichi.Linux.Tests -c Release [-- 画像を保存するフォルダ] [--part 1/3]
//   --part i/n: 全体を n 個に分けた i 番目だけを実行する (同時に走らせて早く終わらせるため)
using System.Diagnostics;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Edamichi;
using Edamichi.Git;
using Edamichi.Linux;
using Edamichi.Linux.Views;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Console.OutputEncoding = Encoding.UTF8;
AppEnv.TestMode = true;
GhCli.Fake = GhCliFake.RunAsync;   // 本物の gh と GitHub には触らない
AppEnv.UiTest = true;   // 設定は、テスト用のフォルダに本当に保存する
Loc.Init("ja");
Terms.English = false;
Edamichi.Linux.Program.AppSettings.GitTermsEnglish = false;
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
Environment.SetEnvironmentVariable("EDAMICHI_SETTINGS_DIR", Path.Combine(work, "app-settings"));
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

        // 同じ並びが繰り返すファイル: 先頭に足したあとでも、押したハンクの場所だけが変わる (ほかの値 n は、ずれた場所にも当たる値)
        static string[] Blocks(params (int Id, int Value)[] blocks) => blocks.SelectMany(b => new[] { $"--- {b.Id}", "a", "b", "c", $"value {b.Value}", "d", "e", "f" }).ToArray();
        foreach (var (button, n) in new[] { ("ハンクをステージ", 1), ("ハンクを破棄", 0) })
        {
            var r = NewRepo("hunks-repeat-" + n);
            r.Write("a.txt", Blocks((1, n), (2, n), (3, 1), (4, n), (5, n))); r.Commit("1");
            r.Write("a.txt", Blocks((9, 1), (1, n), (2, n), (3, 0), (4, n), (5, n)));
            await Open(w, r, changes: true);
            await Until(() => Buttons(w, button).Count == 2, "ハンクが 2 つ出る");
            Click(Buttons(w, button)[1]);
            if (n == 0) (await NextDialog(w)).Accept();
            await Idle(w);
            var values = string.Concat((n == 0 ? r.Read("a.txt") : r.Git("show", ":a.txt")).Split('\n').Where(l => l.StartsWith("value", StringComparison.Ordinal)).Select(l => l[^1]));
            Check(values == (n == 0 ? "100100" : "11011"), $"{button}: 同じ並びの別の場所は変わらない ({values})");
        }

        // 破棄の確認を開いている間に、別のファイルを選んでも、押したときのファイルを破棄する。外でファイルが変わったら、何もせずに止めて出し直す
        var stale = NewRepo("hunks-stale");
        stale.Write("a.txt", Blocks((1, 0), (2, 0), (3, 1), (4, 0))); stale.Write("b.txt", "1"); stale.Commit("1");
        stale.Write("a.txt", Blocks((9, 1), (1, 0), (2, 0), (3, 0), (4, 0))); stale.Write("b.txt", "2");
        await Open(w, stale, changes: true);
        await Until(() => Buttons(w, "ハンクを破棄").Count == 2, "ハンクが 2 つ出る");
        Click(Buttons(w, "ハンクを破棄")[0]);
        var confirm = await NextDialog(w);
        ChangeList(w, 0).SelectedIndex = 1;
        await Until(() => Buttons(w, "ハンクを破棄").Count == 1, "b.txt の差分に変わる");
        confirm.Accept();
        await Idle(w);
        Check(stale.Read("a.txt") == string.Join("\n", Blocks((1, 0), (2, 0), (3, 0), (4, 0))) + "\n" && stale.Read("b.txt") == "2\n", "確認の間に選択が変わっても、押したときのハンクを破棄する");
        ChangeList(w, 0).SelectedIndex = 0;
        await Until(() => DiffList(w).Items.OfType<DiffLine>().Any(l => l.Text == "value 1") && Buttons(w, "ハンクを破棄").Count == 1, "a.txt の差分に戻る");
        Click(Buttons(w, "ハンクを破棄")[0]);
        confirm = await NextDialog(w);
        stale.Write("a.txt", Blocks((8, 0), (1, 0), (2, 0), (3, 0), (4, 0)));
        var outside = stale.Read("a.txt");
        confirm.Accept();
        var stopped = await NextDialog(w, confirm);
        Check(Texts(stopped).Any(t => t.Contains("何もせずに中止しました")) && stale.Read("a.txt") == outside, "差分を出したあとに変わっていたら、何もせずに止める");
        stopped.Accept();
        await Idle(w);
        Check(DiffList(w).Items.OfType<DiffLine>().Any(l => l.Text == "--- 8"), "止めたあとは、新しい差分が出る");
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
        // 選んだものがほかで削除されていたら、残っているスタッシュに触らずに知らせる
        g.Git("stash", "push", "-q", "-m", "消えるもの");
        await w.ActiveTab!.View!.RefreshAllAsync();
        row = SideRow(w, "On main: 消えるもの");
        g.Write("a.txt", "4"); g.Git("stash", "push", "-q", "-m", "残るもの"); g.Git("stash", "drop", "-q", "stash@{1}");
        await MenuClick(row, "削除…");
        d = await NextDialog(w);
        d.Accept();
        d = await NextDialog(w, d);
        Check(Texts(d).Any(t => t.StartsWith("選んだスタッシュは、もうありません", StringComparison.Ordinal)), "選んだスタッシュがもうないことを知らせる");
        d.Accept();
        await Idle(w);
        Check(g.Git("stash", "list").Contains("残るもの"), "ほかのスタッシュは削除しない");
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
        await w.ActiveTab!.View!.RefreshAllAsync();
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
        await w.ActiveTab!.View!.RefreshAllAsync();
        await MenuClick(CommitRow(w, "picked"), "チェリーピック");
        await Until(() => w.IsIdle && File.Exists(g.Full("c.txt")), "チェリーピック");
        g.Write("a.txt", "dirty");
        await w.ActiveTab!.View!.RefreshAllAsync();
        await MenuClick(CommitRow(w, "one"), "'main' をここまでリセット", "hard — 変更をすべて破棄");
        d = await NextDialog(w);
        d.Accept();
        var confirm = await NextDialog(w, d);
        Check(Texts(confirm).Any(t => t.Contains("すべて失われます")), "hard でローカルの変更が消えるときは、もう一度確認する");
        confirm.Accept();
        await Idle(w);
        Check(g.Git("log", "-1", "--format=%s").Trim() == "one" && g.Read("a.txt").Trim() == "1", "リセット (hard)");
    });

    await Case("タブ: 開く・切り替え・閉じる・復元", async () =>
    {
        var (a, b, c) = (Small("tab-a"), Small("tab-b"), Small("tab-c"));
        w = await Restart(w);
        await Open(w, a); await Open(w, b); await Open(w, c);
        Check(Names(w) == "tab-a tab-b tab-c" && w.ActiveTab!.Name == "tab-c", "開くたびにタブが増える");
        await Open(w, a);
        Check(w.Tabs.Count == 3 && w.ActiveTab!.Name == "tab-a", "開いているリポジトリは、そのタブに移る");
        PressKey(w, Key.Tab, KeyModifiers.Control | KeyModifiers.Shift);
        Check(w.ActiveTab!.Name == "tab-c", "Ctrl+Shift+Tab で前のタブ (先頭の前は最後)");

        // 裏のタブの書きかけと選択は、そのまま残る
        await Open(w, c, changes: true);
        var box = Box(w, "コミットメッセージ (概要)");
        box.Text = "書きかけ";
        ClickAt(w, w.TabBarForTest.BodyOf(w.Tabs[1])!);
        await Idle(w);
        Check(w.ActiveTab!.Name == "tab-b" && Texts(w).Contains("tab-b のコミット") && !Texts(w).Contains("tab-c のコミット"), "タブを押すと、そのリポジトリの画面になる");
        ClickAt(w, w.TabBarForTest.BodyOf(w.Tabs[2])!);
        await Idle(w);
        Check(Box(w, "コミットメッセージ (概要)").Text == "書きかけ", "戻ると、書きかけのメッセージが残っている");

        c.Write("new.txt", "x");
        await w.ActiveTab!.View!.RefreshAllAsync();
        Check(w.ActiveTab.Dirty && !w.Tabs[0].Dirty, "変更のあるタブに印が付く");
        Shot(w, "tabs");

        PressKey(w, Key.T, Primary());
        await Until(() => Texts(w).Contains("最近使ったリポジトリ"), "最近使ったリポジトリが出る");
        Check(w.ActiveTab is { View: null } && w.Tabs.Count == 4, "新しいタブ");
        Shot(w, "new-tab");
        await Open(w, Small("tab-d"));
        Check(Names(w) == "tab-a tab-b tab-c tab-d", "「新しいタブ」で開くと、そのタブが置き換わる");
        PressKey(w, Key.W, Primary());
        Check(Names(w) == "tab-a tab-b tab-c" && w.ActiveTab!.Name == "tab-c", "タブを閉じると、隣のタブに移る");
        await TabMenu(w, 1, "タブの名前を変更…");
        var d = await NextDialog(w);
        d.GetVisualDescendants().OfType<TextBox>().First().Text = "べつの名前"; d.Accept();
        await Idle(w);

        w = await Restart(w, keep: true);
        Check(Names(w) == "tab-a べつの名前 tab-c" && w.ActiveTab!.Name == "tab-c", "起動し直すと、タブ・名前・表示中のタブが戻る");
        Directory.Move(a.Root, a.Root + "-moved");
        w = await Restart(w, keep: true);
        Check(Names(w) == "べつの名前 tab-c" && w.ActiveTab!.Name == "tab-c", "なくなったリポジトリのタブは飛ばし、表示中のタブは変わらない");
    });

    await Case("日時がおかしいコミット", async () =>
    {
        w = await Restart(w);
        var g = Small("bad-date");
        g.Write("b.txt", "2"); g.Git("add", "-A");
        g.Git("commit", "-q", "--date=@99999999999999 +0000", "-m", "日時が範囲の外");
        await Open(w, g);
        Check(Texts(w).Contains("日時が範囲の外") && Texts(w).Contains("bad-date のコミット"), "履歴に、ほかのコミットと一緒に出る");
        ClickAt(w, CommitRow(w, "日時が範囲の外"));
        await Idle(w);
        Check(Texts(w).Any(t => t.StartsWith("9999/12/31 ", StringComparison.Ordinal) && t.Length == 19) && Texts(w).Contains("変更されたファイル (1)"), "詳細が出る");
        Shot(w, "bad-date");
        w = await Restart(w, keep: true);
        Check(Names(w) == "bad-date" && Texts(w).Contains("日時が範囲の外"), "起動し直しても、前回のタブで開ける");
    });

    await Case("予期しないエラー", async () =>
    {
        w = await Restart(w);
        await Open(w, Small("unexpected"));
        // アプリのハンドラーのあとに呼ばれる。アプリが処理済みにしたかを数えて、テストは続ける
        int seen = 0, handled = 0;
        void Observe(object sender, DispatcherUnhandledExceptionEventArgs e) { seen++; if (e.Handled) handled++; e.Handled = true; }
        async Task<bool> Throw(Action fail, int times = 1)
        {
            (seen, handled) = (0, 0);
            for (int i = 0; i < times; i++) Dispatcher.UIThread.Post(fail);
            await Until(() => seen >= times, "例外が届く");
            await Task.Delay(50);
            return handled == seen;
        }
        async Task CloseError() { (await NextDialog(w)).Accept(); await Idle(w); }
        // 閉じるとウィンドウに戻って読み直すので、その失敗で出たものも閉じる。閉じた数を返す
        async Task<int> CloseErrors()
        {
            int n = 0;
            for (; n < 6 && w.OwnedWindows.Count > 0; n++)
            {
                (await NextDialog(w)).Accept();
                await Task.Delay(100);
                await Until(() => w.IsIdle, "読み直しが終わる");
                await Task.Delay(50);
            }
            return n;
        }
        // 投げる場所が違えば、別のエラー
        Action a = () => throw new InvalidOperationException("エラー A"), b = () => throw new InvalidOperationException("エラー B"), c = () => throw new InvalidOperationException("エラー C");
        var log = Path.Combine(Settings.Dir, "error.log");
        int Logged(string message) => File.Exists(log) ? File.ReadAllText(log).Split("InvalidOperationException: " + message).Length - 1 : 0;
        Dispatcher.UIThread.UnhandledException += Observe;
        LinuxApp.ErrorOwner = w;
        try
        {
            Check(!await Throw(a) && w.OwnedWindows.Count == 0 && Logged("エラー A") == 0, "自動テストでは隠さない");
            AppEnv.TestMode = false;
            Check(await Throw(a) && w.OwnedWindows.Count == 1, "ふだんは、止まらずにダイアログで知らせる");
            var d = await NextDialog(w);
            Shot(d, "unexpected-error");
            Check(await Throw(b) && w.OwnedWindows.Count == 1 && Texts(d).Contains("予期しないエラー") && Texts(d).Contains("エラー A"), "続けて別のエラーが起きても、ダイアログは 1 つだけ");
            await CloseError();
            Check(await Throw(a, times: 3) && w.OwnedWindows.Count == 0 && Logged("エラー A") == 1, "閉じた直後の同じエラーは、知らせず、記録も増やさない");
            Check(await Throw(b) && w.OwnedWindows.Count == 1, "まだ知らせていないエラーは、閉じた直後でも知らせる");
            await CloseError();
            Check(await Throw(a) && await Throw(b) && await Throw(a) && w.OwnedWindows.Count == 0, "2 種類のエラーが交互に起き続けても、閉じるたびに出ない");
            var quiet = LinuxApp.ErrorQuietTime;
            LinuxApp.ErrorQuietTime = TimeSpan.Zero;
            Action again = () => throw new InvalidOperationException("エラー D");
            Check(await Throw(again) && w.OwnedWindows.Count == 1, "時間がたったあとのエラーを知らせる");
            await CloseError();
            Check(await Throw(again) && w.OwnedWindows.Count == 1 && Logged("エラー D") == 2, "時間がたてば、同じエラーでもまた知らせる");
            LinuxApp.ErrorQuietTime = quiet;
            await CloseError();
            LinuxApp.ErrorOwner = null;
            Check(await Throw(c) && w.OwnedWindows.Count == 0 && Logged("エラー C") == 1, "ウィンドウがなければ記録だけ");
            LinuxApp.ErrorOwner = w;

            var same = new InvalidOperationException("同じオブジェクト") { Data = { ["note"] = "残す" } };
            Check(await Throw(() => throw same, times: 2) && same.Data.Contains("note"), "同じ例外のオブジェクトが 2 回届いても止まらない");
            await CloseError();

            // 読み直しが毎回失敗する。待っていた側が違えばスタックも違うので、最初の操作と、閉じて戻ったときの読み直しの 2 回まで
            var view = w.ActiveTab!.View!;
            void Broken() => throw new InvalidOperationException("読み直せない");
            view.HeaderChanged += Broken;
            Check(await Throw(async () => await view.RefreshAllAsync()) && w.OwnedWindows.Count == 1, "読み直しの失敗を知らせる");
            int closed = await CloseErrors();
            Check(closed is 1 or 2 && Logged("読み直せない") == closed, $"閉じたあとの読み直しが失敗し続けても、ダイアログと記録を繰り返さない ({closed} 回)");
            Check(await Throw(async () => await view.RefreshAllAsync(), times: 2) && await CloseErrors() is 1 or 2, "1 つの読み直しを 2 か所で待っていても止まらない");
            view.HeaderChanged -= Broken;
            // もう投げられた失敗が、ハンドラーを戻したあとに届かないように
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.SystemIdle);
        }
        finally
        {
            AppEnv.TestMode = true;
            LinuxApp.ErrorOwner = null;
            Dispatcher.UIThread.UnhandledException -= Observe;
        }
        await Open(w, Small("unexpected-after"));
        Check(Texts(w).Contains("unexpected-after のコミット"), "そのあとも操作を続けられる");

        // 最初の読み込みに失敗したタブは、次に表示したときに読み直す
        var first = new RepoView(w, w.ActiveTab!.View!.Repo);
        int failures = 1;
        first.HeaderChanged += () => { if (failures-- > 0) throw new InvalidOperationException("最初だけ失敗"); };
        async Task<bool> Loads() { try { await first.EnsureInitializedAsync(); return true; } catch (InvalidOperationException) { return false; } }
        Check(!await Loads() && await Loads(), "最初の読み込みに失敗しても、次は読み直せる");
        first.Dispose();
    });

    await Case("前回のタブを戻す途中のエラー", async () =>
    {
        w = await Restart(w);
        await Open(w, Small("broken-a"));
        await Open(w, Small("broken-b"));
        string Saved()
        {
            Edamichi.Linux.Program.ReloadSettings();
            return string.Join(" ", Edamichi.Linux.Program.AppSettings.OpenTabs!.Select(Path.GetFileName));
        }
        void SetGroups(List<TabGroupSetting>? groups)
        {
            Edamichi.Linux.Program.ReloadSettings();
            Edamichi.Linux.Program.AppSettings.TabGroups = groups!;
            Edamichi.Linux.Program.AppSettings.Save();
        }
        int errors = 0;
        void Observe(object sender, DispatcherUnhandledExceptionEventArgs e) { errors++; e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Observe;
        try
        {
            w.Close();
            SetGroups(null);   // 壊れた設定ファイル
            w = new MainWindow();
            w.Show();
            await Until(() => errors > 0, "戻す途中でエラーになる");
            await Idle(w);
            await Open(w, Small("broken-c"));
            await Open(w, Small("broken-d"));
            Check(Names(w) == "broken-c broken-d" && errors == 1, $"ほかのリポジトリは開けて、エラーを繰り返さない ({Names(w)}, {errors} 回)");
            w.Close();
            Check(Saved() == "broken-a broken-b", $"閉じても、保存したタブを上書きしない ({Saved()})");
            SetGroups(new());
            w = new MainWindow();
            w.Show();
            await Idle(w);
            Check(Names(w) == "broken-a broken-b" && errors == 1, $"設定が直れば、前回のタブが戻る ({Names(w)})");
        }
        finally
        {
            Edamichi.Linux.Program.AppSettings.TabGroups ??= new();
            Dispatcher.UIThread.UnhandledException -= Observe;
        }
    });

    await Case("git を使えないときの起動", async () =>
    {
        w = await Restart(w);
        var (a, b, c) = (Small("nogit-a"), Small("nogit-b"), Small("nogit-c"));
        await Open(w, a);
        await Open(w, b);
        int Saved() => Edamichi.Linux.Program.AppSettings.OpenTabs!.Count(p => p.Length > 0);
        async Task<Dialog> StartWithoutGit()
        {
            GitRunner.GitExe = "git-is-broken";
            w.Close();
            Edamichi.Linux.Program.ReloadSettings();
            w = new MainWindow();
            w.Show();
            return await NextDialog(w);
        }
        try
        {
            var d = await StartWithoutGit();
            Shot(d, "git-missing");
            Check(Texts(d).Any(t => t.Contains("前回のタブは残してあります")), "git を使えないことを知らせる");
            d.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle(w);
            PressKey(w, Key.T, Primary());
            Edamichi.Linux.Program.ReloadSettings();
            Check(Saved() == 2, "保存したタブを空で上書きしない");
            GitRunner.GitExe = "git";
            await Open(w, c);
            Check(Names(w) == "nogit-a nogit-b nogit-c" && Saved() == 3, "git が直ってからリポジトリを開くと、前回のタブも戻る: " + Names(w));

            d = await StartWithoutGit();
            GitRunner.GitExe = "git";
            d.Accept();
            await Idle(w);
            Check(Names(w) == "nogit-a nogit-b nogit-c", "「もう一度試す」で戻る: " + Names(w));
        }
        finally { GitRunner.GitExe = "git"; }
    });

    await Case("カレントフォルダの git などを動かさない", async () =>
    {
        if (OperatingSystem.IsWindows()) return;   // 実行権限を使うので (Windows の分は Edamichi.SelfTest)
        w = await Restart(w);
        var (a, b) = (Small("cwd-a"), Small("cwd-b"));
        var bin = Directory.CreateDirectory(Path.Combine(work, "cwd-bin")).FullName;
        static void Tool(string path, UnixFileMode mode)
        {
            File.WriteAllText(path, "#!/bin/sh\necho planted\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
        }
        const UnixFileMode Rw = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        foreach (var n in new[] { "git", "gh", "open", "xdg-open" }) Tool(a.Full(n), Rw | UnixFileMode.UserExecute);
        Tool(Path.Combine(bin, "git"), Rw);
        // 切れたリンクも、実行できないものとして飛ばす
        var gone = Directory.CreateDirectory(Path.Combine(work, "cwd-gone")).FullName;
        File.CreateSymbolicLink(Path.Combine(gone, "git"), Path.Combine(gone, "none"));
        var (path, dir) = (Environment.GetEnvironmentVariable("PATH"), Environment.CurrentDirectory);
        try
        {
            Environment.CurrentDirectory = a.Root;
            Environment.SetEnvironmentVariable("PATH", gone + ":" + bin);
            _ = w.OpenFromOsAsync(a.Root);
            var d = await NextDialog(w);
            Check(Texts(d).Any(t => t.Contains("git を使えません")), "PATH に実行できる git がなければ、カレントフォルダのものは使わず、git がないと知らせる");
            d.Close();
            await Idle(w);
            Environment.SetEnvironmentVariable("PATH", gone + ":" + bin + ":" + path);
            await Open(w, a);
            await Open(w, b);
            Check(Names(w) == "cwd-a cwd-b" && Texts(w).Contains("cwd-b のコミット"), "あとから PATH に入った git で開く: " + Names(w));

            // ファイルや URL を開くコマンド (Avalonia が名前だけで起動する) も、リポジトリの中のものにならないように
            Edamichi.Linux.Program.LeaveStartupFolder();
            Check(!File.Exists("open") && !File.Exists("xdg-open"), "起動したフォルダをカレントフォルダのままにしない");
        }
        finally
        {
            Environment.CurrentDirectory = dir;
            Environment.SetEnvironmentVariable("PATH", path);
        }
    });

    await Case("タブ: 並べ替え・ピン留め・グループ", async () =>
    {
        w = await Restart(w);
        foreach (var n in new[] { "g1", "g2", "g3", "g4" }) await Open(w, Small(n));
        Drag(w, w.TabBarForTest.BodyOf(w.Tabs[3])!, w.TabBarForTest.BodyOf(w.Tabs[0])!, 0.2);
        Check(Names(w) == "g4 g1 g2 g3", "ドラッグで並べ替え");
        await TabMenu(w, 3, "ピン留め");
        Check(Names(w) == "g3 g4 g1 g2" && w.Tabs[0].IsPinned, "ピン留めすると左端に移る");
        Drag(w, w.TabBarForTest.BodyOf(w.Tabs[3])!, w.TabBarForTest.BodyOf(w.Tabs[0])!, 0.2);
        Check(Names(w) == "g3 g2 g4 g1" && !w.Tabs[1].IsPinned, "ピン留めしたタブの左には動かせない");

        // Ctrl + クリックで 2 つ選んで、グループにする
        ClickAt(w, w.TabBarForTest.BodyOf(w.Tabs[1])!);
        ClickAt(w, w.TabBarForTest.BodyOf(w.Tabs[3])!, MacIntegration.IsMac ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await TabMenu(w, 3, "新しいグループに追加 (2 タブ)");
        await Until(() => MainWindow.LastGroupEditor?.IsEffectivelyVisible == true, "グループの名前を付ける画面が開く");
        var edit = MainWindow.LastGroupEditor!;
        edit.GetVisualDescendants().OfType<TextBox>().First().Text = "仕事";
        Click(edit.GetVisualDescendants().OfType<Button>().First(x => x.Tag as string == "green"));
        edit.GetVisualDescendants().OfType<TextBox>().First().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Until(() => Texts(w.TabBarForTest).Contains("仕事"), "グループの名前が出る");
        var g = w.Tabs[1].Group!;
        Check(Names(w) == "g3 g2 g1 g4" && w.Tabs[2].Group == g && w.Tabs[3].Group == null && g.Color == "green", "選んだタブをグループにまとめる");
        Shot(w, "tab-group");

        ClickAt(w, w.TabBarForTest.ChipOf(g)!);
        Check(g.Collapsed && w.ActiveTab!.Name == "g4", "ラベルを押すと折りたたみ、表示中のタブはグループの外へ移る");
        w = await Restart(w, keep: true);
        g = w.Tabs[1].Group!;
        Check(Names(w) == "g3 g2 g1 g4" && g is { Name: "仕事", Color: "green", Collapsed: true } && w.Tabs[2].Group == g && w.Tabs[0].IsPinned && w.ActiveTab!.Name == "g4", "起動し直すと、グループ・折りたたみ・ピン留めが戻る");
        ClickAt(w, w.TabBarForTest.ChipOf(g)!);
        Check(!g.Collapsed, "もう一度押すと開く");
        Drag(w, w.TabBarForTest.BodyOf(w.Tabs[3])!, w.TabBarForTest.BodyOf(w.Tabs[2])!, 0.2);
        Check(Names(w) == "g3 g2 g4 g1" && w.Tabs[2].Group == g, "グループの中に落とすと、グループに入る");
        await TabMenu(w, 2, "グループから外す");
        Check(w.Tabs.Single(t => t.Name == "g4").Group == null && w.Tabs.Count(t => t.Group == g) == 2, "グループから外す");

        // グループを閉じて、開き直す
        w.TabBarForTest.ChipOf(g)!.RaiseEvent(new ContextRequestedEventArgs());
        await Until(() => MainWindow.LastGroupEditor != edit && MainWindow.LastGroupEditor?.IsEffectivelyVisible == true, "グループの編集が開く");
        Click(Buttons(MainWindow.LastGroupEditor!, "グループを閉じる").Single());
        await Idle(w);
        Check(Names(w) == "g3 g4" && w.TabBarForTest.ClosedGroupsButton.IsVisible, "グループを閉じる");
        Click(w.TabBarForTest.ClosedGroupsButton);
        await Task.Delay(20);
        await Choose("仕事");
        await Until(() => w.Tabs.Count == 4 && w.IsIdle, "グループを開き直す");
        Check(Names(w) == "g3 g4 g2 g1" && w.Tabs[2].Group is { Name: "仕事" } && w.ActiveTab!.Name == "g2" && !w.TabBarForTest.ClosedGroupsButton.IsVisible, "閉じたグループを開き直す");

        await TabMenu(w, 1, "ほかのタブを閉じる");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(Names(w) == "g3 g4", "ほかのタブを閉じても、ピン留めしたタブは残る");
        for (int i = 0; i < 14; i++) await w.OpenFromOsAsync(Small("many-tabs-" + i).Root);
        await Idle(w);
        var last = w.TabBarForTest.BodyOf(w.ActiveTab!)!;
        double right = last.TranslatePoint(new Point(last.Bounds.Width, 0), w)!.Value.X;
        Check(right <= w.ClientSize.Width - 60, "収まらないときはスクロールし、選んだタブが見える");
        Shot(w, "tabs-overflow");
    });

    await Case("設定", async () =>
    {
        var g = NewRepo("settings", remote: true);
        g.Write("src/a.txt", "1"); g.Commit("設定のテスト"); g.Git("push", "-q", "-u", "origin", "main");
        g.Write("src/a.txt", "2"); g.Git("add", "-A");
        w = await Restart(w);
        await Open(w, g, changes: true);
        Check(Box(w, "コミットメッセージ (概要)").TranslatePoint(default, w)!.Value.X > 400, "コミット欄は差分の下 (既定)");
        Box(w, "コミットメッセージ (概要)").Text = "書きかけの概要";

        var d = await OpenSettings();
        Shot(d, "settings");
        Radio(d, "ライト"); Radio(d, "ファイル一覧の下"); Radio(d, "リポジトリのルートからのパス"); Radio(d, "Enter で送信");
        Click(Buttons(d, "フェッチ・プル").First());
        await Task.Delay(30);
        Shot(d, "settings-fetch");
        d.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle(w);
        var s = Edamichi.Linux.Program.AppSettings;
        Check(s is { Theme: "Dark", EnterToSend: false, CommitBoxBelowDiff: true, FilePathMode: "name" }, "キャンセルすると変えない");

        d = await OpenSettings();
        Radio(d, "ファイル一覧の下"); Radio(d, "リポジトリのルートからのパス"); Radio(d, "Enter で送信");
        d.Accept();
        await Idle(w);
        Check(Box(w, "コミットメッセージ (概要)").TranslatePoint(default, w)!.Value.X < 400 && Texts(w).Contains("src/"), "コミット欄の位置とファイルの表示がすぐに変わる");
        d = await OpenSettings();
        Radio(d, "ライト"); d.Accept();
        await Idle(w);
        Check(Palette.Light && Box(w, "コミットメッセージ (概要)").Text == "書きかけの概要", "ライトテーマに変えても、画面と書きかけは引き継ぐ");
        Shot(w, "light-changes");
        await Open(w, g);
        Shot(w, "light-history");
        await Open(w, g, changes: true);
        d = await OpenSettings();
        Radio(d, "English"); d.Accept();
        await Idle(w);
        Check(Loc.English && Texts(w).Contains("Local Changes") | Texts(w).Contains("Local changes") && !Texts(w).Contains("ローカル変更"), "再起動しないで英語になる");
        Shot(w, "english");
        await Until(() => w.IsIdle, "読み直し");
        d = await OpenSettings();
        Radio(d, "日本語"); d.Accept();
        await Idle(w);
        Edamichi.Linux.Program.ReloadSettings();
        s = Edamichi.Linux.Program.AppSettings;
        Check(s is { Theme: "Light", EnterToSend: true, CommitBoxBelowDiff: false, FilePathMode: "full", Language: "ja" }, "設定を保存する");

        // Enter で送信
        var summary = Box(w, "コミットメッセージ (概要)");
        summary.Text = "Enter でコミット";
        summary.Focus();
        PressKey(w, Key.Enter, KeyModifiers.None);
        await Until(() => w.IsIdle && g.Git("log", "-1", "--format=%s").Trim() == "Enter でコミット", "Enter で送信の設定なら、概要の Enter でコミットする");

        // 自動フェッチ: ほかの人がプッシュした分が ↓ に出る
        var other = new TestRepo(Path.Combine(work, "settings-other"));
        other.Git("clone", "-q", g.Root + ".git", ".");
        other.Write("b.txt", "x"); other.Commit("ほかの人"); other.Git("push", "-q");
        await w.ActiveTab!.View!.AutoFetchAsync();
        Check(Texts(w).Any(t => t.Contains("↓1")) && Texts(w).Any(t => t.StartsWith("✓ 自動フェッチ origin/main", StringComparison.Ordinal)), "自動フェッチで、プルできる数が出る");
        d = await OpenSettings();
        Radio(d, "ダーク"); d.Accept();
        await Idle(w);
        Check(!Palette.Light, "ダークテーマに戻す");

        async Task<Dialog> OpenSettings()
        {
            Click(w.TabBarForTest.SettingsButton);
            return await NextDialog(w);
        }
    });

    await Case("クイック起動", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("quick");
        g.Write("a.txt", "1"); g.Commit("最初"); g.Git("branch", "feature/x"); g.Git("branch", "fix"); g.Git("tag", "v1");
        var other = Small("quick-other");
        await Open(w, other); await Open(w, g);
        var quick = w.QuickForTest;
        PressKey(w, Key.P, Primary());
        await Until(() => quick.IsVisible, "Ctrl+P で開く");
        Check(!quick.Rows.Any(r => r.Item?.Group is "コミット" or "タグ"), "入力が空のうちは、コミットとタグを出さない");
        quick.Query.Text = "feature";
        await Task.Delay(30);
        Check(quick.Rows[1].Item is { Group: "ブランチ", Title: "feature/x" }, "ブランチが先頭に出る");
        Shot(w, "quick");
        quick.Query.Focus();
        PressKey(w, Key.Enter, KeyModifiers.None);
        await Until(() => !quick.IsVisible && w.IsIdle && g.Git("branch", "--show-current").Trim() == "feature/x", "Enter でチェックアウト");
        await Idle(w);
        PressKey(w, Key.P, Primary());
        quick.Query.Text = "> fetch";
        await Task.Delay(30);
        Check(quick.Rows.Where(r => !r.IsHeader).All(r => r.Item!.IsCommand) && quick.Rows.Any(r => r.Item?.Title == "フェッチ"), "> でコマンドだけになり、英語でも見つかる");
        quick.Query.Text = "quick-other";
        await Task.Delay(30);
        quick.Query.Focus();
        PressKey(w, Key.Down, KeyModifiers.None);
        PressKey(w, Key.Up, KeyModifiers.None);
        PressKey(w, Key.Enter, KeyModifiers.None);
        await Until(() => w.ActiveTab!.Name == "quick-other", "開いているタブへ移る");
        PressKey(w, Key.P, Primary());
        quick.Query.Focus();
        PressKey(w, Key.Escape, KeyModifiers.None);
        Check(!quick.IsVisible, "Esc で閉じる");
        PressKey(w, Key.F1, KeyModifiers.None);
        var d = await NextDialog(w);
        Check(Texts(d).Contains("クイック起動"), "F1 でショートカットの一覧");
        Shot(d, "shortcuts");
        d.Accept();
        await Idle(w);
    });

    await Case("リポジトリのフォルダ", async () =>
    {
        w = await Restart(w);
        var root = Path.Combine(work, "folders");
        foreach (var name in new[] { "api", Path.Combine("group", "web"), Path.Combine("group", "worker") }) Small(Path.Combine("folders", name));
        Edamichi.Linux.Program.AppSettings.RepoFolders = new() { root };
        w = await Restart(w);
        var f = w.FoldersForTest;
        await Until(() => f.Rows.Count() == 5, "登録したフォルダの中を探して、階層のまま出す");
        Check(string.Join(" ", f.Rows.Skip(1).Select(r => r.Name)) == "group web worker api", "フォルダが先、名前の順");
        Shot(w, "folders");
        f.Filter.Text = "wo";
        await Task.Delay(30);
        Check(f.Rows.Count(r => r.IsRepo) == 1, "名前で絞り込む");
        f.Filter.Focus();
        PressKey(w, Key.Enter, KeyModifiers.None);
        await Until(() => w.ActiveTab?.Name == "worker", "Enter で開く");
        await Idle(w);
        PressKey(w, Key.P, Primary());
        w.QuickForTest.Query.Text = "web";
        await Task.Delay(30);
        Check(w.QuickForTest.Rows.Any(r => r.Item is { Group: "フォルダのリポジトリ", Title: "web" }), "クイック起動にも出る");
        w.QuickForTest.Close();
        Click(w.TabBarForTest.SettingsButton);
        var d = await NextDialog(w);
        Click(Buttons(d, "リポジトリのフォルダ").First());
        await Task.Delay(50);
        Shot(d, "settings-folders");
        Click(Buttons(d, "外す")[0]);
        d.Accept();
        await Idle(w);
        Check(Edamichi.Linux.Program.AppSettings.RepoFolders.Count == 0 && Directory.Exists(root), "設定で一覧から外しても、フォルダは消えない");
    });

    await Case("クローンと初期化", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("clone-src", remote: true);
        g.Write("a.txt", "1"); g.Commit("1"); g.Git("push", "-q", "origin", "main");
        var dest = Path.Combine(work, "clones");
        Directory.CreateDirectory(Path.Combine(dest, "full")); File.WriteAllText(Path.Combine(dest, "full", "x"), "");
        _ = w.CloneAsync();
        var d = await NextDialog(w);
        var boxes = d.GetVisualDescendants().OfType<TextBox>().ToList();
        boxes[0].Text = g.Root + ".git"; boxes[1].Text = dest;
        await Task.Delay(30);
        Check(boxes[2].Text == Path.GetFileName(g.Root), "フォルダ名を URL から決める");
        boxes[2].Text = "full"; d.Accept();
        Check(d.IsVisible, "空でないフォルダにはクローンしない");
        Shot(d, "clone");
        boxes[2].Text = "copy"; d.Accept();
        await Until(() => w.ActiveTab?.Name == "copy" && w.IsIdle, "クローンして開く");
        Check(File.Exists(Path.Combine(dest, "copy", "a.txt")), "中身がある");

        var plain = Path.Combine(work, "plain");
        Directory.CreateDirectory(plain); File.WriteAllText(Path.Combine(plain, "memo.txt"), "x");
        _ = w.OpenFromOsAsync(plain);
        d = await NextDialog(w);
        foreach (var c in d.GetVisualDescendants().OfType<CheckBox>()) c.IsChecked = false;   // テンプレートの取得は通信が要る
        Shot(d, "init");
        d.Accept();
        await Until(() => w.ActiveTab?.Name == "plain" && w.IsIdle, "初期化して開く");
        Check(Directory.Exists(Path.Combine(plain, ".git")) && File.Exists(Path.Combine(plain, "memo.txt")), "初期化しても、中のファイルはそのまま");
    });

    // ---------------------------------------------------------------- ワークツリー・サブモジュール・リモートとのやり取り

    await Case("ワークツリー", async () =>
    {
        w = await Restart(w);
        var g = Small("wt");
        g.Git("branch", "side");
        await Open(w, g);
        await MenuClick(SideRow(w, "side"), "このブランチのワークツリーを追加…");
        var d = await NextDialog(w);
        Shot(d, "worktree-add");
        var dir = Path.GetFullPath(d.GetVisualDescendants().OfType<TextBox>().Last(b => b.IsEffectivelyVisible).Text!);
        d.Accept();
        await Until(() => w.Tabs.Count == 2 && w.Active?.View?.CurrentBranch == "side", "追加したワークツリーがタブで開く");
        await Idle(w);
        Check(Directory.Exists(dir) && Texts(w).Contains("wt (メイン)"), "ワークツリーを追加して、タブで開く");
        Shot(w, "worktree-tab");
        // 元のリポジトリから、チェックアウト中のブランチへ切り替えようとする
        await Open(w, g);
        await MenuClick(SideRow(w, "side"), "チェックアウト");
        d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("チェックアウト中のため")), "ほかのワークツリーで使っているブランチは、そのワークツリーを開くか聞く");
        d.Close(false);
        await Idle(w);
        // 変更が残っていると削除は止まり、強制なら消せる
        File.WriteAllText(Path.Combine(dir, "new.txt"), "x");
        await MenuClick(SideRow(w, Path.GetFileName(dir)), "削除…");
        (await NextDialog(w)).Accept();
        await Until(() => w.OwnedWindows.OfType<Dialog>().Any(x => Texts(x).Any(t => t.Contains("失敗しました"))), "削除が止まる");
        w.OwnedWindows.OfType<Dialog>().First().Close(false);
        await Idle(w);
        Check(Directory.Exists(dir) && w.Tabs.Count == 2, "変更があると削除しない");
        await MenuClick(SideRow(w, Path.GetFileName(dir)), "削除…");
        d = await NextDialog(w);
        d.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
        d.Accept();
        await Idle(w);
        Check(!Directory.Exists(dir) && w.Tabs.Count == 1, "強制で削除すると、タブも閉じる");
    });

    await Case("サブモジュールと入れ子のリポジトリ", async () =>
    {
        w = await Restart(w);
        var lib = Small("lib");
        var g = Small("parent");
        g.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", lib.Root, "mods/lib");
        g.Commit("サブモジュール");
        var inner = new TestRepo(g.Full("mods/lib"));
        inner.Write("a.txt", "2");
        var nested = new TestRepo(g.Full("nested"));
        nested.Git("init", "-q", "-b", "main");
        nested.Write("n.txt", "1"); nested.Commit("n");
        await Open(w, g, changes: true);
        Check(Texts(w).Contains("mods/lib") && Texts(w).Contains("Git リポジトリ"), "サイドバーと変更の一覧に出る");
        Shot(w, "submodule");
        await Until(() => Buttons(w, "ハンクをステージ").Count == 1, "中のファイルの差分が出る");
        await Press(w, "ハンクをステージ");
        await Idle(w);
        Check(inner.Git("status", "--porcelain").Trim() == "M  a.txt", "中のファイルのハンクは、サブモジュールでステージする");
        inner.Git("reset", "-q");
        await w.ActiveTab!.View!.RefreshAllAsync();
        await Idle(w);
        await Press(w, "すべてステージ ↓");
        await Idle(w);
        Check(inner.Git("diff", "--cached", "--name-only").Trim() == "a.txt" && !g.Git("diff", "--cached", "--name-only").Contains("nested"), "中の変更はサブモジュールでステージし、入れ子のリポジトリは含めない");
        Box(w, "コミットメッセージ (概要)").Text = "lib を直す";
        await Press(w, "コミット (1)");
        await Idle(w);
        Check(inner.Git("log", "-1", "--format=%s").Trim() == "lib を直す" && g.Git("log", "-1", "--format=%s").Trim() == "サブモジュール", "サブモジュールのリポジトリにコミットする");
        await Press(w, "記録をステージ");
        await Idle(w);
        Check(g.Git("diff", "--cached", "--name-only").Trim() == "mods/lib", "親の記録をステージする");
        await MenuClick(ChangeRow(w, "nested"), "サブモジュールとして登録…");
        var d = await NextDialog(w);
        d.GetVisualDescendants().OfType<TextBox>().First().Text = lib.Root;
        d.Accept();
        await Idle(w);
        Check(File.ReadAllText(g.Full(".gitmodules")).Contains("nested"), "入れ子のリポジトリをサブモジュールとして登録する");
    });

    await Case("プッシュとプル", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("sync", remote: true);
        g.Write("a.txt", "1"); g.Write("b.txt", "1"); g.Commit("1");
        await Open(w, g);
        await Press(w, "プッシュ");
        var d = await NextDialog(w);
        Shot(d, "push");
        d.Accept();
        await Idle(w);
        Check(g.Git("rev-parse", "origin/main").Trim() == g.Head() && g.Git("rev-parse", "--abbrev-ref", "@{u}").Trim() == "origin/main", "最初のプッシュで上流を設定する");
        // 強制プッシュは、もう一度確認する
        g.Git("commit", "-q", "--amend", "-m", "1 改");
        await w.Active!.View!.RefreshAllAsync();
        await Press(w, "プッシュ");
        d = await NextDialog(w);
        d.GetVisualDescendants().OfType<CheckBox>().Last().IsChecked = true;
        d.Accept();
        (await NextDialogOf(d)).Accept();
        await Idle(w);
        Check(g.Git("ls-remote", "origin", "main").StartsWith(g.Head(), StringComparison.Ordinal), "強制プッシュは確認してから");

        // コミットしていない変更が邪魔をするプル: スタッシュして、終わったら戻す
        var other = Clone(g, "sync-other");
        other.Write("a.txt", "2"); other.Commit("相手"); other.Git("push", "-q");
        g.Git("fetch", "-q");
        g.Write("a.txt", "1", "手元");
        await w.Active.View.RefreshAllAsync();
        await Press(w, "プル");
        d = await NextDialog(w);
        await Until(() => Texts(d).Any(t => t.Contains("このままではプルできない")), "プルが止まることを知らせる");
        await Until(() => Texts(d).Contains("スタッシュしてプルし、終わったら戻す"), "プルの前にどうするかを選べる");
        Shot(d, "pull-blocked");
        Radio(d, "コミットしてからプルする");
        d.Accept();
        await Task.Delay(30);
        Check(d.IsVisible, "メッセージがなければコミットしない");
        Radio(d, "スタッシュしてからプルする");
        d.Accept();
        // ダイアログが閉じたあとの続きは画面のスレッドに予約されるので、それが動いたところで見る (git の速さには左右されない)
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
        Check(Texts(w).Contains("スタッシュしています…"), "確定した直後から操作中になる (スタッシュの前の調べものの間も)");
        await Idle(w);
        Check(g.Git("log", "-1", "--format=%s").Trim() == "相手" && g.Git("stash", "list").Contains("プル前の変更") && Buttons(w, "変更を戻す").Count == 1, "スタッシュしてからプルする");
    });

    await Case("分岐の解決", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("diverge", remote: true);
        g.Write("a.txt", "1"); g.Commit("1"); g.Git("push", "-q", "-u", "origin", "main");
        var other = Clone(g, "diverge-other");
        other.Write("b.txt", "相手"); other.Commit("相手の変更"); other.Git("push", "-q");
        g.Write("c.txt", "手元"); g.Commit("手元の変更");
        g.Git("fetch", "-q");
        g.Write("a.txt", "書きかけ");
        await Open(w, g);
        var before = g.Head();
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        var d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("おすすめ")) && Texts(d).Contains("手元の変更") && Texts(d).Contains("相手の変更"), "両側のコミットとおすすめを出す");
        Shot(d, "divergence");
        d.Accept();
        await Until(() => Buttons(w, "元に戻す").Count > 0, "終わったら、元に戻すボタンが出る");
        await Idle(w);
        Check(g.Git("rev-list", "--count", "HEAD..origin/main").Trim() == "0" && g.Read("a.txt").Contains("書きかけ"), "取り込んで、書きかけの変更は残る");
        Shot(w, "divergence-done");
        await Press(w, "元に戻す");
        d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("いったんスタッシュしてから戻します")), "コミットしていない変更がどうなるかを知らせる");
        Shot(d, "divergence-undo");
        d.Accept();
        await Until(() => Texts(w).Any(t => t.StartsWith("✓ 退避したときの状態に戻しました", StringComparison.Ordinal)), "戻したことを知らせる");
        await Idle(w);
        Check(g.Head() == before, "実行前の状態に戻せる");
        Check(g.Read("a.txt").Contains("書きかけ") && g.Git("stash", "list").Trim().Split('\n').Length == 1 && Buttons(w, "退避した変更を戻す").Count == 0, "書きかけの変更は残り、スタッシュは「Edamichi 退避」だけになる");

        // あとから、サイドバーの「Edamichi 退避」で戻す
        g.Write("d.txt", "あと"); g.Git("add", "d.txt"); g.Git("commit", "-q", "-m", "あとのコミット", "--", "d.txt");
        await w.Active!.View!.RefreshAllAsync();
        await MenuClick(SideRow(w, g.Git("stash", "list", "--format=%gs").Trim()), "この状態にブランチを戻す… (main)");
        (await NextDialog(w)).Accept();
        await Until(() => Texts(w).Any(t => t.StartsWith("✓ 退避したときの状態に戻しました", StringComparison.Ordinal)), "戻したことを知らせる");
        await Idle(w);
        Check(g.Head() == before && g.Read("a.txt").Contains("書きかけ"), "「Edamichi 退避」のメニューから戻しても、書きかけの変更は残る");
    });

    await Case("分岐の解決 (元に戻すまでの変化)", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("undo-race", remote: true);
        g.Write("a.txt", "1"); g.Write("b.txt", "1"); g.Commit("1"); g.Git("push", "-q", "-u", "origin", "main");
        var other = Clone(g, "undo-race-other");
        other.Write("a.txt", "相手"); other.Commit("相手の変更"); other.Git("push", "-q");
        g.Write("c.txt", "手元"); g.Commit("手元の変更");
        g.Git("fetch", "-q");
        await Open(w, g);
        var view = w.Active!.View!;
        var before = g.Head();
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        var d = await NextDialog(w);
        Radio(d, "4. リモートに合わせる");
        d.Accept();
        await Until(() => Buttons(w, "元に戻す").Count > 0 && w.IsIdle, "元に戻すボタンが出る");
        // お知らせのボタンが残っているうちに、別のブランチに切り替わった
        g.Git("checkout", "-q", "-b", "feature"); g.Write("f.txt", "f"); g.Commit("feature だけのコミット");
        var feature = g.Head();
        await view.RefreshAllAsync();
        await Press(w, "元に戻す");
        d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("main ではないため")), "解決したブランチと違うときは、理由を知らせて中止する");
        Shot(d, "divergence-undo-other-branch");
        d.Accept();
        await Idle(w);
        Check(g.Head() == feature, "ボタンから、別のブランチを戻さない");

        // メニューからの確認画面を出している間に切り替わった
        g.Git("checkout", "-q", "main");
        await view.RefreshAllAsync();
        var backup = g.Git("stash", "list", "--format=%gs").Trim();
        await MenuClick(SideRow(w, backup), "この状態にブランチを戻す… (main)");
        d = await NextDialog(w);
        g.Git("checkout", "-q", "feature");
        d.Accept();
        d = await NextDialog(w, d);
        Check(Texts(d).Any(t => t.Contains("何もせずに中止しました")), "確認画面を出したあとに切り替わったら、中止して知らせる");
        d.Close(false);
        await Idle(w);
        Check(g.Head() == feature, "確認画面のあとに切り替わったブランチを戻さない");

        // 戻したあとの読み直しの間に別の操作が始まると、退避した変更をすぐには取り出せない
        g.Git("checkout", "-q", "main"); g.Write("b.txt", "書きかけ");
        await view.RefreshAllAsync();
        await MenuClick(SideRow(w, backup), "この状態にブランチを戻す… (main)");
        (await NextDialog(w)).Accept();
        bool cutIn = false;
        for (var sw = Stopwatch.StartNew(); !cutIn && sw.ElapsedMilliseconds < 10000; await Task.Delay(1))
            if (g.Head() == before) await view.RunOp("割り込み", async () => { cutIn = true; await Task.Delay(1500); });
        Check(cutIn, "戻したあとの読み直しの間に、別の操作が始まる");
        await Until(() => Buttons(w, "退避した変更を戻す").Count == 1 && w.IsIdle, "取り出せなかった変更を戻すボタンが出る");
        Check(g.Head() == before && !g.Read("b.txt").Contains("書きかけ") && Texts(w).Any(t => t.Contains("コミットしていない変更はスタッシュに残っています")), "取り出せなかった変更がスタッシュにあることを知らせる");
        await Press(w, "退避した変更を戻す");
        await Idle(w);
        Check(g.Read("b.txt").Contains("書きかけ") && g.Git("stash", "list", "--format=%gs").Trim() == backup, "ボタンで、退避した変更を戻せる");

        // 取り出しを始めて失敗したときは、その理由だけを知らせる (同じボタンを押しても、また失敗する)
        g.Git("reset", "-q", "--hard", "origin/main"); g.Write("b.txt", "書きかけ"); g.Write("c.txt", "別のファイル");
        await view.RefreshAllAsync();
        await MenuClick(SideRow(w, backup), "この状態にブランチを戻す… (main)");
        d = await NextDialog(w);
        d.Accept();
        d = await NextDialog(w, d);
        Check(Texts(d).Any(t => t.Contains("中身はスタッシュに残っています")), "取り出せなかった理由を知らせる");
        d.Close(false);
        await Idle(w);
        Check(g.Head() == before && g.Read("b.txt").Contains("書きかけ") && Buttons(w, "退避した変更を戻す").Count == 0 && !Texts(w).Any(t => t.Contains("コミットしていない変更はスタッシュに残っています")),
            "取り出しに失敗したあとに、事実と違うお知らせやボタンを出さない");
    });

    await Case("分岐の解決 (コンフリクトから元に戻す)", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("diverge-undo", remote: true);
        g.Write("a.txt", "1"); g.Write("b.txt", "1"); g.Commit("1"); g.Git("push", "-q", "-u", "origin", "main");
        var other = Clone(g, "diverge-undo-other");
        other.Write("a.txt", "相手"); other.Commit("相手の変更"); other.Git("push", "-q");
        g.Write("a.txt", "手元"); g.Commit("手元の変更");
        g.Git("fetch", "-q");
        g.Write("b.txt", "書きかけ"); g.Write("new.txt", "新しい");
        await Open(w, g);
        var before = g.Head();
        // チェリーピックの途中で止まる: 書きかけの変更は、一時的にスタッシュしたまま
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        var d = await NextDialog(w);
        Radio(d, "3. 選んだコミットだけをリモートの上に載せ直す");
        d.Accept();
        await Until(() => Buttons(w, "元に戻す").Count > 0 && w.IsIdle, "止まったら、元に戻すボタンが出る");
        Check(g.Git("status", "--porcelain").Contains("UU a.txt") && Buttons(w, "退避した変更を戻す").Count == 1, "コンフリクトで止まる");
        await Press(w, "元に戻す");
        d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("途中の操作は中止し")), "途中の操作の編集が失われることを知らせる");
        Shot(d, "divergence-undo-conflict");
        d.Accept();
        await Until(() => Buttons(w, "退避した変更を戻す").Count == 1 && Buttons(w, "元に戻す").Count == 0 && w.IsIdle, "一時スタッシュを戻すボタンが出る");
        Check(g.Head() == before && g.Git("status", "--porcelain") == "", "チェリーピックを中止して、実行前のコミットに戻す");
        Shot(w, "divergence-undone");
        await Press(w, "退避した変更を戻す");
        await Until(() => File.Exists(g.Full("new.txt")), "スタッシュの変更が戻る");
        await Idle(w);
        Check(g.Read("b.txt").Contains("書きかけ") && g.Git("stash", "list").Trim().Split('\n').Length == 1, "一時的にスタッシュした変更も元どおりになる");

        // 退避した変更を戻すところでコンフリクト (進行中の操作はない)
        g.Git("reset", "-q", "--hard", "HEAD~1"); File.Delete(g.Full("new.txt"));
        g.Write("c.txt", "手元"); g.Commit("ぶつからない変更");
        g.Write("a.txt", "書きかけ"); g.Write("new.txt", "新しい");
        await w.Active!.View!.RefreshAllAsync();
        before = g.Head();
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        (await NextDialog(w)).Accept();
        await Until(() => Buttons(w, "元に戻す").Count > 0 && w.IsIdle, "止まったら、元に戻すボタンが出る");
        await Press(w, "元に戻す");
        d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("コンフリクトが残っているため、コミットしていない変更は失われます")), "コンフリクトの途中の変更が失われることを知らせる");
        d.Accept();
        await Until(() => Buttons(w, "退避した変更を戻す").Count == 1 && Buttons(w, "元に戻す").Count == 0 && w.IsIdle, "一時スタッシュを戻すボタンが出る");
        Check(g.Head() == before && g.Git("status", "--porcelain") == "", "実行前のコミットに戻す");
        await Press(w, "退避した変更を戻す");
        await Until(() => File.Exists(g.Full("new.txt")), "スタッシュの変更が戻る");
        await Idle(w);
        Check(g.Read("a.txt").Contains("書きかけ") && !g.Git("stash", "list").Contains("一時退避"), "退避した変更も元どおりになる");
    });

    await Case("分岐の解決 (止まったあとに、ほかで積まれたスタッシュ)", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("diverge-pop", remote: true);
        g.Write("a.txt", "1"); g.Write("b.txt", "1"); g.Commit("1"); g.Git("push", "-q", "-u", "origin", "main");
        var other = Clone(g, "diverge-pop-other");
        other.Write("a.txt", "相手"); other.Commit("相手の変更"); other.Git("push", "-q");
        g.Write("a.txt", "手元"); g.Commit("手元の変更");
        g.Git("fetch", "-q");
        g.Write("b.txt", "書きかけ");
        await Open(w, g);
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        var d = await NextDialog(w);
        Radio(d, "3. 選んだコミットだけをリモートの上に載せ直す");
        d.Accept();
        await Until(() => Buttons(w, "退避した変更を戻す").Count == 1 && w.IsIdle, "コンフリクトで止まり、退避した変更を戻すボタンが出る");
        g.Git("cherry-pick", "--abort");
        g.Write("b.txt", "別の変更"); g.Git("stash", "push", "-q", "-m", "あとから積んだもの");
        await w.Active!.View!.RefreshAllAsync();
        await Press(w, "退避した変更を戻す");
        await Until(() => g.Read("b.txt").Contains("書きかけ"), "一時的にスタッシュした変更が戻る");
        await Idle(w);
        var left = g.Git("stash", "list");
        Check(left.Contains("あとから積んだもの") && !left.Contains("一時退避"), "あとから積んだスタッシュは取り出さない");
    });

    await Case("分岐の解決 (画面を開いたあとの変化)", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("diverge-race", remote: true);
        g.Write("a.txt", "1"); g.Commit("1"); g.Git("push", "-q", "-u", "origin", "main");
        var other = Clone(g, "diverge-race-other");
        other.Write("a.txt", "相手"); other.Commit("相手の変更"); other.Git("push", "-q");
        g.Write("c.txt", "手元"); g.Commit("手元の変更");
        g.Git("fetch", "-q");
        await Open(w, g);
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        var d = await NextDialog(w);
        Radio(d, "4. リモートに合わせる");
        g.Git("checkout", "-q", "-b", "elsewhere");
        var before = g.Head();
        d.Accept();
        d = await NextDialog(w, d);
        Check(Texts(d).Any(t => t.Contains("開き直して")) && Buttons(d, "元に戻す").Count == 0, "ブランチが切り替わっていたら、中止して開き直してもらう");
        Shot(d, "divergence-changed");
        d.Close(false);
        await Idle(w);
        Check(g.Head() == before && g.Git("rev-parse", "main").Trim() == before && g.Git("stash", "list") == "", "どちらのブランチも変えない");

        // 開いたときは変更がなかったので「一時的にスタッシュ」は出ていない
        g.Git("checkout", "-q", "main");
        await w.Active!.View!.RefreshAllAsync();
        await MenuClick(SideRow(w, "main"), "分岐を解決…");
        d = await NextDialog(w);
        Radio(d, "4. リモートに合わせる");
        g.Write("a.txt", "書きかけ");
        d.Accept();
        d = await NextDialog(w, d);
        Check(Texts(d).Any(t => t.Contains("コミットしていない変更が上書きされるため中止しました")), "開いたあとの編集とぶつかるときは止まる");
        d.Close(false);
        await Idle(w);
        Check(g.Read("a.txt").Contains("書きかけ") && g.Head() == before, "編集は残る");
    });

    await Case("原因の分かる失敗の直し方", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("fixes", remote: true);
        // git は「From …」の URL から .git を省いて出すので、隣に同じ名前の作業フォルダがあると、そちらを指してしまう
        Directory.Move(g.Root + ".git", g.Root + "-remote");
        g.Git("remote", "set-url", "origin", g.Root + "-remote");
        g.Write("a.txt", "1"); g.Commit("1"); g.Git("tag", "v1"); g.Git("push", "-q", "-u", "origin", "main", "v1");
        g.Write("a.txt", "2"); g.Commit("2"); g.Git("tag", "-f", "v1"); g.Git("push", "-q");
        await Open(w, g);
        // 手元とリモートで、同じ名前のタグが別のコミットを指している
        await Press(w, "フェッチ");
        var d = await NextDialog(w);
        Check(Texts(d).Contains("タグが食い違っています"), "タグの食い違いを説明する");
        Shot(d, "tag-clobber");
        d.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
        d.Accept();
        await Idle(w);
        Check(g.Git("rev-parse", "v1").Trim() == g.Git("rev-parse", "HEAD~1").Trim() && g.Git("rev-parse", "v1-local").Trim() == g.Head(), "リモートのタグに置き換え、手元のタグは別の名前で残す");
        // 取り込み元が複数
        g.Git("push", "-q", "origin", "main:dev");
        g.Git("config", "--add", "branch.main.merge", "refs/heads/dev");
        await w.Active!.View!.RefreshAllAsync();
        await Press(w, "プル");
        d = await NextDialog(w);
        Check(Texts(d).Contains("プルの取り込み元が複数あります"), "取り込み元が複数あることを説明する");
        d.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = false;
        d.Accept();
        await Idle(w);
        Check(g.Git("config", "--get-all", "branch.main.merge").Trim() == "refs/heads/main", "1 つにする");
        // 遅れているときのプッシュ: 失敗の説明に、プルのボタンを付ける
        var other = Clone(g, "fixes-other");
        other.Write("b.txt", "1"); other.Commit("相手"); other.Git("push", "-q");
        g.Write("c.txt", "1"); g.Commit("手元");
        await w.Active.View.RefreshAllAsync();
        await Press(w, "プッシュ");
        (await NextDialog(w)).Accept();
        await Until(() => w.OwnedWindows.OfType<Dialog>().Any(x => Buttons(x, "プルする").Count > 0), "プルを勧める");
        d = w.OwnedWindows.OfType<Dialog>().First(x => Buttons(x, "プルする").Count > 0);
        Check(Buttons(d, "分岐を解決…").Count == 1, "プッシュできないときは、プルか分岐の解決を勧める");
        Shot(d, "push-rejected");
        d.Close(false);
        await Idle(w);
        // 大きなファイル: ステージする前に確かめる
        RepoView.LargeFileThreshold = 1000;
        try
        {
            g.Write("big.bin", new string('x', 2000));
            await Open(w, g, changes: true);
            await Press(w, "すべてステージ ↓");
            d = await NextDialog(w);
            Shot(d, "large-file");
            Radio(d, ".gitignore に追加 (ステージしない)");
            d.Accept();
            await Idle(w);
            Check(g.Read(".gitignore").Contains("/big.bin") && !g.Git("status", "--porcelain").Contains("big.bin"), "大きなファイルを無視する");
        }
        finally { RepoView.LargeFileThreshold = GitIgnore.GitHubWarn; }
    });

    // ---------------------------------------------------------------- コミット欄・一覧・差分

    await Case("コミットの修正とステージの省略・ドラッグ", async () =>
    {
        w = await Restart(w);
        var g = Small("commit");
        g.Write("a.txt", "2"); g.Write("b.txt", "1");
        await Open(w, g, changes: true);
        var (u, s) = (ChangeList(w, 0), ChangeList(w, 1));
        Drag(w, ChangeRow(w, "b.txt"), s, 0.5);
        await Idle(w);
        Check(g.Git("diff", "--cached", "--name-only").Trim() == "b.txt", "ドラッグでステージする");
        Drag(w, ChangeRow(w, "b.txt"), u, 0.5);
        await Idle(w);
        Check(g.Git("diff", "--cached", "--name-only").Trim() == "", "ドラッグでステージを解除する");
        var summary = Box(w, "コミットメッセージ (概要)");
        summary.Text = "まとめて";
        await Press(w, "コミット");
        (await NextDialog(w)).Accept();
        await Idle(w);
        Check(g.Git("log", "-1", "--format=%s").Trim() == "まとめて" && g.Git("status", "--porcelain").Trim() == "", "ステージがなければ、すべてステージしてコミットするか聞く");
        w.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsEffectivelyVisible && Texts(c).Contains("直前のコミットを修正 (アメンド)")).IsChecked = true;
        await Until(() => summary.Text == "まとめて", "直前のメッセージが入る");
        summary.Text = "直した";
        await Press(w, "アメンド");
        await Idle(w);
        Check(g.Git("log", "--format=%s").Trim() == "直した\ncommit のコミット", "直前のコミットを直す");
    });

    await Case("ツリー表示・左右の差分・検索・戻る", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("lists");
        g.Write("src/app/a.txt", "1", "2", "3"); g.Write("src/app/b.txt", "1"); g.Write("top.txt", "1"); g.Commit("最初");
        g.Write("src/app/a.txt", "1", "two", "3"); g.Write("src/app/b.txt", "2"); g.Write("top.txt", "2"); g.Commit("まとめて変更");
        g.Write("top.txt", "3"); g.Commit("三つ目");
        g.Write("src/app/a.txt", "1", "TWO", "3"); g.Write("src/app/b.txt", "3"); g.Write("top.txt", "4");
        var st = Edamichi.Linux.Program.AppSettings;
        try
        {
            st.FilePathMode = "tree";
            await Open(w, g, changes: true);
            var folder = ChangeRow(w, "src/app");
            Check(folder != null, "フォルダの行が出る");
            await Press(w, "左右");
            await Task.Delay(60);
            Check(st.DiffSideBySide, "左右の表示を覚える");
            ChangeList(w, 0).SelectedIndex = 1;
            await Task.Delay(150);
            Shot(w, "tree-side");
            ChangeList(w, 0).SelectedIndex = 0;
            await MenuClick(ChangeRow(w, "src/app"), "ステージ");
            await Idle(w);
            Check(g.Git("diff", "--cached", "--name-only").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2, "フォルダごとステージする");

            // 検索
            PressKey(w, Key.F, Primary());
            var box = Box(w, "検索 (件名・作者・SHA・ブランチ)");
            box.Text = "まとめ";
            await Until(() => Lists(w).First(l => l.IsEffectivelyVisible && l.Items.FirstOrDefault() is CommitInfo).ItemCount == 1, "一致するコミットだけになる");
            await Task.Delay(100);
            Shot(w, "search");
            box.Text = "";
            await Until(() => Lists(w).First(l => l.IsEffectivelyVisible && l.Items.FirstOrDefault() is CommitInfo).ItemCount == 3, "空にすると戻る");
            var commits = Lists(w).First(l => l.IsEffectivelyVisible && l.Items.FirstOrDefault() is CommitInfo);
            commits.SelectedIndex = 0;
            commits.SelectedIndex = 2;
            await Task.Delay(50);
            await w.Active!.View!.GoAsync(-1);
            Check(commits.SelectedIndex == 0, "戻ると、前に見たコミットになる");
            await w.Active.View.GoAsync(1);
            Check(commits.SelectedIndex == 2, "進むと元に戻る");
        }
        finally { st.FilePathMode = "name"; w.SetDiffSideBySide(false); }
    });

    await Case("ファイルの画面", async () =>
    {
        // 件数の表示より、行が並ぶほうが遅いことがある
        async Task<ListBoxItem> FirstFileRow()
        {
            ListBoxItem? Find() => w.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(i => i.IsEffectivelyVisible && i.DataContext is Edamichi.Views.FileNode);
            await Until(() => Find() != null, "ファイルの行が並ぶ");
            return Find()!;
        }
        w = await Restart(w);
        var g = NewRepo("files");
        g.Write("docs/guide.md", "# 手引き", "本文"); g.Write("a.txt", "古い"); g.Commit("1");
        g.Write("a.txt", "新しい"); g.Commit("2");
        g.Write("new.txt", "x");
        await Open(w, g);
        PressKey(w, Key.D5, Primary());
        await Until(() => Texts(w).Any(t => t.StartsWith("3 ファイル", StringComparison.Ordinal)), "作業フォルダのファイルが並ぶ");
        Box(w, "ファイル名で絞り込み").Text = "guide";
        await Until(() => Texts(w).Any(t => t.Contains("1 件が一致")), "絞り込む");
        ClickAt(w, await FirstFileRow());
        await Until(() => Texts(w).Contains("# 手引き"), "中身を表示する");
        Shot(w, "files");
        // コミットの時点のファイル
        await Open(w, g);
        await MenuClick(CommitRow(w, "1"), "この時点のファイルを表示");
        await Until(() => Buttons(w, "作業フォルダに戻る").Count == 1, "コミットの時点の表示になる");
        Box(w, "ファイル名で絞り込み").Text = "a.txt";
        await Until(() => Texts(w).Any(t => t.Contains("1 件が一致")), "絞り込む");
        ClickAt(w, await FirstFileRow());
        await Until(() => Texts(w).Contains("古い"), "その時点の中身を表示する");
        Check(true, "ファイルの一覧・絞り込み・コミットの時点の表示");
        await Press(w, "作業フォルダに戻る");
        await Until(() => Texts(w).Contains("新しい"), "作業フォルダの中身に戻る");
        Check(Buttons(w, "作業フォルダに戻る").Count == 0, "作業フォルダに戻る");
    });

    await Case(".gitignore", async () =>
    {
        w = await Restart(w);
        var g = NewRepo("ignore");
        g.Write("keep.txt", "1"); g.Write("old.log", "1"); g.Commit("1");
        g.Write("build/out.o", "1"); g.Write("x.log", "1"); g.Write("old.log", "2");
        await Open(w, g, changes: true);
        ClickAt(w, ChangeRow(w, "x.log"));
        await Task.Delay(30);
        await MenuClick(ChangeRow(w, "x.log"), ".gitignore に追加", "同じ拡張子のファイルすべて (*.log)");
        var d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("old.log")), "追跡中のファイルは、外すか確認する");
        d.Accept();
        await Idle(w);
        Check(g.Read(".gitignore").Trim() == "*.log" && g.Git("ls-files", "old.log").Trim() == "" && File.Exists(g.Full("old.log")), "追加して、追跡をやめる (ファイルは残る)");
        // エディタ
        await Press(w, "編集…");
        await Until(() => w.OwnedWindows.OfType<GitIgnoreWindow>().Any(), "エディタが開く");
        var ed = w.OwnedWindows.OfType<GitIgnoreWindow>().First();
        await Until(() => Texts(ed).Contains("*.log"), "パターンが並ぶ");
        Click(Buttons(ed, "新規…")[0]);
        d = await NextDialogOf(ed);
        var box = d.GetVisualDescendants().OfType<TextBox>().First();
        box.Text = "/bu";
        await Until(() => Texts(d).Contains("build/"), "パスの候補が出る");
        Shot(d, "ignore-pattern");
        d.Accept();
        Check(d.IsVisible == false, "パターンを入力する");
        await Until(() => Texts(ed).Contains("/bu"), "一覧に足される");
        ed.AddPaths(new[] { g.Full("build") });
        await Until(() => Texts(ed).Contains("/build/"), "フォルダのパスから足す");
        if (!OperatingSystem.IsWindows())   // Windows ではリンクを作るのに権限が要る
        {
            Directory.CreateSymbolicLink(g.Root + "-link", g.Root);
            ed.AddPaths(new[] { g.Root + "-link/keep.txt" });
            await Until(() => Texts(ed).Contains("/keep.txt"), "リンクを通ったパスから足す");
        }
        await Task.Delay(300);
        Shot(ed, "ignore-editor");
        Click(Buttons(ed, "適用")[0]);
        await Until(() => Texts(ed).Contains(".gitignore に書き込みました"), "書き込む");
        ed.Close();
        await Idle(w);
        Check(g.Read(".gitignore") is var text && text.Contains("*.log") && !g.Git("status", "--porcelain").Contains("build"), "適用すると無視される");
    });

    await Case(".gitignore のエディタを開いたままの操作", async () =>
    {
        w = await Restart(w);
        var g = Small("ignore-open");
        g.Write(".gitignore", "*.log"); g.Commit("ignore");
        async Task<GitIgnoreWindow> Edit(string file)
        {
            await w.Active!.View!.OpenGitIgnoreEditorAsync(null);
            var e = w.OwnedWindows.OfType<GitIgnoreWindow>().Single();
            await Until(() => Texts(e).Contains("*.log"), "パターンが並ぶ");
            e.AddPaths(new[] { g.Full(file) });
            return e;
        }
        await Open(w, g);
        // メニューバーの項目 (macOS)
        int ran = 0;
        var item = MacIntegration.Item(w, "test", () => { ran++; return Task.CompletedTask; });
        void Raise() => ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
        var ed = await Edit("one.txt");
        Raise();
        Check(ran == 1, "エディタを開いていても、メニューの項目は動く");
        var shown = Dialog.ShowMessageAsync(w, "t", "m");
        var d = await NextDialog(w);
        Raise();
        Check(ran == 1, "ダイアログを開いている間は、メニューの項目は動かない");
        d.Accept();
        await shown;

        // 更新: 適用を頼む前に、エディタの変更を確かめる
        var fake = new Edamichi.Updates.FakeUpdateBackend("9.9.9");
        Edamichi.Updates.AppUpdater.Fake = fake;
        try
        {
            await w.Updates.CheckAsync(manual: true);
            var install = w.Updates.DownloadAndScheduleAsync(w.ReadyToCloseAsync);
            (await NextDialogOf(ed)).CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!await install && !fake.Applied && w.Updates.Progress == -1, "確認でキャンセルすると、更新を頼まず、やり直せる");
            install = w.Updates.DownloadAndScheduleAsync(w.ReadyToCloseAsync);
            (await NextDialogOf(ed)).Accept();
            Check(await install && fake.Applied && g.Read(".gitignore").Contains("/one.txt"), "変更を適用してから、更新を頼む");
        }
        finally { Edamichi.Updates.AppUpdater.Fake = null; }

        // 本体を閉じる
        ed.AddPaths(new[] { g.Full("two.txt") });
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        w.Close();
        (await NextDialogOf(ed)).CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(100);
        Check(!closed && ed.IsVisible, "確認でキャンセルすると、本体もエディタも閉じない");
        w.Close();
        Click(Buttons(await NextDialogOf(ed), "適用しない")[0]);
        await Until(() => closed, "本体が閉じる");
        Check(!g.Read(".gitignore").Contains("two.txt"), "確認に答えると、本体まで閉じる");
        w = await Restart(w);
    });

    await Case("ファイル名の濁点 (macOS)", async () =>
    {
        const string nfc = "\u304C.txt", nfd = "\u304B\u3099.txt";
        Check(MacIntegration.GitPath(nfd, mac: true) == nfc && MacIntegration.GitPath(nfd, mac: false) == nfd, "macOS だけ、git が使う形 (NFC) にする");
        if (!MacIntegration.IsMac) return;
        w = await Restart(w);
        var g = Small("nfd");
        g.Write(nfd, "1");
        Check(g.Git("-c", "core.quotepath=false", "status", "--porcelain").Contains(nfc), "git は NFC で扱う");
        await Open(w, g);
        await w.Active!.View!.OpenGitIgnoreEditorAsync(null);
        var ed = w.OwnedWindows.OfType<GitIgnoreWindow>().Single();
        await Until(() => ed.GetVisualDescendants().OfType<ListBox>().Any(l => l.IsEffectivelyEnabled), "エディタが読み込む");
        ed.AddPaths(new[] { g.Full(nfd) });
        await ed.ApplyAsync();
        ed.Close();
        await Idle(w);
        Check(!g.Git("-c", "core.quotepath=false", "status", "--porcelain").Contains(nfc), "分かれた形で選んでも、無視される");
    });

    await Case("リモートの設定", async () =>
    {
        w = await Restart(w);
        var g = Small("remotes");
        g.Git("init", "-q", "--bare", "-b", "main", g.Root + ".git");
        var calls = new List<string>();
        GhCli.Fake = (_, a) => { calls.Add(string.Join(' ', a)); return Task.FromResult(new GitResult(1, Array.Empty<byte>(), "not logged in")); };
        try
        {
            await Open(w, g);
            await Press(w, "プッシュ");
            (await NextDialog(w)).Accept();
            await Until(() => w.OwnedWindows.OfType<Dialog>().Any(x => Texts(x).Contains("リモートを設定")), "リモートの設定が開く");
            var d = w.OwnedWindows.OfType<Dialog>().First(x => Texts(x).Contains("リモートを設定"));
            Shot(d, "remote-setup");
            Box(d, "例: https://github.com/owner/repo.git または git@server:owner/repo.git").Text = g.Root + ".git";
            d.Accept();
            await Idle(w);
            Check(g.Git("remote", "get-url", "origin").Trim() == g.Root + ".git", "URL を指定してリモートを足す");
            await MenuClick(SideRow(w, "origin"), "編集 (URL・名前)…");
            d = await NextDialog(w);
            d.GetVisualDescendants().OfType<TextBox>().First().Text = "server";
            d.Accept();
            await Idle(w);
            Check(g.Git("remote").Trim() == "server", "名前を変える");
            await MenuClick(SideRow(w, "server"), "リモートの管理…");
            d = await NextDialog(w);
            await Until(() => Texts(d).Contains("server"), "一覧が出る");
            Shot(d, "remote-manage");
            d.Close(false);
            await Idle(w);
            await MenuClick(SideRow(w, "server"), "削除…");
            (await NextDialog(w)).Accept();
            await Idle(w);
            Check(g.Git("remote").Trim() == "", "登録を外す");
        }
        finally { GhCli.Fake = GhCliFake.RunAsync; }
    });

    await Case("アプリの更新", async () =>
    {
        var s = Edamichi.Linux.Program.AppSettings;
        Edamichi.Updates.AppUpdater.Fake = new Edamichi.Updates.FakeUpdateBackend("9.9.0", "9.8.0");
        try
        {
            w = await Restart(w);
            await Open(w, Small("update"));
            var button = w.TabBarForTest.UpdateButton;
            await Until(() => button.IsVisible, "新しい版があるとボタンが出る");
            Click(button);
            await Until(() => MainWindow.LastUpdatePanel is { } p && Buttons(p, "更新して再起動").Count == 1, "内容が出る");
            await Task.Delay(100);
            Shot(TopLevel.GetTopLevel(MainWindow.LastUpdatePanel!) ?? w, "update");
            Click(Buttons(MainWindow.LastUpdatePanel!, "更新して再起動")[0]);
            await Until(() => Texts(MainWindow.LastUpdatePanel!).Contains("ダウンロードしました。再起動しています…"), "ダウンロードする");
            Check(((Edamichi.Updates.FakeUpdateBackend)Edamichi.Updates.AppUpdater.Fake!).Applied, "押したときだけ、ダウンロードして適用を頼む");
            // スキップした版は知らせないが、設定の「今すぐ確認」では出す
            w = await Restart(w);
            await Until(() => w.TabBarForTest.UpdateButton.IsVisible, "新しい版");
            w.Updates.Skip();
            Check(s.SkippedUpdateVersion == "9.9.0" && !w.TabBarForTest.UpdateButton.IsVisible, "この版はスキップ");
            w = await Restart(w);
            await Task.Delay(200);
            Check(!w.TabBarForTest.UpdateButton.IsVisible, "スキップした版は知らせない");
            Click(w.TabBarForTest.SettingsButton);
            var d = await NextDialog(w);
            Click(Buttons(d, "更新")[0]);
            await Until(() => Buttons(d, "今すぐ確認").Count == 1, "更新のページ");
            Click(Buttons(d, "今すぐ確認")[0]);
            await Until(() => Texts(d).Contains("Edamichi 9.9.0 があります"), "今すぐ確認で見つかる");
            await Task.Delay(50);
            Shot(d, "update-settings");
            CheckBoxOf(d, "新しい版を自動で確認する").IsChecked = false;
            d.Accept();
            await Idle(w);
            Check(!s.CheckForUpdates, "自動の確認をやめる");
        }
        finally
        {
            Edamichi.Updates.AppUpdater.Fake = null;
            (s.SkippedUpdateVersion, s.CheckForUpdates) = (null, true);
        }
        Check(Edamichi.Updates.AppUpdater.IsTranslocated("/private/var/folders/x/T/AppTranslocation/1-2/d/Edamichi.app/Contents/MacOS/") && !Edamichi.Updates.AppUpdater.IsTranslocated("/Applications/Edamichi.app/Contents/MacOS/"), "Mac の読み取り専用の一時的な場所を見分ける");
    });

    // ---- GitHub (偽の API と偽の gh。架空のリポジトリ sample-org/sample-app)

    await Case("プルリクエストの一覧と会話", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        var g = GitHubRepoDir("gh-pulls");
        await Open(w, g);
        await Until(() => Texts(w).Contains("PR #12"), "ブランチに PR のバッジが出る");
        PressKey(w, Key.D3, Primary());
        await Until(() => Texts(w).Any(t => t.Contains("ログイン画面にバリデーションを追加")), "一覧が出る");
        ClickAt(w, GhRow(w, 12));
        await Until(() => Texts(w).Any(t => t.Contains("未入力チェックは送信前にも必要だと思います。")), "会話が出る");
        await Until(() => Texts(w).Any(t => t.StartsWith("チェック (", StringComparison.Ordinal)), "チェックの数が出る");
        await Task.Delay(200);
        Shot(w, "gh-pull");
        Check(Texts(w).Any(t => t.StartsWith("チェック: ", StringComparison.Ordinal)), "マージの欄に、チェックとレビューの状態を出す");
        // コメント
        ClickText(w, "コメントを書く…");
        await Until(() => w.GetVisualDescendants().OfType<TextBox>().Any(b => b.IsEffectivelyVisible && b.PlaceholderText == "コメントを書く (Markdown が使えます)"), "入力欄が開く");
        Box(w, "コメントを書く (Markdown が使えます)").Text = "確認しました。**よさそう**です";
        await Task.Delay(50);
        await Press(w, "コメントする");
        await Until(() => Texts(w).Any(t => t.Contains("よさそう")) && Requests(gh, "POST", "/issues/12/comments") == 1, "コメントが会話に出る");
        Check(true, "コメントを送る");
        // チェック
        await PressTab(w, "チェック (");
        await Until(() => Texts(w).Contains("deploy-preview"), "チェックの一覧");
        Shot(w, "gh-checks");
        // 絞り込みと検索
        await PressTab(w, "自分が作成");
        await Until(() => GhRows(w).SequenceEqual(new[] { 9 }), "自分が作成したものに絞る");
        await PressTab(w, "すべて");
        await Until(() => GhRows(w).Contains(12), "絞り込みを戻す");
        Box(w, "検索 (番号・タイトル・本文・作成者・ラベル)").Text = "レイアウト";
        await Until(() => GhRows(w).SequenceEqual(new[] { 9 }) && gh.LastSearch.Contains("レイアウト"), "GitHub 全体から検索する");
        Check(true, "絞り込みと検索");
        Box(w, "検索 (番号・タイトル・本文・作成者・ラベル)").Text = "";   // 検索は Issue に移っても残る
        await Until(() => GhRows(w).Contains(12), "検索をやめる");
        // Issue とクローズ
        PressKey(w, Key.D4, Primary());
        await Until(() => GhRows(w).Contains(10), "Issue の一覧が出る");
        ClickAt(w, GhRow(w, 10));
        await Until(() => Texts(w).Any(t => t.Contains("URL エンコードの漏れが原因のようです。")), "Issue の会話が出る");
        await Task.Delay(150);
        Shot(w, "gh-issue");
        Check(Buttons(w, "変更ファイル").Count == 0, "Issue には変更ファイルを出さない");
        ClickText(w, "コメントを書く…");
        await Press(w, "Issue をクローズ");
        (await NextDialog(w)).Accept();
        await Until(() => Texts(w).Contains("再オープン"), "クローズする");
        Check(gh.RequestLog.Any(r => r.Contains("PATCH")), "Issue をクローズする");
        // 履歴のバッジから PR へ、戻るで前の画面へ
        await Open(w, g);
        await Until(() => Texts(w).Contains("PR #12"), "バッジ");
        ClickText(w, "PR #12");
        await Until(() => Texts(w).Any(t => t.Contains("未入力チェックは送信前にも必要だと思います。")), "バッジを押すと PR が開く");
        Check(true, "PR のバッジ");
    }));

    await Case("行へのコメントとレビュー", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        await Open(w, GitHubRepoDir("gh-review"));
        PressKey(w, Key.D3, Primary());
        await Until(() => GhRows(w).Contains(12), "一覧が出る");
        ClickAt(w, GhRow(w, 12));
        await PressTab(w, "変更ファイル");
        await Until(() => Texts(w).Any(t => t.Contains("この正規表現だと")), "行にスレッドが出る");
        Check(Texts(w).Any(t => t.Contains("意図的にゆるくしています")), "返信も出る");
        var line = await GhLine(w, "    private static bool IsValidEmail(string s) =>");
        await MenuClick(line, "この行にコメント");
        var d = await NextDialog(w);
        Box(d, "コメントを書く (Markdown が使えます。```suggestion で修正案も書けます)").Text = "名前を IsEmail にしませんか";
        await Task.Delay(50);
        Shot(d, "gh-line-comment");
        d.Accept();
        await Until(() => Texts(w).Any(t => t.StartsWith("未送信の行コメント 1 件", StringComparison.Ordinal)), "未送信として残る");
        Check(Requests(gh, "POST", "/reviews") == 0, "まだ送らない");
        await Task.Delay(200);
        Shot(w, "gh-files");
        await Press(w, "レビューを送信 (1)");
        d = await NextDialog(w);
        Radio(d, "変更を要求");
        d.Accept();
        Check(d.IsVisible, "変更を要求するときは、理由を求める");
        Box(d, "全体へのコメント (承認のときは省略できます)").Text = "1 点だけ直してください";
        await Task.Delay(50);
        Shot(d, "gh-review");
        d.Accept();
        await Until(() => Texts(w).Any(t => t.Contains("レビューを送信しました")), "送信する");
        Check(Requests(gh, "POST", "/pulls/12/reviews") == 1 && !Texts(w).Any(t => t.StartsWith("未送信の行コメント", StringComparison.Ordinal)), "行のコメントとまとめて送る");
        // 返信
        await Until(() => Texts(w).Any(t => t.Contains("この正規表現だと")), "読み直す");
        line = await GhLine(w, "        System.Text.RegularExpressions.Regex.IsMatch(s, @\"^[^@\\s]+@[^@\\s]+$\");");
        await MenuClick(line, "taro さんのコメントに返信");
        d = await NextDialog(w);
        d.GetVisualDescendants().OfType<TextBox>().First(b => b.AcceptsReturn).Text = "必須にします";
        await Task.Delay(50);
        d.Accept();
        await Until(() => Texts(w).Any(t => t.Contains("必須にします")), "返信が出る");
        Check(Requests(gh, "POST", "/replies") == 1, "スレッドに返信する");
    }));

    await Case("プルリクエストのマージ", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        var g = GitHubRepoDir("gh-merge");
        g.Git("checkout", "-q", "-b", "feature/login-validation", "origin/feature/login-validation");
        await Open(w, g);
        PressKey(w, Key.D3, Primary());
        await Until(() => GhRows(w).Contains(12), "一覧が出る");
        ClickAt(w, GhRow(w, 12));
        await Press(w, "プルリクエストをマージ…");
        var d = await NextDialog(w);
        await Task.Delay(100);
        Shot(d, "gh-merge");
        var cards = d.GetVisualDescendants().OfType<Button>().Where(b => b.Content is Border { Child: StackPanel { Children: [Canvas, ..] } }).ToList();
        Check(cards.Count == 3 && !cards[2].IsEnabled, "許可されていない方法は選べない");
        Click(cards[1]);
        CheckBoxOf(d, "マージ後にリモートのブランチ").IsChecked = true;
        CheckBoxOf(d, "マージ後に手元のブランチ").IsChecked = true;
        var sw = CheckBoxOf(d, "マージ後に手元を main");
        Check(sw.IsChecked == true && !sw.IsEnabled, "今いるブランチを消すときは、取り込み先へ必ず切り替える");
        d.Accept();
        await Until(() => Texts(w).Any(t => t.Contains("プルリクエストにないコミットがあるため残しました")), "マージして、後片付けまで終わる");
        await Idle(w);
        Check(gh.LastMerge is (12, "squash", _) && gh.DeletedBranches.Contains("feature/login-validation"), "スカッシュでマージして、リモートのブランチを消す");
        Check(g.Git("branch", "--show-current").Trim() == "main", "取り込み先に切り替える");
        Check(g.Git("branch", "--list", "feature/login-validation").Trim().Length > 0, "PR にないコミットがある手元のブランチは残す");
    }));

    await Case("プルリクエストと Issue の作成", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        var g = GitHubRepoDir("gh-create");
        g.Git("checkout", "-q", "-b", "topic"); g.Write("t.txt", "1"); g.Commit("検索を速くする");
        await Open(w, g);
        await MenuClick(SideRow(w, "topic"), "このブランチでプルリクエストを作成…");
        var d = await NextDialog(w);
        Check(d.GetVisualDescendants().OfType<TextBox>().Any(b => b.Text == "検索を速くする"), "タイトルをコミットから下書きする");
        Shot(d, "gh-create-pull");
        d.Accept();
        await Until(() => Texts(w).Any(t => t.Contains("を作成しました")), "作成する");
        await Idle(w);
        Check(g.Git("ls-remote", "origin", "topic").Trim().Length > 0 && Requests(gh, "POST", "/pulls") == 1, "プッシュしてから作成する");
        await Until(() => Texts(w).Any(t => t.StartsWith("検索を速くする", StringComparison.Ordinal)), "作成したものが開く");
        PressKey(w, Key.D4, Primary());
        await Press(w, "＋ Issue を作成");
        d = await NextDialog(w);
        Shot(d, "gh-template");
        Radio(d, "バグ報告");
        d.Accept();
        d = await NextDialog(w, d);
        await Task.Delay(60);
        Shot(d, "gh-issue-form");
        d.GetVisualDescendants().OfType<TextBox>().First(b => b.Text == "[Bug]: ").Text = "[Bug]: 起動しない";
        await Task.Delay(50);
        d.Accept();
        Check(d.IsVisible, "必須の項目を確かめる");
        Box(d, "例) 1.4.2").Text = "2.0";
        CheckBoxOf(d, "同じ内容の Issue").IsChecked = true;
        await Task.Delay(50);
        d.Accept();
        await Until(() => Texts(w).Any(t => t.StartsWith("[Bug]: 起動しない", StringComparison.Ordinal)), "Issue が開く");
        Check(Requests(gh, "POST", "/issues") == 1, "フォームから Issue を作成する");
    }));

    await Case("PR のブランチの取り出しとフォークの同期", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        var g = GitHubRepoDir("gh-fork");
        await Open(w, g);
        await Until(() => Buttons(w, "同期 ↓3").Count == 1, "フォーク元より遅れている数が出る");
        await Press(w, "同期 ↓3");
        var d = await NextDialog(w);
        Shot(d, "gh-sync-fork");
        d.Accept();
        await Until(() => Texts(w).Any(t => t.Contains("の更新を origin/main に取り込みました")), "同期する");
        await Until(() => Buttons(w, "同期").Count == 1, "遅れがなくなる");
        Check(gh.SyncedBranches.SequenceEqual(new[] { "main" }), "フォークの同期");
        PressKey(w, Key.D3, Primary());
        await Until(() => GhRows(w).Contains(12), "一覧が出る");
        ClickAt(w, GhRow(w, 12));
        await Press(w, "ブランチをチェックアウト");
        await Until(() => Texts(w).Any(t => t.Contains("をチェックアウトしました")), "取り出す");
        await Idle(w);
        Check(g.Git("branch", "--show-current").Trim() == "feature/login-validation", "PR のブランチをチェックアウトする");
        string? opened = null;
        MainWindow.UrlOpened = u => opened = u;
        g.Git("remote", "set-url", "origin", "https://github.com/sample-org/sample-app.git");
        await Press(w, "ブラウザ");
        await Until(() => opened != null, "ブラウザで開く");
        Check(opened == "https://github.com/sample-org/sample-app", "リポジトリのページを開く");
        MainWindow.UrlOpened = null;
    }));

    await Case("フォークの PR のブランチの取り出し", () => WithGitHub(async gh =>
    {
        gh.MakeFork(12);
        w = await Restart(w);
        var g = GitHubRepoDir("gh-fork-pr");
        g.Git("config", "log.initialDecorationSet", "all");   // git 2.39 より前と同じく、refs/ の下をすべて装飾に出す
        // PR の先端 (refs/pull/12/head) を、main から作り直して強制プッシュする
        string PushPull(string message)
        {
            var sha = g.Git("commit-tree", "main^{tree}", "-p", "main", "-m", message).Trim();
            g.Git("push", "-q", "-f", "origin", sha + ":refs/pull/12/head");
            return sha;
        }
        bool Done() => Texts(w).Any(t => t.Contains("をチェックアウトしました"));
        bool On(string sha) => g.Git("branch", "--show-current").Trim() == "pr-12" && g.Head() == sha;
        async Task Checkout()
        {
            PressKey(w, Key.D3, Primary());
            await Until(() => GhRows(w).Contains(12), "一覧が出る");
            ClickAt(w, GhRow(w, 12));
            await Press(w, "ブランチをチェックアウト");
        }

        var first = PushPull("フォークのコミット");
        await Open(w, g);
        await Checkout();
        await Until(Done, "取り出す");
        await Idle(w);
        Check(On(first), "pr-番号 のブランチを作って切り替える");
        PressKey(w, Key.D2, Primary());
        await Idle(w);
        var badges = Texts(CommitRow(w, "フォークのコミット")).ToList();
        Check(badges.Contains("✓ pr-12") && !badges.Any(t => t.StartsWith("refs/", StringComparison.Ordinal)), "取ってきた先端の置き場所は、ブランチとして出さない");

        g.Write("local.txt", "1"); g.Commit("手元のコミット");
        var local = g.Head();
        g.Git("checkout", "-q", "main");
        await w.ActiveTab!.View!.RefreshAllAsync();
        await Checkout();
        await Until(() => w.IsIdle && On(local) && Done(), "もう一度取り出す");
        await Idle(w);
        Check(On(local), "手元で足したコミットは残る");

        PushPull("作り直したコミット");
        await Checkout();
        var d = await NextDialog(w);
        Check(Texts(d).Any(t => t.Contains("手元の pr-12 は変えていません")) && Buttons(d, "分岐を解決…").Count == 0, "強制プッシュされていたら、最新にできない理由を説明する");
        Shot(d, "gh-fork-pr-rewritten");
        d.Accept();
        await Idle(w);
        Check(On(local) && !Done(), "手元のブランチは変えず、成功とは出さない");
        PressKey(w, Key.D2, Primary());
        await Idle(w);
        Check(!Texts(w).Contains("作り直したコミット"), "取ってきただけのコミットは履歴に出さない");
    }));

    await Case("GitHub のアカウントとコミットの作成者", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        var s = Edamichi.Linux.Program.AppSettings;
        var g = GitHubRepoDir("gh-accounts");
        await Open(w, g, changes: true);
        await Until(() => w.Accounts.Count == 3 && s.DefaultAccountFor("github.com") == "you-dev", "既定のアカウントが決まる");
        await Idle(w);
        RepoView.LastMenu = null;
        Click(w.TabBarForTest.AccountButton);
        await Until(() => RepoView.LastMenu != null, "メニューが開く");
        await Task.Delay(100);
        Shot(TopLevel.GetTopLevel(RepoView.LastMenu) ?? w, "gh-account-menu");
        ChooseAccount("you-work");
        await Until(() => g.TryGit("config", "--local", "credential.https://github.com.username").Trim() == "you-work", "git の認証も変える");
        Check(s.RepoAccounts.Values.Contains("github.com/you-work"), "リポジトリ用のアカウントを決める");
        await Idle(w);
        // このコミットだけ別のアカウント
        var author = w.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Texts(b).Contains("このリポジトリ用のアカウント"));
        RepoView.LastMenu = null;
        Click(author);
        await Until(() => RepoView.LastMenu != null, "作成者のメニュー");
        ChooseAccount("you-dev");
        await Until(() => Texts(w).Contains("このコミットだけ you-dev"), "このコミットだけのしるし");
        Shot(w, "gh-author");
        g.Write("by.txt", "1"); g.Git("add", "-A");
        await Press(w, "更新");
        await Idle(w);
        Box(w, "コミットメッセージ (概要)").Text = "作成者を変える";
        await Task.Delay(100);
        Click(w.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content is string c && c.StartsWith("コミット", StringComparison.Ordinal)));
        await Until(() => g.Git("log", "-1", "--format=%s").Trim() == "作成者を変える", "コミットする");
        await Idle(w);
        Check(g.Git("log", "-1", "--format=%an").Trim() == s.IdentityFor("github.com", "you-dev")!.Name && !Texts(w).Contains("このコミットだけ you-dev"), "その名前でコミットして、元に戻す");
        // 管理とログイン
        GhCliFake.LoginDelayMs = 700;
        _ = w.ManageAccountsAsync(w);
        var d = await NextDialog(w);
        await Until(() => Buttons(d, "既定にする").Count == 1, "一覧が出る");
        Shot(d, "gh-accounts");
        Click(Buttons(d, "既定にする")[0]);
        await Until(() => s.DefaultAccountFor("github.com") == "you-work", "既定を変える");
        Click(Buttons(d, "＋ アカウントを追加 (ブラウザでログイン)…")[0]);
        (await NextDialogOf(d)).Accept();
        await Until(() => d.OwnedWindows.OfType<Dialog>().Any(x => Texts(x).Any(t => t.StartsWith("ブラウザでの認証を待っています", StringComparison.Ordinal))), "コードが出る");
        var login = d.OwnedWindows.OfType<Dialog>().First();
        Check(login.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Text == "ABCD-1234"), "ワンタイムコードを出す");
        Shot(login, "gh-login");
        await Until(() => Texts(d).Contains("new-user"), "ログインすると一覧に出る");
        Check(s.DefaultAccountFor("github.com") == "you-work", "ログインしても既定は変わらない");
        Button? Logout() => Buttons(d, "ログアウト").FirstOrDefault(b => Texts(b.GetVisualAncestors().OfType<DockPanel>().First()).Contains("new-user"));
        await Until(() => Logout() != null, "ログアウトのボタンが出る");
        Click(Logout()!);
        (await NextDialogOf(d)).Accept();
        await Until(() => !GhCliFake.Accounts.Any(a => a.User == "new-user") && !Texts(d).Contains("new-user"), "ログアウトする");
        Check(true, "ログインとログアウト");
        d.Close();
    }));

    await Case("GitHub の通知", () => WithGitHub(async gh =>
    {
        w = await Restart(w);
        await Open(w, GitHubRepoDir("gh-notify"));
        var bell = w.TabBarForTest.BellButton;
        await Until(() => Texts(bell).Any(t => t.Length > 0), "未読の数が出る");
        int before = int.Parse(Texts(bell).First(t => t.Length > 0), System.Globalization.CultureInfo.InvariantCulture);
        Click(bell);
        await Until(() => MainWindow.LastNotifications is { } l && Texts(l).Any(t => t.StartsWith("hanako: @you-dev", StringComparison.Ordinal)), "一覧と最新のコメントが出る");
        await Task.Delay(150);
        Shot(TopLevel.GetTopLevel(MainWindow.LastNotifications!) ?? w, "gh-notifications");
        var row = MainWindow.LastNotifications!.GetVisualDescendants().OfType<Border>().First(b => b.Tag is Edamichi.GitHub.GhNotification { Number: 12 });
        await w.OpenNotificationAsync((Edamichi.GitHub.GhNotification)row.Tag!);
        await Until(() => Texts(w).Any(t => t.Contains("未入力チェックは送信前にも必要だと思います。")), "PR が開く");
        await Until(() => !gh.IsNotificationUnread(MockGitHub.Me, "3001"), "GitHub でも既読になる");
        await Until(() => Texts(bell).First(t => t.Length > 0) == (before - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "未読の数が減る");
        Check(true, "通知から開いて、既読にする");
        await w.OpenNotificationAsync((Edamichi.GitHub.GhNotification)row.Tag!);
        gh.BumpNotification(MockGitHub.Me, "3005", "taro", "いいですね");
        await w.RefreshNotificationsAsync();
        await Until(() => Texts(w).Any(t => t.StartsWith("🔔 ", StringComparison.Ordinal)), "新しい返信を知らせる");
        Check(true, "新しい通知を知らせる");
    }));

    w.Close();
}

// ---- GitHub

async Task WithGitHub(Func<MockGitHub, Task> body)
{
    var gh = MockGitHub.StartNew();
    AppEnv.GitHubApiOverride = gh.Url;
    AppEnv.GitHubRepoOverride = $"{MockGitHub.Owner}/{MockGitHub.Name}";
    var drafts = Edamichi.GitHub.PendingReviewStore.Key(Edamichi.GitHub.GitHubRepoRef.Parse($"https://github.com/{AppEnv.GitHubRepoOverride}")!, 12);
    Edamichi.GitHub.PendingReviewStore.Shared.Remove(drafts);   // 前のテストの書きかけ
    try { await body(gh); }
    finally
    {
        Edamichi.GitHub.PendingReviewStore.Shared.Remove(drafts);
        (AppEnv.GitHubApiOverride, AppEnv.GitHubRepoOverride) = (null, null);
        gh.Stop();
        var s = Edamichi.Linux.Program.AppSettings;
        s.RepoAccounts.Clear();
        s.DefaultAccounts.Clear();
    }
}

// PR #12 のブランチがリモートにあるリポジトリ
TestRepo GitHubRepoDir(string name)
{
    var g = NewRepo(name, remote: true);
    g.Write("a.txt", "1"); g.Commit("最初のコミット");
    g.Git("push", "-q", "-u", "origin", "main");
    g.Git("checkout", "-q", "-b", "feature/login-validation"); g.Write("login.txt", "1"); g.Commit("入力チェック");
    g.Git("push", "-q", "origin", "feature/login-validation");
    g.Git("checkout", "-q", "main");
    g.Git("branch", "-q", "-D", "feature/login-validation");
    g.Git("fetch", "-q", "origin");
    return g;
}

static int Requests(MockGitHub gh, string method, string path) => gh.RequestLog.ToList().Count(r => r.StartsWith(method, StringComparison.Ordinal) && r.Contains(path, StringComparison.Ordinal));
static List<int> GhRows(Visual root) => root.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible && i.DataContext is Edamichi.GitHub.GhItem).Select(i => ((Edamichi.GitHub.GhItem)i.DataContext!).Number).ToList();
static void ClickText(MainWindow w, string text) => ClickAt(w, w.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == text));
static Control GhRow(Visual root, int number) => root.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsEffectivelyVisible && i.DataContext is Edamichi.GitHub.GhItem x && x.Number == number);
static CheckBox CheckBoxOf(Visual root, string start) => root.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Content as TextBlock)?.Text?.StartsWith(start, StringComparison.Ordinal) == true);

// 区切りのボタン (文字の先頭で探す)
async Task PressTab(MainWindow w, string start)
{
    Avalonia.Controls.Primitives.ToggleButton? Find() => w.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().FirstOrDefault(b => b.IsEffectivelyVisible && b.IsEnabled && Texts(b).Any(t => t.StartsWith(start, StringComparison.Ordinal)));
    await Until(() => Find() != null, $"「{start}」が出る");
    Find()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Task.Delay(20);
}

// PR の差分の行 (右クリックできる部品)
async Task<Control> GhLine(MainWindow w, string text)
{
    TextBlock? Find() => DiffList(w).GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Text == text);
    await Until(() => Lists(w).Any(l => l.IsEffectivelyVisible && l.Items.OfType<DiffLine>().Any()) && Find() != null, "差分の行が出る");
    return Find()!;
}

static void ChooseAccount(string user)
{
    var item = RepoView.LastMenu!.Items.OfType<MenuItem>().First(m => m.Tag as string == user);
    RepoView.LastMenu.Close();
    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}

// ---- タブ

static KeyModifiers Primary() => MacIntegration.IsMac ? KeyModifiers.Meta : KeyModifiers.Control;

// 起動し直す (keep = 前回のタブと設定のまま。なければ何も開いていない状態から)
async Task<MainWindow> Restart(MainWindow old, bool keep = false)
{
    old.Close();
    if (keep) Edamichi.Linux.Program.ReloadSettings();
    else
    {
        var s = Edamichi.Linux.Program.AppSettings;
        s.OpenTabs = new(); s.OpenRepos = new(); s.TabGroups = new(); s.ClosedTabGroups = new(); s.PinnedTabs = 0; s.TabNames = new();
    }
    var w = new MainWindow();
    w.Show();
    await Idle(w);
    return w;
}

TestRepo Small(string name)
{
    var g = NewRepo(name);
    g.Write("a.txt", "1"); g.Commit(name + " のコミット");
    return g;
}

static string Names(MainWindow w) => string.Join(" ", w.Tabs.Select(t => t.Name));
static TextBox Box(Visual root, string placeholder) => root.GetVisualDescendants().OfType<TextBox>().First(b => b.IsEffectivelyVisible && b.PlaceholderText == placeholder);

async Task TabMenu(MainWindow w, int tab, string item)
{
    w.TabBarForTest.BodyOf(w.Tabs[tab])!.RaiseEvent(new ContextRequestedEventArgs());
    await Task.Delay(20);
    await Choose(item);
}

static void Radio(Dialog d, string label) =>
    ((ILogical)d).GetSelfAndLogicalDescendants().OfType<RadioButton>().First(r => ((StackPanel)r.Content!).Children[0] is TextBlock t && t.Text == label).IsChecked = true;

static Point At(MainWindow w, Control c, double fx = 0.5)
{
    w.UpdateLayout();
    return c.TranslatePoint(new Point(c.Bounds.Width * fx, c.Bounds.Height / 2), w)!.Value;
}

static void ClickAt(MainWindow w, Control c, RawInputModifiers mods = RawInputModifiers.None)
{
    var p = At(w, c, 0.3);
    w.MouseDown(p, MouseButton.Left, mods);
    w.MouseUp(p, MouseButton.Left, mods);
    w.UpdateLayout();
}

static void Drag(MainWindow w, Control from, Control to, double fx)
{
    var (a, b) = (At(w, from, 0.3), At(w, to, fx));
    w.MouseDown(a, MouseButton.Left);
    w.MouseMove(new Point((a.X + b.X) / 2, a.Y), RawInputModifiers.LeftMouseButton);
    w.MouseMove(b, RawInputModifiers.LeftMouseButton);
    w.MouseUp(b, MouseButton.Left);
    w.UpdateLayout();
}

static void PressKey(MainWindow w, Key key, KeyModifiers mods)
{
    // macOS ではメニューバーが受けるキー (⌘T など) は、メニューの項目を直接実行する
    if (mods == KeyModifiers.Meta && NativeMenu.GetMenu(w) is { } menu)
    {
        var item = menu.Items.OfType<NativeMenuItem>().SelectMany(m => m.Menu!.Items.OfType<NativeMenuItem>()).First(i => i.Gesture is { } g && g.Key == key && g.KeyModifiers == mods);
        ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
        return;
    }
    var target = (InputElement?)w.FocusManager?.GetFocusedElement() ?? w;
    target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = target });
}

// ---- 画面の操作

async Task Case(string name, Func<Task> body)
{
    if (caseNo++ % parts != part - 1) return;
    Console.WriteLine("\n" + name);
    var sw = Stopwatch.StartNew();
    try { await body(); }
    catch (Exception ex) { failed++; Console.WriteLine("  NG  " + ex.Message + "\n" + ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Program.cs")) + "\n" + OpenDialogs()); }
    Console.WriteLine($"  ({sw.ElapsedMilliseconds} ms)");
}

// 失敗したときに開いていたダイアログの文章
static string OpenDialogs()
{
    static IEnumerable<Window> All(Window o) => o.OwnedWindows.SelectMany(c => All(c).Prepend(c));
    return string.Join("\n", All(TestApp.Window!).Select(d => "  ダイアログ: " + string.Join(" | ", Texts(d))));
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
    TestApp.Window = w;
    await Task.Delay(30);
    await Until(() => w.IsIdle && w.OwnedWindows.Count == 0, "操作が終わる");
    await Task.Delay(60);   // 差分の表示
    w.UpdateLayout();
}

async Task Open(MainWindow w, TestRepo g, bool changes = false)
{
    foreach (var d in w.OwnedWindows.ToList()) d.Close();
    await w.OpenFromOsAsync(g.Root);
    var nav = Lists(w).First(l => l.IsEffectivelyVisible && l.ItemCount > 0 && l.Items[0]?.GetType().Name == "NavItem");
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
    await Choose(path);
}

// 最後に出したメニューの項目を選ぶ
async Task Choose(params string[] path)
{
    IEnumerable<object?> items = RepoView.LastMenu!.Items;
    MenuItem? hit = null;
    foreach (var header in path)
    {
        hit = items.OfType<MenuItem>().FirstOrDefault(m => (m.Header as TextBlock)?.Text == header)
              ?? throw new InvalidOperationException($"メニューに「{header}」がない: " + string.Join(" / ", items.OfType<MenuItem>().Select(m => (m.Header as TextBlock)?.Text)));
        items = hit.Items;
    }
    if (!hit!.IsEnabled) throw new InvalidOperationException($"「{path[^1]}」が使えない");
    RepoView.LastMenu.Close();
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
// 一覧の中身が変わっても、行ができるのは次に画面が組み直されるとき。混んでいると遅れるので、探す前に済ませる
static Visual LaidOut(Visual root) { (root as Avalonia.Layout.Layoutable)?.UpdateLayout(); return root; }
static Control SideRow(Visual root, string text) => Row(root, text, "SideItem");
static Control CommitRow(Visual root, string subject) => Row(root, subject, "CommitInfo");
static Control Row(Visual root, string text, string itemType) => LaidOut(root).GetVisualDescendants().OfType<ListBoxItem>()
    .Where(i => i.IsEffectivelyVisible && i.DataContext?.GetType().Name == itemType && Texts(i).Contains(text)).Select(i => (Control)i.Presenter!.Child!).FirstOrDefault()
    ?? throw new InvalidOperationException($"行がない: {text}");

static ListBox ChangeList(Visual root, int index) => Lists(root).Where(l => l.IsEffectivelyVisible && l.SelectionMode == SelectionMode.Multiple && l.ItemTemplate != null && l.FindAncestorOfType<DiffPanel>() == null).ElementAt(index);
static Control ChangeRow(Visual root, string name) => LaidOut(root).GetVisualDescendants().OfType<ListBoxItem>()
    .Where(i => i.IsEffectivelyVisible && i.DataContext is FileItem or Edamichi.Views.FolderRow && Texts(i).Contains(name)).Select(i => (Control)i.Presenter!.Child!).FirstOrDefault()
    ?? throw new InvalidOperationException($"ファイルの行がない: {name}");

// ダイアログの上に開いたダイアログ
async Task<Dialog> NextDialogOf(Window owner)
{
    await Until(() => owner.OwnedWindows.OfType<Dialog>().Any(d => d.IsVisible), "ダイアログが開く");
    await Task.Delay(30);
    return owner.OwnedWindows.OfType<Dialog>().First(d => d.IsVisible);
}

TestRepo Clone(TestRepo from, string name)
{
    var g = new TestRepo(Path.Combine(work, name));
    g.Git("clone", "-q", from.Git("remote", "get-url", "origin").Trim(), ".");
    return g;
}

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
    public void Write(string path, params string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), string.Join("\n", lines) + "\n");
    }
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
    public static Window? Window { get; set; }
    public static AppBuilder BuildAvaloniaApp() => Edamichi.Linux.Program.BuildAvaloniaApp()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
