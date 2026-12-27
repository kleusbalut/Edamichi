// 実際に Edamichi を起動して、マウスとキーボードで操作する UI テスト (FlaUI)。
// スクリーンショットのテストでは通らない、本物のダイアログ表示やクリック操作を確かめる。
//
// 使い方: dotnet run --project tests/Edamichi.UiTests -- --exe <Edamichi.exe> [--work <作業フォルダ>] [--filter <テスト名の一部>]
//   - テスト用のリポジトリを作業フォルダに作り、設定は作業フォルダの settings に保存する (本物の設定は使わない)
//   - 画面の英語表示 (--lang en) で操作する。失敗したときは作業フォルダの failures にスクリーンショットを残す
//   - 実行中はマウスとキーボードを使うので、触らないこと
using System.Diagnostics;
using System.IO;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

string? exe = null;
string? filter = null;
string work = Path.Combine(Path.GetTempPath(), "Edamichi-uitest");
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--exe" && i + 1 < args.Length) exe = Path.GetFullPath(args[++i]);
    else if (args[i] == "--work" && i + 1 < args.Length) work = Path.GetFullPath(args[++i]);
    else if (args[i] == "--filter" && i + 1 < args.Length) filter = args[++i];
}
if (exe == null || !File.Exists(exe))
{
    Console.Error.WriteLine("--exe <Edamichi.exe> を指定してください");
    return 2;
}

if (Directory.Exists(work)) ForceDelete(work);
Directory.CreateDirectory(work);
var settingsDir = Path.Combine(work, "settings");
Directory.CreateDirectory(settingsDir);
var failuresDir = Path.Combine(work, "failures");

int failures = 0, passed = 0;
using var automation = new UIA3Automation();
var cf = automation.ConditionFactory;

// ---- テスト用のリポジトリ
// main と feature (それぞれリモート origin にプッシュ済み。feature をチェックアウト)
var repoA = MakeRepo("alpha", feature: true);
var repoB = MakeRepo("bravo", feature: false);
var repoC = MakeRepo("charlie", feature: false);

await Test("プル: ダイアログを開くとプレビューが読み込まれる", repoA, async (app, main) =>
{
    Click(main, "PullButton");
    var d = await WaitWindow(app, "Pull");
    // 読み込みが終わると OK ボタンが「Pull (merge)」などに変わる (読み込まれないと「Pull」のまま)
    var ok = await WaitElement(d, cf.ByAutomationId("OkButton"));
    await WaitUntil(() => ok.Name.Contains('('), $"OK ボタンが読み込み後の表示にならない (\"{ok.Name}\")");
    Click(d, "CancelButton");
});

await Test("取り込み: ダイアログを開くと分析の結果が出る", repoA, async (app, main) =>
{
    Click(main, "MergeButton");
    var d = await WaitWindow(app, "Integrate branch");
    // 開いたあとの分析 (コミット数・変更ファイル数) が終わると、下に要約の行が出る
    await WaitUntil(() => d.FindAllDescendants(cf.ByControlType(ControlType.Text))
                           .Any(t => SafeName(t).Contains("changed files")),
        "分析の結果 (… changed files) が表示されない");
    Click(d, "CancelButton");
});

var forkGitHub = MockGitHub.StartNew();
forkGitHub.MakeFork(12);
await Test("フォークの PR: もう一度チェックアウトしても、手元で足したコミットが残る",
    new[] { MakeForkPullRepo("mike", 12), "--github-api", forkGitHub.Url, "--github-repo", $"{MockGitHub.Owner}/{MockGitHub.Name}" }, async (app, main) =>
{
    var dir = Path.Combine(work, "mike");
    string Head() => File.ReadAllText(Path.Combine(dir, ".git", "HEAD")).Trim();
    string PullBranch() => File.ReadAllText(Path.Combine(dir, ".git", "refs", "heads", "pr-12")).Trim();
    bool Shown(string id) => main.FindFirstDescendant(cf.ByAutomationId(id)) is { IsOffscreen: false };

    await WaitUntil(() => Shown("NavPulls"), "プルリクエストの項目が出ない");
    Click(main, "NavPulls");
    var list = await WaitElement(main, cf.ByAutomationId("ItemsList"));
    (await WaitElement(list, cf.ByName("feature/login-validation → main"))).Click();
    await WaitUntil(() => Shown("CheckoutButton"), "プルリクエストの内容が出ない");
    Click(main, "CheckoutButton");
    // 知らせが出るのは、チェックアウトと画面の更新がすべて終わったあと
    await WaitUntil(() => SafeName(main.FindFirstDescendant(cf.ByAutomationId("StatusText"))!) == "✓ Checked out branch pr-12 of #12", "チェックアウトが終わらない");
    if (Head() != "ref: refs/heads/pr-12") throw new Exception($"pr-12 に切り替わっていない ({Head()})");

    File.WriteAllText(Path.Combine(dir, "local.txt"), "local\n");
    Git(dir, "add", "-A");
    Git(dir, "commit", "-q", "-m", "Local commit");
    var local = PullBranch();
    Git(dir, "checkout", "-q", "main");
    Click(main, "CheckoutButton");
    await WaitUntil(() => Head() == "ref: refs/heads/pr-12", "もう一度チェックアウトできない");
    if (PullBranch() != local) throw new Exception("手元で足したコミットがブランチから外れた");
});
forkGitHub.Stop();

await Test("タブ: Ctrl + クリックで 2 つ選んで閉じる (確認あり)", new[] { repoA, repoB, repoC }, async (app, main) =>
{
    var tabs = await WaitTabs(main, 3);
    // 2 つ目を表示してから、Ctrl + クリックで 3 つ目を足す (表示中のタブも選択に入る)
    tabs[1].Click();
    await Task.Delay(300);
    using (Keyboard.Pressing(VirtualKeyShort.CONTROL)) tabs[2].Click();
    await Task.Delay(300);
    tabs[2].RightClick();
    var item = await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.MenuItem).And(cf.ByName("Close tab (2 tabs)")));
    item.Click();
    var confirm = await WaitWindow(app, "Close tab");
    Click(confirm, "OkButton");
    await WaitUntil(() => Tabs(main).Count == 1, $"タブが 1 つにならない ({Tabs(main).Count})");
});

await Test("タブグループ: Shift + クリックで範囲を選んでグループに入れる", new[] { repoA, repoB, repoC }, async (app, main) =>
{
    var tabs = await WaitTabs(main, 3);
    tabs[0].Click();
    await Task.Delay(300);
    using (Keyboard.Pressing(VirtualKeyShort.SHIFT)) tabs[2].Click();
    await Task.Delay(300);
    tabs[1].RightClick();
    var item = await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.MenuItem).And(cf.ByName("Add to new group (3 tabs)")));
    item.Click();
    await NameGroup("Range");
    (await WaitElement(main, cf.ByName("Range"))).Click();
    var visible = await WaitTabs(main, 1);
    if (visible[0].Name != "New tab") throw new Exception("グループ外の新しいタブに切り替わらない");
    using (Keyboard.Pressing(VirtualKeyShort.CONTROL)) Keyboard.Press(VirtualKeyShort.TAB);
    await Task.Delay(200);
    if (Tabs(main).Count != 1) throw new Exception("Ctrl+Tab で折りたたんだグループが展開された");
});

await Test("タブ: 名前を変更すると表示と設定に残る", repoA, async (app, main) =>
{
    var tabs = await WaitTabs(main, 1);
    tabs[0].RightClick();
    (await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.MenuItem).And(cf.ByName("Rename tab…")))).Click();
    var d = await WaitWindow(app, "Rename tab");
    var box = (await WaitElement(d, cf.ByControlType(ControlType.Edit))).AsTextBox();
    box.Text = "My tab";
    Click(d, "OkButton");
    await WaitUntil(() => Tabs(main).FirstOrDefault()?.Name == "My tab", "タブの名前が変わらない");
    var json = File.ReadAllText(Path.Combine(settingsDir, "settings.json"));
    if (!json.Contains("My tab")) throw new Exception("設定に名前が保存されていない");
});

await Test("タブグループ: アプリを開き直しても残る (#11)", new[] { MakeRepo("echo", feature: false), MakeRepo("foxtrot", feature: false) }, async (app, main) =>
{
    var tabs = await WaitTabs(main, 2);
    tabs[0].Click();
    await Task.Delay(300);
    using (Keyboard.Pressing(VirtualKeyShort.CONTROL)) tabs[1].Click();
    await Task.Delay(300);
    tabs[1].RightClick();
    (await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.MenuItem).And(cf.ByName("Add to new group (2 tabs)")))).Click();
    await NameGroup("Keep");
    await WaitUntil(() => main.FindFirstDescendant(cf.ByName("Keep")) != null, "グループのラベルが出ない");

    // 閉じて、リポジトリを指定せずに開き直す (前回のタブとグループを設定から戻す)
    main.Close();
    await WaitUntil(() => app.HasExited, "アプリが終了しない");
    using var again = Launch(Array.Empty<string>());
    try
    {
        var main2 = again.GetMainWindow(automation, TimeSpan.FromSeconds(30)) ?? throw new Exception("開き直したウィンドウが開かない");
        await WaitTabs(main2, 2);
        await WaitUntil(() => main2.FindFirstDescendant(cf.ByName("Keep")) != null, "開き直したらグループが消えている");
    }
    finally { try { again.Kill(); } catch { } }
});

await Test("git を使えないときの起動: 前回のタブを残し、直ったら戻す", new[] { MakeRepo("juliet", feature: false), MakeRepo("kilo", feature: false) }, async (app, main) =>
{
    await WaitTabs(main, 2);
    main.Close();
    await WaitUntil(() => app.HasExited, "アプリが終了しない");
    int Saved()
    {
        using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(settingsDir, "settings.json")));
        return settings.RootElement.GetProperty("OpenTabs").GetArrayLength();
    }
    // リンクを作るまでは git が見つからない。作業フォルダの外に置く (中に置くと、作業フォルダの片付けがリンクの先の Git に及ぶ)
    var link = Path.Combine(Path.GetTempPath(), "Edamichi-uitest-git-" + Guid.NewGuid().ToString("N")[..8]);
    var path = Path.Combine(link, "cmd") + ";" + Environment.SystemDirectory;
    void Repair() { using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{GitRoot()}\"") { CreateNoWindow = true, UseShellExecute = false })!; p.WaitForExit(); }
    void Break() { if (Directory.Exists(link)) Directory.Delete(link); }   // リンクだけを消す
    async Task Start(Func<Application, Window, Window, Task> body)
    {
        Break();
        using var again = Launch(Array.Empty<string>(), path);
        try
        {
            var d = await WaitWindow(again, "Previous tabs");
            var main2 = again.GetAllTopLevelWindows(automation).First(w => SafeName(w) != "Previous tabs");
            await body(again, main2, d);
            main2.Close();
            await WaitUntil(() => again.HasExited, "アプリが終了しない");
        }
        finally { try { again.Kill(); } catch { } }
    }
    static void Press(Window d, string id) => d.FindFirstDescendant(c => c.ByAutomationId(id))!.Patterns.Invoke.Pattern.Invoke();
    try
    {
        await Start(async (_, main2, d) => { Press(d, "CancelButton"); await WaitTabs(main2, 0); });
        if (Saved() != 2) throw new Exception($"保存したタブが消えた ({Saved()})");

        await Start(async (_, main2, d) =>
        {
            Repair();
            Press(d, "OkButton");
            await WaitTabs(main2, 2);
        });

        // あとで git が直り、リポジトリを開いたとき
        await Start(async (_, main2, d) =>
        {
            Press(d, "CancelButton");
            Repair();
            var recent = await WaitElement(main2, cf.ByAutomationId("RecentList"));
            var item = await WaitElement(recent, cf.ByControlType(ControlType.ListItem));
            main2.SetForeground();
            item.Patterns.SelectionItem.Pattern.Select();
            item.Focus();
            await WaitUntil(() => IsForeground(main2), "メインウィンドウが前に出ない");
            Keyboard.Press(VirtualKeyShort.RETURN);
            await WaitTabs(main2, 2);
        });
        if (Saved() != 2) throw new Exception($"戻したタブが保存されていない ({Saved()})");
    }
    finally { Break(); }
});

await Test("タブグループ: ドラッグで出入りでき、ラベルでまとめて移動できる", new[] { repoA, repoB, repoC }, async (app, main) =>
{
    var tabs = await WaitTabs(main, 3);
    tabs[1].RightClick();
    (await WaitElement(automation.GetDesktop(), cf.ByName("Add to new group"))).Click();
    await NameGroup("Drag group");
    var chip = await WaitElement(main, cf.ByName("Drag group"));
    await Drag(tabs[0].GetClickablePoint(), chip.GetClickablePoint());
    await WaitUntil(() => GroupRepositories().SequenceEqual(new[] { repoA, repoB }), "単独タブのグループに追加できない");
    chip = await WaitElement(main, cf.ByName("Drag group"));
    var last = Tabs(main)[2].BoundingRectangle;
    await Drag(chip.GetClickablePoint(), new System.Drawing.Point(last.Right + 15, last.Top + last.Height / 2));
    await WaitUntil(() => Tabs(main).Select(t => t.Name).SequenceEqual(new[] { "charlie", "alpha", "bravo" }), "グループがひとかたまりで移動しない");
    tabs = Tabs(main);
    var first = tabs[0].BoundingRectangle;
    await Drag(tabs[2].GetClickablePoint(), new System.Drawing.Point(first.Left - 5, first.Top + first.Height / 2));
    await WaitUntil(() => GroupRepositories().SequenceEqual(new[] { repoA }), "タブがグループから外れない");
});

await Test("タブグループ: 閉じたグループを再起動後に復元できる", new[] { repoA, repoB }, async (app, main) =>
{
    var tabs = await WaitTabs(main, 2);
    tabs[0].RightClick();
    (await WaitElement(automation.GetDesktop(), cf.ByName("Add to new group"))).Click();
    await NameGroup("Restore group");
    (await WaitElement(main, cf.ByName("Restore group"))).RightClick();
    (await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.Button).And(cf.ByName("Close group")))).Click();
    await WaitTabs(main, 1);
    main.Close();
    await WaitUntil(() => app.HasExited, "アプリが終了しない");
    using var again = Launch(Array.Empty<string>());
    try
    {
        var main2 = again.GetMainWindow(automation, TimeSpan.FromSeconds(30)) ?? throw new Exception("開き直したウィンドウが開かない");
        await WaitTabs(main2, 1);
        Click(main2, "ClosedGroupsButton");
        (await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.MenuItem).And(cf.ByName("Restore group")))).Click();
        await WaitTabs(main2, 2);
        await WaitUntil(() => GroupRepositories().SequenceEqual(new[] { repoA }), "グループのタブ構成を復元できない");
    }
    finally { try { again.Kill(); } catch { } }
});

await Test("コンフリクト: 中止すると解決の画面が閉じる", MakeConflictRepo("delta"), async (app, main) =>
{
    // バナーの「コンフリクトを解決」で解決の画面を開く
    Click(main, "BannerShowConflicts");
    var resolve = cf.ByName("Mark resolved (stage)");
    await WaitUntil(() => main.FindFirstDescendant(resolve) is { IsOffscreen: false }, "解決の画面が開かない");
    // 中止 → 確認 → 解決の画面が消える
    Click(main, "BannerAbort");
    var confirm = await WaitWindow(app, "Abort");
    Click(confirm, "OkButton");
    await WaitUntil(() => main.FindFirstDescendant(resolve) is not { IsOffscreen: false }, "中止したあとも解決の画面が残っている");
});

await Test("タイトルバー: 空き領域のダブルクリックで新しいタブを開かない", repoA, async (app, main) =>
{
    var tabs = await WaitTabs(main, 1);
    var r = tabs[^1].BoundingRectangle;
    // 最後のタブの右の空き (「+」ボタンよりさらに右) をダブルクリック
    var p = new System.Drawing.Point(r.Right + 200, r.Top + r.Height / 2);
    var before = main.Patterns.Window.Pattern.WindowVisualState.Value;
    Mouse.DoubleClick(p);
    await Task.Delay(800);
    if (Tabs(main).Count != 1) throw new Exception($"タブが増えた ({Tabs(main).Count})");
    // ダブルクリックで最大化 / 元に戻すは効く
    if (main.Patterns.Window.Pattern.WindowVisualState.Value == before) throw new Exception("ダブルクリックで最大化 / 元に戻すにならない");
});

await Test("タイトルバー: 空き領域をドラッグするとウィンドウが動く", repoA, async (app, main) =>
{
    var tabs = await WaitTabs(main, 1);
    if (main.Patterns.Window.Pattern.WindowVisualState.Value == WindowVisualState.Maximized)
        main.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Normal);
    await Task.Delay(300);
    var before = main.BoundingRectangle;
    var r = tabs[^1].BoundingRectangle;
    var from = new System.Drawing.Point(r.Right + 200, r.Top + r.Height / 2);
    Mouse.MoveTo(from);
    Mouse.Down(MouseButton.Left);
    for (int i = 1; i <= 10; i++) { Mouse.MoveTo(new System.Drawing.Point(from.X + 8 * i, from.Y + 5 * i)); await Task.Delay(30); }
    Mouse.Up(MouseButton.Left);
    await Task.Delay(500);
    var after = main.BoundingRectangle;
    if (Math.Abs(after.Left - before.Left) < 40 || Math.Abs(after.Top - before.Top) < 20)
        throw new Exception($"ウィンドウが動かない ({before.Left},{before.Top} → {after.Left},{after.Top})");
});

await Test("タイトルバー: メニューを開いた状態からのクリックをダブルクリックとみなさない", repoA, async (app, main) =>
{
    var tabs = await WaitTabs(main, 1);
    var before = main.Patterns.Window.Pattern.WindowVisualState.Value;
    // タブのメニューを開く (通知などのポップアップと同じく、外側のクリックで閉じる)
    tabs[0].RightClick();
    await WaitElement(automation.GetDesktop(), cf.ByControlType(ControlType.MenuItem).And(cf.ByName("Rename tab…")));
    var r = tabs[^1].BoundingRectangle;
    var p = new System.Drawing.Point(r.Right + 200, r.Top + r.Height / 2);
    // 1 回目でメニューを閉じ、すぐに 2 回目をクリック (ダブルクリックの間隔の内)
    Mouse.Click(p);
    await Task.Delay(120);
    Mouse.Click(p);
    await Task.Delay(800);
    var after = main.Patterns.Window.Pattern.WindowVisualState.Value;
    if (after != before) throw new Exception($"メニューを閉じたクリックと合わせてダブルクリックになった ({before} → {after})");
});

await Test("ローカル変更: ドラッグ＆ドロップでステージ・ステージ解除", MakeChangesRepo("golf"), async (app, main) =>
{
    (await WaitElement(main, cf.ByName("Local changes"))).Click();
    var unstaged = await WaitElement(main, cf.ByAutomationId("UnstagedList"));
    var staged = await WaitElement(main, cf.ByAutomationId("StagedList"));
    int Count(AutomationElement lb) => lb.FindAllChildren(cf.ByControlType(ControlType.ListItem)).Length;
    await WaitUntil(() => Count(unstaged) == 2, $"未ステージが 2 件にならない ({Count(unstaged)})");

    // 1 件を未ステージ → ステージ済みへ
    await DragTo(unstaged.FindAllChildren(cf.ByControlType(ControlType.ListItem))[0], staged);
    await WaitUntil(() => Count(staged) == 1 && Count(unstaged) == 1, $"ドロップでステージされない (未ステージ {Count(unstaged)} / ステージ済み {Count(staged)})");

    // ステージ済み → 未ステージへ戻す
    await DragTo(staged.FindAllChildren(cf.ByControlType(ControlType.ListItem))[0], unstaged);
    await WaitUntil(() => Count(staged) == 0 && Count(unstaged) == 2, $"ドロップでステージ解除されない (未ステージ {Count(unstaged)} / ステージ済み {Count(staged)})");
});

await Test(".gitignore のエディタ: 補完で追加し、閉じるときの確認から適用する", MakeChangesRepo("hotel"), async (app, main) =>
{
    var dir = Path.Combine(work, "hotel");
    Directory.CreateDirectory(Path.Combine(dir, "build", "out"));
    File.WriteAllText(Path.Combine(dir, "build", "out", "app.bin"), "x");
    (await WaitElement(main, cf.ByName("Edit .gitignore"))).Click();
    var ed = await WaitWindow(app, "Edit .gitignore — hotel");
    // ファイルを読み込むまではボタンが無効 (読み込み前に開くと、補完の基準のフォルダが決まっていない)
    var newButton = await WaitElement(ed, cf.ByAutomationId("NewButton"));
    await WaitUntil(() => newButton.IsEnabled, "ファイルを読み込んでも New が有効にならない");
    newButton.Click();
    var d = await WaitWindow(app, "Add pattern");
    var box = (await WaitElement(d, cf.ByAutomationId("PatternBox"))).AsTextBox();
    box.Focus();
    Keyboard.Type("/bu");
    // 候補 (build/) が出たら Enter で確定 → フォルダなので続けて中身 (out/) → Enter
    // 候補はポップアップ (このアプリの別のウィンドウ) に出る。デスクトップ全体ではなく、このアプリのウィンドウの中だけを探す
    bool HasCandidates() => automation.GetDesktop().FindAllChildren(cf.ByProcessId(app.ProcessId))
        .Any(w => w.FindFirstDescendant(cf.ByAutomationId("CompletionList")) is { } l && l.FindAllChildren().Length > 0);
    await WaitUntil(HasCandidates, $"補完の候補が出ない (入力: \"{box.Text}\")");
    Keyboard.Press(VirtualKeyShort.ENTER);
    await WaitUntil(() => box.Text == "/build/", $"候補の確定で /build/ にならない (\"{box.Text}\")");
    Click(d, "OkButton");
    var list = await WaitElement(ed, cf.ByAutomationId("GitIgnoreList"));
    await WaitUntil(() => list.FindAllChildren(cf.ByControlType(ControlType.ListItem)).Length == 1, "一覧にパターンが入らない");

    // 適用せずに閉じる → 確認 → 適用して閉じる
    Click(ed, "CloseButton");
    var confirm = await WaitWindow(app, "Close");
    Click(confirm, "OkButton");
    var gi = Path.Combine(dir, ".gitignore");
    await WaitUntil(() => File.Exists(gi) && File.ReadAllText(gi).Contains("/build/"), ".gitignore に書き込まれない");
    await WaitUntil(() => app.GetAllTopLevelWindows(automation).All(w => !SafeName(w).Contains("Edit .gitignore")), "エディタが閉じない");
    await WaitUntil(() => IsForeground(main), "エディタを閉じたあと、メインウィンドウが前に出ない (ほかのウィンドウの後ろに隠れる)");
});

await Test(".gitignore のエディタ: 何も変えずに閉じると、メインウィンドウが前に出る", MakeChangesRepo("india"), async (app, main) =>
{
    (await WaitElement(main, cf.ByName("Edit .gitignore"))).Click();
    var ed = await WaitWindow(app, "Edit .gitignore — india");
    var newButton = await WaitElement(ed, cf.ByAutomationId("NewButton"));
    await WaitUntil(() => newButton.IsEnabled, "ファイルを読み込んでも New が有効にならない");
    Click(ed, "CloseButton");
    await WaitUntil(() => app.GetAllTopLevelWindows(automation).All(w => !SafeName(w).Contains("Edit .gitignore")), "エディタが閉じない");
    await WaitUntil(() => IsForeground(main), "エディタを閉じたあと、メインウィンドウが前に出ない (ほかのウィンドウの後ろに隠れる)");
});

// いちばん前のウィンドウ (キーボードの入力を受けるウィンドウ) が、このウィンドウか
static bool IsForeground(AutomationElement window) => GetForegroundWindow() == window.Properties.NativeWindowHandle.ValueOrDefault;
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

Console.WriteLine(failures == 0 ? $"\nすべて成功 ({passed} 件)" : $"\n{failures} 件失敗 / {passed} 件成功 (スクリーンショット: {failuresDir})");
return failures == 0 ? 0 : 1;

// ================================================================== 実行の仕組み

async Task Test(string name, object repos, Func<Application, Window, Task> body)
{
    if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) return;
    var list = repos as string[] ?? new[] { (string)repos };
    Application? app = null;
    try
    {
        File.Delete(Path.Combine(settingsDir, "settings.json"));
        app = Launch(list);
        var main = app.GetMainWindow(automation, TimeSpan.FromSeconds(30))
                   ?? throw new Exception("メインウィンドウが開かない");
        main.SetForeground();
        await Task.Delay(1500);   // リポジトリの読み込み
        await body(app, main);
        passed++;
        Console.WriteLine($"  OK   {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"  FAIL {name}\n       {ex.Message}");
        try
        {
            Directory.CreateDirectory(failuresDir);
            Capture.Screen().ToFile(Path.Combine(failuresDir, $"{failures:00}-{Safe(name)}.png"));
        }
        catch { }
    }
    finally
    {
        try { app?.Kill(); } catch { }
        app?.Dispose();
        await Task.Delay(500);
    }
}

async Task NameGroup(string name)
{
    var box = (await WaitElement(automation.GetDesktop(), cf.ByAutomationId("TabGroupName"))).AsTextBox();
    box.Text = name;
    box.Focus();
    Keyboard.Press(VirtualKeyShort.RETURN);
    await WaitUntil(() => automation.GetDesktop().FindFirstDescendant(cf.ByAutomationId("TabGroupName")) == null, "グループの編集が閉じない");
}

IEnumerable<string?> GroupRepositories()
{
    using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(settingsDir, "settings.json")));
    return settings.RootElement.GetProperty("TabGroups").EnumerateArray()
        .SelectMany(g => g.GetProperty("Paths").EnumerateArray()).Select(p => p.GetString()).ToList();
}

// path: PATH を差し替える (git が見つからない環境を作る)
Application Launch(string[] repos, string? path = null)
{
    var psi = new ProcessStartInfo(exe!) { UseShellExecute = false };
    foreach (var a in new[] { "--ui-test", "--lang", "en" }.Concat(repos)) psi.ArgumentList.Add(a);
    psi.Environment["EDAMICHI_SETTINGS_DIR"] = settingsDir;
    if (path != null) psi.Environment["PATH"] = path;
    return Application.Launch(psi);
}

static void Click(AutomationElement parent, string automationId)
{
    var e = parent.FindFirstDescendant(c => c.ByAutomationId(automationId))
            ?? throw new Exception($"{automationId} が見つからない");
    e.Click();
}

async Task<Window> WaitWindow(Application app, string title)
{
    Window? w = null;
    // ダイアログはメインウィンドウの子として見えることがあるので、最上位のウィンドウとその子孫を探す
    var byTitle = cf.ByControlType(ControlType.Window).And(cf.ByName(title));
    await WaitUntil(() =>
    {
        foreach (var top in app.GetAllTopLevelWindows(automation))
        {
            if (SafeName(top) == title) { w = top; return true; }
            if (top.FindFirstDescendant(byTitle) is { } child) { w = child.AsWindow(); return true; }
        }
        return false;
    }, $"ウィンドウ「{title}」が開かない");
    return w!;
}

static async Task<AutomationElement> WaitElement(AutomationElement parent, ConditionBase condition)
{
    AutomationElement? e = null;
    await WaitUntil(() => (e = parent.FindFirstDescendant(condition)) != null, $"見つからない: {condition}");
    return e!;
}

List<AutomationElement> Tabs(Window main)
{
    // タブの名前の TextBlock (x:Name="name")。タブバーの中だけ (画面の上端の 40px) に限る
    var top = main.BoundingRectangle.Top;
    return main.FindAllDescendants(cf.ByAutomationId("name"))
        .Where(e => { try { return e.BoundingRectangle.Top - top < 40 && !e.IsOffscreen; } catch { return false; } })
        .OrderBy(e => e.BoundingRectangle.Left).ToList();
}

async Task<List<AutomationElement>> WaitTabs(Window main, int count)
{
    await WaitUntil(() => Tabs(main).Count == count, $"タブが {count} つにならない");
    return Tabs(main);
}

static async Task WaitUntil(Func<bool> condition, string message, int timeoutMs = 20000)
{
    var sw = Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < timeoutMs)
    {
        try { if (condition()) return; } catch { }
        await Task.Delay(200);
    }
    throw new Exception(message);
}

static string SafeName(AutomationElement e)
{
    try { return e.Name ?? ""; } catch { return ""; }
}

static string Safe(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

// ================================================================== テスト用のリポジトリ

string MakeRepo(string name, bool feature)
{
    var dir = Path.Combine(work, name);
    var origin = Path.Combine(work, name + ".origin.git");
    Git(work, "init", "-q", "--bare", "-b", "main", origin);
    Git(work, "init", "-q", "-b", "main", dir);
    Git(dir, "remote", "add", "origin", origin);
    File.WriteAllText(Path.Combine(dir, "README.md"), $"# {name}\n");
    Git(dir, "add", "-A");
    Git(dir, "commit", "-q", "-m", "Initial commit");
    Git(dir, "push", "-q", "-u", "origin", "main");
    if (feature)
    {
        Git(dir, "checkout", "-q", "-b", "feature");
        File.WriteAllText(Path.Combine(dir, "feature.txt"), "feature\n");
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", "Add feature");
        Git(dir, "push", "-q", "-u", "origin", "feature");
    }
    return dir;
}

// フォークからのプルリクエストの先端 (refs/pull/番号/head) が origin にあるリポジトリ。
string MakeForkPullRepo(string name, int number)
{
    var dir = MakeRepo(name, feature: false);
    Git(dir, "checkout", "-q", "-b", "fork");
    File.WriteAllText(Path.Combine(dir, "fork.txt"), "fork\n");
    Git(dir, "add", "-A");
    Git(dir, "commit", "-q", "-m", "Commit on fork");
    Git(dir, "push", "-q", "origin", $"HEAD:refs/pull/{number}/head");
    Git(dir, "checkout", "-q", "main");
    Git(dir, "branch", "-q", "-D", "fork");
    return dir;
}

// チェリーピックの途中でコンフリクトしているリポジトリ (main と other で同じ行を変えた)。
string MakeConflictRepo(string name)
{
    var dir = MakeRepo(name, feature: false);
    File.WriteAllText(Path.Combine(dir, "a.txt"), "base\n");
    Git(dir, "add", "-A");
    Git(dir, "commit", "-q", "-m", "Add a.txt");
    Git(dir, "checkout", "-q", "-b", "other");
    File.WriteAllText(Path.Combine(dir, "a.txt"), "theirs\n");
    Git(dir, "commit", "-q", "-am", "Change on other");
    Git(dir, "checkout", "-q", "main");
    File.WriteAllText(Path.Combine(dir, "a.txt"), "ours\n");
    Git(dir, "commit", "-q", "-am", "Change on main");
    RunGit(dir, true, new[] { "cherry-pick", "other" });   // ここでコンフリクトして止まる
    return dir;
}

// 未追跡のファイルが 2 つあるリポジトリ。
string MakeChangesRepo(string name)
{
    var dir = MakeRepo(name, feature: false);
    File.WriteAllText(Path.Combine(dir, "one.txt"), "1\n");
    File.WriteAllText(Path.Combine(dir, "two.txt"), "2\n");
    return dir;
}

// 要素を掴んで、少しずつ動かしてから target の中央で離す (WPF のドラッグの開始には途中の移動が要る)。
static Task DragTo(AutomationElement item, AutomationElement target)
{
    var a = item.BoundingRectangle;
    var b = target.BoundingRectangle;
    var from = new System.Drawing.Point(a.Left + 40, a.Top + a.Height / 2);
    var to = new System.Drawing.Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
    return Drag(from, to);
}

static async Task Drag(System.Drawing.Point from, System.Drawing.Point to)
{
    Mouse.MoveTo(from);
    await Task.Delay(200);
    Mouse.Down(MouseButton.Left);
    for (int i = 1; i <= 15; i++)
    {
        Mouse.MoveTo(new System.Drawing.Point(from.X + (to.X - from.X) * i / 15, from.Y + (to.Y - from.Y) * i / 15));
        await Task.Delay(40);
    }
    await Task.Delay(200);
    Mouse.Up(MouseButton.Left);
    await Task.Delay(300);
}

static void Git(string dir, params string[] args) => RunGit(dir, false, args);

// Git for Windows のフォルダ (…\Git\mingw64\libexec\git-core の 3 つ上)
static string GitRoot()
{
    using var p = Process.Start(new ProcessStartInfo("git", "--exec-path") { UseShellExecute = false, RedirectStandardOutput = true })!;
    return Path.GetFullPath(Path.Combine(p.StandardOutput.ReadToEnd().Trim(), "..", "..", ".."));
}

static void RunGit(string dir, bool allowFail, string[] args)
{
    var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in new[] { "-c", "user.name=UI Test", "-c", "user.email=uitest@example.com", "-c", "core.autocrlf=false" }.Concat(args))
        psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var err = p.StandardError.ReadToEnd();
    p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    if (p.ExitCode != 0 && !allowFail) throw new Exception($"git {string.Join(' ', args)}: {err}");
}

static void ForceDelete(string dir)
{
    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
    try { Directory.Delete(dir, true); } catch { }
}
