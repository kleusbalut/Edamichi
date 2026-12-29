// GUI を使わずに Edamichi の git 操作層を検証する簡易テスト。
// 使い方: dotnet run --project tests/Edamichi.SelfTest
//        dotnet run --project tests/Edamichi.SelfTest -- --serve-mock 8765   (画面確認用の偽 GitHub API を起動したままにする)
//        dotnet run --project tests/Edamichi.SelfTest -- --serve-mock 8765 --english   (中身を英語で)
using System.Globalization;
using System.IO;
using System.Text;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Graph;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

if (args.Length >= 2 && args[0] == "--serve-mock")
{
    MockGitHub.English = args.Contains("--english");   // 中身を英語に (README.en.md のスクリーンショット用)
    var server = new MockGitHub(int.Parse(args[1], CultureInfo.InvariantCulture));
    server.Start();
    Console.WriteLine($"偽 GitHub API: http://localhost:{args[1]}  (Ctrl+C で終了)");
    await Task.Delay(Timeout.Infinite);
    return 0;
}
int failures = 0;
void Check(bool cond, string name)
{
    Console.WriteLine((cond ? "  OK   " : "  FAIL ") + name);
    if (!cond) failures++;
}

var dir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(dir);
async Task<string> Git(params string[] args)
{
    var r = await GitRunner.RunAsync(dir, args);
    if (!r.Ok) throw new Exception("git " + string.Join(' ', args) + ": " + r.Stderr);
    return r.Stdout;
}

try
{
    await Git("init", "-q", "-b", "main");
    await Git("config", "user.name", "Test");
    await Git("config", "user.email", "test@example.com");
    await Git("config", "core.autocrlf", "false");
    var lines = Enumerable.Range(1, 30).Select(i => $"line {i}").ToList();
    File.WriteAllText(Path.Combine(dir, "a.txt"), string.Join("\n", lines) + "\n");
    await Git("add", "-A");
    await Git("commit", "-qm", "init");

    var opened = await GitRepo.OpenAsync(dir);
    Check(opened != null, "リポジトリを開ける");
    var repo = opened!;

    // ---- ハンク単位のステージ
    lines[1] = "line 2 CHANGED";
    lines[27] = "line 28 CHANGED";
    File.WriteAllText(Path.Combine(dir, "a.txt"), string.Join("\n", lines) + "\n");
    var file = new FileItem { Path = "a.txt", Status = 'M' };
    var diff = DiffParser.Parse(await repo.GetWorkingDiffAsync(file)).Single();
    Check(diff.Hunks.Count == 2, $"2 つのハンクに分かれる ({diff.Hunks.Count})");
    await repo.ApplyPatchAsync(diff.BuildHunkPatch(1, reverse: false), cached: true, reverse: false);
    var cached = await Git("diff", "--cached");
    Check(cached.Contains("line 28 CHANGED") && !cached.Contains("line 2 CHANGED"), "2 番目のハンクだけステージされる");

    var stagedFile = new FileItem { Path = "a.txt", Status = 'M', Staged = true };
    var sdiff = DiffParser.Parse(await repo.GetWorkingDiffAsync(stagedFile)).Single();
    await repo.ApplyPatchAsync(sdiff.BuildHunkPatch(0, reverse: true), cached: true, reverse: true);
    Check((await Git("diff", "--cached")).Length == 0, "ハンクのステージ解除");

    var udiff = DiffParser.Parse(await repo.GetWorkingDiffAsync(file)).Single();
    await repo.ApplyPatchAsync(udiff.BuildHunkPatch(0, reverse: true), cached: false, reverse: true);
    var work = File.ReadAllText(Path.Combine(dir, "a.txt"));
    Check(!work.Contains("line 2 CHANGED") && work.Contains("line 28 CHANGED"), "ハンクの破棄 (1 番目のみ)");

    // ---- 行単位のステージ / ステージ解除 / 破棄
    var lfile = Path.Combine(dir, "lines.txt");
    var ll = Enumerable.Range(1, 10).Select(i => $"row {i}").ToList();
    File.WriteAllText(lfile, string.Join("\n", ll) + "\n");
    await Git("add", "lines.txt");
    await Git("commit", "-qm", "lines");
    ll[2] = "row 3 EDIT";
    ll[3] = "row 4 EDIT";
    File.WriteAllText(lfile, string.Join("\n", ll) + "\n");
    var lf = new FileItem { Path = "lines.txt", Status = 'M' };
    var ld = DiffParser.Parse(await repo.GetWorkingDiffAsync(lf)).Single();
    Check(ld.Hunks.Count == 1 && ld.SupportsLineOps, "隣接した変更は 1 ハンク");
    // row 3 の削除と追加だけを選ぶ
    var pick3 = ld.Lines.Where(l => l.IsChange && l.Text.StartsWith("row 3", StringComparison.Ordinal)).ToList();
    await repo.ApplyPatchAsync(ld.BuildLinesPatch(pick3, reverse: false)!, cached: true, reverse: false, recount: true);
    var cachedL = await Git("diff", "--cached", "--", "lines.txt");
    Check(cachedL.Contains("+row 3 EDIT") && !cachedL.Contains("row 4 EDIT"), "選択行だけステージ (row 3 のみ)");

    var sdL = DiffParser.Parse(await repo.GetWorkingDiffAsync(new FileItem { Path = "lines.txt", Status = 'M', Staged = true })).Single();
    var addOnly = sdL.Lines.Where(l => l.Kind == DiffLineKind.Add).ToList();
    var delOnly = sdL.Lines.Where(l => l.Kind == DiffLineKind.Delete).ToList();
    await repo.ApplyPatchAsync(sdL.BuildLinesPatch(addOnly.Concat(delOnly), reverse: true)!, cached: true, reverse: true, recount: true);
    Check((await Git("diff", "--cached", "--", "lines.txt")).Length == 0, "選択行のステージ解除");

    ld = DiffParser.Parse(await repo.GetWorkingDiffAsync(lf)).Single();
    var pick4 = ld.Lines.Where(l => l.IsChange && l.Text.StartsWith("row 4", StringComparison.Ordinal)).ToList();
    await repo.ApplyPatchAsync(ld.BuildLinesPatch(pick4, reverse: true)!, cached: false, reverse: true, recount: true);
    var lwork = File.ReadAllText(lfile);
    Check(lwork.Contains("row 3 EDIT") && !lwork.Contains("row 4 EDIT") && lwork.Contains("row 4\n"), "選択行の破棄 (row 4 だけ元に戻る)");

    // 追加行だけ選んでステージ → 元の行は残ったまま新しい行が入る
    ld = DiffParser.Parse(await repo.GetWorkingDiffAsync(lf)).Single();
    var add3 = ld.Lines.Where(l => l.Kind == DiffLineKind.Add).ToList();
    await repo.ApplyPatchAsync(ld.BuildLinesPatch(add3, reverse: false)!, cached: true, reverse: false, recount: true);
    var idx = await Git("show", ":lines.txt");
    Check(idx.Contains("row 3\n") && idx.Contains("row 3 EDIT\n"), "追加行だけのステージ (削除行は残る)");
    await Git("checkout", "--", "lines.txt");
    await Git("reset", "-q", "--", "lines.txt");
    await Git("checkout", "--", "lines.txt");

    // ---- 同じ並びが繰り返すファイル (Unity のシーンなど): 一部のハンク・行だけを当てても、同じ並びの別の場所を書き換えない
    {
        var rdir = dir + "-repeat";
        Directory.CreateDirectory(rdir);
        async Task<string> G(params string[] a)
        {
            var r = await GitRunner.RunAsync(rdir, a);
            if (!r.Ok) throw new Exception("git " + string.Join(' ', a) + ": " + r.Stderr);
            return r.Stdout;
        }
        await G("init", "-q", "-b", "main");
        await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com"); await G("config", "core.autocrlf", "false");
        var rpath = Path.Combine(rdir, "s.txt");
        await G("commit", "-q", "--allow-empty", "-m", "base");
        var rrepo = (await GitRepo.OpenAsync(rdir))!;

        var changes = "";   // 最後の差分の、ハンクごとの +追加 -削除 の行数
        // before → after の変更のうち、hunk 番目のハンク (lines があれば、それに合う行) だけを当てて、変わった側の中身を返す
        async Task<string> Apply(HunkAction action, string before, string after, int hunk, Func<DiffLine, bool>? lines = null)
        {
            File.WriteAllText(rpath, before);
            await G("add", "s.txt"); await G("commit", "-q", "--allow-empty", "-m", "before");
            File.WriteAllText(rpath, after);
            if (action == HunkAction.Unstage) await G("add", "s.txt");
            var d = DiffParser.Parse(await rrepo.GetWorkingDiffAsync(new FileItem { Path = "s.txt", Status = 'M', Staged = action == HunkAction.Unstage })).Single();
            changes = string.Join(' ', d.Lines.Where(l => l.HunkIndex >= 0).GroupBy(l => l.HunkIndex, (_, ls) => (Add: ls.Count(l => l.Kind == DiffLineKind.Add), Del: ls.Count(l => l.Kind == DiffLineKind.Delete))).Select(c => $"+{c.Add}-{c.Del}"));
            bool reverse = action != HunkAction.Stage;
            var patch = lines == null ? d.BuildHunkPatch(hunk, reverse) : d.BuildLinesPatch(d.Lines.Where(lines), reverse)!;
            try { await rrepo.ApplyPatchAsync(patch, cached: action != HunkAction.Discard, reverse, recount: lines != null); }
            catch (GitException ex) { return ex.Message; }
            return action == HunkAction.Discard ? File.ReadAllText(rpath) : await G("show", ":s.txt");
        }
        // 10 行ずつの同じ形のブロック。違うのは番号と値だけ
        static string Scene(string name, params (int Id, int Value)[] blocks) => "%YAML 1.1\n" + string.Concat(blocks.Select(b =>
            $"--- !u!23 &{b.Id}\n{name}\n  m_Enabled: 1\n  m_CastShadows: 1\n  m_ReceiveShadows: 1\n  m_LightProbeUsage: {b.Value}\n  m_ReflectionProbeUsage: 1\n  m_RayTracingMode: 2\n  m_RenderingLayerMask: 1\n  m_Priority: 0\n"));
        static string Values(string text) => string.Concat(text.Split('\n').Where(l => l.StartsWith("  m_LightProbeUsage: ", StringComparison.Ordinal)).Select(l => l[^1]));

        foreach (var action in new[] { HunkAction.Stage, HunkAction.Unstage, HunkAction.Discard })
        {
            const string Mesh = "MeshRenderer:";
            // ほかのブロックの値 n は、ずれた場所にも当たる値にする (ステージでは変更前、解除・破棄では変更後と同じ)
            int n = action == HunkAction.Stage ? 1 : 0;
            // ハンク 0: 先頭にブロック 100 / 1: ブロック 3 の値 / 2: ブロック 101 / 3: ブロック 8 の値
            var before = Scene(Mesh, (1, n), (2, n), (3, 1), (4, n), (5, n), (6, n), (7, n), (8, 1), (9, n));
            var after = Scene(Mesh, (100, 1), (1, n), (2, n), (3, 0), (4, n), (5, n), (101, 1), (6, n), (7, n), (8, 0), (9, n));

            var text = await Apply(action, before, after, 1);
            Check(changes == "+10-0 +1-1 +10-0 +1-1", $"繰り返しの多いファイル: 想定どおりのハンクに分かれる ({action}, {changes})");
            var expected = action == HunkAction.Stage
                ? Scene(Mesh, (1, n), (2, n), (3, 0), (4, n), (5, n), (6, n), (7, n), (8, 1), (9, n))
                : Scene(Mesh, (100, 1), (1, n), (2, n), (3, 1), (4, n), (5, n), (101, 1), (6, n), (7, n), (8, 0), (9, n));
            Check(text == expected, $"繰り返しの多いファイル: ハンク ({action}, {Values(text)})");
            text = await Apply(action, before, after, 0, l => l.HunkIndex == 1);
            Check(text == expected, $"繰り返しの多いファイル: 1 つのハンクの行 ({action}, {Values(text)})");

            text = await Apply(action, before, after, 0, l => l.HunkIndex >= 1);
            expected = action == HunkAction.Stage
                ? Scene(Mesh, (1, n), (2, n), (3, 0), (4, n), (5, n), (101, 1), (6, n), (7, n), (8, 0), (9, n))
                : Scene(Mesh, (100, 1), (1, n), (2, n), (3, 1), (4, n), (5, n), (6, n), (7, n), (8, 1), (9, n));
            Check(text == expected, $"繰り返しの多いファイル: 複数のハンクの行 ({action}, {Values(text)})");

            // 前のハンクを一部の行だけ入れたときは、入れた行の分だけずれる
            text = await Apply(action, before, after, 0, l => l.HunkIndex == 3 || l.Text == "--- !u!23 &101");
            var values = action == HunkAction.Stage ? "111111101" : "10000010010";
            Check(Values(text) == values && text.Contains("&101\n") == (action == HunkAction.Stage), $"繰り返しの多いファイル: 前のハンクは 1 行だけ ({action}, {Values(text)})");

            // 先頭への挿入だけのハンク
            text = await Apply(action, before, after, 0);
            expected = action == HunkAction.Stage
                ? Scene(Mesh, (100, 1), (1, n), (2, n), (3, 1), (4, n), (5, n), (6, n), (7, n), (8, 1), (9, n))
                : Scene(Mesh, (1, n), (2, n), (3, 0), (4, n), (5, n), (101, 1), (6, n), (7, n), (8, 0), (9, n));
            Check(text == expected, $"先頭への挿入だけのハンク ({action}, {Values(text)})");

            // 見出しの関数名の「->」を行番号と取り違えない
            const string Func = "def f(a=-5) -> int:";
            text = await Apply(action, Scene(Func, (1, n), (2, n), (3, 1), (4, n)), Scene(Func, (1, n), (2, n), (3, 0), (4, n)), 0, l => l.IsChange);
            expected = Scene(Func, (1, n), (2, n), (3, action == HunkAction.Stage ? 0 : 1), (4, n));
            Check(text == expected, $"関数名に -> があるハンクの行 ({action}, {Values(text)})");

            // 末尾に改行がない
            text = await Apply(action, before + "tail 1", after + "tail 2", 4);
            Check(text == (action == HunkAction.Stage ? before + "tail 2" : after + "tail 1"), $"末尾に改行のないファイル: 最後のハンク ({action}, {Values(text)})");
            text = await Apply(action, before + "tail 1", after + "tail 2", 0, l => l.HunkIndex is 1 or 4);
            Check(Values(text) == (action == HunkAction.Stage ? "110111111" : "10010010000") && text.EndsWith(action == HunkAction.Stage ? "0\ntail 2" : "0\ntail 1", StringComparison.Ordinal),
                $"末尾に改行のないファイル: 離れたハンクの行 ({action}, {Values(text)})");

            // 追跡中の空のファイル (開始行が 0 になる)
            text = await Apply(action, "", "a\nb\nc\n", 0);
            Check(text == (action == HunkAction.Stage ? "a\nb\nc\n" : ""), $"空のファイルへの追加: ハンク ({action})");
            text = await Apply(action, "", "a\nb\nc\n", 0, l => l.Text == "b");
            Check(text == (action == HunkAction.Stage ? "b\n" : "a\nc\n"), $"空のファイルへの追加: 行 ({action})");
            text = await Apply(action, "a\nb\nc\n", "", 0);
            Check(text == (action == HunkAction.Stage ? "" : "a\nb\nc\n"), $"空にしたファイル: ハンク ({action})");
            text = await Apply(action, "a\nb\nc\n", "", 0, l => l.Text == "b");
            Check(text == (action == HunkAction.Stage ? "a\nc\n" : "b\n"), $"空にしたファイル: 行 ({action})");
        }

        // 新規・削除のファイルのハンク (反対側は /dev/null)
        await G("add", "s.txt"); await G("commit", "-q", "--allow-empty", "-m", "clean");
        File.WriteAllText(Path.Combine(rdir, "new.txt"), "a\nb\n");
        await G("add", "new.txt");
        var added = DiffParser.Parse(await rrepo.GetWorkingDiffAsync(new FileItem { Path = "new.txt", Status = 'A', Staged = true })).Single();
        await rrepo.ApplyPatchAsync(added.BuildHunkPatch(0, reverse: true), cached: true, reverse: true);
        Check((await G("status", "--porcelain")).Trim() == "?? new.txt", "新規ファイルのハンクのステージ解除");
        await G("add", "new.txt"); await G("commit", "-qm", "new");
        File.Delete(Path.Combine(rdir, "new.txt"));
        var gone = DiffParser.Parse(await rrepo.GetWorkingDiffAsync(new FileItem { Path = "new.txt", Status = 'D' })).Single();
        await rrepo.ApplyPatchAsync(gone.BuildHunkPatch(0, reverse: false), cached: true, reverse: false);
        Check((await G("status", "--porcelain")).Trim() == "D  new.txt", "削除したファイルのハンクのステージ");
        await G("reset", "-q");
        await rrepo.ApplyPatchAsync(gone.BuildHunkPatch(0, reverse: true), cached: false, reverse: true);
        Check(File.Exists(Path.Combine(rdir, "new.txt")) && (await G("status", "--porcelain")).Length == 0, "削除したファイルのハンクの破棄");

        // 差分を表示したあとに変わっていたら、何も当てずに止める
        {
            var item = new FileItem { Path = "s.txt", Status = 'M' };
            var stagedItem = new FileItem { Path = "s.txt", Status = 'M', Staged = true };
            async Task<(byte[] Bytes, FileDiff Diff)> Shown(FileItem f) { var b = await rrepo.GetWorkingDiffAsync(f); return (b, DiffParser.Parse(b).Single()); }
            async Task<string> Try(Func<Task> apply)
            {
                try { await apply(); return "ok"; }
                catch (InvalidOperationException) { return "stopped"; }
                catch (GitException ex) { return ex.Message; }
            }
            Task<string> ApplyHunk(FileItem f, (byte[] Bytes, FileDiff Diff) shown, int hunk, HunkAction action) =>
                Try(() => rrepo.ApplyShownDiffAsync(f, shown.Bytes, shown.Diff.BuildHunkPatch(hunk, action != HunkAction.Stage), action));
            Task<string> ApplyLines(FileItem f, (byte[] Bytes, FileDiff Diff) shown, int hunk, HunkAction action) =>
                Try(() => rrepo.ApplyShownDiffAsync(f, shown.Bytes, shown.Diff.BuildLinesPatch(shown.Diff.Lines.Where(l => l.HunkIndex == hunk), action != HunkAction.Stage)!, action, recount: true));
            const string Mesh = "MeshRenderer:";
            async Task Prepare(int n)
            {
                File.WriteAllText(rpath, Scene(Mesh, (1, n), (2, n), (3, 1), (4, n), (5, n)));
                await G("add", "-A"); await G("commit", "-q", "--allow-empty", "-m", "before");
                File.WriteAllText(rpath, Scene(Mesh, (100, 1), (1, n), (2, n), (3, 0), (4, n), (5, n)));
            }

            // 先頭のハンクをステージすると、その下は 10 行ずれる
            await Prepare(1);
            var shown = await Shown(item);
            Check(await ApplyHunk(item, shown, 0, HunkAction.Stage) == "ok" && Values(await G("show", ":s.txt")) == "111111", "表示中の差分: 変わっていなければ当てる (ハンク)");
            var result = await ApplyHunk(item, shown, 1, HunkAction.Stage) + " " + await ApplyLines(item, shown, 1, HunkAction.Stage);
            Check(result == "stopped stopped" && Values(await G("show", ":s.txt")) == "111111", $"古い差分のステージ: 止めて、インデックスを変えない ({result}, {Values(await G("show", ":s.txt"))})");
            shown = await Shown(item);
            Check(await ApplyLines(item, shown, 0, HunkAction.Stage) == "ok" && Values(await G("show", ":s.txt")) == "111011", "表示中の差分: 取り直せば当てられる (行)");

            await Prepare(0);
            await G("add", "s.txt");
            shown = await Shown(stagedItem);
            File.WriteAllText(rpath, Scene(Mesh, (101, 0), (100, 1), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0)));
            await G("add", "s.txt");
            result = await ApplyHunk(stagedItem, shown, 1, HunkAction.Unstage) + " " + await ApplyLines(stagedItem, shown, 1, HunkAction.Unstage);
            Check(result == "stopped stopped" && Values(await G("show", ":s.txt")) == "0100000", $"古い差分のステージ解除: 止めて、インデックスを変えない ({result}, {Values(await G("show", ":s.txt"))})");

            await Prepare(0);
            shown = await Shown(item);
            File.WriteAllText(rpath, Scene(Mesh, (101, 0), (100, 1), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0)));
            var changed = File.ReadAllBytes(rpath);
            result = await ApplyHunk(item, shown, 1, HunkAction.Discard) + " " + await ApplyLines(item, shown, 1, HunkAction.Discard);
            Check(result == "stopped stopped" && File.ReadAllBytes(rpath).SequenceEqual(changed), $"古い差分の破棄: 止めて、ファイルを 1 バイトも変えない ({result}, {Values(File.ReadAllText(rpath))})");

            // 中身が同じなら必ず通る: 更新時刻だけの変更、短い SHA の桁数の変化 (フェッチでオブジェクトが増えると伸びる)
            shown = await Shown(item);
            File.SetLastWriteTimeUtc(rpath, DateTime.UtcNow.AddMinutes(5));
            await G("config", "core.abbrev", "20");
            result = await ApplyHunk(item, shown, 1, HunkAction.Discard);
            await G("config", "--unset", "core.abbrev");
            Check(result == "ok" && Values(File.ReadAllText(rpath)) == "0100100", $"中身が同じなら通る: 更新時刻・SHA の桁数 ({result})");

            // 未追跡のファイル・名前の変更
            File.WriteAllText(Path.Combine(rdir, "untracked.txt"), "a\n");
            var untracked = new FileItem { Path = "untracked.txt", Status = '?' };
            result = await ApplyHunk(untracked, await Shown(untracked), 0, HunkAction.Stage);
            Check(result == "ok" && await G("show", ":untracked.txt") == "a\n", $"中身が同じなら通る: 未追跡のファイル ({result})");
            await Prepare(0);
            await G("add", "-A");
            await G("mv", "s.txt", "moved.txt");
            var moved = new FileItem { Path = "moved.txt", OrigPath = "s.txt", Status = 'R', Staged = true };
            result = await ApplyHunk(moved, await Shown(moved), 1, HunkAction.Unstage);
            Check(result == "ok", $"中身が同じなら通る: 名前の変更 ({result})");
            await G("reset", "-q", "--hard");

            // 利用者の diff の設定で、パッチの形が変わらない
            Directory.CreateDirectory(Path.Combine(rdir, "dir"));
            var blank = "a\n\nb\n\nc\n";
            File.WriteAllText(rpath, blank); File.WriteAllText(Path.Combine(rdir, "dir", "s.txt"), blank);
            await G("add", "-A"); await G("commit", "-qm", "settings");
            var nested = new FileItem { Path = "dir/s.txt", Status = 'M' };
            foreach (var setting in new[] { "diff.noprefix", "diff.mnemonicPrefix", "diff.suppressBlankEmpty" })
            {
                await G("config", setting, "true");
                foreach (var action in new[] { HunkAction.Stage, HunkAction.Discard })
                {
                    File.WriteAllText(Path.Combine(rdir, "dir", "s.txt"), blank.Replace("b", "B"));
                    result = await ApplyHunk(nested, await Shown(nested), 0, action);
                    var state = (await G("status", "--porcelain")).Trim();
                    Check(result == "ok" && state == (action == HunkAction.Stage ? "M  dir/s.txt" : ""), $"{setting}=true: 正しいファイルに当てる ({action}, {result.Trim()}, {state})");
                    await G("reset", "-q", "--hard");
                }
                await G("config", "--unset", setting);
            }
        }

        // 行番号の表示も、見出しの範囲だけから読む (行数の省略・マージの差分の見出しも)
        static (int?, int?) First(string header) => DiffParser.Parse(Encoding.UTF8.GetBytes($"diff --git a/f b/f\n{header}\n x\n")).Single().Lines.Where(l => l.Kind == DiffLineKind.Context).Select(l => (l.OldNo, l.NewNo)).Single();
        Check(First("@@ -100,7 +120,8 @@ def f(a: int = -5, b=+3) -> int:") == (100, 120), "行番号: 関数名の - と + を読まない");
        Check(First("@@ -5 +6 @@") == (5, 6), "行番号: 行数の省略");
        Check(First("@@@ -10,2 -20,2 +30,4 @@@ f -> x") == (20, 30), "行番号: マージの差分");
        try { foreach (var f in Directory.EnumerateFiles(rdir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(rdir, true); } catch { }
    }

    // ---- ワイルドカードに見える名前 / 末尾に改行のないファイルの行単位の操作 / # で始まるメッセージ
    {
        var ldir = dir + "-literal";
        Directory.CreateDirectory(ldir);
        async Task<string> G(params string[] a)
        {
            var r = await GitRunner.RunAsync(ldir, a);
            if (!r.Ok) throw new Exception("git " + string.Join(' ', a) + ": " + r.Stderr);
            return r.Stdout;
        }
        string P(string name) => Path.Combine(ldir, name);
        await G("init", "-q", "-b", "main");
        await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com"); await G("config", "core.autocrlf", "false");
        File.WriteAllText(P("a[1].txt"), "one\n");
        File.WriteAllText(P("a1.txt"), "one\n");
        File.WriteAllText(P("tail.txt"), "first\nold last");
        await G("add", "-A"); await G("commit", "-qm", "base");
        var lrepo = (await GitRepo.OpenAsync(ldir))!;

        // 「a[1].txt」は、そのまま渡すと「a1.txt」にも当たる
        File.WriteAllText(P("a[1].txt"), "two\n");
        File.WriteAllText(P("a1.txt"), "two\n");
        File.WriteAllText(P("n[12].txt"), "new\n");
        File.WriteAllText(P("n1.txt"), "new\n");
        await lrepo.StageAsync(new[] { "a[1].txt" });
        Check((await G("diff", "--cached", "--name-only")).Trim() == "a[1].txt", "[ ] のある名前: ステージは選んだファイルだけ");
        var bracketDiff = DiffParser.Parse(await lrepo.GetWorkingDiffAsync(new FileItem { Path = "a[1].txt", Status = 'M', Staged = true }));
        Check(bracketDiff.Count == 1, $"[ ] のある名前: 差分はそのファイルだけ ({bracketDiff.Count})");
        await G("add", "a1.txt");
        await lrepo.UnstageAsync(new[] { "a[1].txt" });
        Check((await G("diff", "--cached", "--name-only")).Trim() == "a1.txt", "[ ] のある名前: ステージ解除は選んだファイルだけ");
        await G("reset", "-q");
        await lrepo.DiscardAsync(new[] { new FileItem { Path = "a[1].txt", Status = 'M' }, new FileItem { Path = "n[12].txt", Status = '?' } });
        Check(File.ReadAllText(P("a[1].txt")) == "one\n" && !File.Exists(P("n[12].txt")), "[ ] のある名前: 選んだファイルは破棄される");
        Check(File.ReadAllText(P("a1.txt")) == "two\n" && File.Exists(P("n1.txt")), "[ ] のある名前: 破棄がほかのファイルを巻き込まない");
        await G("checkout", "--", "a1.txt");
        File.Delete(P("n1.txt"));

        // 末尾に改行のない最後の行を書き換えて、追加した行だけをステージ: 「old lastnew last」とつながってはいけない
        File.WriteAllText(P("tail.txt"), "first\nnew last");
        var tf = new FileItem { Path = "tail.txt", Status = 'M' };
        var td = DiffParser.Parse(await lrepo.GetWorkingDiffAsync(tf)).Single();
        await lrepo.ApplyPatchAsync(td.BuildLinesPatch(td.Lines.Where(l => l.Kind == DiffLineKind.Add), reverse: false)!, cached: true, reverse: false, recount: true);
        var tidx = (await GitRunner.RunAsync(ldir, new[] { "show", ":tail.txt" })).Stdout;
        Check(tidx == "first\nold last\nnew last", $"改行なしの最終行: 追加行だけのステージ ({tidx.Replace("\n", "\\n")})");
        await G("reset", "-q");
        // 削除した行だけを破棄 (元の行が戻り、新しい行も残る)
        td = DiffParser.Parse(await lrepo.GetWorkingDiffAsync(tf)).Single();
        await lrepo.ApplyPatchAsync(td.BuildLinesPatch(td.Lines.Where(l => l.Kind == DiffLineKind.Delete), reverse: true)!, cached: false, reverse: true, recount: true);
        var twork = File.ReadAllText(P("tail.txt"));
        Check(twork == "first\nold last\nnew last", $"改行なしの最終行: 削除行だけの破棄 ({twork.Replace("\n", "\\n")})");
        // 改行なしの行のあとに行を足して、足した行だけをステージ
        File.WriteAllText(P("tail.txt"), "first\nold last\nadded\n");
        td = DiffParser.Parse(await lrepo.GetWorkingDiffAsync(tf)).Single();
        await lrepo.ApplyPatchAsync(td.BuildLinesPatch(td.Lines.Where(l => l.Kind == DiffLineKind.Add && l.Text.StartsWith("added", StringComparison.Ordinal)), reverse: false)!, cached: true, reverse: false, recount: true);
        tidx = (await GitRunner.RunAsync(ldir, new[] { "show", ":tail.txt" })).Stdout;
        Check(tidx == "first\nold last\nadded\n", $"改行なしの最終行: あとに足した行だけのステージ ({tidx.Replace("\n", "\\n")})");
        // 全部選べば、これまでどおり
        await G("reset", "-q");
        File.WriteAllText(P("tail.txt"), "first\nnew last");
        td = DiffParser.Parse(await lrepo.GetWorkingDiffAsync(tf)).Single();
        await lrepo.ApplyPatchAsync(td.BuildLinesPatch(td.Lines.Where(l => l.IsChange), reverse: false)!, cached: true, reverse: false, recount: true);
        Check((await GitRunner.RunAsync(ldir, new[] { "show", ":tail.txt" })).Stdout == "first\nnew last", "改行なしの最終行: 全部の行のステージ");

        // # で始まる行はコメントとして消さない
        await lrepo.StageAllAsync();
        await lrepo.CommitAsync("#42 を修正\n\n本文\n#43 も関係する\n\n", amend: false);
        var lmsg = (await G("log", "-1", "--format=%B")).TrimEnd();
        Check(lmsg == "#42 を修正\n\n本文\n#43 も関係する", $"# で始まる行のあるメッセージ ({lmsg.Replace("\n", "\\n")})");
        try { foreach (var f in Directory.EnumerateFiles(ldir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(ldir, true); } catch { }
    }

    // ---- コンフリクト: 予測 / ブロック単位の解決 / ファイル全体 / 変更・削除
    {
        var cdir = dir + "-conflict";
        Directory.CreateDirectory(cdir);
        async Task<GitResult> G(params string[] a) => await GitRunner.RunAsync(cdir, a);
        await G("init", "-q", "-b", "main");
        await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com"); await G("config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(cdir, "g.txt"), "head\r\none\r\nmid1\r\nmid2\r\nmid3\r\nmid4\r\ntwo\r\ntail\r\n");
        File.WriteAllText(Path.Combine(cdir, "h.txt"), "x\n");
        File.WriteAllText(Path.Combine(cdir, "d.txt"), "keep me\n");
        await G("add", "-A"); await G("commit", "-qm", "base");
        await G("checkout", "-q", "-b", "feat");
        File.WriteAllText(Path.Combine(cdir, "g.txt"), "head\r\nONE-feat\r\nmid1\r\nmid2\r\nmid3\r\nmid4\r\nTWO-feat\r\ntail\r\n");
        File.WriteAllText(Path.Combine(cdir, "h.txt"), "x-feat\n");
        File.Delete(Path.Combine(cdir, "d.txt"));
        await G("add", "-A"); await G("commit", "-qm", "feat");
        await G("checkout", "-q", "main");
        File.WriteAllText(Path.Combine(cdir, "g.txt"), "head\r\nONE-main\r\nmid1\r\nmid2\r\nmid3\r\nmid4\r\nTWO-main\r\ntail\r\n");
        File.WriteAllText(Path.Combine(cdir, "h.txt"), "x-main\n");
        File.WriteAllText(Path.Combine(cdir, "d.txt"), "keep me (main)\n");
        await G("add", "-A"); await G("commit", "-qm", "main");

        var crepo = (await GitRepo.OpenAsync(cdir))!;
        var (supported, predicted) = await crepo.PredictConflictsAsync("HEAD", "feat");
        Check(supported && predicted.Count == 3, $"コンフリクトの予測 ({string.Join(",", predicted)})");

        bool failed = false;
        try { await crepo.MergeAsync("feat", MergeMode.Default); } catch (GitException ex) { failed = ex.Result.Message.Contains("CONFLICT"); }
        Check(failed && crepo.GetState() == RepoState.Merging, "マージでコンフリクト → マージ中の状態");
        Check(crepo.GetIncomingName() == "feat", $"取り込むブランチ名 ({crepo.GetIncomingName()})");

        var st = await crepo.GetStatusAsync();
        Check(st.Any(e => e.Path == "d.txt" && e.IsConflict && $"{e.Index}{e.Work}" == "UD"), "変更/削除のコンフリクト (UD)");

        var gpath = Path.Combine(cdir, "g.txt");
        var cf = ConflictFile.Load(gpath)!;
        Check(cf.ConflictCount == 2 && cf.Conflicts.First().Ours[0] == "ONE-main\r\n" && cf.Conflicts.First().Theirs[0] == "ONE-feat\r\n",
            $"マーカーの解析 (2 ブロック, {cf.ConflictCount})");
        cf.Save(gpath, cf.Resolve(0, ConflictChoice.Theirs));
        cf = ConflictFile.Load(gpath)!;
        Check(cf.ConflictCount == 1, "1 ブロック目を相手で解決 → 残り 1");
        cf.Save(gpath, cf.Resolve(cf.Conflicts.First().ConflictIndex, ConflictChoice.OursThenTheirs));
        var gtext = File.ReadAllText(gpath);
        Check(gtext == "head\r\nONE-feat\r\nmid1\r\nmid2\r\nmid3\r\nmid4\r\nTWO-main\r\nTWO-feat\r\ntail\r\n", "両方を残す・改行コード (CRLF) を保持");
        await crepo.StageAsync(new[] { "g.txt" });

        await crepo.TakeSideAsync("h.txt", ours: false);
        Check(File.ReadAllText(Path.Combine(cdir, "h.txt")) == "x-feat\n", "ファイル全体を相手の内容に");
        await crepo.KeepFileAsync("d.txt");
        st = await crepo.GetStatusAsync();
        Check(!st.Any(e => e.IsConflict), "すべて解決 (コンフリクトなし)");
        await crepo.ContinueAsync(RepoState.Merging);
        Check(crepo.GetState() == RepoState.Normal, "マージをコミットして完了");
        var mlog = await crepo.GetLogAsync(3, await crepo.GetRefsAsync());
        Check(mlog[0].IsMerge, "マージコミットができる");

        // スカッシュ
        await G("checkout", "-q", "-b", "sq", "HEAD~1");
        File.WriteAllText(Path.Combine(cdir, "s.txt"), "s\n");
        await G("add", "-A"); await G("commit", "-qm", "sq1");
        await G("checkout", "-q", "main");
        await crepo.MergeAsync("sq", MergeMode.Squash);
        var sst = await crepo.GetStatusAsync();
        Check(sst.Any(e => e.Path == "s.txt" && e.HasStaged) && crepo.GetState() == RepoState.Normal, "--squash: 変更がステージされ、コミットはまだ");
        try { foreach (var f in Directory.EnumerateFiles(cdir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(cdir, true); } catch { }
    }

    // ---- 分岐の解決: 普通の分岐 / リモートで書き換え / 手元で書き換え
    {
        var future = new Dictionary<string, string> { ["GIT_COMMITTER_DATE"] = "2030-01-01T00:00:00" };
        var made = new List<string>();
        async Task<(string A, string B, GitRepo Repo)> Setup(string name)
        {
            var bare = $"{dir}-{name}.git"; var a = $"{dir}-{name}-a"; var b = $"{dir}-{name}-b";
            made.AddRange(new[] { bare, a, b });
            await GitRunner.RunAsync(dir, new[] { "init", "-q", "--bare", "-b", "main", bare });
            await GitRunner.RunAsync(dir, new[] { "clone", "-q", bare, a });
            foreach (var w in new[] { a })
            {
                await GitRunner.RunAsync(w, new[] { "config", "user.name", "A" });
                await GitRunner.RunAsync(w, new[] { "config", "user.email", "a@example.com" });
            }
            foreach (var n in new[] { "c1", "c2", "c3" })
            {
                File.WriteAllText(Path.Combine(a, n + ".txt"), n + "\n");
                await GitRunner.RunAsync(a, new[] { "add", "-A" });
                await GitRunner.RunAsync(a, new[] { "commit", "-qm", n });
            }
            await GitRunner.RunAsync(a, new[] { "push", "-q", "-u", "origin", "main" });
            await GitRunner.RunAsync(dir, new[] { "clone", "-q", bare, b });
            await GitRunner.RunAsync(b, new[] { "config", "user.name", "B" });
            await GitRunner.RunAsync(b, new[] { "config", "user.email", "b@example.com" });
            return (a, b, (await GitRepo.OpenAsync(a))!);
        }
        async Task Commit(string w, string file, string msg)
        {
            File.WriteAllText(Path.Combine(w, file), msg + "\n");
            await GitRunner.RunAsync(w, new[] { "add", "-A" });
            await GitRunner.RunAsync(w, new[] { "commit", "-qm", msg });
        }

        // 1. 普通の分岐
        var (a1, b1, r1) = await Setup("div-normal");
        await Commit(b1, "r.txt", "remote work"); await GitRunner.RunAsync(b1, new[] { "push", "-q" });
        await Commit(a1, "l.txt", "local work"); await r1.FetchAsync();
        var d1 = (await r1.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!;
        Check(d1.IsDiverged && d1.Kind == DivergenceKind.Normal && d1.LocalUnique == 1 && d1.RemoteUnique == 1, $"分岐: 普通の分岐と判定 ({d1.Kind})");

        // 2. リモートで書き換え (B が c3 を作り直して強制プッシュ) + 手元に新しいコミット
        var (a2, b2, r2) = await Setup("div-remote");
        await GitRunner.RunAsync(b2, new[] { "reset", "-q", "--hard", "HEAD~1" });
        await GitRunner.RunAsync(b2, new[] { "cherry-pick", "origin/main" }, env: future);              // c3 と同じ変更の別コミット
        await GitRunner.RunAsync(b2, new[] { "commit", "-q", "--amend", "-m", "c3 (reworded)" }, env: future);
        await GitRunner.RunAsync(b2, new[] { "push", "-q", "--force" });
        await Commit(a2, "mine.txt", "my new work");
        await r2.FetchAsync();
        var d2 = (await r2.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!;
        Check(d2.Kind == DivergenceKind.RemoteRewritten && d2.Matched == 1 && d2.LocalUnique == 1 && d2.RemoteUnique == 0,
            $"分岐: リモートで書き換えと判定 ({d2.Kind}, 対応 {d2.Matched}, 手元だけ {d2.LocalUnique})");
        Check(d2.LocalCommits.Single(c => c.Subject == "c3").Relation == CommitRelation.SamePatch, "分岐: 作り直されたコミットを同じ変更と認識");
        Check(d2.LocalCommits.Single(c => c.Subject == "my new work").Selected && !d2.LocalCommits.Single(c => c.Subject == "c3").Selected,
            "分岐: 手元だけの新しいコミットだけが既定で選ばれる");
        // 3. 選んだコミットだけを載せ直す
        var backupSha = await r2.CreateBackupStashAsync("main", d2.LocalSha, "テスト");
        await r2.ExecAsync("reset", "--hard", "origin/main");
        await r2.CherryPickManyAsync(d2.LocalCommits.Where(c => c.Selected).Reverse().Select(c => c.Sha).ToList());
        var refs2 = await r2.GetRefsAsync();
        var log2 = await r2.GetLogAsync(10, refs2);
        Check(refs2.Current!.Ahead == 1 && refs2.Current.Behind == 0 && log2[0].Subject == "my new work" && log2[1].Subject == "c3 (reworded)",
            "分岐: 載せ直し後はリモート + 自分の 1 件 (↑1 ↓0)");
        Check(refs2.Locals.Count == 1 && refs2.Stashes.Any(s => s.IsBackup && s.BaseSha == d2.LocalSha && s.Sha == backupSha),
            "分岐: 退避はブランチを増やさず、スタッシュに「Edamichi 退避」として残る");
        Check((await r2.GetStatusAsync()).Count == 0, "分岐: 退避しても作業ツリーは変わらない");
        await r2.ExecAsync("reset", "--hard", backupSha + "^1");
        Check((await r2.GetRefsAsync()).HeadSha == d2.LocalSha, "分岐: 退避から元の状態に戻せる");
        await r2.ExecAsync("reset", "--hard", refs2.HeadSha!);

        // 4. 手元で書き換え (プッシュ済みの c3 をアメンド)
        var (a3, b3, r3) = await Setup("div-local");
        await GitRunner.RunAsync(a3, new[] { "commit", "-q", "--amend", "-m", "c3 (fixed message)" }, env: future);
        await r3.FetchAsync();
        var d3 = (await r3.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!;
        Check(d3.Kind == DivergenceKind.LocalRewritten && d3.RemoteUnique == 0, $"分岐: 手元で書き換えと判定 ({d3.Kind})");
        // 確認した後に他の人がプッシュしたら、強制プッシュは止まる
        await GitRunner.RunAsync(b3, new[] { "pull", "-q" });
        await Commit(b3, "late.txt", "someone pushed later"); await GitRunner.RunAsync(b3, new[] { "push", "-q" });
        bool leaseStopped = false;
        try { await r3.ForcePushWithLeaseAsync("origin", "main", "main", d3.UpstreamSha); } catch (GitException) { leaseStopped = true; }
        Check(leaseStopped, "分岐: 確認後に他の人がプッシュしていたら強制プッシュは止まる");
        await r3.FetchAsync();
        var d3b = (await r3.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!;
        Check(d3b.RemoteUnique == 1, "分岐: 再確認するとリモートだけの新しいコミットが 1 件");
        // 6. リモートの新しいコミットを取り込んでから上書き
        await r3.CherryPickManyAsync(d3b.RemoteCommits.Where(c => c.Selected).Reverse().Select(c => c.Sha).ToList());
        await r3.ForcePushWithLeaseAsync("origin", "main", "main", d3b.UpstreamSha);
        await r3.FetchAsync();
        var refs3 = await r3.GetRefsAsync();
        var remoteLog = await GitRunner.RunAsync(a3, new[] { "log", "--format=%s", "origin/main" });
        Check(refs3.Current!.Ahead == 0 && refs3.Current.Behind == 0 && remoteLog.Stdout.Contains("someone pushed later") && remoteLog.Stdout.Contains("c3 (fixed message)"),
            "分岐: 取り込んでから上書き → 他の人のコミットも残る");

        // ---- 分岐の解決の実行 (DivergencePlan)
        async Task<string> GitIn(string w, params string[] a)
        {
            var r = await GitRunner.RunAsync(w, a);
            return r.Ok ? r.Stdout.Trim() : throw new Exception("git " + string.Join(' ', a) + ": " + r.Stderr);
        }
        // 失敗したときに画面に出す説明 (成功したら null)
        async Task<string?> Failure(Func<Task> op)
        {
            try { await op(); return null; }
            catch (GitException ex) { return GitErrors.Explain(ex.Result.Message) ?? ex.Message; }
            catch (InvalidOperationException ex) { return ex.Message; }
        }
        // 手元は l.txt を追加、リモートは c1.txt を変更して r.txt を追加した分岐で、画面を開いたところ (conflict = 手元でも c1.txt を変更)
        async Task<(string W, GitRepo Repo, DivergencePlan Plan)> Diverged(string name, DivergenceAction action, bool stash = false, bool conflict = false)
        {
            var (w, other, r) = await Setup(name);
            await Commit(other, "c1.txt", "remote c1"); await Commit(other, "r.txt", "remote r"); await GitIn(other, "push", "-q");
            if (conflict) await Commit(w, "c1.txt", "local c1");
            await Commit(w, "l.txt", "local work"); await r.FetchAsync();
            var info = (await r.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!;
            return (w, r, new DivergencePlan(info, preferRebase: false, dirtyFiles: 0) { Action = action, Stash = stash });
        }
        string ReadIn(string w, string file) => File.Exists(Path.Combine(w, file)) ? File.ReadAllText(Path.Combine(w, file)).Trim() : "(なし)";

        // 画面を開いたあとに状態が変わっていたら、何もせずに中止する
        {
            var (w, r, plan) = await Diverged("exec-branch", DivergenceAction.MatchRemote);
            await GitIn(w, "checkout", "-q", "-b", "elsewhere", "HEAD~1");
            var head = await GitIn(w, "rev-parse", "HEAD");
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why?.Contains("開き直して") == true && await GitIn(w, "rev-parse", "HEAD") == head && await GitIn(w, "rev-parse", "main") == plan.Info.LocalSha
                  && await r.StashTopAsync() == null && plan.BackupSha == null, $"分岐の実行: ブランチが切り替わっていたら、何もせずに中止する ({why})");
        }
        {
            var (w, r, plan) = await Diverged("exec-commit", DivergenceAction.MatchRemote);
            await Commit(w, "late.txt", "late");
            var head = await GitIn(w, "rev-parse", "HEAD");
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why?.Contains("開き直して") == true && await GitIn(w, "rev-parse", "HEAD") == head && await r.StashTopAsync() == null, "分岐の実行: コミットが増えていたら、何もせずに中止する");
        }
        {
            var (w, r, plan) = await Diverged("exec-merging", DivergenceAction.MatchRemote, stash: true);
            await GitIn(w, "merge", "-q", "--no-commit", "--no-ff", "origin/main");
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why?.Contains("開き直して") == true && r.GetState() == RepoState.Merging && await r.StashTopAsync() == null, "分岐の実行: マージが始まっていたら、何もせずに中止する");
        }

        // 画面を開いたあとの編集・スタッシュしないことにした変更は、消さない
        foreach (var staged in new[] { false, true })
        {
            var (w, r, plan) = await Diverged("exec-edit" + staged, DivergenceAction.MatchRemote);
            File.WriteAllText(Path.Combine(w, "c1.txt"), "mine\n");
            if (staged) await GitIn(w, "add", "c1.txt");
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why == "コミットしていない変更が上書きされるため中止しました。スタッシュかコミットしてください"
                  && ReadIn(w, "c1.txt") == "mine" && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha, $"分岐の実行: 変更がリモートの内容とぶつかるときは止まり、変更は残る (ステージ {staged}: {why})");
        }
        {
            var (w, r, plan) = await Diverged("exec-untracked", DivergenceAction.MatchRemote);
            File.WriteAllText(Path.Combine(w, "r.txt"), "mine\n");
            Check(await Failure(() => plan.ExecuteAsync(r)) != null && ReadIn(w, "r.txt") == "mine" && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha,
                "分岐の実行: 同じ名前の未追跡のファイルがあるときも止まる");
        }
        foreach (var action in new[] { DivergenceAction.MatchRemote, DivergenceAction.Replant })
        {
            var (w, r, plan) = await Diverged("exec-keep" + action, action);
            File.WriteAllText(Path.Combine(w, "c2.txt"), "unstaged\n");
            File.WriteAllText(Path.Combine(w, "c3.txt"), "staged\n");
            File.WriteAllText(Path.Combine(w, "n.txt"), "new\n");
            await GitIn(w, "add", "c3.txt", "n.txt");
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why == null && await GitIn(w, "rev-list", "--count", "HEAD..origin/main") == "0" && ReadIn(w, "l.txt") == (action == DivergenceAction.Replant ? "local work" : "(なし)")
                  && ReadIn(w, "c2.txt") == "unstaged" && ReadIn(w, "c3.txt") == "staged" && ReadIn(w, "n.txt") == "new", $"分岐の実行: ぶつからない変更は、ステージ済みでも残る ({action}: {why})");
        }
        {
            var (w, r, plan) = await Diverged("exec-touch", DivergenceAction.MatchRemote);
            File.SetLastWriteTimeUtc(Path.Combine(w, "c1.txt"), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why == null && ReadIn(w, "c1.txt") == "remote c1", $"分岐の実行: 更新時刻だけ変わったファイルでは止まらない ({why})");
        }
        {
            var (w, r, plan) = await Diverged("exec-unmerged", DivergenceAction.ForcePush);
            var blob = await GitIn(w, "rev-parse", "HEAD:l.txt");
            await GitRunner.RunAsync(w, new[] { "update-index", "--index-info" }, System.Text.Encoding.UTF8.GetBytes($"0 {new string('0', 40)}\tl.txt\n100644 {blob} 2\tl.txt\n100644 {blob} 3\tl.txt\n"));
            bool unmerged = (await r.GetHeadStatusAsync()).HasConflicts;
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(unmerged && why == null && plan.Pushed, $"分岐の実行: 未解決のファイルがあっても、強制プッシュはできる ({why})");
        }
        {
            var (w, r, _) = await Diverged("exec-tag", DivergenceAction.Merge);
            await GitIn(w, "tag", "main", "HEAD~1");
            var info = (await r.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!;
            var why = await Failure(() => new DivergencePlan(info, preferRebase: false, dirtyFiles: 0) { Action = DivergenceAction.Merge }.ExecuteAsync(r));
            Check(info.LocalCommits.Count == 1 && info.RemoteCommits.Count == 2 && info.LocalUnique == 1 && why == null && await GitIn(w, "rev-list", "--count", "HEAD..origin/main") == "0",
                $"分岐の実行: ブランチと同じ名前のタグがあっても、ブランチのほうを調べて実行する (手元 {info.LocalCommits.Count} 件: {why})");
        }
        {
            const string stopped = "error: Entry 'a.txt' not uptodate. Cannot merge.\nfatal: Could not reset index file to revision ";
            Check(GitErrors.Explain(stopped + "'origin/main'.") == "コミットしていない変更が上書きされるため中止しました。スタッシュかコミットしてください"
                  && GitErrors.Explain(stopped + "'HEAD'.") == null && GitErrors.Explain(stopped + "'" + new string('a', 40) + "'.") == null,
                "分岐の実行: スタッシュをすすめるのは reset --keep が止まったときだけ (merge --abort などが同じ文で止まったときは、スタッシュできない)");
        }

        // ---- 「元に戻す」: コミットしていない変更を残して、「Edamichi 退避」に記録したコミットに戻す
        // 画面と同じ手順 (戻す → 退避した変更を取り出す)。戻り値は、止まったときの説明
        Task<string?> Undo(GitRepo r, DivergencePlan plan) => UndoTo(r, plan.BackupSha + "^1", plan.PendingStash);
        async Task<string?> UndoTo(GitRepo r, string tip, string? pending = null)
        {
            string? stashed = null;
            return await Failure(async () =>
            {
                await r.UndoToBackupAsync(tip, await r.GetHeadStatusAsync(), sha => stashed = sha, pending);
                if (stashed != null) await r.StashPopByShaAsync(stashed);
            });
        }
        const string leftInStash = "同じ名前のファイルがあるため、スタッシュの未追跡のファイルを戻せませんでした。中身はスタッシュに残っています";
        async Task<int> OtherStashes(GitRepo r) => (await r.GetRefsAsync()).Stashes.Count(s => !s.IsBackup);

        {
            var (w, r, plan) = await Diverged("undo-edit", DivergenceAction.MatchRemote);
            File.WriteAllText(Path.Combine(w, "c2.txt"), "unstaged\n");
            await plan.ExecuteAsync(r);
            File.WriteAllText(Path.Combine(w, "c3.txt"), "staged\n");
            await GitIn(w, "add", "c3.txt");
            File.WriteAllText(Path.Combine(w, "n.txt"), "new\n");
            var why = await Undo(r, plan);
            Check(why == null && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha && ReadIn(w, "l.txt") == "local work"
                  && ReadIn(w, "c2.txt") == "unstaged" && ReadIn(w, "c3.txt") == "staged" && ReadIn(w, "n.txt") == "new" && await OtherStashes(r) == 0,
                $"元に戻す: コミットしていない変更は、操作の前のものもあとのものも残る ({why})");
        }
        // 途中で止まったところから戻し、一時的にスタッシュした変更も戻す
        foreach (var action in new[] { DivergenceAction.Merge, DivergenceAction.Rebase, DivergenceAction.Replant })
        {
            var (w, r, plan) = await Diverged("undo-stop" + action, action, stash: true, conflict: true);
            File.WriteAllText(Path.Combine(w, "c2.txt"), "mine\n");
            File.WriteAllText(Path.Combine(w, "n.txt"), "new\n");
            foreach (var c in plan.Info.LocalCommits) c.Selected = true;
            bool stopped = await Failure(() => plan.ExecuteAsync(r)) != null && r.GetState() != RepoState.Normal && plan.StillStashed
                           && (await r.GetHeadStatusAsync()).Branch == "main";   // リベース中は HEAD が切り離されていても、リベースしているブランチ
            File.WriteAllText(Path.Combine(w, "c1.txt"), "half resolved\n");
            var why = await Undo(r, plan);
            Check(stopped && why == null && r.GetState() == RepoState.Normal && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha
                  && await GitIn(w, "status", "--porcelain") == "" && await OtherStashes(r) == 1, $"元に戻す: コンフリクトの途中から戻せる ({action}: {why})");
            why = await Failure(() => r.StashPopByShaAsync(plan.PendingStash!));
            Check(why == null && ReadIn(w, "c2.txt") == "mine" && ReadIn(w, "n.txt") == "new" && await OtherStashes(r) == 0, $"元に戻す: そのあと、一時スタッシュの変更も戻せる ({action}: {why})");
        }
        {
            var (w, r, plan) = await Diverged("undo-merge-dirty", DivergenceAction.Merge, conflict: true);
            File.WriteAllText(Path.Combine(w, "c2.txt"), "mine\n");
            bool stopped = await Failure(() => plan.ExecuteAsync(r)) != null && r.GetState() == RepoState.Merging;
            var why = await Undo(r, plan);
            Check(stopped && why == null && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha && ReadIn(w, "c1.txt") == "local c1" && ReadIn(w, "c2.txt") == "mine",
                $"元に戻す: コンフリクトの途中でも、関係のない変更は残る ({why})");
        }
        // 一時的にスタッシュした変更を戻すところでコンフリクト (進行中の操作はないが、未解決のファイルがあるのでスタッシュできない)
        foreach (var edited in new[] { false, true })
        {
            var (w, r, plan) = await Diverged("undo-pop" + edited, DivergenceAction.Merge, stash: true);
            File.WriteAllText(Path.Combine(w, "c1.txt"), "mine\n");
            File.WriteAllText(Path.Combine(w, "n.txt"), "new\n");
            bool stopped = await Failure(() => plan.ExecuteAsync(r)) != null && r.GetState() == RepoState.Normal && plan.StillStashed
                           && (await r.GetStatusAsync()).Any(f => f.IsConflict) && ReadIn(w, "n.txt") == "new";
            if (edited) File.WriteAllText(Path.Combine(w, "n.txt"), "edited\n");
            var why = await Undo(r, plan);
            Check(stopped && why == null && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha && await GitIn(w, "status", "--porcelain") == ""
                  && await OtherStashes(r) == (edited ? 2 : 1), $"元に戻す: 退避した変更のコンフリクトから戻せる (未追跡のファイルを編集 {edited}: {why})");
            if (edited) Check(await GitIn(w, "show", "stash@{0}^3:n.txt") == "edited", "元に戻す: 編集した未追跡のファイルは、別のスタッシュに残る");
            why = await Failure(() => r.StashPopByShaAsync(plan.PendingStash!));
            Check(why == null && ReadIn(w, "c1.txt") == "mine" && ReadIn(w, "n.txt") == "new" && await OtherStashes(r) == (edited ? 1 : 0), $"元に戻す: そのあと、退避した変更をぶつからずに戻せる ({why})");
        }
        {
            var (w, r, plan) = await Diverged("undo-dropped", DivergenceAction.Merge, stash: true);
            File.WriteAllText(Path.Combine(w, "c1.txt"), "mine\n");
            File.WriteAllText(Path.Combine(w, "n.txt"), "new\n");
            bool stopped = await Failure(() => plan.ExecuteAsync(r)) != null;
            await GitIn(w, "stash", "drop", "-q", "stash@{0}");
            var why = await Undo(r, plan);
            Check(stopped && why == null && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha && ReadIn(w, "n.txt") == "new", $"元に戻す: 一時スタッシュがもうなければ、戻っていた未追跡のファイルは消さない ({why})");
        }
        // 中に別のリポジトリがあるフォルダ (サブモジュールなど) を足したコミットへ戻す
        {
            var (w, _, r) = await Setup("undo-nested");
            var mod = Path.Combine(w, "mod");
            Directory.CreateDirectory(mod);
            await GitIn(mod, "init", "-q", "-b", "main"); await GitIn(mod, "config", "user.name", "A"); await GitIn(mod, "config", "user.email", "a@example.com");
            await Commit(mod, "f.txt", "nested");
            await GitIn(w, "add", "mod"); await GitIn(w, "commit", "-qm", "mod");
            var tip = await GitIn(w, "rev-parse", "HEAD");
            await GitIn(w, "reset", "-q", "--keep", "HEAD~1");
            string? stashed = null;
            var why = await Failure(async () => await r.UndoToBackupAsync(tip, await r.GetHeadStatusAsync(), sha => stashed = sha));
            Check(why == null && stashed == null && await GitIn(w, "rev-parse", "HEAD") == tip && ReadIn(w, "mod/f.txt") == "nested" && await GitIn(mod, "log", "--format=%s") == "nested",
                $"元に戻す: 別のリポジトリのフォルダには触らない ({why})");
        }
        // 確認画面を出したあとに状態が変わっていたら、何もせずに中止する
        foreach (var change in new[] { "branch", "commit", "merge", "conflict" })
        {
            var (w, r, plan) = await Diverged("undo-race-" + change, DivergenceAction.MatchRemote);
            await plan.ExecuteAsync(r);
            File.WriteAllText(Path.Combine(w, "c2.txt"), "stashed\n");
            await GitIn(w, "stash", "push", "-q");
            await Commit(w, "c2.txt", "committed");
            var seen = await r.GetHeadStatusAsync();
            if (change == "branch") await GitIn(w, "checkout", "-q", "-b", "feature");
            else if (change == "commit") await Commit(w, "late.txt", "late");
            else if (change == "merge") await GitIn(w, "merge", "-q", "--no-commit", "--no-ff", plan.Info.LocalSha);
            else await GitRunner.RunAsync(w, new[] { "stash", "pop" });   // コンフリクト
            var before = await GitIn(w, "status", "--porcelain=v2", "--branch");
            var why = await Failure(() => r.UndoToBackupAsync(plan.BackupSha + "^1", seen, _ => { }));
            Check(why?.Contains("何もせずに中止しました") == true && await GitIn(w, "status", "--porcelain=v2", "--branch") == before, $"元に戻す: 確認したあとに状態が変わっていたら、何もせずに中止する ({change}: {why})");
        }
        // 無視されるファイル (戻すコミットでは追跡している)。関係のない無視ファイル (ビルドの出力など) には触らない
        {
            var (w, _, r) = await Setup("undo-ignored");
            await Commit(w, "settings.local", "old");
            var tip = await GitIn(w, "rev-parse", "HEAD");
            await GitIn(w, "rm", "-q", "--cached", "settings.local");
            await Commit(w, ".gitignore", "settings.local\nbin/");
            File.WriteAllText(Path.Combine(w, "settings.local"), "mine\n");
            File.WriteAllText(Path.Combine(w, "c2.txt"), "edit\n");
            Directory.CreateDirectory(Path.Combine(w, "bin"));
            File.WriteAllText(Path.Combine(w, "bin", "out.txt"), "build\n");
            var why = await UndoTo(r, tip);
            Check(why == leftInStash && await GitIn(w, "rev-parse", "HEAD") == tip && ReadIn(w, "settings.local") == "old" && ReadIn(w, "c2.txt") == "edit" && ReadIn(w, "bin/out.txt") == "build"
                  && await GitIn(w, "ls-tree", "-r", "--name-only", "stash@{0}^3") == "settings.local" && await GitIn(w, "show", "stash@{0}^3:settings.local") == "mine",
                $"元に戻す: 上書きされる無視ファイルはスタッシュに残り、ほかの無視ファイルには触らない ({why})");
        }
        // 追跡中のファイルとフォルダを、同じ名前で置き換えた (git stash push は、置き換えた側を退避せずに消す)
        foreach (var toFolder in new[] { true, false })
        {
            var (w, _, r) = await Setup("undo-replaced" + toFolder);
            Directory.CreateDirectory(Path.Combine(w, "d"));
            await Commit(w, "d/x.txt", "x");
            var tip = await GitIn(w, "rev-parse", "HEAD");
            await Commit(w, "late.txt", "late");
            if (toFolder) { File.Delete(Path.Combine(w, "c2.txt")); Directory.CreateDirectory(Path.Combine(w, "c2.txt")); }
            else Directory.Delete(Path.Combine(w, "d"), true);
            var mine = toFolder ? "c2.txt/in.txt" : "d";
            File.WriteAllText(Path.Combine(w, mine), "mine\n");
            var why = await UndoTo(r, tip);
            // フォルダに置き換えたものは git が取り出せないので、スタッシュに残る
            Check(await GitIn(w, "rev-parse", "HEAD") == tip && (toFolder ? why == leftInStash && await GitIn(w, "show", "stash@{0}^3:" + mine) == "mine" : why == null && ReadIn(w, mine) == "mine"),
                $"元に戻す: 追跡中のものと置き換えた未追跡のファイルを、黙って消さない ({mine}: {why})");
        }
        // submodule.recurse が有効だと、git reset はサブモジュールの中の変更まで消す
        {
            var (w, peer, r) = await Setup("undo-recurse");
            var lib = $"{dir}-undo-recurse-lib"; made.Add(lib);
            Directory.CreateDirectory(lib);
            foreach (var a in new[] { new[] { "init", "-q", "-b", "main" }, new[] { "config", "user.name", "A" }, new[] { "config", "user.email", "a@example.com" } }) await GitIn(lib, a);
            await Commit(lib, "f.txt", "f1");
            await GitIn(w, "-c", "protocol.file.allow=always", "submodule", "--quiet", "add", lib, "sub");
            await GitIn(w, "commit", "-qm", "sub"); await GitIn(w, "push", "-q");
            await GitIn(peer, "pull", "-q"); await Commit(peer, "r.txt", "remote r"); await GitIn(peer, "push", "-q");
            var sub = Path.Combine(w, "sub");
            await GitIn(sub, "config", "user.name", "A"); await GitIn(sub, "config", "user.email", "a@example.com");
            await Commit(sub, "g.txt", "g"); await Commit(w, "l.txt", "local work"); await r.FetchAsync();
            await GitIn(w, "config", "submodule.recurse", "true");
            var plan = new DivergencePlan((await r.AnalyzeDivergenceAsync("main", "origin/main", "origin"))!, preferRebase: false, dirtyFiles: 0) { Action = DivergenceAction.MatchRemote };
            File.WriteAllText(Path.Combine(sub, "f.txt"), "mine\n");
            var why = await Failure(() => plan.ExecuteAsync(r));
            Check(why == null && ReadIn(sub, "f.txt") == "mine" && await GitIn(w, "rev-parse", "HEAD") == plan.Info.UpstreamSha, $"分岐の実行: サブモジュールの中の変更には触らない ({why})");
            File.WriteAllText(Path.Combine(sub, "f.txt"), "mine\n");
            why = await Undo(r, plan);
            Check(why == null && ReadIn(sub, "f.txt") == "mine" && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha, $"元に戻す: サブモジュールの中の変更には触らない ({why})");
            await Commit(w, "r.txt", "local r"); await Commit(w, "l.txt", "later");
            foreach (var start in new[] { new[] { "merge", "origin/main" }, new[] { "cherry-pick", "origin/main" }, new[] { "revert", "--no-edit", plan.Info.LocalSha }, new[] { "rebase", "origin/main" } })
            {
                await GitRunner.RunAsync(w, start);
                var state = r.GetState();
                File.WriteAllText(Path.Combine(sub, "f.txt"), "mine\n");
                why = await Failure(() => r.AbortAsync(state));
                Check(state != RepoState.Normal && why == null && r.GetState() == RepoState.Normal && ReadIn(sub, "f.txt") == "mine", $"元に戻す: 途中の操作を中止しても、サブモジュールの中の変更は消えない ({state}: {why})");
            }
        }
        // 番号は取り出す直前に引き直す。間にほかの読み取りを挟むと、その間に積み降ろしされて別のものを指しやすい
        {
            var (w, r, _) = await Diverged("pop-by-sha", DivergenceAction.MatchRemote);
            foreach (var text in new[] { "one", "two" }) { File.WriteAllText(Path.Combine(w, "l.txt"), text + "\n"); await GitIn(w, "stash", "push", "-q", "-m", text); }
            var one = await GitIn(w, "rev-parse", "stash@{1}");
            var trace = Path.Combine(w, ".git", "trace.txt");
            var oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE");
            Environment.SetEnvironmentVariable("GIT_TRACE", trace);
            try { await r.StashPopByShaAsync(one); }
            finally { Environment.SetEnvironmentVariable("GIT_TRACE", oldTrace); }
            var commands = File.ReadAllText(trace);
            Check(ReadIn(w, "l.txt") == "one" && (await GitIn(w, "stash", "list", "--format=%s")).EndsWith("two", StringComparison.Ordinal) && commands.Contains("stash pop") && !commands.Contains("for-each-ref"),
                "スタッシュを SHA で取り出す: 直前に番号を引き直し、選んだものだけを取り出す");
            Check(await Failure(() => r.StashPopByShaAsync(one)) != null && (await GitIn(w, "stash", "list")).Length > 0, "スタッシュを SHA で取り出す: もうなければ、別のものを取り出さない");
        }
        // git stash push が、スタッシュを作ったあとで止まる (使用中のファイルなど。ここでは、作業ツリーに書き戻すフィルタを失敗させる)
        {
            var (w, r, plan) = await Diverged("undo-stash-fail", DivergenceAction.MatchRemote);
            await plan.ExecuteAsync(r);
            await GitIn(w, "config", "filter.stop.clean", "cat"); await GitIn(w, "config", "filter.stop.smudge", "false"); await GitIn(w, "config", "filter.stop.required", "true");
            File.WriteAllText(Path.Combine(w, ".git", "info", "attributes"), "c2.txt filter=stop\n");
            File.WriteAllText(Path.Combine(w, "c2.txt"), "edit\n");
            File.WriteAllText(Path.Combine(w, "l.txt"), "mine\n");
            string? stashed = null;
            var why = await Failure(async () => await r.UndoToBackupAsync(plan.BackupSha + "^1", await r.GetHeadStatusAsync(), sha => stashed = sha));
            Check(why != null && stashed != null && await GitIn(w, "show", stashed + ":c2.txt") == "edit" && await GitIn(w, "show", stashed + "^3:l.txt") == "mine", $"元に戻す: スタッシュを作ったあとで止まっても、変更がスタッシュにあることが分かる ({why})");
        }
        // 戻すコミットのファイルと同じ名前の未追跡のファイル (reset --hard は確認なしに上書きし、フォルダなら中身ごと消す)
        foreach (var path in new[] { "l.txt", "l.txt/in.txt" })
        {
            var (w, r, plan) = await Diverged("undo-untracked" + path.Length, DivergenceAction.MatchRemote);
            await plan.ExecuteAsync(r);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(w, path))!);
            File.WriteAllText(Path.Combine(w, path), "mine\n");
            File.WriteAllText(Path.Combine(w, "c2.txt"), "edit\n");
            var why = await Undo(r, plan);
            Check(why == leftInStash
                  && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha && ReadIn(w, "l.txt") == "local work" && ReadIn(w, "c2.txt") == "edit"
                  && await GitIn(w, "show", "stash@{0}^3:" + path) == "mine", $"元に戻す: 同じ名前の未追跡のファイルは、スタッシュに残る ({path}: {why})");
        }
        // 2 つ目のコミットが未追跡のファイルとぶつかって止まると、CHERRY_PICK_HEAD がないまま sequencer が残る
        {
            var (w, r, plan) = await Diverged("undo-sequencer", DivergenceAction.TakeRemoteThenForce);
            File.WriteAllText(Path.Combine(w, "r.txt"), "mine\n");
            var sequencer = Path.Combine(w, ".git", "sequencer");
            bool stopped = await Failure(() => plan.ExecuteAsync(r)) != null && r.GetState() == RepoState.Normal && Directory.Exists(sequencer);
            var why = await Undo(r, plan);
            Check(stopped && why == null && await GitIn(w, "rev-parse", "HEAD") == plan.Info.LocalSha && ReadIn(w, "r.txt") == "mine" && !Directory.Exists(sequencer),
                $"元に戻す: チェリーピックの途中の記録を残さない ({why})");
        }
        {
            var (w, r, plan) = await Diverged("undo-fail", DivergenceAction.MatchRemote);
            await plan.ExecuteAsync(r);
            File.WriteAllText(Path.Combine(w, "c2.txt"), "edit\n");
            string? stashed = null;
            // コミットではないものには戻せないので、退避したあとで止まる
            var why = await Failure(async () => await r.UndoToBackupAsync(plan.Info.LocalSha + "^{tree}", await r.GetHeadStatusAsync(), sha => stashed = sha));
            Check(why != null && stashed != null && await Failure(() => r.StashPopByShaAsync(stashed)) == null && ReadIn(w, "c2.txt") == "edit", "元に戻す: 退避したあとに失敗しても、退避した変更が分かる");
        }

        // ---- フェッチでタグが拒否される (リモートでタグを付け直した: would clobber existing tag) → リモートのタグで置き換える
        {
            var (ta, tb, _) = await Setup("tag");
            await GitRunner.RunAsync(ta, new[] { "tag", "-a", "v1", "-m", "v1", "HEAD~1" });
            await GitRunner.RunAsync(ta, new[] { "push", "-q", "origin", "v1" });
            await GitRunner.RunAsync(tb, new[] { "fetch", "-q", "--tags" });
            var head = (await GitRunner.RunAsync(ta, new[] { "rev-parse", "HEAD" })).Stdout.Trim();
            await GitRunner.RunAsync(ta, new[] { "tag", "-f", "-a", "v1", "-m", "v1 again", "HEAD" });
            await GitRunner.RunAsync(ta, new[] { "push", "-q", "--force", "origin", "v1" });
            var repoB = (await GitRepo.OpenAsync(tb))!;
            var before = await repoB.TagCommitAsync("v1");
            string clobberOut = "";
            try { await repoB.FetchAsync(); } catch (GitException ex) { clobberOut = ex.Result.Message; }
            var clobbered = TagClobber.Parse(clobberOut);
            Check(TagClobber.IsClobber(clobberOut) && clobbered.Count == 1 && clobbered[0].Name == "v1" && before != head,
                $"タグ: フェッチでタグの食い違いを読み取る ({clobbered.FirstOrDefault()?.Source})");
            var remoteCommit = await repoB.RemoteTagCommitAsync(clobbered[0].Source, "v1");
            Check(remoteCommit == head && await repoB.CommitSubjectAsync(before!) == "c2", "タグ: 手元とリモートのコミット (注釈付きタグはコミットまでたどる)");
            await repoB.ReplaceTagFromRemoteAsync(clobbered[0].Source, "v1");
            bool refetched = true;
            try { await repoB.FetchAsync(); } catch { refetched = false; }
            Check(await repoB.TagCommitAsync("v1") == head && refetched, "タグ: リモートのタグで置き換えると、フェッチが通る");
            Check(TagClobber.Parse("From https://github.com/a/b\n ! [rejected]        v0.6.0     -> v0.6.0  (would clobber existing tag)\n ! [rejected] refs/tags/x -> refs/tags/x (would clobber existing tag)\n")
                      .Select(t => t.Name + "@" + t.Source).SequenceEqual(new[] { "v0.6.0@https://github.com/a/b", "x@https://github.com/a/b" })
                  && TagClobber.IsGitHub("https://github.com/a/b") && !TagClobber.IsGitHub("C:/repos/x.git"),
                "タグ: 拒否の行の読み取り (取得元・refs/tags/ の名前)");
        }

        // ---- プルの取り込み元 (上流 = branch.名前.merge) が複数ある → git pull が止まる → 1 つにするとプルできる
        {
            var (ma, mb, _) = await Setup("multi");
            await GitRunner.RunAsync(ma, new[] { "push", "-q", "origin", "main:develop" });
            await Commit(ma, "c4.txt", "c4");
            await GitRunner.RunAsync(ma, new[] { "push", "-q", "origin", "main" });
            await GitRunner.RunAsync(mb, new[] { "config", "--add", "branch.main.merge", "refs/heads/develop" });
            var repoM = (await GitRepo.OpenAsync(mb))!;
            string multiOut = "";
            try { await repoM.PullAsync(false, PullFastForward.Only); } catch (GitException ex) { multiOut = ex.Result.Message; }
            var (mRemote, mRefs) = await repoM.GetPullSourcesAsync("main");
            Check(MultipleUpstream.IsMultiple(multiOut) && mRemote == "origin" && mRefs.SequenceEqual(new[] { "refs/heads/main", "refs/heads/develop" })
                  && MultipleUpstream.Recommended("main", mRefs) == 0 && MultipleUpstream.Display(mRemote, mRefs[1]) == "origin/develop",
                $"取り込み元が複数: プルが止まり、設定を読み取る");
            await repoM.SetSinglePullSourceAsync("main", mRefs[0]);
            bool multiPulled = true;
            try { await repoM.PullAsync(false, PullFastForward.Only); } catch { multiPulled = false; }
            Check(multiPulled && (await repoM.GetPullSourcesAsync("main")).MergeRefs.Count == 1 && File.Exists(Path.Combine(mb, "c4.txt")),
                "取り込み元が複数: 1 つにすると、プルできる");
            Check(MultipleUpstream.Recommended("feature", new[] { "refs/heads/x", "refs/heads/feature" }) == 1
                  && MultipleUpstream.Recommended("feature", new[] { "refs/heads/x", "refs/heads/y" }) == 0
                  && MultipleUpstream.Display(".", "refs/heads/main") == "main"
                  && MultipleUpstream.IsMultiple("fatal: Cannot rebase onto multiple branches.") && !MultipleUpstream.IsMultiple("fatal: Not possible to fast-forward, aborting."),
                "取り込み元が複数: おすすめ (ブランチと同じ名前 → なければ最初) と表示名");
        }

        foreach (var m in made)
        {
            try { foreach (var f in Directory.EnumerateFiles(m, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(m, true); } catch { }
        }
    }

    // ---- GitHub 連携 (偽の GitHub API に対して実行。本物の GitHub にはアクセスしない)
    {
        var p1 = GitHubRepoRef.Parse("https://github.com/sample-org/sample-app.git");
        var p2 = GitHubRepoRef.Parse("git@github.com:sample-org/sample-app.git");
        var p3 = GitHubRepoRef.Parse("ssh://git@github.example.co.jp:2222/team/app");
        var p4 = GitHubRepoRef.Parse("https://user@github.com/sample-org/sample-app");
        Check(p1?.FullName == "sample-org/sample-app" && p2?.FullName == "sample-org/sample-app" && p4?.FullName == "sample-org/sample-app" && p1.IsGitHubCom,
            "GitHub: remote の URL を解析 (https / scp 形式 / ユーザー名付き)");
        Check(p3 != null && !p3.IsGitHubCom && p3.ApiBase == "https://github.example.co.jp/api/v3", $"GitHub: Enterprise の API URL ({p3?.ApiBase})");

        foreach (var (url, host) in new[]
        {
            ("http://github.com/o/r", "github.com"), ("https://github.com:443/o/r.git/", "github.com"), ("https://user:pa%40ss@github.com/o/r.git", "github.com"),
            ("ssh://git@github.com/o/r.git", "github.com"), ("ssh://git@ssh.github.com:443/o/r.git", "github.com"), ("git@ssh.github.com:o/r.git", "github.com"),
            ("git@github-work:o/r.git", "github-work"), ("git@github.com_work:o/r.git", "github.com_work"), ("github_2:o/r", "github_2"),
            ("https://GitHub.example.com:8443/o/r.git", "GitHub.example.com"), ("git@github.example.com:o/r", "github.example.com"), ("git://github.example.com/o/r", "github.example.com"),
        })
            Check(GitHubRepoRef.Parse(url) is { FullName: "o/r" } g && g.Host == host, $"GitHub: URL のホスト ({url})");

        // ホストの部分に区切りの文字を混ぜた URL は、別のサーバーを GitHub と取り違えないように、対象にしない
        {
            var urls = new[]
            {
                "https://evil.example?.github.com/o/r.git", "https://evil.example#.github.com/o/r.git", @"https://evil.example\.github.com/o/r.git",
                "https://evil.example%2f.github.com/o/r.git", "https://evil.example .github.com/o/r.git", "https://a@evil.example?.github.com:443/o/r.git",
                "ssh://git@evil.example?.github.com/o/r.git", "git@evil.example?.github.com:o/r.git", @"git@evil.example\.github.com:o/r.git",
                "https://github.com@evil.example/o/r.git", "https://github.com:x@evil.example/o/r.git", "https://a@github.com@evil.example/o/r.git",
                "https://evil.example?@github.com/o/r.git", "https://evil.example#@github.com/o/r.git", "https://evil.example/a/b/c@github.com:o/r.git",
                "https://evil.example@.github.com/o/r.git", "https://a..github.com/o/r.git", "git@.github.com:o/r.git",
            };
            var dir3 = Path.Combine(Path.GetTempPath(), "edamichi-selftest-host-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir3);
            await GitRunner.RunAsync(dir3, new[] { "init", "-q" });
            await GitRunner.RunAsync(dir3, new[] { "remote", "add", "origin", "https://github.com/o/r.git" });
            var hrepo = (await GitRepo.OpenAsync(dir3))!;
            Check(await GitHubService.DetectAsync(hrepo, new[] { "origin" }) is { Repo.Host: "github.com" }, "GitHub: 普通の URL のリモートは GitHub とみなす");
            foreach (var url in urls)
            {
                await GitRunner.RunAsync(dir3, new[] { "config", "remote.origin.url", url });
                Check(await GitHubService.DetectAsync(hrepo, new[] { "origin" }) == null, $"GitHub: 別のサーバーを GitHub とみなさない ({url})");
            }
            try { Directory.Delete(dir3, true); } catch { }
        }

        // 環境変数のトークンは、どのホストのものか分からない。github.com と、GH_HOST で指定したホストだけに使う
        {
            var tokens = new[] { "GH_TOKEN", "GITHUB_TOKEN", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN" };
            var saved = tokens.Append("GH_HOST").Append("EDAMICHI_GITHUB_TOKEN").ToDictionary(n => n, Environment.GetEnvironmentVariable);
            Edamichi.Git.GhCli.Exe = "gh-is-broken";   // 本物の gh と Git Credential Manager には聞かない
            GitRunner.GitExe = "git-is-broken";
            try
            {
                foreach (var n in tokens) Environment.SetEnvironmentVariable(n, "dummy");
                Environment.SetEnvironmentVariable("EDAMICHI_GITHUB_TOKEN", " dummy-edamichi ");
                int Passed(string host, string? user = null) => tokens.Count(GitHubClient.CreateTokenStartInfo(host, user).Environment.ContainsKey);
                async Task<string?> Token(string host) => (await GitHubClient.GetTokenAsync(host, Path.GetTempPath())).Token;

                Environment.SetEnvironmentVariable("GH_HOST", null);
                Check(Passed("github.com") == 4 && Passed("GitHub.com", "me") == 4 && Passed("foo.github.com") == 4, "GitHub: github.com では、環境変数のトークンを gh に渡す");
                Check(Passed("github.example.com") == 0 && Passed("github.example.com", "me") == 0 && Passed("github.com.example.com") == 0 && Passed("notgithub.com") == 0,
                    "GitHub: ほかのホストでは、環境変数のトークンを gh に渡さない");
                Check(await Token("github.com") == "dummy-edamichi" && await Token("GitHub.com") == "dummy-edamichi", "GitHub: EDAMICHI_GITHUB_TOKEN を github.com に使う");
                Check(await Token("github.example.com") == null && await Token("github.com.example.com") == null, "GitHub: EDAMICHI_GITHUB_TOKEN をほかのホストに使わない");

                Environment.SetEnvironmentVariable("GH_HOST", "github.example.com");
                Check(Passed("GitHub.example.com") == 4 && await Token("GitHub.example.com") == "dummy-edamichi" && Passed("github.com") == 4 && await Token("github.com") == "dummy-edamichi",
                    "GitHub: GH_HOST のホストには、環境変数のトークンを使う");
                Check(Passed("github.other.example") == 0 && await Token("github.other.example") == null, "GitHub: GH_HOST があっても、ほかのホストには使わない");
                int PassedToLogin(string host) => tokens.Count(GhLogin.CreateStartInfo(Path.GetTempPath(), host).Environment.ContainsKey);
                Check(PassedToLogin("github.other.example") == 0 && PassedToLogin("github.example.com") == 4 && PassedToLogin("github.com") == 4,
                    "GitHub: 使わない環境変数のトークンは、gh のログインにも渡さない (あると gh がログインを断る)");

                var psi = GitHubClient.CreateTokenStartInfo("github.example.com", "me");
                Check(psi.ArgumentList.SequenceEqual(new[] { "auth", "token", "--hostname", "github.example.com", "--user", "me" })
                      && GitHubClient.CreateTokenStartInfo("github.com").ArgumentList.SequenceEqual(new[] { "auth", "token", "--hostname", "github.com" })
                      && psi.Environment["GH_PROMPT_DISABLED"] == "1", "GitHub: gh auth token の引数");

                // git の資格情報のヘルパーが gh auth git-credential のときも、gh は渡された環境変数のトークンを返す
                Environment.SetEnvironmentVariable("EDAMICHI_GITHUB_TOKEN", null);
                GitRunner.GitExe = "git";
                var credDir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-cred-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(credDir);
                await GitRunner.RunAsync(credDir, new[] { "init", "-q" });
                await GitRunner.RunAsync(credDir, new[] { "config", "--add", "credential.helper", "" });   // 本物のヘルパーを呼ばない
                await GitRunner.RunAsync(credDir, new[] { "config", "--add", "credential.helper",
                    "!f() { echo username=u; echo \"password=" + string.Concat(tokens.Select(n => "$" + n)) + "\"; }; f" });
                async Task<string?> FromHelper(string host) => (await GitHubClient.GetTokenAsync(host, credDir)).Token;
                var all = string.Concat(tokens.Select(_ => "dummy"));
                Check(await FromHelper("github.com") == all && await FromHelper("github.example.com") == all, "GitHub: git の資格情報のヘルパーにも、github.com と GH_HOST のホストでは環境変数のトークンを渡す");
                Check(await FromHelper("github.other.example") == null, "GitHub: git の資格情報のヘルパーにも、ほかのホストでは環境変数のトークンを渡さない");
                try { Directory.Delete(credDir, true); } catch { }
            }
            finally
            {
                foreach (var (n, v) in saved) Environment.SetEnvironmentVariable(n, v);
                (Edamichi.Git.GhCli.Exe, GitRunner.GitExe) = ("gh", "git");
            }
        }

        // 初期化したばかりのリポジトリ (コミットなし・core.autocrlf=true・LF のファイル):
        // 未追跡ファイルの差分 (diff --no-index は差分があると終了コード 1) や HEAD の確認で、失敗を報告しない
        {
            var fresh = Path.Combine(Path.GetTempPath(), "edamichi-selftest-fresh-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(fresh);
            await GitRunner.RunAsync(fresh, new[] { "init", "-b", "main" });
            await GitRunner.RunAsync(fresh, new[] { "config", "core.autocrlf", "true" });
            File.WriteAllText(Path.Combine(fresh, "app.manifest"), "<assembly>\n  <trustInfo/>\n</assembly>\n");
            var frepo = (await GitRepo.OpenAsync(fresh))!;
            var freshFailures = new List<string>();
            frepo.CommandFinished += (cmd, r) => { if (!r.Ok) freshFailures.Add(cmd + " — " + r.Message); };
            var refs0 = await frepo.GetRefsAsync();
            var st0 = await frepo.GetStatusAsync();
            var untracked = new FileItem { Path = "app.manifest", Status = '?' };
            var freshDiff = Encoding.UTF8.GetString(await frepo.GetWorkingDiffAsync(untracked));
            await frepo.StageAsync(new[] { "app.manifest" });
            await frepo.UnstageAsync(new[] { "app.manifest" });   // コミットがないときは rm --cached
            Check(refs0.HeadSha == null && st0.Any(e => e.Path == "app.manifest") && freshDiff.Contains("+<assembly>") && freshFailures.Count == 0,
                "新しいリポジトリ: 未追跡ファイルの差分・ステージ・解除で失敗を報告しない" + (freshFailures.Count > 0 ? " (" + string.Join(" / ", freshFailures) + ")" : ""));
            try { Directory.Delete(fresh, true); } catch { }
        }

        // タブのグループの色: ラベルは白い文字なので、どの色も白とのコントラスト比 4.5 以上 (WCAG AA)
        {
            static double Lum(string hex)
            {
                double Ch(int i) { var c = Convert.ToInt32(hex.Substring(1 + i * 2, 2), 16) / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
                return 0.2126 * Ch(0) + 0.7152 * Ch(1) + 0.0722 * Ch(2);
            }
            var low = Edamichi.TabGroup.Palette.Where(p => 1.05 / (Lum(p.Hex) + 0.05) < 4.5).Select(p => p.Key).ToList();
            Check(low.Count == 0, "タブのグループ: すべての色で白い文字が読める (コントラスト比 4.5 以上)" + (low.Count > 0 ? " (" + string.Join(", ", low) + ")" : ""));
        }

        // コンフリクトの判定 (「コンフリクトを解決」のボタンを出すか)
        Check(Edamichi.GitHub.PullMerge.HasConflict(new GhItem { Mergeable = false })
              && Edamichi.GitHub.PullMerge.HasConflict(new GhItem { MergeableState = "dirty" })
              && !Edamichi.GitHub.PullMerge.HasConflict(new GhItem { Mergeable = true, MergeableState = "clean" })
              && !Edamichi.GitHub.PullMerge.HasConflict(new GhItem()),
            "PR: コンフリクトありのときだけ「コンフリクトを解決」を出す");

        // PR の見出しのチェックのチップは短く: 「チェック完了・9/9」
        {
            string Chip(string k, int d, int t) => Edamichi.GitHub.PullMerge.ChecksLabel(k, d, t);
            Check(Chip("ok", 9, 9).EndsWith("9/9", StringComparison.Ordinal) && Chip("fail", 9, 9).EndsWith("9/9", StringComparison.Ordinal) && Chip("running", 4, 9).EndsWith("4/9", StringComparison.Ordinal) && !Chip("ok", 9, 9).Contains(" 9/9")
                  && new[] { Chip("ok", 9, 9), Chip("fail", 9, 9), Chip("running", 9, 9) }.Distinct().Count() == 3,
                "PR: チェックのチップは「状態・完了数/全体」の短い表記");
        }

        // マージした PR の手元のブランチ: PR の最後のコミットに含まれていれば消してよい、手元にだけあるコミットがあれば残す
        {
            var md = Path.Combine(Path.GetTempPath(), "edamichi-selftest-mergedlocal-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(md);
            async Task<string> G(params string[] a) => (await GitRunner.RunAsync(md, a)).Stdout.Trim();
            await G("init", "-b", "main");
            await G("config", "user.name", "t"); await G("config", "user.email", "t@example.com");
            File.WriteAllText(Path.Combine(md, "a.txt"), "1\n");
            await G("add", "."); await G("commit", "-m", "1");
            var older = await G("rev-parse", "HEAD");
            File.WriteAllText(Path.Combine(md, "a.txt"), "2\n");
            await G("commit", "-am", "2");
            var head = await G("rev-parse", "HEAD");          // PR の最後のコミット
            await G("checkout", "-b", "extra");
            File.WriteAllText(Path.Combine(md, "a.txt"), "3\n");
            await G("commit", "-am", "3");
            var ahead = await G("rev-parse", "HEAD");         // 手元にだけあるコミット
            Check(await GitRepo.IsContainedInAsync(md, head, head)
                  && await GitRepo.IsContainedInAsync(md, older, head)
                  && !await GitRepo.IsContainedInAsync(md, ahead, head)
                  && !await GitRepo.IsContainedInAsync(md, older, null)
                  && !await GitRepo.IsContainedInAsync(md, older, "0123456789abcdef0123456789abcdef01234567"),
                "マージ後の手元のブランチ: PR に含まれていれば削除、手元にだけあるコミットや不明な PR なら残す");
            try { Directory.Delete(md, true); } catch { }
        }

        // ローカルの変更で切り替えられないチェックアウト: git の出力から判定し、止めたファイルを取り出す
        {
            var cd = Path.Combine(Path.GetTempPath(), "edamichi-selftest-co-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(cd);
            async Task G(params string[] a) => await GitRunner.RunAsync(cd, a);
            await G("init", "-b", "main");
            await G("config", "user.name", "t"); await G("config", "user.email", "t@example.com");
            File.WriteAllText(Path.Combine(cd, "a.txt"), "1\n");
            await G("add", "."); await G("commit", "-m", "1");
            await G("checkout", "-b", "other");
            File.WriteAllText(Path.Combine(cd, "a.txt"), "2\n");
            await G("commit", "-am", "2");
            await G("checkout", "main");
            File.WriteAllText(Path.Combine(cd, "a.txt"), "local\n");      // other と重なる変更
            var co = await GitRunner.RunAsync(cd, new[] { "checkout", "other" });
            Check(!co.Ok && CheckoutBlock.IsBlocked(co.Message) && CheckoutBlock.Files(co.Message).SequenceEqual(new[] { "a.txt" })
                  && !CheckoutBlock.IsBlocked("error: pathspec 'nope' did not match any file(s) known to git"),
                "チェックアウト: ローカルの変更で止められたことと、そのファイルを判定");
            try { Directory.Delete(cd, true); } catch { }
        }

        // gh のアカウント (gh auth status の JSON / 文字の出力、切り替え・ログアウト)
        {
            var json = "{\"hosts\":{\"github.com\":[{\"state\":\"success\",\"active\":false,\"host\":\"github.com\",\"login\":\"you-work\",\"tokenSource\":\"keyring\",\"gitProtocol\":\"https\"}," +
                       "{\"state\":\"success\",\"active\":true,\"host\":\"github.com\",\"login\":\"you-dev\",\"tokenSource\":\"keyring\",\"gitProtocol\":\"ssh\"}]," +
                       "\"ghe.example.co.jp\":[{\"state\":\"error\",\"error\":\"token is invalid\",\"active\":true,\"host\":\"ghe.example.co.jp\",\"login\":\"taro\",\"tokenSource\":\"keyring\",\"gitProtocol\":\"https\"}]}}";
            var acc = GhAuth.ParseJson(json);
            Check(acc.Select(x => $"{x.Host}/{x.User}/{x.Active}/{x.Ok}").SequenceEqual(new[] { "github.com/you-dev/True/True", "github.com/you-work/False/True", "ghe.example.co.jp/taro/True/False" })
                  && acc[0].Protocol == "ssh" && acc[2].Error == "token is invalid", "gh アカウント: --json の解析 (使用中を先に、ホストごと)");
            var text = "github.com\n  ✓ Logged in to github.com account you-dev (keyring)\n  - Active account: true\n  - Git operations protocol: https\n  - Token: gho_****\n\n" +
                       "  X Failed to log in to github.com account old-me (keyring)\n  - Active account: false\n  - The token in keyring is invalid.\n  - To re-authenticate, run: gh auth login -h github.com\n";
            var acc2 = GhAuth.ParseText(text);
            var acc3 = GhAuth.ParseText("github.com\n  ✓ Logged in to github.com as legacy (oauth_token)\n  ✓ Git operations for github.com configured to use https protocol.\n");
            Check(acc2.Count == 2 && acc2[0].User == "you-dev" && acc2[0].Active && acc2[0].Protocol == "https" && !acc2[1].Ok && !acc2[1].Active && acc2[1].Error == "The token in keyring is invalid."
                  && acc3.Single().User == "legacy" && acc3[0].Active, "gh アカウント: 文字の出力 (新旧の gh) の解析");

            // ブラウザでのログイン: gh の出力からワンタイムコードと URL を読む (いまの gh / 古い gh)
            var (c1, u1) = GhLogin.ParseCode("\n! One-time code (07D5-166B) copied to clipboard\nOpen this URL to continue in your web browser: https://github.com/login/device\n");
            var (c2, u2) = GhLogin.ParseCode("! First copy your one-time code: AB12-CD34\nPress Enter to open github.com in your browser...");
            Check(c1 == "07D5-166B" && u1 == "https://github.com/login/device" && c2 == "AB12-CD34" && u2 == null
                  && GhLogin.ParseUser("✓ Authentication complete.\n✓ Logged in as you-dev\n") == "you-dev", "ログイン: ワンタイムコード・URL・ログインしたアカウントを読む");
            Edamichi.Git.GhCli.Fake = Edamichi.Git.GhCliFake.RunAsync;
            Edamichi.Git.GhCliFake.LoginDelayMs = 50;
            var savedAccounts = Edamichi.Git.GhCliFake.Accounts.ToList();
            try
            {
                string? gotCode = null;
                var gl = new GhLogin();
                gl.CodeReady += (c, u) => gotCode = c + " " + u;
                var lr = await gl.RunAsync(Path.GetTempPath(), "github.com", CancellationToken.None);
                var env = await GhAuth.EnvForAsync(Path.GetTempPath(), "github.com", "you-work");
                var asWork = await Edamichi.Git.GhCli.StatusAsync(Path.GetTempPath(), env);
                var asActive = await Edamichi.Git.GhCli.StatusAsync(Path.GetTempPath());
                Check(lr.Ok && lr.User == "new-user" && gotCode == "ABCD-1234 https://github.com/login/device"
                      && asWork.Login == "you-work" && asActive.Login == "new-user", "ログイン (偽の gh): コードを知らせてログイン、リポジトリごとのアカウントで gh を動かす");
            }
            finally
            {
                Edamichi.Git.GhCli.Fake = null;
                Edamichi.Git.GhCliFake.Accounts.Clear();
                Edamichi.Git.GhCliFake.Accounts.AddRange(savedAccounts);   // ほかのテストのために元に戻す
            }

            // Edamichi の既定のアカウント: 設定 (ホストは大文字小文字を区別しない) と、git の認証のユーザー名
            {
                var st = new Edamichi.Settings();
                st.SetDefaultAccount("GitHub.com", "you-work");
                st.SetDefaultAccount("ghe.example.com", "corp-me");
                st.SetDefaultAccount("github.com", "you-dev");   // 上書き (キーは 1 つ)
                var defOk = st.DefaultAccountFor("github.com") == "you-dev" && st.DefaultAccounts.Count == 2 && st.DefaultAccountFor("other.example") == null;
                st.SetDefaultAccount("ghe.example.com", null);
                defOk &= st.DefaultAccounts.Count == 1;

                var adir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-acct-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(adir);
                await GitRunner.RunAsync(adir, new[] { "init", "-q" });
                var arepo = (await GitRepo.OpenAsync(adir))!;
                var defaults = new Dictionary<string, string> { ["github.com"] = "you-dev", ["ghe.example.com"] = "corp-me" };
                // リポジトリの設定がなければ既定のユーザー名が git に渡る
                arepo.ConfigArgs = await GitRepo.DefaultCredentialArgsAsync(adir, defaults);
                var cu1 = (await arepo.RunAsync("config", "--get", "credential.https://github.com.username")).Stdout.Trim();
                var cu2 = (await arepo.RunAsync("config", "--get", "credential.https://ghe.example.com.username")).Stdout.Trim();
                // リポジトリごとの設定 (git の設定ファイル) があるホストは、既定で上書きしない
                await GitRunner.RunAsync(adir, new[] { "config", "--local", "credential.https://github.com.username", "you-work" });
                arepo.ConfigArgs = await GitRepo.DefaultCredentialArgsAsync(adir, defaults);
                var cu3 = (await arepo.RunAsync("config", "--get", "credential.https://github.com.username")).Stdout.Trim();
                var cu4 = (await arepo.RunAsync("config", "--get", "credential.https://ghe.example.com.username")).Stdout.Trim();
                var none = await GitRepo.DefaultCredentialArgsAsync(adir, new Dictionary<string, string>());
                Check(defOk && cu1 == "you-dev" && cu2 == "corp-me" && cu3 == "you-work" && cu4 == "corp-me" && none.Length == 0,
                      "既定のアカウント: 設定と git の認証のユーザー名 (リポジトリごとの設定が優先)");
                try { Directory.Delete(adir, true); } catch { }

                // 既定は必ず 1 つ: 未設定なら gh の使用中、ログアウトしたアカウントが既定なら残ったもの、設定済みならそのまま
                GhAccount Acc(string host, string user, bool active) => new(host, user, active, true, "keyring", "https", null);
                var n = new Edamichi.Settings();
                var list1 = new[] { Acc("github.com", "you-dev", true), Acc("github.com", "you-work", false), Acc("ghe.example.com", "corp-me", false) };
                var ch1 = n.NormalizeDefaultAccounts(list1);
                var nOk = ch1 && n.DefaultAccountFor("github.com") == "you-dev" && n.DefaultAccountFor("ghe.example.com") == "corp-me";
                n.SetDefaultAccount("github.com", "you-work");
                nOk &= !n.NormalizeDefaultAccounts(list1) && n.DefaultAccountFor("github.com") == "you-work";   // ログインしても既定は変わらない
                var list2 = new[] { Acc("github.com", "you-dev", true), Acc("ghe.example.com", "corp-me", false) };   // you-work をログアウト
                nOk &= n.NormalizeDefaultAccounts(list2) && n.DefaultAccountFor("github.com") == "you-dev";
                Check(nOk, "既定のアカウント: 常に 1 つに決まる (未設定・ログアウト時は gh の使用中、設定済みは保つ)");
            }

            // 本物の gh があれば、空の設定フォルダ (GH_CONFIG_DIR) で切り替え・ログアウトを確かめる (ネットワークにもふだんのログインにも触らない)
            var cfg = Path.Combine(Path.GetTempPath(), "edamichi-selftest-ghcfg-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(cfg);
            File.WriteAllText(Path.Combine(cfg, "hosts.yml"),
                "example.invalid:\n    users:\n        test-user:\n            oauth_token: fake-1\n        other-user:\n            oauth_token: fake-2\n    git_protocol: https\n    user: test-user\n    oauth_token: fake-1\n");
            var oldCfg = Environment.GetEnvironmentVariable("GH_CONFIG_DIR");
            Environment.SetEnvironmentVariable("GH_CONFIG_DIR", cfg);
            try
            {
                var sw = await GhAuth.SwitchAsync(cfg, "example.invalid", "other-user");
                if (sw.ExitCode == -1) Console.WriteLine("  SKIP gh アカウント: gh がないので本物での確認は省略");
                else
                {
                    var afterSwitch = File.ReadAllText(Path.Combine(cfg, "hosts.yml"));
                    var lo = await GhAuth.LogoutAsync(cfg, "example.invalid", "test-user");
                    var afterLogout = File.ReadAllText(Path.Combine(cfg, "hosts.yml"));
                    Check(sw.Ok && afterSwitch.Contains("user: other-user") && lo.Ok && !afterLogout.Contains("test-user:"),
                        "gh アカウント: 本物の gh で切り替え・ログアウト (分離した設定)");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("GH_CONFIG_DIR", oldCfg);
                try { Directory.Delete(cfg, true); } catch { }
            }
        }

        var mock = MockGitHub.StartNew();
        int port = new Uri(mock.Url).Port;
        var second = MockGitHub.StartNew(port);
        Check(second.Url != mock.Url, "偽の GitHub: 使用中のポートを避けて始める");
        second.Stop();
        var repoRef = new GitHubRepoRef("github.com", MockGitHub.Owner, MockGitHub.Name);
        var gh = new GitHubClient(repoRef, "test-token", $"http://localhost:{port}");
        try
        {
            // ---- コミットの名前とメール (アカウントごと) とリポジトリのページの URL
            {
                var api = $"http://localhost:{port}";
                var idWork = await AccountIdentities.FromApiAsync("github.com", api, "test-you-work");
                var idDev = await AccountIdentities.FromApiAsync("github.com", api, "test-you-dev");
                Check(idWork is { Name: "Work Account", Email: "you-work@example.co.jp" } && idDev is { Name: "Dev Account", Email: "1001+you-dev@users.noreply.github.com" }
                      && CommitIdentity.FromGitHubUser("ghe.example.com", "corp-me", 5, null, null) == null
                      && CommitIdentity.FromGitHubUser("github.com", "nameless", 7, null, null) is { Name: "nameless", Email: "7+nameless@users.noreply.github.com" },
                    "コミットの名前とメール: GitHub のプロフィール (公開メール、なければ noreply。GHE で公開メールがなければ決めない)");

                var st = new Edamichi.Settings();
                st.SetIdentity("GitHub.com", "You-Work", idWork);
                Check(st.IdentityFor("github.com", "you-work")?.Email == "you-work@example.co.jp" && st.IdentityFor("github.com", "you-dev") == null,
                    "コミットの名前とメール: アカウントごとに保存 (ホスト・ユーザーの大文字小文字は区別しない)");

                var idir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-ident-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(idir);
                await GitRunner.RunAsync(idir, new[] { "init", "-q" });
                // テスト用のリポジトリの名前とメール (グローバルの設定がない環境でも動くように)
                await GitRunner.RunAsync(idir, new[] { "config", "--local", "user.name", "Local Person" });
                await GitRunner.RunAsync(idir, new[] { "config", "--local", "user.email", "local@example.com" });
                var irepo = (await GitRepo.OpenAsync(idir))!;
                async Task<string> Author() => (await irepo.RunAsync("log", "-1", "--format=%an <%ae>|%cn <%ce>")).Stdout.Trim();
                async Task CommitFile(string name, CommitIdentity? author = null, bool amend = false)
                {
                    File.WriteAllText(Path.Combine(idir, name), name);
                    await irepo.StageAllAsync();
                    await irepo.CommitAsync("add " + name, amend, author);
                }
                // 既定のアカウント: リポジトリの git の設定 (user.email) があればそちら
                irepo.ConfigArgs = await GitRepo.IdentityArgsAsync(idir, idWork, overrideLocal: false);
                await CommitFile("a.txt");
                var a1 = await Author();
                // リポジトリ用のアカウント: リポジトリの設定より優先 (コミットした人も同じ)
                irepo.ConfigArgs = await GitRepo.IdentityArgsAsync(idir, idWork, overrideLocal: true);
                await CommitFile("b.txt");
                var a2 = await Author();
                // このコミットだけ別のアカウント
                await CommitFile("c.txt", idDev);
                var a3 = await Author();
                // マージなどほかの操作も同じ名前とメール (-c はすべての git に付く)
                await irepo.ExecAsync("tag", "-a", "v1", "-m", "tag");
                var tagger = (await irepo.RunAsync("for-each-ref", "refs/tags/v1", "--format=%(taggername) %(taggeremail)")).Stdout.Trim();
                // アメンド: いつもの設定なら作成者は保つ、別のアカウントを選んだら作成者も変える
                await CommitFile("d.txt", null, amend: true);
                var a4 = await Author();
                await CommitFile("e.txt", idWork, amend: true);
                var a5 = await Author();
                Check(a1 == "Local Person <local@example.com>|Local Person <local@example.com>"
                      && a2 == "Work Account <you-work@example.co.jp>|Work Account <you-work@example.co.jp>"
                      && a3 == "Dev Account <1001+you-dev@users.noreply.github.com>|Dev Account <1001+you-dev@users.noreply.github.com>"
                      && tagger == "Work Account <you-work@example.co.jp>"
                      && a4 == "Dev Account <1001+you-dev@users.noreply.github.com>|Work Account <you-work@example.co.jp>"
                      && a5 == "Work Account <you-work@example.co.jp>|Work Account <you-work@example.co.jp>",
                    $"コミットの名前とメール: リポジトリのアカウントで作成 (既定はリポジトリの設定を尊重)・このコミットだけ別のアカウント・タグ・アメンド ({a1} / {a2} / {a3} / {tagger} / {a4} / {a5})");
                try { Directory.Delete(idir, true); } catch { }

                var webOk = RemoteUrl.ToWebUrl("https://github.com/sample-org/sample-app.git") == "https://github.com/sample-org/sample-app"
                    && RemoteUrl.ToWebUrl("git@github.com:sample-org/sample-app.git") == "https://github.com/sample-org/sample-app"
                    && RemoteUrl.ToWebUrl("ssh://git@ssh.github.com:443/sample-org/sample-app.git") == "https://github.com/sample-org/sample-app"
                    && RemoteUrl.ToWebUrl("https://user:secret@gitlab.example.com/group/sub/app.git") == "https://gitlab.example.com/group/sub/app"
                    && RemoteUrl.ToWebUrl("git@ssh.dev.azure.com:v3/org/proj/repo") == "https://dev.azure.com/org/proj/_git/repo"
                    && RemoteUrl.ToWebUrl("http://intranet.local/scm/app.git/") == "http://intranet.local/scm/app"
                    && RemoteUrl.ToWebUrl(@"C:\repos\app") == null && RemoteUrl.ToWebUrl("C:/repos/app") == null && RemoteUrl.ToWebUrl(@"\\server\share\app.git") == null;
                Check(webOk, "リポジトリのページ: リモートの URL (HTTPS / SSH / 認証情報付き / Azure DevOps) → ブラウザの URL、ローカルのパスは対象外");
            }

            // ---- 通知センター (Notifications API)
            {
                var api = $"http://localhost:{port}";
                var cDev = new GitHubNotificationClient("github.com", "you-dev", "test-you-dev", api);
                var cWork = new GitHubNotificationClient("github.com", "you-work", "test-you-work", api);
                var store = new NotificationStore();
                var fresh0 = await store.RefreshAsync(new[] { cDev, cWork });
                Check(store.Items.Count == 9 && store.UnreadCount == 5 && fresh0.Count == 0 && store.Errors.Count == 0,
                    $"通知: 2 アカウント分をまとめる (PR / Issue だけ 9 件、未読 5 件、初回は新着として知らせない) ({store.Items.Count}, {store.UnreadCount}, {fresh0.Count})");
                var n12 = store.Items.First(n => n.Id == "3001");
                var n7 = store.Items.First(n => n.Id == "3002");
                Check(n12.Number == 12 && n12.IsPull && n12.ReasonText == "メンション" && n12.HtmlUrl == "https://github.com/sample-org/sample-app/pull/12"
                      && n7.Number == 7 && !n7.IsPull && n7.ReasonText == "あなたが作成" && n7.HtmlUrl == "https://github.com/sample-org/sample-app/issues/7"
                      && store.Items.First(n => n.Id == "4001").Account == "you-work",
                    "通知: 番号・種類・理由 (日本語)・ブラウザの URL・受け取ったアカウント");
                Check(store.Items.Count(n => GhNotification.MatchesFilter(n, "mention")) == 3
                      && store.Items.Count(n => GhNotification.MatchesFilter(n, "author")) == 2
                      && store.Items.Count(n => GhNotification.MatchesFilter(n, "comment")) == 2
                      && store.Items.Select(n => n.UpdatedAt).SequenceEqual(store.Items.Select(n => n.UpdatedAt).OrderByDescending(t => t)),
                    "通知: 絞り込み (メンション・作成した・コメントした) と新しい順");

                int before304 = mock.NotifNotModified;
                var fresh1 = await store.RefreshAsync(new[] { cDev, cWork });
                Check(mock.NotifNotModified == before304 + 2 && fresh1.Count == 0 && store.Items.Count == 9,
                    "通知: 2 回目からは差分の確認 (If-Modified-Since → 304 で読み直さない)");

                mock.BumpNotification("you-dev", "3005", "jiro", "もう 1 点だけ: 保存ボタンの位置を右に揃えてください。");
                var fresh2 = await store.RefreshAsync(new[] { cDev, cWork });
                Check(fresh2.Count == 1 && fresh2[0].Id == "3005" && fresh2[0].Unread && store.UnreadCount == 6,
                    $"通知: 新しい返信が来たスレッドは新着として返し、未読に戻る ({fresh2.Count})");

                await store.LoadLatestCommentsAsync();
                Check(n12.LatestAuthor == null && store.Items.First(n => n.Id == "3001").LatestAuthor == "hanako"
                      && store.Items.First(n => n.Id == "3005").LatestBody!.Contains("保存ボタン"),
                    "通知: 最新のコメント (投稿者と本文) を読み込む");
                var (foreignUser, _) = await cDev.GetLatestCommentAsync("https://example.invalid/repos/x/y/issues/comments/1");
                Check(foreignUser == null && !cDev.SameOrigin(new Uri("https://example.invalid/")) && cDev.SameOrigin(new Uri(api + "/x")),
                    "通知: API 以外のサーバーにはトークンを送らない");

                await store.MarkReadAsync(store.Items.First(n => n.Id == "3001"));
                Check(!mock.IsNotificationUnread("you-dev", "3001") && store.UnreadCount == 5, "通知: 開くと既読 (GitHub 側も既読)");
                await store.RefreshAsync(new[] { cDev, cWork });
                Check(!store.Items.First(n => n.Id == "3001").Unread && store.UnreadCount == 5, "通知: 既読にしたあとの取得でも既読のまま");

                await store.MarkAllReadAsync();
                Check(store.UnreadCount == 0 && !mock.IsNotificationUnread("you-work", "4001") && !mock.IsNotificationUnread("you-dev", "3003"),
                    "通知: すべて既読 (両方のアカウント)");

                var expired = new GitHubNotificationClient("github.com", "old-me", "test-expired", api);
                await store.RefreshAsync(new[] { cDev, expired });
                Check(store.Errors.Count == 1 && store.Errors[0].Contains("old-me") && store.Items.All(n => n.Account == "you-dev"),
                    "通知: 取得できないアカウントはエラーを出し、ほかのアカウントの通知は出す (外したアカウントの通知は消える)");
            }

            var pulls = await gh.ListPullsAsync("open");
            Check(pulls.Count == 2 && pulls.All(p => p.IsPull) && pulls.Any(p => p.Draft), $"GitHub: オープンな PR の一覧 ({pulls.Count} 件, 下書きを含む)");
            var issues = await gh.ListIssuesAsync("open");
            Check(issues.Count is > 0 and < GitHubClient.PageSize && issues.All(i => !i.IsPull) && issues.Any(i => i.Number == 10) && !issues.Any(i => i.Number is 12 or 9),
                $"GitHub: Issue の一覧から PR を除く (1 ページ目 {issues.Count} 件)");
            var all = await gh.ListPullsAsync("all");
            Check(all.Any(p => p.IsMerged && p.StateKey == "merged" && p.StateText == Edamichi.Terms.State("merged")), "GitHub: マージ済みの PR を判定");
            // 状態の名前は Git 用語の設定に合わせる (英語の用語: Open / Merged、カタカナ: オープン / マージ済み)
            {
                var keep = Edamichi.Terms.English;
                Edamichi.Terms.English = true;
                bool en = Edamichi.Terms.State("open") == "Open" && Edamichi.Terms.State("merged") == "Merged" && Edamichi.Terms.State("closed") == "Closed" && Edamichi.Terms.State("draft") == "Draft";
                Edamichi.Terms.English = false;
                bool ja = Edamichi.Loc.English || (Edamichi.Terms.State("open") == "オープン" && Edamichi.Terms.State("merged") == "マージ済み" && Edamichi.Terms.State("closed") == "クローズ");
                Edamichi.Terms.English = keep;
                Check(en && ja, "GitHub: 状態の名前が Git 用語の設定に合う (Open / オープン)");
            }

            var pr = await gh.GetPullAsync(12);
            Check(pr.Head?.Ref == "feature/login-validation" && pr.Base?.Ref == "main" && pr.BranchText == "feature/login-validation → main", "GitHub: PR の詳細 (ブランチ)");
            var comments = await gh.ListCommentsAsync(12);
            Check(comments.Count == 2 && comments[1].User?.Login == MockGitHub.Me, "GitHub: コメントの取得");
            var files = await gh.ListPullFilesAsync(12);
            Check(files.Count == 2 && files[0].Patch!.StartsWith("@@", StringComparison.Ordinal), "GitHub: PR の変更ファイル");

            var issue = await gh.CreateIssueAsync("テストの Issue", "本文です", new[] { "bug" });
            Check(issue.Number == 13 && issue.Labels.Single().Name == "bug", $"GitHub: Issue を作成 (#{issue.Number})");
            var newPr = await gh.CreatePullAsync("テストの PR", "feature/x", "main", "説明", draft: true);
            Check(newPr.IsPull && newPr.Draft && newPr.Number == 14, $"GitHub: PR を作成 (#{newPr.Number}, 下書き)");

            var edited = await gh.UpdateAsync(issue, title: "テストの Issue (修正)", body: "本文を修正", labels: new[] { "bug", "urgent" });
            Check(edited.Title == "テストの Issue (修正)" && edited.Body == "本文を修正" && edited.Labels.Count == 2, "GitHub: タイトル・本文・ラベルを編集");
            var c = await gh.AddCommentAsync(issue.Number, "コメントします");
            var c2 = await gh.EditCommentAsync(c.Id, "コメントを修正");
            Check(c2.Body == "コメントを修正" && (await gh.ListCommentsAsync(issue.Number)).Single().Body == "コメントを修正", "GitHub: コメントの追加と編集");
            var closed = await gh.UpdateAsync(edited, state: "closed");
            Check(closed.State == "closed" && closed.StateText == Edamichi.Terms.State("closed"), "GitHub: クローズ");

            // G5: 自分の作業
            var review = await gh.SearchAsync(true, "review-requested:@me", "open");
            Check(review.Count == 1 && review[0].Number == 12 && review[0].IsPull, $"GitHub: レビュー依頼された PR を検索 ({string.Join(",", review.Select(r => r.Number))})");
            var assigned = await gh.SearchAsync(false, "assignee:@me", "open");
            Check(assigned.Count == 1 && assigned[0].Number == 10 && !assigned[0].IsPull, "GitHub: 担当の Issue を検索 (PR を含まない)");
            Check(await gh.SearchCountAsync(true, "review-requested:@me", "open") == 1 && await gh.SearchCountAsync(true, "review-requested:@me", "closed") == 0,
                "GitHub: 検索の件数 (状態で絞り込み)");
            // 件数のバッジは GraphQL で数える (REST の検索は 1 分に 30 回までなので使わない)
            int searchBefore = mock.SearchCalls, gqlBefore = mock.GraphQlCalls;
            var counts = await gh.OpenCountsAsync((true, "review-requested:@me"), (false, "assignee:@me"), (true, ""), (false, ""));
            Check(counts[0] == 1 && counts[1] == 1 && counts[2] == await gh.SearchCountAsync(true, "", "open") && counts[3] == await gh.SearchCountAsync(false, "", "open")
                  && mock.GraphQlCalls == gqlBefore + 1 && mock.SearchCalls == searchBefore + 2,
                $"GitHub: オープンな件数をまとめて数える (GraphQL 1 回・REST の検索を使わない) ({string.Join(",", counts)})");
            // 上限のメッセージ: どの上限か・あと何秒か
            using (var rl = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden))
            {
                var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
                rl.Headers.Add("x-ratelimit-resource", "search");
                rl.Headers.Add("x-ratelimit-limit", "30");
                rl.Headers.Add("x-ratelimit-remaining", "0");
                rl.Headers.Add("x-ratelimit-reset", "1800000042");
                var msg = GitHubClient.RateLimitMessage("API rate limit exceeded", rl.Headers, now);
                Check(msg.Contains("検索") && msg.Contains("30 回") && msg.Contains("42 秒"), "GitHub: 検索の上限のメッセージ (残り秒数) " + msg);
                rl.Headers.Remove("x-ratelimit-resource");
                rl.Headers.Remove("x-ratelimit-limit");
                rl.Headers.Remove("x-ratelimit-reset");
                rl.Headers.Add("x-ratelimit-limit", "5000");
                rl.Headers.Add("x-ratelimit-reset", "1800001500");
                msg = GitHubClient.RateLimitMessage("API rate limit exceeded", rl.Headers, now);
                Check(msg.Contains("1 時間あたり 5000 回") && msg.Contains("25 分"), "GitHub: API 全体の上限のメッセージ (残り分数) " + msg);
                rl.Headers.Add("retry-after", "60");
                msg = GitHubClient.RateLimitMessage("You have exceeded a secondary rate limit", rl.Headers, now);
                Check(msg.Contains("一時的に制限") && msg.Contains("1 分"), "GitHub: 短時間の使いすぎの制限のメッセージ " + msg);
            }

            // G3: CI のチェック
            var prDetail = await gh.GetPullAsync(12);
            var checks = await gh.GetChecksAsync(prDetail.Head!.Sha!);
            Check(checks.Checks.Count == 5 && checks.Fail == 1 && checks.Running == 1 && checks.Ok == 3 && checks.Key == "fail",
                $"GitHub: チェックの集計 ({checks.Text})");
            Check(checks.Done == 4 && checks.Progress == "5 件中 4 件完了" && checks.Breakdown == "失敗 1 件、実行中 1 件、成功 3 件",
                $"GitHub: チェックの何件中何件完了と内訳 (GitHub と同じ数え方) ({checks.Progress} / {checks.Breakdown})");
            // 成功 (200) なのに JSON でない応答 (空・プロキシのページ) でも、GitHubException にする (ほかの例外だとアプリが落ちる)
            foreach (var raw in new[] { "", "<html>Sign in</html>" })
            {
                mock.RawReply = raw;
                var calls = new Func<Task>[]
                {
                    () => gh.GetChecksAsync(prDetail.Head!.Sha!),
                    () => new GitHubNotificationClient("github.com", MockGitHub.Me, "test-token", $"http://localhost:{port}").ListAsync(null),
                };
                foreach (var (call, i) in calls.Select((c, i) => (c, i)))
                {
                    Exception? error = null;
                    try { await call(); } catch (Exception ex) { error = ex; }
                    Check(error is GitHubException, $"GitHub: JSON でない応答 ({(raw.Length == 0 ? "空" : "HTML")}、{(i == 0 ? "チェック" : "通知")}) をエラーとして扱う ({error?.GetType().Name})");
                }
            }
            mock.RawReply = null;
            // アプリの更新 (Velopack)。テスト用の差し替えで、確認・ダウンロード・適用の流れと表示用の値
            Edamichi.Updates.AppUpdater.Fake = new Edamichi.Updates.FakeUpdateBackend("0.5.0", "0.4.0");
            var upd = await Edamichi.Updates.AppUpdater.CheckAsync();
            var updProgress = -1;
            await Edamichi.Updates.AppUpdater.DownloadAsync(upd!, p => updProgress = p);
            Edamichi.Updates.AppUpdater.ApplyAfterExit(upd!);
            Check(Edamichi.Updates.AppUpdater.IsAvailable && Edamichi.Updates.AppUpdater.CurrentVersion == "0.4.0" && upd!.Version == "0.5.0"
                  && upd.ReleasePage == "https://github.com/kleusbalut/Edamichi/releases/tag/v0.5.0" && updProgress == 100
                  && ((Edamichi.Updates.FakeUpdateBackend)Edamichi.Updates.AppUpdater.Fake).Applied,
                "更新: 新しい版の確認・ダウンロード・適用 (テスト用の差し替え)");
            Check(Edamichi.Updates.AppUpdater.FormatSize(3_456_789) == "3.3 MB" && Edamichi.Updates.AppUpdater.FormatSize(123_886) == "120 KB" && Edamichi.Updates.AppUpdater.FormatSize(0) == "",
                "更新: ダウンロードの大きさの表示");
            // 配布元: ふだんは最新の Release の添付ファイルを直接読み (API の回数の制限を受けない)、一覧がないとき (404) だけ API で探す
            var feedDirect = new FakeUpdateSource();
            var feedApi = new FakeUpdateSource();
            var feedSource = new Edamichi.Updates.ReleaseFeedSource(feedDirect, feedApi);
            var feedLog = new Velopack.Logging.NullVelopackLogger();
            await feedSource.GetReleaseFeed(feedLog, "Edamichi", "win");
            await feedSource.DownloadReleaseEntry(feedLog, new Velopack.VelopackAsset(), "x", _ => { });
            Check(feedDirect.Feeds == 1 && feedDirect.Downloads == 1 && feedApi.Feeds == 0 && feedApi.Downloads == 0,
                "更新: 一覧とパッケージは最新の Release の添付ファイルから直接読む (GitHub の API を使わない)");
            feedDirect.Error = new System.Net.Http.HttpRequestException("404", null, System.Net.HttpStatusCode.NotFound);
            await feedSource.GetReleaseFeed(feedLog, "Edamichi", "win");
            await feedSource.DownloadReleaseEntry(feedLog, new Velopack.VelopackAsset(), "x", _ => { });
            Check(feedApi.Feeds == 1 && feedApi.Downloads == 1 && feedDirect.Downloads == 1,
                "更新: 最新の Release に一覧がまだないとき (404) は API で探し、パッケージもそこから取る");
            feedDirect.Error = new System.Net.Http.HttpRequestException("500", null, System.Net.HttpStatusCode.InternalServerError);
            var feedFailed = false;
            try { await feedSource.GetReleaseFeed(feedLog, "Edamichi", "win"); } catch (System.Net.Http.HttpRequestException) { feedFailed = true; }
            Check(feedFailed && feedApi.Feeds == 1, "更新: 404 以外の失敗では API に回さない");
            Check(Edamichi.Updates.AppUpdater.LatestDownloadUrl == "https://github.com/kleusbalut/Edamichi/releases/latest/download/",
                "更新: 最新の Release の添付ファイルの置き場所");
            Edamichi.Updates.AppUpdater.Fake = null;
            Check(!Edamichi.Updates.AppUpdater.IsAvailable, "更新: 開発中のビルドでは更新しない (Velopack で入れていない)");
            // 出来事 (Timeline API): 会話に出す 1 行 (コミットはまとめる・コメントなどは出さない・マージした PR の closed は出さない)
            var prEvents = await gh.ListTimelineAsync(12);
            var issueEvents = await gh.ListTimelineAsync(10);
            var tlPr = await gh.GetPullAsync(12);
            var evRows = Edamichi.Views.TimelineEvents.Build(prEvents, tlPr, dark: true);
            Check(prEvents.Count == 5 && evRows.Count == 4 && evRows[0].EventKind == "commit" && evRows[0].EventHtml!.Contains("2 件のコミット")
                  && evRows[1].EventHtml!.Contains("class=\"label\"") && evRows[1].EventHtml!.Contains("enhancement")
                  && evRows[2].EventHtml!.Contains("レビューを依頼") && evRows[3].EventHtml!.Contains("#10"),
                $"GitHub: プルリクエストの出来事 (コミット 2 件をまとめる・ラベル・レビューの依頼・言及) ({evRows.Count} 行)");
            var issue10 = await gh.GetIssueAsync(10);
            var issueRows = Edamichi.Views.TimelineEvents.Build(issueEvents, issue10, dark: false);
            Check(issueRows.Count == 3 && issueRows[1].EventHtml!.Contains("を担当にしました") && issueRows[2].EventHtml!.Contains("/pull/12"),
                "GitHub: Issue の出来事 (ラベル・担当・プルリクエストからの言及)");
            var mergedPr = new GhItem { IsPull = true, MergedAt = DateTimeOffset.Now, State = "closed", Base = new GhBranchRef { Ref = "main" } };
            var mergedRows = Edamichi.Views.TimelineEvents.Build(new[]
            {
                new GhTimelineEvent { Event = "merged", Actor = new GhUser { Login = "taro" }, CommitId = "abcdef1234567", CreatedAt = DateTimeOffset.Now },
                new GhTimelineEvent { Event = "closed", Actor = new GhUser { Login = "taro" }, CreatedAt = DateTimeOffset.Now },
                new GhTimelineEvent { Event = "subscribed", Actor = new GhUser { Login = "taro" }, CreatedAt = DateTimeOffset.Now },
            }, mergedPr, dark: true);
            Check(mergedRows.Count == 1 && mergedRows[0].EventKind == "merged" && mergedRows[0].EventHtml!.Contains("abcdef1"),
                "GitHub: マージした PR は「マージ」だけを出す (closed・subscribed は出さない)");

            var visInfo = await gh.GetRepoAsync();
            Check(visInfo.VisibilityKind == "public" && new GhRepo { Private = true }.VisibilityKind == "private"
                  && new GhRepo { Visibility = "internal" }.VisibilityKind == "internal", "GitHub: リポジトリの公開状態");
            Check(checks.Checks[0].Kind == "fail" && checks.Checks[1].Kind == "running" && checks.Checks.Any(c => c.Name == "ci/legacy-check" && c.Kind == "ok"),
                "GitHub: 失敗 → 実行中 → 成功の順、従来のステータスも含む");
            Check((await gh.GetChecksAsync("head009")).Key == "none", "GitHub: チェックのないコミット");

            // Markdown (GitHub と同じ表示)
            var before = mock.RequestLog.Count(l => l == "POST /markdown");
            var html1 = await gh.RenderMarkdownAsync(prDetail.Body!);
            var html2 = await gh.RenderMarkdownAsync(prDetail.Body!);
            Check(html1.Contains("<table>") && html1.Contains("task-list-item-checkbox") && html1.Contains("class=\"issue-link\"") && html1.Contains("user-mention"),
                "GitHub: Markdown を HTML に (表・タスクリスト・#番号・@メンション)");
            Check(html1 == html2 && mock.RequestLog.Count(l => l == "POST /markdown") == before + 1, "GitHub: 同じ本文の Markdown は再取得しない");
            var page = Edamichi.Views.MarkdownHtml.Page(html1, dark: true);
            Check(page.Contains("<html") && page.Contains("markdown-body") && page.Contains(html1), "GitHub: 表示用 HTML ページを組み立てる");

            // G2: レビュー
            var reviews = await gh.ListReviewsAsync(12);
            var rcs = await gh.ListReviewCommentsAsync(12);
            var rootRc = rcs.Single(c => c.InReplyToId == null);
            Check(reviews.Any(r => r.State == "CHANGES_REQUESTED" && r.Kind == "fail") && reviews.Any(r => r.State == "APPROVED" && r.StateText == "承認"),
                "GitHub: レビューの一覧 (変更を要求・承認)");
            Check(rootRc.Path == "src/Login/LoginForm.cs" && rootRc.Line == 16 && rootRc.Side == "RIGHT" && rootRc.DiffHunk!.EndsWith("$\");", StringComparison.Ordinal)
                  && rcs.Single(c => c.InReplyToId != null).InReplyToId == rootRc.Id, "GitHub: 行コメントとスレッドの返信 (行・差分の抜粋)");
            var pend = new List<PendingReviewComment>
            {
                new() { Path = "src/Login/LoginForm.cs", Line = 13, Side = "RIGHT", Body = "空白だけも弾きませんか" },
                new() { Path = "src/Login/LoginForm.cs", Line = 13, Side = "LEFT", Body = "元の実装はここ" },
                new() { Path = "src/Login/LoginForm.cs", Line = 15, Side = "RIGHT", StartLine = 13, StartSide = "RIGHT", Body = "範囲へのコメント" },
            };
            var sent = await gh.SubmitReviewAsync(12, prDetail.Head!.Sha!, "APPROVE", "良さそうです", pend);
            var rcs2 = await gh.ListReviewCommentsAsync(12);
            Check(sent.State == "APPROVED" && rcs2.Count(c => c.PullRequestReviewId == sent.Id) == 3
                  && rcs2.Any(c => c.Side == "LEFT" && c.Line == 13) && rcs2.Any(c => c.StartLine == 13 && c.Line == 15 && c.LineText == "13〜15 行目"),
                "GitHub: 行コメントをまとめてレビューとして送信 (変更前の行・範囲を含む)");
            var reply = await gh.ReplyReviewCommentAsync(12, rootRc.Id, "了解です");
            Check(reply.InReplyToId == rootRc.Id && reply.Path == rootRc.Path, "GitHub: 行コメントに返信");
            bool notInDiff = false;
            try { await gh.SubmitReviewAsync(12, "x", "COMMENT", "", new[] { new PendingReviewComment { Path = "src/Login/LoginForm.cs", Line = 99, Side = "RIGHT", Body = "x" } }); }
            catch (GitHubException ex) { notInDiff = ex.Message.Contains("差分にありません"); }
            Check(notInDiff, "GitHub: 差分にない行へのコメントは日本語で説明");
            bool ownApprove = false;
            try { await gh.SubmitReviewAsync(9, "x", "APPROVE", "", Array.Empty<PendingReviewComment>()); }
            catch (GitHubException ex) { ownApprove = ex.Message.Contains("自分のプルリクエストは承認できません"); }
            Check(ownApprove, "GitHub: 自分の PR の承認は日本語で説明");
            var tl = Edamichi.Views.MarkdownHtml.Timeline(new[]
            {
                new Edamichi.Views.TimelineEntry("taro", DateTimeOffset.Now, "<p>確認</p>", "確認", false, false, null)
                {
                    Action = "が変更を要求しました", ReviewKind = "fail", ReviewLabel = "変更を要求",
                    Threads = new[] { new Edamichi.Views.ReviewThreadView(1, "a.cs", "3 行目", false, "@@ -1 +1 @@\n-old\n+new",
                        new[] { new Edamichi.Views.ReviewThreadComment("taro", DateTimeOffset.Now, "<p>ここ</p>", "ここ") }) },
                },
            }, true, null);
            Check(tl.Contains("review-fail") && tl.Contains("edamichi:reply:1") && tl.Contains("edamichi:goto:1") && tl.Contains("class=\"del\">-old"),
                "GitHub: 会話タブにレビューとスレッド (差分の抜粋・返信リンク)");

            // 一覧の並び順
            var byCreatedAsc = await gh.ListIssuesAsync("all", GhSort.Parse("created-asc"));
            Check(mock.LastListQuery == "sort=created&direction=asc" && byCreatedAsc.Zip(byCreatedAsc.Skip(1)).All(p => p.First.CreatedAt <= p.Second.CreatedAt)
                  && byCreatedAsc.All(i => i.SortKey == "created"), $"並び順: 作成が古い順 ({string.Join(",", byCreatedAsc.Select(i => i.Number))})");
            var byNumber = await gh.ListIssuesAsync("all", GhSort.Parse("number-desc"));
            Check(mock.LastListQuery == "sort=created&direction=desc" && byNumber.Select(i => i.Number).SequenceEqual(byNumber.Select(i => i.Number).OrderByDescending(n => n)),
                $"並び順: 番号の大きい順 ({string.Join(",", byNumber.Select(i => i.Number))})");
            var byUpdated = await gh.ListPullsAsync("all", GhSort.Parse("updated-asc"));
            Check(mock.LastListQuery == "sort=updated&direction=asc" && byUpdated.Zip(byUpdated.Skip(1)).All(p => p.First.UpdatedAt <= p.Second.UpdatedAt),
                "並び順: 更新が古い順 (PR)");
            Check(GhSort.Parse("bogus").Id == "updated-desc" && GhSort.Parse("number-asc").ApiSort == "created", "並び順: 設定値の解析");
            Check(GhSort.Options.All(o => o.ToString() == o.Label && !o.ToString().Contains('{') && GhSort.Parse(o.Id).Id == o.Id),
                "並び順: 選択欄の表示は日本語の名前 ({ Id = … } にならない)");

            // 未送信のレビューコメントの保存 (Q13)
            var storePath = Path.Combine(Path.GetTempPath(), "edamichi-selftest-" + Guid.NewGuid().ToString("N"), "pending-reviews.json");
            var storeRepo = new GitHubRepoRef("github.com", "Sample-Org", "sample-app");
            var key = PendingReviewStore.Key(storeRepo, 12);
            var store1 = new PendingReviewStore(storePath);
            store1.Get(key).Add(new PendingReviewComment { Path = "src/LoginForm.cs", Line = 16, Side = "RIGHT", StartLine = 14, StartSide = "RIGHT", Body = "保存のテスト" });
            store1.Save();
            var store2 = new PendingReviewStore(storePath);   // 次回の起動
            var restored = store2.Get(key);
            Check(File.Exists(storePath) && restored.Count == 1 && restored[0].Body == "保存のテスト" && restored[0].StartLine == 14
                  && restored[0].LineText == "14〜16 行目" && store2.Count(PendingReviewStore.Key(storeRepo, 13)) == 0
                  && key == "github.com/sample-org/sample-app#12", "未送信のレビューコメント: 保存して次回も読める");
            store2.Remove(key);
            Check(!File.Exists(storePath) && new PendingReviewStore(storePath).CountAll == 0, "未送信のレビューコメント: 送信後に消える");
            try { Directory.Delete(Path.GetDirectoryName(storePath)!, true); } catch { }

            // Issue テンプレート
            var set = await gh.GetIssueTemplatesAsync();
            Check(set.Templates.Select(t => t.FileName).SequenceEqual(new[] { "bug_report.yml", "feature_request.md" }) && set.BlankIssuesEnabled
                  && set.ContactLinks.Single().Name.StartsWith("使い方の質問", StringComparison.Ordinal), $"テンプレート: 一覧と config.yml ({set.Source})");
            var bug = set.Templates[0];
            var feat = set.Templates[1];
            var form = bug.Form ?? throw new InvalidOperationException("バグ報告のテンプレートがフォームとして読めない");
            Check(bug.IsForm && bug.Name == "バグ報告" && bug.Title == "[Bug]: " && bug.Labels.SequenceEqual(new[] { "bug", "triage" }) && bug.Assignees.Single() == "you-dev"
                  && form.Select(f => f.Type).SequenceEqual(new[] { "markdown", "input", "textarea", "dropdown", "textarea", "checkboxes" })
                  && form[1].Required && form[3].Options.Count == 3 && form[3].Default == 0 && form[4].Render == "shell"
                  && form[5].Checks[0].Required && !form[5].Checks[1].Required, "テンプレート: Issue フォーム (.yml) の解析");
            Check(!feat.IsForm && feat.Title == "[要望] " && feat.Labels.SequenceEqual(new[] { "enhancement" }) && feat.Assignees.Count == 0
                  && feat.Body.StartsWith("## 困っていること", StringComparison.Ordinal), "テンプレート: Markdown テンプレートの前付けと本文");
            var values = new Dictionary<int, object> { [1] = "1.4.2", [2] = "1. 開く\n2. 押す\n", [3] = "Windows 11", [4] = "", [5] = (IReadOnlyList<bool>)new[] { true, false } };
            var composed = IssueTemplateParser.ComposeBody(form, values);
            Check(composed == "### バージョン\n\n1.4.2\n\n### 再現手順\n\n1. 開く\n2. 押す\n\n### OS\n\nWindows 11\n\n### ログ\n\n_No response_\n\n" +
                              "### 確認事項\n\n- [x] 同じ内容の Issue がないか検索しました\n- [ ] 最新版でも起きることを確認しました\n",
                "テンプレート: 入力から本文を組み立てる (GitHub と同じ形式)");
            values[4] = "error: x";
            Check(IssueTemplateParser.ComposeBody(bug.Form, values).Contains("### ログ\n\n```shell\nerror: x\n```"), "テンプレート: render 指定はコードブロック");
            Check(IssueTemplateParser.Validate(bug.Form, values) == null
                  && IssueTemplateParser.Validate(bug.Form, new Dictionary<int, object>(values) { [1] = " " })!.Contains("「バージョン」は必須")
                  && IssueTemplateParser.Validate(bug.Form, new Dictionary<int, object>(values) { [5] = (IReadOnlyList<bool>)new[] { false, true } })!.Contains("チェックを入れて"),
                "テンプレート: 必須項目の確認");
            var fromTemplate = await gh.CreateIssueAsync("[Bug]: 保存できない", composed, bug.Labels, bug.Assignees);
            Check(fromTemplate.Labels.Count == 2 && fromTemplate.Assignees.Single().Login == "you-dev", "テンプレート: ラベル・担当者付きで作成");
            var noFront = IssueTemplateParser.ParseMarkdown("ISSUE_TEMPLATE.md", "### 内容\n");
            var badYaml = IssueTemplateParser.ParseForm("x.yml", "name: [壊れた");
            Check(noFront!.Name == "ISSUE_TEMPLATE" && noFront.Body == "### 内容\n" && badYaml == null, "テンプレート: 前付けなし・壊れた YAML");
            var saved = new Dictionary<string, string>(mock.RepoFiles);
            mock.RepoFiles.Clear();
            mock.RepoFiles[".github/ISSUE_TEMPLATE.md"] = "---\nname: 旧形式\n---\n本文";
            var legacy = await gh.GetIssueTemplatesAsync();
            mock.RepoFiles.Clear();
            var none = await gh.GetIssueTemplatesAsync();
            foreach (var kv in saved) mock.RepoFiles[kv.Key] = kv.Value;
            Check(legacy.Templates.Single().Name == "旧形式" && none.IsEmpty, "テンプレート: 旧形式の 1 ファイル / テンプレートなし");

            // コミットのファイルの GitHub URL
            Check(repoRef.FileUrl("abc123", "docs/設計 メモ.md") ==
                  "https://github.com/sample-org/sample-app/blob/abc123/docs/%E8%A8%AD%E8%A8%88%20%E3%83%A1%E3%83%A2.md",
                "GitHub: ファイルの URL (日本語・空白をエスケープ)");

            bool explained = false;
            try { await gh.CreatePullAsync("同じブランチ", "main", "main", "", false); }
            catch (GitHubException ex) { explained = ex.Message.Contains("コミットがありません") && ex.Status == System.Net.HttpStatusCode.UnprocessableEntity; }
            Check(explained, "GitHub: エラーを日本語で説明 (コミットがない PR)");
            bool unauth = false;
            try { await new GitHubClient(repoRef, "", $"http://localhost:{port}").ListPullsAsync("open"); }
            catch (GitHubException ex) { unauth = ex.Status == System.Net.HttpStatusCode.Unauthorized && ex.Message.Contains("gh auth login"); }
            Check(unauth, "GitHub: 未ログインなら gh auth login を案内");

            // 一覧のページ送り (スクロールで続きを読み込む)
            var pg1 = await gh.ListIssuesPageAsync("open", GhSort.Default, 1);
            var pg2 = await gh.ListIssuesPageAsync("open", GhSort.Default, 2);
            var pg3 = await gh.ListIssuesPageAsync("open", GhSort.Default, 3);
            var allOpen = pg1.Items.Concat(pg2.Items).Concat(pg3.Items).ToList();
            Check(pg1.HasMore && !pg2.HasMore && pg3.Items.Count == 0 && allOpen.Select(i => i.Number).Distinct().Count() == allOpen.Count
                  && allOpen.Count > GitHubClient.PageSize && allOpen.All(i => !i.IsPull && i.State == "open") && allOpen.Any(i => i.Number == 7),
                $"一覧: ページ送りで全件 ({pg1.Items.Count} + {pg2.Items.Count} 件、PR は除く)");
            var s1 = await gh.SearchPageAsync(false, "", "open", GhSort.Default, 1);
            var s2 = await gh.SearchPageAsync(false, "", "open", GhSort.Default, 2);
            Check(s1.HasMore && !s2.HasMore && s1.Total == allOpen.Count && s1.Items.Count + s2.Items.Count == allOpen.Count, "検索: ページ送りと総件数");

            // 検索欄の文字は GitHub の検索へ (読み込んでいない古いものも、本文の文字でも見つかる)
            var hits = await gh.SearchPageAsync(false, "ロケール", "all", GhSort.Default, 1);
            Check(hits.Items.Select(i => i.Number).SequenceEqual(new[] { 137 }) && !pg1.Items.Any(i => i.Number == 137)
                  && mock.LastSearch == "repo:sample-org/sample-app is:issue ロケール",
                "検索: 1 ページ目にない古い Issue を本文の文字で見つける");
            var labelHits = await gh.SearchPageAsync(false, "label:bug 文字化け", "open", GhSort.Default, 1);
            Check(labelHits.Items.Count > 0 && labelHits.Items.All(i => i.Labels.Any(l => l.Name == "bug") && i.Title.Contains("文字化け")),
                "検索: GitHub の検索条件 (label:) も使える");

            // PR のマージ (Q10)
            var repoInfo = await gh.GetRepoAsync();
            var pr12 = await gh.GetPullAsync(12);
            Check(repoInfo.AllowMergeCommit == true && repoInfo.AllowSquashMerge == true && repoInfo.AllowRebaseMerge == false
                  && pr12.Mergeable == true && pr12.MergeableState == "unstable" && pr12.Commits == 3, "マージ: リポジトリの許可とマージできるかの状態");
            string? Fail(Func<Task> a) { try { a().GetAwaiter().GetResult(); return null; } catch (GitHubException ex) { return $"{(int?)ex.Status}:{ex.Message}"; } }
            var rebaseErr = Fail(() => gh.MergePullAsync(12, "rebase", pr12.Head!.Sha, null, null));
            var staleErr = Fail(() => gh.MergePullAsync(12, "squash", "oldsha", null, null));
            var draftErr = Fail(() => gh.MergePullAsync(9, "merge", null, null, null));
            Check(rebaseErr != null && rebaseErr.StartsWith("405:", StringComparison.Ordinal) && rebaseErr.Contains("リベースマージが許可されていません")
                  && staleErr != null && staleErr.StartsWith("409:", StringComparison.Ordinal) && staleErr.Contains("読み直して")
                  && draftErr != null && draftErr.StartsWith("405:", StringComparison.Ordinal), "マージ: 許可されていない方法・古い表示・下書きは日本語で説明");
            var merged = await gh.MergePullAsync(12, "squash", pr12.Head!.Sha, "ログイン画面にバリデーションを追加 (#12)", "");
            await gh.DeleteBranchAsync("feature/login-validation");
            var after = await gh.GetPullAsync(12);
            Check(merged.Merged && after.IsMerged && after.State == "closed" && mock.LastMerge == (12, "squash", "ログイン画面にバリデーションを追加 (#12)")
                  && mock.DeletedBranches.SequenceEqual(new[] { "feature/login-validation" }), "マージ: スカッシュでマージしてブランチを削除");

            // フォークの同期 (Sync fork)
            Check(repoInfo.Fork && repoInfo.Parent?.FullName == $"{MockGitHub.ParentOwner}/{MockGitHub.Name}" && repoInfo.Parent.Owner == MockGitHub.ParentOwner
                  && repoInfo.Parent.CloneUrl?.EndsWith(".git", StringComparison.Ordinal) == true, "フォーク: フォーク元を読み取る");
            var cmp = await gh.CompareWithParentAsync(MockGitHub.ParentOwner, "main", "main");
            Check(cmp.BehindBy == 3 && cmp.AheadBy == 0 && mock.LastCompare == $"{MockGitHub.ParentOwner}:main...{MockGitHub.Owner}:main", "フォーク: フォーク元との比較 (owner:branch...owner:branch)");
            mock.ForkConflict = true;
            var conflictErr = Fail(() => gh.SyncForkAsync("main"));
            mock.ForkConflict = false;
            var noBranchErr = Fail(() => gh.SyncForkAsync("feature/x"));
            Check(conflictErr != null && conflictErr.StartsWith("409:", StringComparison.Ordinal) && conflictErr.Contains("コンフリクト")
                  && noBranchErr != null && noBranchErr.StartsWith("422:", StringComparison.Ordinal) && noBranchErr.Contains("フォーク元と同期できませんでした")
                  && mock.SyncedBranches.Count == 0, "フォーク: コンフリクト・同期できないときは日本語で説明");
            var synced = await gh.SyncForkAsync("main");
            var again = await gh.SyncForkAsync("main");
            Check(synced.MergeType == "fast-forward" && synced.BaseBranch == $"{MockGitHub.ParentOwner}:main" && again.MergeType == "none"
                  && mock.SyncedBranches.SequenceEqual(new[] { "main", "main" }), "フォーク: フォーク元の更新を取り込む (2 回目は変更なし)");
            mock.ForkBehind = 3;

            // git init 用の .gitignore テンプレート (フォルダの中身から選ぶ・偽の API から取得)
            var initDir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-init-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(Path.Combine(initDir, "src", "App"));
            Directory.CreateDirectory(Path.Combine(initDir, ".vscode"));
            Directory.CreateDirectory(Path.Combine(initDir, "web", "node_modules", "x"));
            File.WriteAllText(Path.Combine(initDir, "src", "App", "App.csproj"), "<Project/>");
            File.WriteAllText(Path.Combine(initDir, "web", "package.json"), "{}");
            File.WriteAllText(Path.Combine(initDir, "web", "node_modules", "x", "setup.py"), "");   // node_modules の中は見ない
            var sugg = Edamichi.Git.GitignoreTemplates.Detect(initDir);
            Check(sugg.Select(x => x.Path).SequenceEqual(new[] { "VisualStudio", "Node", "Global/VisualStudioCode", "Global/Windows" }),
                $"gitignore: フォルダの中身から候補 ({string.Join(", ", sugg.Select(x => x.Name))})");
            Edamichi.Git.GitignoreTemplates.ApiBase = $"http://localhost:{port}";
            Edamichi.Git.GitignoreTemplates.RawBase = $"http://localhost:{port}/gitignore/raw";
            var names = await Edamichi.Git.GitignoreTemplates.ListAsync();
            var vs = await Edamichi.Git.GitignoreTemplates.FetchAsync("VisualStudio");
            var win = await Edamichi.Git.GitignoreTemplates.FetchAsync("Global/Windows");
            var composed2 = Edamichi.Git.GitignoreTemplates.Compose(new[] { ("VisualStudio", vs), ("Global/Windows", win) });
            Check(names.Contains("VisualStudio") && !names.Contains("Global/Windows") && composed2.Contains("[Bb]in/") && composed2.Contains("Thumbs.db")
                  && composed2.Contains("# ==================== Global/Windows.gitignore") && composed2.StartsWith("# Edamichi で作成: https://github.com/github/gitignore", StringComparison.Ordinal),
                "gitignore: テンプレートの一覧・取得・組み合わせ");
            bool missing = false;
            try { await Edamichi.Git.GitignoreTemplates.FetchAsync("NoSuchTemplate"); } catch (InvalidOperationException) { missing = true; }
            Check(missing, "gitignore: 取得できないときは分かるエラー");
            try { Directory.Delete(initDir, true); } catch { }

            // gh でのリモートの設定 (引数の組み立てと、偽の gh で手元にリモートを登録)
            var cargs = Edamichi.Git.GhCli.CreateArgs("sample-org", "my-tool", "private", "社内ツール", "origin", push: true);
            Check(Edamichi.Git.GhCli.Display(cargs) == "gh repo create sample-org/my-tool --private --source . --remote origin --description 社内ツール --push"
                  && Edamichi.Git.GhCli.SuggestName("設定 ツール v2") == "v2" && Edamichi.Git.GhCli.SuggestName("My Tool") == "My-Tool"
                  && Edamichi.Git.GhCli.IsValidRepoName("my.tool_2") && !Edamichi.Git.GhCli.IsValidRepoName("my tool") && !Edamichi.Git.GhCli.IsValidRepoName(".."),
                "gh: repo create の引数・リポジトリ名の候補と確認");
            var parsed = Edamichi.Git.GhCli.ParseRepos("[{\"name\":\"a\",\"nameWithOwner\":\"o/a\",\"url\":\"https://github.com/o/a\",\"sshUrl\":\"git@github.com:o/a.git\",\"isPrivate\":true}]");
            Check(parsed.Single().NameWithOwner == "o/a" && parsed[0].IsPrivate && parsed[0].SshUrl == "git@github.com:o/a.git", "gh: repo list の JSON");
            var ghRepoDir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-gh-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(ghRepoDir);
            await GitRunner.RunAsync(ghRepoDir, new[] { "init", "-b", "main" });
            Edamichi.Git.GhCli.Fake = Edamichi.Git.GhCliFake.RunAsync;
            var ghStatus = await Edamichi.Git.GhCli.StatusAsync(ghRepoDir);
            var created = await Edamichi.Git.GhCli.RunAsync(ghRepoDir, Edamichi.Git.GhCli.CreateArgs("you-dev", "my-tool", "private", null, "origin", push: false));
            var dup = await Edamichi.Git.GhCli.RunAsync(ghRepoDir, Edamichi.Git.GhCli.CreateArgs("you-dev", "sample-app", "private", null, "upstream", push: false));
            var remoteUrl = (await GitRunner.RunAsync(ghRepoDir, new[] { "remote", "get-url", "origin" })).Stdout.Trim();
            Check(ghStatus.Installed && ghStatus.Login == "you-dev" && created.Ok && remoteUrl == "https://github.com/you-dev/my-tool.git"
                  && !dup.Ok && dup.Stderr.Contains("already exists"), "gh: 偽の gh でリポジトリを作成してリモートに登録 (本物の GitHub には触らない)");
            Edamichi.Git.GhCli.Fake = null;
            try { Directory.Delete(ghRepoDir, true); } catch { }
        }
        finally { mock.Stop(); }
    }

    // ---- Git 用語の表示
    Edamichi.Terms.English = true;
    Check(Edamichi.Terms.T("コミットを作成") == "Commit を作成", $"用語: 英語 ({Edamichi.Terms.T("コミットを作成")})");
    Check(Edamichi.Terms.T("マージコミット") == "Merge Commit", $"用語: 英単語の連続は空白区切り ({Edamichi.Terms.T("マージコミット")})");
    Check(Edamichi.Terms.T("未ステージ (2)") == "Unstaged (2)", $"用語: 複合語 ({Edamichi.Terms.T("未ステージ (2)")})");
    Check(Edamichi.Terms.Tip("プル")?.StartsWith("Pull（プル）", StringComparison.Ordinal) == true, "用語: 説明 (英語表示)");
    Edamichi.Terms.English = false;
    Check(Edamichi.Terms.T("コミットを作成") == "コミットを作成" && Edamichi.Terms.Tip("プル")?.StartsWith("プル (Pull)", StringComparison.Ordinal) == true, "用語: 日本語表示");
    Edamichi.Terms.English = true;
    Check(Edamichi.Views.RelativeTime.Format(DateTimeOffset.Now.AddDays(-3)) == "3 日前", "相対日時");

    // ---- 日時がおかしいコミット: 範囲の外の値・数字でない値でも、履歴を読める
    {
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch, last = DateTimeOffset.FromUnixTimeSeconds(253402300799), first = DateTimeOffset.MinValue;
        foreach (var (text, expected) in new[]
        {
            ("1767225600", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), ("0", epoch), ("-1", epoch.AddSeconds(-1)),
            ("253402300799", last), ("253402300800", last), ("99999999999999", last), (new string('9', 400), last),
            ("-62135596800", first), ("-62135596801", first), ("-" + new string('9', 400), first), ("", epoch), ("abc", epoch),
        })
        {
            string got;
            try { got = GitRepo.ParseUnixTime(text) == expected ? "" : GitRepo.ParseUnixTime(text).ToString("u", CultureInfo.InvariantCulture); } catch (Exception ex) { got = ex.GetType().Name; }
            Check(got == "", $"Unix 時刻の変換: 「{(text.Length > 20 ? text[..5] + "…" : text)}」 {got}");
        }
        Check(Edamichi.Views.RelativeTime.Format(last) == "これから" && Edamichi.Views.RelativeTime.Format(first).EndsWith("年前", StringComparison.Ordinal), "相対日時: 端の値");

        var tdir = dir + "-time";
        Directory.CreateDirectory(tdir);
        async Task<string> G(string? stdin, params string[] a)
        {
            var r = await GitRunner.RunAsync(tdir, a, stdin == null ? null : Encoding.UTF8.GetBytes(stdin));
            if (!r.Ok) throw new Exception("git " + string.Join(' ', a) + ": " + r.Stderr);
            return r.Stdout.Trim();
        }
        await G(null, "init", "-q", "-b", "main");
        await G(null, "config", "user.name", "T"); await G(null, "config", "user.email", "t@example.com");
        await G(null, "commit", "-q", "--allow-empty", "-m", "base");
        var tree = await G(null, "rev-parse", "HEAD^{tree}");
        // git commit では作れない値もあるので、コミットのオブジェクトを直接書く
        async Task<string> Add(string parent, string time) =>
            await G($"tree {tree}\nparent {parent}\nauthor T <t@example.com> {time}\ncommitter T <t@example.com> {time}\n\n日時: {time}\n", "hash-object", "-t", "commit", "-w", "--stdin", "--literally");
        var tbase = await G(null, "rev-parse", "HEAD");
        var tip = tbase;
        foreach (var time in new[] { "99999999999999 +0000", "99999999999999999999999999 +0000", "-5 +0000", "" }) tip = await Add(tip, time);
        await G(null, "update-ref", "refs/heads/main", tip);
        await G(null, "update-ref", "refs/remotes/origin/main", await Add(tbase, "99999999999999 +0900"));
        var trepo = (await GitRepo.OpenAsync(tdir))!;
        var tlog = new List<CommitInfo>();
        string terror = "";
        try { tlog = await trepo.GetLogAsync(100, await trepo.GetRefsAsync()); } catch (Exception ex) { terror = ex.GetType().Name; }
        Check(tlog.Count == 6 && tlog.All(c => c.DateText.Length == 16) && tlog.Count(c => c.DateText.StartsWith("9999/", StringComparison.Ordinal)) >= 2, $"日時がおかしいコミット: 履歴 ({tlog.Count} 件 {terror})");
        int details = 0;
        try { foreach (var sha in (await G(null, "rev-list", "--all")).Split('\n')) if (await trepo.GetCommitDetailAsync(sha) is { } d && d.Sha == sha) details++; } catch (Exception ex) { terror = ex.GetType().Name; }
        Check(details == 6, $"日時がおかしいコミット: 詳細 ({details} 件 {terror})");
        DivergenceInfo? tdiv = null;
        try { tdiv = await trepo.AnalyzeDivergenceAsync("main", "origin/main", "origin"); } catch (Exception ex) { terror = ex.GetType().Name; }
        Check(tdiv is { IsDiverged: true } && tdiv.LocalCommits.Count == 4 && tdiv.RemoteCommits.Count == 1 && tdiv.LocalCommits.All(c => c.DateText.Length == 11), $"日時がおかしいコミット: 分岐の分析 ({terror})");
        try { foreach (var f in Directory.EnumerateFiles(tdir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(tdir, true); } catch { }
    }

    // ---- 日本語コミット
    await repo.StageAllAsync();
    await repo.CommitAsync("日本語のコミットメッセージ\n\n本文です。", amend: false);
    var refs = await repo.GetRefsAsync();
    var log = await repo.GetLogAsync(100, refs);
    Check(log[0].Subject == "日本語のコミットメッセージ", "日本語メッセージで履歴に出る");
    var detail = await repo.GetCommitDetailAsync(log[0].Sha);
    Check(detail?.Message.Contains("本文です。") == true && detail.Files.Count == 1, "コミット詳細 (本文・ファイル)");

    // ---- Shift-JIS ファイルの差分
    File.WriteAllBytes(Path.Combine(dir, "sjis.txt"), Encoding.GetEncoding(932).GetBytes("日本語テキスト\n"));
    var status = await repo.GetStatusAsync();
    Check(status.Any(s => s.Path == "sjis.txt" && s.IsUntracked), "未追跡ファイルの検出");
    var sj = DiffParser.Parse(await repo.GetWorkingDiffAsync(new FileItem { Path = "sjis.txt", Status = '?' })).Single();
    Check(sj.Lines.Any(l => l.Text == "日本語テキスト"), "Shift-JIS の行を正しく表示");

    // ---- 日本語ファイル名
    File.WriteAllText(Path.Combine(dir, "資料.md"), "x\n");
    status = await repo.GetStatusAsync();
    Check(status.Any(s => s.Path == "資料.md"), "日本語ファイル名 (quotepath 無効)");
    await repo.StageAllAsync();
    await repo.CommitAsync("add files", false);

    // ---- ブランチ / マージ / グラフ
    await repo.CreateBranchAsync("feature/x", "HEAD", checkout: true);
    File.WriteAllText(Path.Combine(dir, "b.txt"), "b\n");
    await repo.StageAllAsync();
    await repo.CommitAsync("feature commit", false);
    await repo.CheckoutAsync("main");
    File.WriteAllText(Path.Combine(dir, "c.txt"), "c\n");
    await repo.StageAllAsync();
    await repo.CommitAsync("main commit", false);
    await repo.MergeAsync("feature/x", noFf: true);
    refs = await repo.GetRefsAsync();
    Check(refs.CurrentBranch == "main" && refs.Locals.Any(b => b.Name == "feature/x"), "ブランチ作成・チェックアウト");
    log = await repo.GetLogAsync(100, refs);
    int lanes = GraphBuilder.Build(log);
    Check(log[0].IsMerge && lanes == 2, $"マージコミットとグラフのレーン数 ({lanes})");
    Check(log[0].Graph!.Lines.Count(l => !l.TopHalf) == 2, "マージ行から 2 本の線が出る");
    Check(log.Last().Graph!.Lines.All(l => l.TopHalf), "最初のコミットから下に線は出ない");

    // ---- スタッシュ
    File.AppendAllText(Path.Combine(dir, "a.txt"), "stash me\n");
    await repo.StashAsync("テスト", includeUntracked: true);
    refs = await repo.GetRefsAsync();
    Check(refs.Stashes.Count == 1 && refs.Stashes[0].Message.Contains("テスト"), "スタッシュの作成");
    Check((await repo.GetStatusAsync()).Count == 0, "スタッシュ後は変更なし");
    await repo.StashPopAsync(refs.Stashes[0].Name);
    Check((await repo.GetStatusAsync()).Any(s => s.Path == "a.txt"), "スタッシュのポップ");
    // 一覧を読んだあとに、ほかでスタッシュが積まれて番号がずれたとき
    await repo.StashAsync("選んだもの", includeUntracked: true);
    var chosen = (await repo.GetRefsAsync()).Stashes[0];
    File.AppendAllText(Path.Combine(dir, "a.txt"), "stash later\n");
    await repo.StashAsync("あとから", includeUntracked: true);
    await Git("config", "log.date", "iso");   // reflog の表示が日付になりうる設定でも、番号で返る
    Check(await repo.StashNameAsync(chosen) == "stash@{1}", "スタッシュ: 番号がずれても、選んだもののいまの番号を引き直す");
    await Git("config", "--unset", "log.date");
    await repo.StashDropAsync(await repo.StashNameAsync(chosen));
    refs = await repo.GetRefsAsync();
    Check(refs.Stashes.Count == 1 && refs.Stashes[0].Message.Contains("あとから"), "スタッシュ: 番号がずれても、選んだものだけを削除する");
    string? stashGone = null;
    try { await repo.StashDropAsync(await repo.StashNameAsync(chosen)); }
    catch (InvalidOperationException ex) { stashGone = ex.Message; }
    refs = await repo.GetRefsAsync();
    Check(stashGone?.StartsWith("選んだスタッシュは、もうありません", StringComparison.Ordinal) == true && refs.Stashes.Count == 1,
        $"スタッシュ: 選んだものがもうなければ中止し、ほかのスタッシュに触らない ({stashGone})");
    if (refs.Stashes.Count > 0) await repo.StashPopAsync(refs.Stashes[0].Name);

    // ---- 破棄 / リセット
    await repo.DiscardAsync(new[] { new FileItem { Path = "a.txt", Status = 'M' } });
    Check((await repo.GetStatusAsync()).Count == 0, "変更の破棄");
    var head1 = log[1].Sha;
    await repo.ResetAsync(head1, "hard");
    refs = await repo.GetRefsAsync();
    Check(refs.HeadSha == head1, "hard リセット");
    Check(repo.GetState() == RepoState.Normal, "リポジトリ状態は通常");

    // ---- リモート: 自動フェッチ (追跡先のみ) と fast-forward の扱い
    var bare = dir + "-remote.git";
    var other = dir + "-other";
    await GitRunner.RunAsync(dir, new[] { "init", "-q", "--bare", "-b", "main", bare });
    await Git("remote", "add", "origin", bare);
    await Git("push", "-q", "-u", "origin", "main");
    await GitRunner.RunAsync(dir, new[] { "clone", "-q", bare, other });

    // log.decorate=full だと、git は装飾を refs/heads/main の形で返す
    await Git("tag", "badge"); await Git("config", "log.decorate", "full");
    var headRefs = (await repo.GetLogAsync(10, await repo.GetRefsAsync())).Single(c => c.IsHead).Refs;
    Check(headRefs.Any(r => r is { Name: "main", Kind: RefKind.LocalBranch, IsCurrent: true }) && headRefs.Any(r => r is { Name: "origin/main", Kind: RefKind.RemoteBranch })
          && headRefs.Any(r => r is { Name: "badge", Kind: RefKind.Tag }),
        $"履歴のバッジ: log.decorate=full でもブランチ・リモート・タグを出す ({string.Join(", ", headRefs.Select(r => r.Name))})");
    await Git("config", "--unset", "log.decorate"); await Git("tag", "-d", "badge");

    async Task OtherCommit(string msg)
    {
        File.AppendAllText(Path.Combine(other, "remote.txt"), msg + "\n");
        await GitRunner.RunAsync(other, new[] { "add", "-A" });
        await GitRunner.RunAsync(other, new[] { "-c", "user.name=O", "-c", "user.email=o@example.com", "commit", "-qm", msg });
        await GitRunner.RunAsync(other, new[] { "push", "-q", "origin", "main" });
    }

    await OtherCommit("remote 1");
    var fr = await repo.FetchBranchQuietAsync("origin", "main");
    refs = await repo.GetRefsAsync();
    Check(fr.Ok && refs.Current?.Behind == 1, $"自動フェッチで ↓1 になる (behind={refs.Current?.Behind})");

    await repo.PullAsync(rebase: false, PullFastForward.Only);
    refs = await repo.GetRefsAsync();
    log = await repo.GetLogAsync(5, refs);
    Check(refs.Current?.Behind == 0 && !log[0].IsMerge, "--ff-only: fast-forward で取り込み (マージコミットなし)");

    await OtherCommit("remote 2");
    await repo.FetchAsync();
    await repo.PullAsync(rebase: false, PullFastForward.Never);
    log = await repo.GetLogAsync(5, await repo.GetRefsAsync());
    Check(log[0].IsMerge, "--no-ff: fast-forward 可能でもマージコミットを作る");

    await OtherCommit("remote 3");
    File.WriteAllText(Path.Combine(dir, "local.txt"), "local\n");
    await repo.StageAllAsync();
    await repo.CommitAsync("local commit", false);
    await repo.FetchAsync();
    bool ffOnlyFailed = false;
    try { await repo.PullAsync(rebase: false, PullFastForward.Only); }
    catch (GitException) { ffOnlyFailed = true; }
    Check(ffOnlyFailed, "--ff-only: 分岐しているときはプルを中止する");
    await repo.PullAsync(rebase: false, PullFastForward.Allow);
    log = await repo.GetLogAsync(5, await repo.GetRefsAsync());
    Check(log[0].IsMerge && (await repo.GetRefsAsync()).Current?.Behind == 0, "--ff (既定): 分岐時はマージコミットで取り込む");

    foreach (var extra in new[] { bare, other })
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(extra, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(extra, true);
        }
        catch { }
    }
}
catch (Exception ex)
{
    Console.WriteLine("  FAIL 例外: " + ex);
    failures++;
}
finally
{
    try
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }
    catch { }
}

// ---- プル: コミットしていない変更で止まるかの見積もり (Issue #31) と、止まるときの選択肢 (スタッシュ / スタッシュして戻す / コミット)
Console.WriteLine("\nプル: コミットしていない変更");
{
    StatusEntry S(string path, char x, char y, string? orig = null) => new() { Path = path, Index = x, Work = y, OrigPath = orig };
    var inc = new[] { "a.txt", "new.txt" };
    var p0 = PullBlock.Predict(Array.Empty<StatusEntry>(), inc, false, PullFastForward.Allow, 0, 1);
    Check(!p0.Blocked && p0.ChangedFiles == 0, "見積もり: 変更がなければ止まらない");
    var pr = PullBlock.Predict(new[] { S("b.txt", ' ', 'M') }, inc, true, PullFastForward.Allow, 0, 1);
    var prU = PullBlock.Predict(new[] { S("x.txt", '?', '?') }, inc, true, PullFastForward.Allow, 0, 1);
    var prA = PullBlock.Predict(new[] { S("b.txt", ' ', 'M') }, inc, true, PullFastForward.Allow, 0, 1, autoStash: true);
    var pr0 = PullBlock.Predict(new[] { S("b.txt", 'M', ' ') }, Array.Empty<string>(), true, PullFastForward.Allow, 1, 0);
    Check(pr.Reason == PullBlockReason.RebaseDirty && !prU.Blocked && !prA.Blocked && prA.AutoStash && pr0.Reason == PullBlockReason.RebaseDirty,
        "見積もり: リベースは追跡中のファイルの変更があれば止まる (未追跡だけ・自動スタッシュなら止まらない、取り込むものがなくても止まる)");
    var mo = PullBlock.Predict(new[] { S("a.txt", ' ', 'M'), S("b.txt", ' ', 'M') }, inc, false, PullFastForward.Allow, 0, 1);
    var mn = PullBlock.Predict(new[] { S("b.txt", 'M', ' ') }, inc, false, PullFastForward.Allow, 0, 1);
    var mr = PullBlock.Predict(new[] { S("c.txt", 'R', ' ', "a.txt") }, inc, false, PullFastForward.Allow, 0, 1);
    Check(mo.Reason == PullBlockReason.Overwritten && mo.Files.SequenceEqual(new[] { "a.txt" }) && !mn.Blocked && mn.ChangedFiles == 1 && mr.Reason == PullBlockReason.Overwritten,
        "見積もり: マージは取り込む変更と重なるファイルがあれば止まる (重ならなければ止まらない、名前の変更は元の名前も見る)");
    var ms1 = PullBlock.Predict(new[] { S("b.txt", 'M', ' ') }, inc, false, PullFastForward.Allow, 1, 1);
    var ms2 = PullBlock.Predict(new[] { S("b.txt", 'A', ' ') }, inc, false, PullFastForward.Never, 0, 1);
    var ms3 = PullBlock.Predict(new[] { S("b.txt", ' ', 'M') }, inc, false, PullFastForward.Allow, 1, 1);
    Check(ms1.Reason == PullBlockReason.StagedForMerge && ms2.Reason == PullBlockReason.StagedForMerge && !ms3.Blocked,
        "見積もり: マージコミットを作るときはステージ済みの変更で止まる (ステージしていない変更では止まらない)");
    var mu = PullBlock.Predict(new[] { S("new.txt", '?', '?') }, inc, false, PullFastForward.Allow, 0, 1);
    var m0 = PullBlock.Predict(new[] { S("a.txt", ' ', 'M') }, Array.Empty<string>(), false, PullFastForward.Allow, 0, 0);
    var mff = PullBlock.Predict(new[] { S("a.txt", ' ', 'M') }, inc, false, PullFastForward.Only, 2, 1);
    Check(mu.Reason == PullBlockReason.UntrackedOverwritten && mu.Files.Single() == "new.txt" && mu.Message != null && !m0.Blocked && m0.Message == null && !mff.Blocked,
        "見積もり: 同じ名前の未追跡のファイルで止まる・取り込むものがなければ止まらない・--ff-only の中止は別に知らせる");
    const string mergeOut = "error: Your local changes to the following files would be overwritten by merge:\n\ta.txt\n\tsrc/b.txt\nPlease commit your changes or stash them before you merge.\nAborting\n";
    const string ortOut = "error: Your local changes to the following files would be overwritten by merge:\n  b.txt\nMerge with strategy ort failed.\n";
    Check(PullBlock.IsBlockedOutput(mergeOut) && PullBlock.IsBlockedOutput("error: cannot pull with rebase: You have unstaged changes.\nerror: Please commit or stash them.")
          && !PullBlock.IsBlockedOutput("fatal: Not possible to fast-forward, aborting.")
          && PullBlock.BlockingFiles(mergeOut).SequenceEqual(new[] { "a.txt", "src/b.txt" }) && PullBlock.BlockingFiles(ortOut).SequenceEqual(new[] { "b.txt" }),
        "プルの出力: コミットしていない変更で止まったことと、そのファイルを判定");

    // 実際のリポジトリで: 見積もりと実際の git pull の結果が合うこと、選択肢の流れで取り込めること
    var pd = Path.Combine(Path.GetTempPath(), "edamichi-selftest-pull-" + Guid.NewGuid().ToString("N")[..8]);
    var bareP = Path.Combine(pd, "origin.git");
    var pa = Path.Combine(pd, "a");
    var pb = Path.Combine(pd, "b");
    Directory.CreateDirectory(pd);
    try
    {
        async Task<GitResult> G(string cwd, params string[] a) => await GitRunner.RunAsync(cwd, a);
        async Task Setup(string d)
        {
            await G(d, "config", "user.name", "T"); await G(d, "config", "user.email", "t@example.com"); await G(d, "config", "core.autocrlf", "false");
            // 全体の設定 (自動スタッシュ) に左右されないように
            await G(d, "config", "rebase.autoStash", "false"); await G(d, "config", "merge.autoStash", "false");
        }
        string Lines(IEnumerable<string> ls) => string.Join("\n", ls) + "\n";
        await G(pd, "init", "-q", "--bare", "-b", "main", bareP);
        await G(pd, "clone", "-q", bareP, pa);
        await Setup(pa);
        File.WriteAllText(Path.Combine(pa, "a.txt"), Lines(Enumerable.Range(1, 10).Select(i => $"a{i}")));
        File.WriteAllText(Path.Combine(pa, "b.txt"), "b\n");
        await G(pa, "add", "-A"); await G(pa, "commit", "-qm", "init"); await G(pa, "push", "-q", "-u", "origin", "main");
        await G(pd, "clone", "-q", bareP, pb);
        await Setup(pb);
        async Task Remote(string msg, string file, string content)
        {
            File.WriteAllText(Path.Combine(pb, file), content);
            await G(pb, "add", "-A"); await G(pb, "commit", "-qm", msg); await G(pb, "push", "-q", "origin", "main");
        }
        var repoA = (await GitRepo.OpenAsync(pa))!;
        async Task<PullBlockCheck> Predict(bool rebase)
        {
            var inputs = await PullBlock.LoadAsync(repoA, "origin/main");
            return inputs.Predict(rebase, PullFastForward.Allow, await repoA.CountCommitsAsync("origin/main..HEAD"), await repoA.CountCommitsAsync("HEAD..origin/main"));
        }
        async Task<string?> PullError(bool rebase)
        {
            try { await repoA.PullAsync(rebase, PullFastForward.Allow); return null; }
            catch (GitException ex) { return ex.Result.Message; }
        }

        // 取り込む変更と同じファイル (a.txt) の変更 → マージでも止まる
        await Remote("remote a1", "a.txt", Lines(Enumerable.Range(1, 10).Select(i => i == 1 ? "a1 remote" : $"a{i}")));
        await repoA.FetchAsync();
        File.WriteAllText(Path.Combine(pa, "a.txt"), Lines(Enumerable.Range(1, 10).Select(i => i == 10 ? "a10 local" : $"a{i}")));
        var c1 = await Predict(false);
        var out1 = await PullError(false);
        Check(c1.Reason == PullBlockReason.Overwritten && c1.Files.SequenceEqual(new[] { "a.txt" }) && out1 != null && PullBlock.IsBlockedOutput(out1) && PullBlock.BlockingFiles(out1).Contains("a.txt"),
            "プル: 重なる変更があると「止まる」と見積もり、実際にも止まる" + (out1 == null ? " (プルが通った)" : ""));

        // 「スタッシュしてプルし、終わったら戻す」: 取り込んだ変更と手元の変更の両方が残る
        await repoA.StashAsync("Edamichi: main のプル前の変更", true);
        await repoA.PullAsync(false, PullFastForward.Allow);
        await repoA.StashPopAsync("stash@{0}");
        var merged = File.ReadAllText(Path.Combine(pa, "a.txt"));
        var refsA = await repoA.GetRefsAsync();
        Check(merged.Contains("a1 remote") && merged.Contains("a10 local") && refsA.Stashes.Count == 0 && refsA.Current?.Behind == 0,
            "プル: スタッシュしてプルし、戻すと、取り込んだ変更と手元の変更の両方が残る");

        // 重ならない変更 (a.txt) のまま b.txt を取り込む → マージは止まらない・リベースは止まる
        await Remote("remote b", "b.txt", "b remote\n");
        await repoA.FetchAsync();
        var c2m = await Predict(false);
        var c2r = await Predict(true);
        var out2 = await PullError(true);
        Check(!c2m.Blocked && c2m.ChangedFiles == 1 && c2r.Reason == PullBlockReason.RebaseDirty && out2 != null && PullBlock.IsBlockedOutput(out2),
            "プル: 重ならない変更は、マージなら止まらない・リベースなら止まると見積もり、リベースは実際にも止まる" + (out2 == null ? " (リベースが通った)" : ""));
        var out2m = await PullError(false);
        Check(out2m == null && File.ReadAllText(Path.Combine(pa, "a.txt")).Contains("a10 local") && File.ReadAllText(Path.Combine(pa, "b.txt")) == "b remote\n",
            "プル: 重ならない変更はそのまま残って、マージ (fast-forward) で取り込める" + (out2m != null ? ": " + out2m : ""));

        // 取り込むファイルと同じ名前の未追跡のファイル → 止まる。「スタッシュしてからプル」なら変更はスタッシュに残る
        await Remote("remote new", "new.txt", "remote\n");
        await repoA.FetchAsync();
        File.WriteAllText(Path.Combine(pa, "new.txt"), "local\n");
        var c3 = await Predict(false);
        var out3 = await PullError(false);
        Check(c3.Reason == PullBlockReason.UntrackedOverwritten && c3.Files.SequenceEqual(new[] { "new.txt" }) && out3 != null && PullBlock.IsBlockedOutput(out3),
            "プル: 取り込むファイルと同じ名前の未追跡のファイルがあると「止まる」と見積もり、実際にも止まる");
        await repoA.StashAsync("Edamichi: main のプル前の変更", true);
        await repoA.PullAsync(false, PullFastForward.Allow);
        refsA = await repoA.GetRefsAsync();
        Check(File.ReadAllText(Path.Combine(pa, "new.txt")) == "remote\n" && refsA.Stashes.Count == 1 && (await repoA.GetStatusAsync()).Count == 0,
            "プル: スタッシュしてからプルすると、取り込めて、変更はスタッシュに残る");
        await repoA.StashDropAsync("stash@{0}");

        // 「コミットしてからプル」(リベース): 手元の変更がコミットになり、取り込んだコミットの上に載る
        await Remote("remote b2", "b.txt", "b remote 2\n");
        await repoA.FetchAsync();
        File.AppendAllText(Path.Combine(pa, "a.txt"), "a11 local\n");
        File.WriteAllText(Path.Combine(pa, "local.txt"), "x\n");
        var c4 = await Predict(true);
        await repoA.StageAllAsync();
        await repoA.CommitAsync("作業途中の変更", false);
        await repoA.PullAsync(true, PullFastForward.Allow);
        var logA = await repoA.GetLogAsync(3, await repoA.GetRefsAsync());
        Check(c4.Reason == PullBlockReason.RebaseDirty && logA[0].Subject == "作業途中の変更" && logA[1].Subject == "remote b2" && (await repoA.GetStatusAsync()).Count == 0,
            "プル: コミットしてからプル (リベース) で、手元の変更のコミットが取り込んだコミットの上に載る");
    }
    catch (Exception ex) { Console.WriteLine("  FAIL 例外: " + ex.Message); failures++; }
    finally
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(pd, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(pd, true);
        }
        catch { }
    }
}

// ---- フォークのプルリクエストのチェックアウト (RepoView.CheckoutPullRequestAsync と同じ順に実行する)
Console.WriteLine("\nフォークのプルリクエスト");
{
    var fd = Path.Combine(Path.GetTempPath(), "edamichi-selftest-forkpr-" + Guid.NewGuid().ToString("N")[..8]);
    var origin = Path.Combine(fd, "origin.git");
    var author = Path.Combine(fd, "author");
    var mine = Path.Combine(fd, "mine");
    Directory.CreateDirectory(fd);
    try
    {
        async Task<string> G(string cwd, params string[] a) { var r = await GitRunner.RunAsync(cwd, a); return r.Ok ? r.Stdout.Trim() : throw new Exception(string.Join(" ", a) + ": " + r.Stderr); }
        async Task<string> Commit(string cwd, string file, string msg)
        {
            File.WriteAllText(Path.Combine(cwd, file), msg + "\n");
            await G(cwd, "add", "-A"); await G(cwd, "commit", "-qm", msg);
            return await G(cwd, "rev-parse", "HEAD");
        }
        await G(fd, "init", "-q", "--bare", "-b", "main", origin);
        await G(fd, "clone", "-q", origin, author);
        await G(author, "config", "user.name", "A"); await G(author, "config", "user.email", "a@example.com");
        await Commit(author, "a.txt", "base");
        await G(author, "push", "-q", "origin", "HEAD:refs/heads/main");
        await G(fd, "clone", "-q", origin, mine);
        await G(mine, "config", "user.name", "T"); await G(mine, "config", "user.email", "t@example.com");
        await G(mine, "config", "log.initialDecorationSet", "all");   // git 2.39 より前と同じく、refs/ の下をすべて装飾に出す
        var repo = (await GitRepo.OpenAsync(mine))!;

        async Task<string> PushPull(string file, string msg)
        {
            var sha = await Commit(author, file, msg);
            await G(author, "push", "-q", "--force", "origin", "HEAD:refs/pull/21/head");
            return sha;
        }
        async Task Checkout()
        {
            await repo.FetchPullRefAsync("origin", 21);
            if ((await repo.GetRefsAsync()).Locals.Any(l => l.Name == "pr-21"))
            {
                await repo.CheckoutAsync("pr-21");
                await repo.FastForwardToPullRefAsync(21, "pr-21");
            }
            else await repo.ExecAsync("checkout", "-b", "pr-21", GitRepo.PullRef(21));
        }
        async Task<bool> At(string sha) { var r = await repo.GetRefsAsync(); return r.CurrentBranch == "pr-21" && r.HeadSha == sha; }

        await G(author, "checkout", "-q", "-b", "topic");
        var first = await PushPull("p.txt", "PR 1");
        await Checkout();
        Check(await At(first), "フォークの PR: 初回は pr-番号 を作って切り替える");
        var log = await repo.GetLogAsync(10, await repo.GetRefsAsync());
        Check(log[0].Sha == first && log[0].Refs.Select(r => r.Name).SequenceEqual(new[] { "pr-21" }),
            "フォークの PR: 取ってきた先端の置き場所は、ブランチのバッジにしない (" + string.Join(", ", log[0].Refs.Select(r => r.Name)) + ")");

        await Checkout();
        Check(await At(first), "フォークの PR: pr-番号 にいるときにもう一度チェックアウトしても止まらない");
        var second = await PushPull("p.txt", "PR 2");
        await Checkout();
        Check(await At(second), "フォークの PR: pr-番号 にいても、PR に足されたコミットを取り込む");
        await repo.CheckoutAsync("main");
        var third = await PushPull("p.txt", "PR 3");
        await Checkout();
        Check(await At(third), "フォークの PR: 手元のコミットがなければ、切り替えて最新にする");

        // 切り替えたあと、取り込む前にほかのブランチへ移っていたら、そのブランチを PR の先端まで進めない
        async Task<string> Branches() => string.Join(" ", (await repo.GetRefsAsync()).Locals.Select(l => l.Name + "=" + l.Sha));
        async Task<string?> FastForwardError()
        {
            try { await repo.FastForwardToPullRefAsync(21, "pr-21"); return null; }
            catch (Exception ex) { return ex.Message; }
        }
        await repo.CheckoutAsync("main");
        var branches = await Branches();
        var elsewhere = await FastForwardError();
        Check(elsewhere?.Contains("いまのブランチが pr-21 ではなくなった", StringComparison.Ordinal) == true && await Branches() == branches,
            $"フォークの PR: ほかのブランチにいるときは取り込まず、どのブランチも動かさない ({elsewhere})");
        await G(mine, "checkout", "-q", "--detach", "main");
        var detachedAt = await G(mine, "rev-parse", "HEAD");
        elsewhere = await FastForwardError();
        Check(elsewhere != null && await G(mine, "rev-parse", "HEAD") == detachedAt && await Branches() == branches, "フォークの PR: 切り離した HEAD でも取り込まない");
        await repo.CheckoutAsync("pr-21");
        await G(mine, "tag", "pr-21");
        elsewhere = await FastForwardError();
        Check(elsewhere == null, $"フォークの PR: 同じ名前のタグがあっても、pr-番号 にいれば取り込む ({elsewhere})");
        await G(mine, "tag", "-d", "pr-21");

        var local = await Commit(mine, "local.txt", "手元のコミット");
        await repo.CheckoutAsync("main");
        await Checkout();
        Check(await At(local), "フォークの PR: 手元で足したコミットは、もう一度チェックアウトしても残る");

        await G(author, "reset", "-q", "--hard", "origin/main");
        var rewritten = await PushPull("p.txt", "PR 作り直し");
        await repo.CheckoutAsync("main");
        string? stopped = null;
        try { await Checkout(); }
        catch (GitException ex) { stopped = GitErrors.Explain(ex.Result.Message) ?? ex.Message; }
        Check(await At(local), "フォークの PR: 強制プッシュされても、手元の pr-番号 は変えない");
        Check(stopped?.Contains("手元の pr-21 は変えていません", StringComparison.Ordinal) == true, $"フォークの PR: 強制プッシュで最新にできなかった理由を説明する ({stopped})");
        log = await repo.GetLogAsync(20, await repo.GetRefsAsync());
        Check(log.Any(c => c.Sha == local) && !log.Any(c => c.Sha == rewritten), "フォークの PR: 取ってきただけのコミットは履歴に出さない");
    }
    catch (Exception ex) { Console.WriteLine("  FAIL 例外: " + ex.Message); failures++; }
    finally
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(fd, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(fd, true);
        }
        catch { }
    }
}

// ---- ワークツリー (git worktree list --porcelain の読み取りと、実際の追加・削除)
Console.WriteLine("\nワークツリー");
{
    var wts = GitRepo.ParseWorktrees(
        "worktree C:/src/app\nHEAD 1111111111111111111111111111111111111111\nbranch refs/heads/main\n\n" +
        "worktree C:/src/app-fix\nHEAD 2222222222222222222222222222222222222222\nbranch refs/heads/feature/fix\nlocked\n\n" +
        "worktree C:/src/app-old\nHEAD 3333333333333333333333333333333333333333\ndetached\nprunable gitdir file points to non-existent location\n\n",
        @"C:\src\app-fix");
    Check(wts.Count == 3 && wts[0].IsMain && wts[0].Branch == "main", "メインのワークツリーとブランチを読む");
    Check(wts[1].IsCurrent && wts[1].IsLocked && wts[1].Branch == "feature/fix" && !wts[1].IsMain, "いま開いているワークツリー・ロック・feature/xxx");
    Check(wts[2].IsDetached && wts[2].IsPrunable && wts[2].Branch == null, "切り離し・フォルダなし (prunable)");

    var wdir = Path.Combine(Path.GetTempPath(), "edamichi-wt-" + Guid.NewGuid().ToString("N")[..8]);
    var main = Path.Combine(wdir, "app");
    Directory.CreateDirectory(main);
    try
    {
        async Task G(params string[] a) { var r = await GitRunner.RunAsync(main, a); if (!r.Ok) throw new Exception(r.Stderr); }
        await G("init", "-q", "-b", "main");
        await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com");
        File.WriteAllText(Path.Combine(main, "a.txt"), "a");
        await G("add", "-A"); await G("commit", "-qm", "init");
        var repo = (await GitRepo.OpenAsync(main))!;
        var wtPath = Path.Combine(wdir, "app-feature");
        await repo.AddWorktreeAsync(wtPath, "HEAD", "feature/x");
        var refs = await repo.GetRefsAsync();
        Check(refs.Worktrees.Count == 2 && refs.Worktrees[1].Branch == "feature/x" && refs.Worktrees[0].IsCurrent, "worktree add で新しいブランチのワークツリーを作る");
        var linked = (await GitRepo.OpenAsync(wtPath))!;
        Check(linked.IsLinkedWorktree && !repo.IsLinkedWorktree, "ワークツリーのフォルダを開くとワークツリーと分かる");
        var refs2 = await linked.GetRefsAsync();
        Check(refs2.CurrentBranch == "feature/x" && refs2.Worktrees.Single(w => w.IsCurrent).Branch == "feature/x", "ワークツリー側から見た現在のブランチ");
        await repo.RemoveWorktreeAsync(wtPath, force: false);
        Check(!Directory.Exists(wtPath) && (await repo.GetRefsAsync()).Worktrees.Count == 1, "worktree remove でフォルダごと削除");
        var mb = await repo.MergeBaseAsync("main", "feature/x");
        var list = await repo.ListCommitsAsync(3, "HEAD");
        Check(mb != null && list.Count == 1 && list[0].Subject == "init", "共通の祖先とコミットの一覧 (取り込みのプレビュー用)");
    }
    catch (Exception ex) { Console.WriteLine("  FAIL 例外: " + ex.Message); failures++; }
    finally { try { Directory.Delete(wdir, true); } catch { } }
}

// ---- 切り替え・プルの前の退避 (追跡中のファイルの変更だけ)
Console.WriteLine("\n切り替え・プルの前の退避");
{
    var blockOut = "error: Your local changes to the following files would be overwritten by checkout:\n\t.gitignore\nPlease commit your changes or stash them before you switch branches.\n" +
                   "error: The following untracked working tree files would be overwritten by checkout:\n\tnew.txt\n\tsub/b c.txt\nPlease move or remove them before you switch branches.\nAborting\n";
    Check(GitRepo.UntrackedBlockingFiles(blockOut).SequenceEqual(new[] { "new.txt", "sub/b c.txt" }), "切り替えを止めている未追跡のファイルを、出力から取り出す");
    Check(GitRepo.UntrackedBlockingFiles("error: Your local changes to the following files would be overwritten by checkout:\n\ta.txt\nAborting\n").Count == 0,
        "追跡中のファイルだけで止まったときは、未追跡のファイルはなし");

    var tdir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-stash-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(tdir);
    try
    {
        async Task G(params string[] a) { var r = await GitRunner.RunAsync(tdir, a); if (!r.Ok) throw new Exception(string.Join(" ", a) + ": " + r.Stderr); }
        await G("init", "-q", "-b", "main");
        await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com"); await G("config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(tdir, "a.txt"), "a");
        File.WriteAllText(Path.Combine(tdir, "s.txt"), "s");
        await G("add", "-A"); await G("commit", "-qm", "init");
        var repo = (await GitRepo.OpenAsync(tdir))!;

        Check(!await repo.StashForSwitchAsync("nothing"), "退避するものがなければスタッシュを作らない");

        // 変更 (未ステージ・ステージ済み) と、ビルドの出力のような未追跡のファイル
        File.WriteAllText(Path.Combine(tdir, "a.txt"), "a2");
        File.WriteAllText(Path.Combine(tdir, "s.txt"), "s2");
        await G("add", "s.txt");
        Directory.CreateDirectory(Path.Combine(tdir, "build-x"));
        File.WriteAllText(Path.Combine(tdir, "build-x", "out.bin"), "o");
        File.WriteAllText(Path.Combine(tdir, "new.txt"), "n");
        Check(await repo.StashForSwitchAsync("tracked only"), "追跡中のファイルの変更を退避する");
        Check(File.ReadAllText(Path.Combine(tdir, "a.txt")) == "a" && File.ReadAllText(Path.Combine(tdir, "s.txt")) == "s",
            "未ステージ・ステージ済みの変更の両方を退避する");
        Check(File.Exists(Path.Combine(tdir, "build-x", "out.bin")) && File.Exists(Path.Combine(tdir, "new.txt")),
            "未追跡のファイル (ビルドの出力など) は巻き込まない");
        await G("stash", "pop", "-q");

        Check(await repo.StashForSwitchAsync("with blocking", new[] { "new.txt" }), "切り替えを止めている未追跡のファイルも一緒に退避する");
        Check(File.ReadAllText(Path.Combine(tdir, "a.txt")) == "a" && File.ReadAllText(Path.Combine(tdir, "s.txt")) == "s" && !File.Exists(Path.Combine(tdir, "new.txt")),
            "追跡中のファイルの変更と、挙げた未追跡のファイルを退避する");
        Check(File.Exists(Path.Combine(tdir, "build-x", "out.bin")), "挙げていない未追跡のファイルは残す");
        await G("stash", "pop", "-q");
        Check(File.ReadAllText(Path.Combine(tdir, "a.txt")) == "a2" && File.Exists(Path.Combine(tdir, "new.txt")), "取り出すと元に戻る");

        // 追跡中のファイルをフォルダに置き換えてあると、git stash push は中のファイルを退避せずに消す
        await G("checkout", "-q", "--", "a.txt", "s.txt");
        File.Delete(Path.Combine(tdir, "a.txt"));
        Directory.CreateDirectory(Path.Combine(tdir, "a.txt"));
        File.WriteAllText(Path.Combine(tdir, "a.txt", "in.txt"), "in");
        Check(await repo.StashForSwitchAsync("replaced") && File.ReadAllText(Path.Combine(tdir, "a.txt")) == "a", "ファイルをフォルダに置き換えた変更を退避する");
        Check((await GitRunner.RunAsync(tdir, new[] { "show", "stash@{0}^3:a.txt/in.txt" })).Stdout == "in" && File.Exists(Path.Combine(tdir, "build-x", "out.bin")) && File.Exists(Path.Combine(tdir, "new.txt")),
            "置き換えたフォルダの中のファイルもスタッシュに入り、ほかの未追跡のファイルは残る");

        // ステージ済みの置き換え・削除。退避するパスを git に渡すとき、どこにもなくなったパスがあると止まる
        Directory.CreateDirectory(Path.Combine(tdir, "d"));
        File.WriteAllText(Path.Combine(tdir, "d", "x.txt"), "x");
        File.WriteAllText(Path.Combine(tdir, "del.txt"), "del");
        await G("add", "d", "del.txt"); await G("commit", "-qm", "d");
        string Files() => string.Join(" ", Directory.EnumerateFiles(tdir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(tdir, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(f => f + "=" + File.ReadAllText(Path.Combine(tdir, f))));
        foreach (var kind in new[] { "フォルダ→ファイル", "ファイル→フォルダ", "削除" })
        foreach (var blocking in new[] { null, new[] { "new.txt" } })
        {
            await G("reset", "-q", "--hard"); await G("stash", "clear");
            File.WriteAllText(Path.Combine(tdir, "new.txt"), "n");
            await G("rm", "-q", "del.txt");
            if (kind == "フォルダ→ファイル") { await G("rm", "-qr", "d"); File.WriteAllText(Path.Combine(tdir, "d"), "file"); await G("add", "d"); }
            if (kind == "ファイル→フォルダ")
            {
                await G("rm", "-q", "a.txt");
                Directory.CreateDirectory(Path.Combine(tdir, "a.txt"));
                File.WriteAllText(Path.Combine(tdir, "a.txt", "in.txt"), "in");
                await G("add", "a.txt"); await G("mv", "s.txt", "moved.txt");
            }
            var before = Files();
            string why = "";
            try
            {
                if (!await repo.StashForSwitchAsync("staged", blocking)) why = "退避していない";
                else if ((await GitRunner.RunAsync(tdir, new[] { "status", "--porcelain", "-uno" })).Stdout.Length > 0) why = "変更が残っている";
                await repo.StashPopAsync("stash@{0}");
            }
            catch (Exception ex) { why += ex.Message; }
            Check(why == "" && Files() == before && await repo.StashTopAsync() == null, $"ステージ済みの置き換え・削除も、退避して取り出せる ({kind}、未追跡のファイルも退避 {blocking != null}: {why})");
        }
        // 退避できなかったら、ステージが外れるだけで、変更は作業ツリーに残る
        {
            await G("reset", "-q", "--hard");
            await G("rm", "-q", "del.txt");
            File.WriteAllText(Path.Combine(tdir, "a.txt"), "a3"); await G("add", "a.txt");
            var before = Files();
            var stop = Path.Combine(tdir, ".git", "refs", "stash.lock");
            File.WriteAllText(stop, "");
            bool failed = false;
            try { await repo.StashForSwitchAsync("locked", new[] { "new.txt" }); } catch (GitException) { failed = true; }
            File.Delete(stop);
            Check(failed && Files() == before, "退避に失敗しても、作業ツリーの変更は残る");
        }
    }
    finally
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(tdir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(tdir, true);
        }
        catch { }
    }
}

// ---- プッシュが容量の上限で拒否されたとき
Console.WriteLine("\nプッシュが容量の上限で拒否されたとき");
{
    var rejected = "remote: error: Trace: 117e6f\nremote: error: See https://gh.io/lfs for more information.        \n" +
                   "remote: error: File AllishAshbinArmor/etc/Blender/AllishAshbinArmor.blend is 134.81 MB; this exceeds GitHub's file size limit of 100.00 MB        \n" +
                   "remote: error: File a b/c.bin is 101.5 MB; this exceeds GitHub's file size limit of 100.00 MB\n" +
                   "remote: error: GH001: Large files detected. You may want to try Git Large File Storage - https://git-lfs.github.com.        \n" +
                   "To https://github.com/u/r.git\n ! [remote rejected] HEAD -> master (pre-receive hook declined)\nerror: failed to push some refs\n";
    var big = LargeFilePush.Parse(rejected);
    Check(LargeFilePush.IsRejected(rejected) && !LargeFilePush.IsRejected("! [rejected] main -> main (fetch first)"), "容量の上限での拒否を見分ける");
    Check(big.Count == 2 && big[0].Path == "AllishAshbinArmor/etc/Blender/AllishAshbinArmor.blend" && Math.Abs(big[0].SizeMb - 134.81) < 0.001 && big[0].LimitMb == 100
          && big[1].Path == "a b/c.bin", "上限を超えたファイルと大きさを読む (空白を含むパスも)");
    Check(LargeFilePush.RejectedSource(rejected) == "HEAD" && LargeFilePush.RejectedSource(" ! [remote rejected] refs/heads/dev -> dev (x)") == "dev",
        "拒否されたプッシュの手元のブランチを読む");
    Check(LargeFilePush.LfsPattern("a b/c[1].bin") == @"a[[:space:]]b/c\[1\].bin" && LargeFilePush.LfsPattern("x,y.bin") == "x[,]y.bin",
        "LFS のパターンは 1 つのファイルだけに一致させる (空白・記号・, を打ち消す)");
    Check(LargeFilePush.ShQuote("it's") == @"'it'\''s'", "filter-branch のコマンドに埋めるパスをクォートする");

    var ldir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-large-" + Guid.NewGuid().ToString("N")[..8]);
    var bare = Path.Combine(ldir, "remote.git");
    var work = Path.Combine(ldir, "work");
    Directory.CreateDirectory(work);
    try
    {
        async Task G(params string[] a) { var r = await GitRunner.RunAsync(work, a); if (!r.Ok) throw new Exception(string.Join(" ", a) + ": " + r.Stderr); }
        async Task<string> Out(params string[] a) => (await GitRunner.RunAsync(work, a)).Stdout.Trim();
        await GitRunner.RunAsync(ldir, new[] { "init", "-q", "--bare", "-b", "main", bare });
        await G("init", "-q", "-b", "main");
        await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com"); await G("config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(work, "a.txt"), "a");
        await G("add", "-A"); await G("commit", "-qm", "init");
        await G("remote", "add", "origin", bare);
        await G("push", "-q", "-u", "origin", "main");
        var pushed = await Out("rev-parse", "HEAD");

        // まだプッシュしていないコミットに「大きなファイル」(テストでは小さい) を入れ、そのあとにもコミット
        Directory.CreateDirectory(Path.Combine(work, "x y"));
        var bigPath = "x y/big file.blend";
        var content = new byte[3000]; new Random(1).NextBytes(content);
        File.WriteAllBytes(Path.Combine(work, "x y", "big file.blend"), content);
        await G("add", "-A"); await G("commit", "-qm", "big");
        File.WriteAllText(Path.Combine(work, "a.txt"), "a2");
        await G("commit", "-qam", "after");
        var repo = (await GitRepo.OpenAsync(work))!;
        Check((await repo.UnpushedCommitsTouchingAsync("main", bigPath)).SingleOrDefault()?.EndsWith(" big", StringComparison.Ordinal) == true,
            "そのファイルが入っている、まだプッシュしていないコミットを挙げる");

        // 未追跡のファイルは書き換えのあとも残る (コミットしていない変更は呼び出し側で退避する)
        File.WriteAllText(Path.Combine(work, "untracked.txt"), "u");
        var hasLfs = await repo.HasLfsAsync();
        if (hasLfs)
        {
            await G("branch", "before-lfs");
            await repo.MigrateToLfsAsync("main", new[] { bigPath });
            var lfsFiles = await Out("lfs", "ls-files", "--name-only");
            Check(lfsFiles.Split('\n').Select(x => x.Trim()).Contains(bigPath), "Git LFS に移す: ファイルが LFS の管理になる");
            Check(await Out("rev-parse", "HEAD~2") == pushed, "Git LFS に移す: プッシュ済みのコミットは書き換えない");
            Check(File.ReadAllBytes(Path.Combine(work, "x y", "big file.blend")).SequenceEqual(content) && File.Exists(Path.Combine(work, "untracked.txt")),
                "Git LFS に移す: 手元のファイルと未追跡のファイルはそのまま");
            Check((await Out("status", "--porcelain")) == "?? untracked.txt", "Git LFS に移す: 書き換えのあとに変更が残らない");
            await G("reset", "-q", "--hard", "before-lfs");
        }
        else Console.WriteLine("  SKIP Git LFS がないので、LFS に移すテストは飛ばす");

        await repo.RemoveFromUnpushedAsync("main", new[] { bigPath });
        Check((await Out("log", "--format=%h", "main", "--not", "--remotes", "--", bigPath)).Length == 0 &&
              (await Out("ls-tree", "-r", "--name-only", "HEAD")).Split('\n').All(x => x.Trim() != bigPath),
            "コミットから外す: まだプッシュしていないコミットからファイルがなくなる");
        Check(await Out("rev-parse", "HEAD~2") == pushed && await Out("log", "-1", "--format=%s") == "after",
            "コミットから外す: プッシュ済みのコミットは書き換えず、ほかの変更は残る");
        Check(File.Exists(Path.Combine(work, "x y", "big file.blend")) && File.ReadAllBytes(Path.Combine(work, "x y", "big file.blend")).SequenceEqual(content),
            "コミットから外す: 手元のファイルは残す");
        Check(!(await GitRunner.RunAsync(work, new[] { "rev-parse", "-q", "--verify", "refs/original/refs/heads/main" })).Ok,
            "コミットから外す: 書き換え前の記録 (refs/original) を残さない");
    }
    finally
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(ldir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(ldir, true);
        }
        catch { }
    }
}

// ---- サブモジュールと入れ子のリポジトリ
Console.WriteLine("\nサブモジュールと入れ子のリポジトリ");
// git では記録できない名前を、インデックスに直接書く (from は、同じ長さの仮の名前)
static void RenameInIndex(string repoDir, string from, string to)
{
    var file = Path.Combine(repoDir, ".git", "index");
    var bytes = File.ReadAllBytes(file);
    Encoding.UTF8.GetBytes(to).CopyTo(bytes, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(from)));
    File.WriteAllBytes(file, bytes);
}
{
    var mods = GitRepo.ParseGitModules("submodule.FlipImage.path\nFlipImage\0submodule.FlipImage.url\nhttps://github.com/u/FlipImage\0submodule.a.b.path\nlibs/a.b\0");
    Check(mods["FlipImage"] == ("FlipImage", "https://github.com/u/FlipImage") && mods["a.b"].Path == "libs/a.b" && mods["a.b"].Url == null,
        ".gitmodules を読む (名前に . を含んでもよい)");
    var links = GitRepo.ParseGitlinks("100644 1111111111111111111111111111111111111111 0\ta.txt\0160000 " + new string('a', 40) + " 0\tFlipImage\0160000 commit " + new string('b', 40) + "\tlibs/x y\0");
    Check(links.Count == 2 && links["FlipImage"] == new string('a', 40) && links["libs/x y"] == new string('b', 40),
        "サブモジュールの記録 (モード 160000) を読む (ls-files と ls-tree の両方の形)");
    var inner = new FileItem { Path = "FlipImage/src/a.cs", OrigPath = "FlipImage/src/old.cs", Status = 'R', Module = "FlipImage" };
    Check(inner.InnerPath == "src/a.cs" && inner.ForInner().Path == "src/a.cs" && inner.ForInner().OrigPath == "src/old.cs" && inner.ForInner().Module == null,
        "サブモジュールの中のファイル: サブモジュールからのパスで扱う");
    Check(new FileItem { Path = "inner/", Status = '?' }.Directory == "" && new FileItem { Path = "a/inner/", Status = '?' }.Directory == "a",
        "フォルダの行 (末尾が /) のフォルダの部分");

    var sdir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-sub-" + Guid.NewGuid().ToString("N")[..8]);
    var outer = Path.Combine(sdir, "outer");
    Directory.CreateDirectory(outer);
    try
    {
        async Task G(string dir, params string[] a) { var r = await GitRunner.RunAsync(dir, a); if (!r.Ok) throw new Exception(string.Join(" ", a) + ": " + r.Stderr); }
        async Task InitAsync(string dir)
        {
            Directory.CreateDirectory(dir);
            await G(dir, "init", "-q", "-b", "main");
            await G(dir, "config", "user.name", "T"); await G(dir, "config", "user.email", "t@example.com");
            await G(dir, "config", "core.autocrlf", "false");
        }
        await InitAsync(outer);
        File.WriteAllText(Path.Combine(outer, "a.txt"), "a");
        await G(outer, "add", "-A"); await G(outer, "commit", "-qm", "init");

        // コミットのない入れ子のリポジトリ: git add -A だけでは全体が失敗する
        var emptyInner = Path.Combine(outer, "empty repo");
        await InitAsync(emptyInner);
        File.WriteAllText(Path.Combine(emptyInner, "x.txt"), "x");
        File.WriteAllText(Path.Combine(outer, "c.txt"), "c");
        var repo = (await GitRepo.OpenAsync(outer))!;
        var st = await repo.GetStatusAsync();
        Check(repo.NestedRepoPaths(st).SequenceEqual(new[] { "empty repo" }), "入れ子のリポジトリを見つける (未追跡のフォルダの中に .git)");
        await repo.StageAllAsync();
        var st2 = await repo.GetStatusAsync();
        Check(st2.Any(e => e.Path == "c.txt" && e.HasStaged) && st2.Any(e => e.Path == "empty repo/" && e.IsUntracked),
            "すべてステージ: 入れ子のリポジトリを除いてステージする (中にコミットがなくても失敗しない)");

        // コミットのある入れ子のリポジトリ → サブモジュールとして登録
        var lib = Path.Combine(outer, "lib");
        await InitAsync(lib);
        File.WriteAllText(Path.Combine(lib, "l.txt"), "1");
        await G(lib, "add", "-A"); await G(lib, "commit", "-qm", "lib1");
        var subs = await repo.GetSubmodulesAsync(await repo.GetStatusAsync());
        var nested = subs.SingleOrDefault(s => s.Path == "lib");
        Check(nested is { IsNested: true, HasRepo: true, State: SubmoduleState.Nested } && nested.InnerHead != null && nested.InnerBranch == "main",
            "入れ子のリポジトリの状態 (未登録・中のコミットとブランチ)");
        await repo.AddSubmoduleAsync("https://example.com/lib.git", "lib");
        var reg = (await repo.GetSubmodulesAsync(await repo.GetStatusAsync())).SingleOrDefault(s => s.Path == "lib");
        Check(reg is { IsNested: false, IsRegistered: true, Url: "https://example.com/lib.git", HeadSha: null } && reg.IndexSha == nested!.InnerHead && reg.State == SubmoduleState.Clean,
            "サブモジュールとして登録 (.gitmodules と記録をステージ、中身はそのまま)");
        await G(outer, "commit", "-qm", "add lib");

        // 中でコミットすると、親の記録と違う (Moved)。中の変更も数える
        File.WriteAllText(Path.Combine(lib, "l.txt"), "2");
        await G(lib, "commit", "-qam", "lib2");
        File.WriteAllText(Path.Combine(lib, "new.txt"), "n");
        var moved = (await repo.GetSubmodulesAsync(await repo.GetStatusAsync())).Single(s => s.Path == "lib");
        Check(moved.State == SubmoduleState.Moved && moved.HeadSha == moved.IndexSha && moved.InnerHead != moved.IndexSha,
            "中でコミットすると、親の記録と違うコミットになる");
        var log = await ((await GitRepo.OpenAsync(lib))!).LogRangeAsync(moved.IndexSha!, moved.InnerHead!);
        Check(log is { Count: 1 } && log[0].EndsWith(" lib2", StringComparison.Ordinal), "記録から中のコミットまでのコミットの一覧");
        await repo.StageAsync(new[] { "lib" });
        var staged = (await repo.GetSubmodulesAsync(await repo.GetStatusAsync())).Single(s => s.Path == "lib");
        Check(staged.IndexSha == moved.InnerHead && staged.HeadSha != staged.IndexSha, "サブモジュールの記録をステージする (中の未追跡のファイルは親に入らない)");

        // .gitmodules のない記録 (git add で入れてしまった入れ子のリポジトリ) → 登録して直す
        var raw = Path.Combine(outer, "raw");
        await InitAsync(raw);
        File.WriteAllText(Path.Combine(raw, "r.txt"), "r");
        await G(raw, "add", "-A"); await G(raw, "commit", "-qm", "raw");
        await G(outer, "add", "raw");
        var broken = (await repo.GetSubmodulesAsync(await repo.GetStatusAsync())).Single(s => s.Path == "raw");
        Check(broken.State == SubmoduleState.Unregistered, "登録が不完全なサブモジュール (.gitmodules に登録がない) を見分ける");
        await repo.RegisterSubmoduleAsync("raw", "https://example.com/raw.git");
        var fixedSub = (await repo.GetSubmodulesAsync(await repo.GetStatusAsync())).Single(s => s.Path == "raw");
        Check(fixedSub.IsRegistered && fixedSub.Url == "https://example.com/raw.git", "登録が不完全なサブモジュールを .gitmodules に登録して直す");

        // 記録の名前がリポジトリの外を指していても、外のフォルダには触らない
        var other = Path.Combine(sdir, "other");
        await InitAsync(other);
        await G(other, "commit", "-q", "--allow-empty", "-m", "other");
        var away = new List<string> { "../other", "lib/../../other", other, "//edamichi.invalid/share/x", "..", "" };
        if (OperatingSystem.IsWindows()) away.Add(@"\\edamichi.invalid\share\x");
        foreach (var path in away)
            Check(!repo.IsRepoDir(path) && repo.FullPathOf(path) == null, $"サブモジュール: リポジトリの外は調べない ({(path == other ? "絶対パス" : path)})");
        var names = new List<string> { "lib", "libs/日本語 サブ" };
        if (!OperatingSystem.IsWindows()) names.Add(@"libs/a\b");   // Windows の外では、\ は名前に使える
        foreach (var name in names)
        {
            await InitAsync(Path.Combine(outer, name));
            Check(repo.IsRepoDir(name) && repo.IsRepoDir(name + "/") && repo.FullPathOf(name + "/") == Path.Combine(repo.Root, name.Replace('/', Path.DirectorySeparatorChar)),
                $"サブモジュール: リポジトリの中のフォルダの場所 ({name})");
        }
        var crafted = Path.Combine(sdir, "crafted");
        await InitAsync(crafted);
        var sha = (await GitRunner.RunAsync(other, new[] { "rev-parse", "HEAD" })).Stdout.Trim();
        foreach (var target in new[] { "../other", other })
        {
            var temp = new string(target == other ? 'Y' : 'Z', Encoding.UTF8.GetByteCount(target));
            await G(crafted, "update-index", "--add", "--cacheinfo", $"160000,{sha},{temp}");
            RenameInIndex(crafted, temp, target);
            var found = await (await GitRepo.OpenAsync(crafted))!.GetSubmodulesAsync(Array.Empty<StatusEntry>());
            Check(found is [{ HasRepo: false, InnerHead: null } only] && only.Path == target, $"サブモジュールの一覧: 外を指す記録は、中身がないものとして扱う ({(target == other ? "絶対パス" : target)})");
            File.Delete(Path.Combine(crafted, ".git", "index"));
        }
    }
    catch (Exception ex) { Console.WriteLine("  FAIL 例外: " + ex.Message); failures++; }
    finally { try { Directory.Delete(sdir, true); } catch { } }

    // 中のフォルダが bare リポジトリの形をしていても、そこをリポジトリとして使わない (設定にコマンドを書けるため)
    var bdir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-bare-" + Guid.NewGuid().ToString("N")[..8]);
    var app = Path.Combine(bdir, "app");
    Directory.CreateDirectory(app);
    try
    {
        async Task<string> G(string dir, params string[] a) { var r = await GitRunner.RunAsync(dir, a); return r.Ok ? r.Stdout.Trim() : throw new Exception(string.Join(" ", a) + ": " + r.Stderr); }
        async Task<GitRepo> Open(string dir) => await GitRepo.OpenAsync(dir) ?? throw new Exception("開けない: " + dir);
        await G(app, "init", "-q", "-b", "main");
        await G(app, "config", "user.name", "T"); await G(app, "config", "user.email", "t@example.com");
        var docs = Path.Combine(app, "docs");
        var conf = Path.Combine(docs, "config");
        var ran = Path.Combine(bdir, "ran");
        await G(app, "init", "-q", "--bare", docs);
        foreach (var (key, value) in new[] { ("core.bare", "false"), ("core.worktree", "."), ("core.fsmonitor", $"touch '{ran.Replace('\\', '/')}';:") })
            await G(app, "config", "-f", conf, key, value);
        foreach (var d in new[] { "objects", "refs" }) File.WriteAllText(Path.Combine(docs, d, ".keep"), "");
        File.WriteAllText(Path.Combine(docs, ".gitignore"), "*.log\n");
        File.WriteAllText(Path.Combine(docs, "tracked.log"), "t");
        await G(app, "add", "-A"); await G(app, "add", "-f", "docs/tracked.log"); await G(app, "commit", "-qm", "init");

        // 普通のリポジトリ・そのサブモジュール・bare リポジトリのワークツリーに、同じ形のフォルダがある
        var origin = Path.Combine(bdir, "origin.git");
        await G(bdir, "init", "-q", "--bare", "-b", "main", origin);
        await G(app, "push", "-q", origin, "main");
        await G(app, "-c", "protocol.file.allow=always", "submodule", "add", "-q", origin, "lib");
        var hub = Path.Combine(bdir, "hub");
        Directory.CreateDirectory(hub);
        await G(hub, "clone", "-q", "--bare", origin, ".bare");
        File.WriteAllText(Path.Combine(hub, ".git"), "gitdir: ./.bare\n");
        await G(hub, "worktree", "add", "-q", "main");
        var tree = await Open(Path.Combine(hub, "main"));
        var at = new List<(string Name, GitRepo Repo, string Dir)>
        {
            ("ルートの下", await Open(app), docs), ("サブモジュールの中", await Open(app), Path.Combine(app, "lib", "docs")),
            ("サブモジュールを開いて", await Open(Path.Combine(app, "lib")), Path.Combine(app, "lib", "docs")), ("ワークツリー", tree, Path.Combine(tree.Root, "docs")),
        };
        if (!OperatingSystem.IsWindows())   // Windows ではリンクを作るのに権限が要る
        {
            Directory.CreateSymbolicLink(Path.Combine(bdir, "link"), app);
            at.Add(("リンクを通ったパス", await Open(Path.Combine(bdir, "link")), Path.Combine(bdir, "link", "docs")));
        }
        foreach (var (name, r, d) in at)
        {
            r.ConfigArgs = new[] { "-c", "safe.bareRepository=all" };   // この設定がない git (2.38 より前) と同じ状態で確かめる
            File.WriteAllText(Path.Combine(d, "x.log"), "x");
            File.WriteAllText((await r.GitPathAsync("info/exclude"))!, "*.tmp\n");
            File.WriteAllText(Path.Combine(app, ".git", "modules", "lib", "info", "exclude"), "*.tmp\n");
            var m = await r.MatchPatternAsync(d, "*.log");
            Check(!File.Exists(ran) && m.Untracked.SequenceEqual(new[] { "x.log" }) && m.Tracked.SequenceEqual(new[] { "tracked.log" }),
                $"bare リポジトリの形のフォルダでも、中の設定のコマンドを動かさずに、パターンに一致するものを調べる ({name}: {string.Join(" ", m.Untracked)} / {string.Join(" ", m.Tracked)})");
            File.Delete(ran);
            var ignored = await r.CheckIgnoredAsync(d, new[] { "x.log", "a.txt", "b.tmp" });
            Check(!File.Exists(ran) && ignored.SetEquals(new[] { "x.log", "b.tmp" }), $"無視されるファイルを調べるときも同じ ({name}: {string.Join(" ", ignored)})");
            File.Delete(ran);
        }
        foreach (var outside in new[] { ".", ".." })
        {
            await G(app, "config", "-f", conf, "core.worktree", outside);
            var direct = await GitRepo.OpenAsync(docs);
            if (direct != null) { await direct.GetStatusAsync(); await direct.MatchPatternAsync(docs, "*.log"); }
            Check(!File.Exists(ran) && (direct == null || direct.Root == at[0].Repo.Root), $"そのフォルダを直接開いても、中の設定のコマンドを動かさない (core.worktree = {outside})");
            File.Delete(ran);
        }

        // ほかの利用者が置いた .git は、git が使うのを断る。その確認を飛ばさない (共有のフォルダに置かれた設定のコマンドを動かさない)
        {
            var planted = Path.Combine(app, "shared");
            await G(app, "init", "-q", planted);
            await G(planted, "config", "core.fsmonitor", $"touch '{ran.Replace('\\', '/')}';:");
            File.WriteAllText(Path.Combine(planted, "x.log"), "x");
            var mine = await Open(app);
            var others = new Dictionary<string, string> { ["GIT_TEST_ASSUME_DIFFERENT_OWNER"] = "1", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = Path.Combine(bdir, "no-config") };   // 所有者が違うことにする
            var old = others.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
            foreach (var (k, v) in others) Environment.SetEnvironmentVariable(k, v);
            try
            {
                var refused = !(await GitRunner.RunAsync(planted, new[] { "status" })).Ok;
                var m = await mine.MatchPatternAsync(planted, "*.log");
                var ignored = await mine.CheckIgnoredAsync(planted, new[] { "x.log" });
                Check(refused && !File.Exists(ran) && m.Untracked.Count == 0 && ignored.Count == 0, "ほかの利用者が置いたリポジトリの設定のコマンドを動かさない");
            }
            finally { foreach (var (k, v) in old) Environment.SetEnvironmentVariable(k, v); }
            File.Delete(ran);
        }

        // bare リポジトリや、.git が別の場所にある普通の使い方は、これまでどおり動く
        var apart = Path.Combine(bdir, "apart");
        await G(bdir, "init", "-q", apart);
        Directory.CreateDirectory(Path.Combine(apart, "files"));
        await G(apart, "config", "core.worktree", "../files");
        Check((await Open(apart)).Root == (await Open(Path.Combine(apart, "files"))).Root && Path.GetFileName((await Open(apart)).Root) == "files", "core.worktree で、中のフォルダを作業フォルダにしたリポジトリを開ける");
        await G(tree.Root, "config", "user.name", "T"); await G(tree.Root, "config", "user.email", "t@example.com");
        await G(tree.Root, "worktree", "add", "-q", Path.Combine(origin, "in-bare"), "-b", "in-bare");
        await G(bdir, "init", "-q", "--separate-git-dir", Path.Combine(bdir, "separate-git"), Path.Combine(bdir, "separate"));
        Directory.CreateDirectory(Path.Combine(app, "src"));
        Check(tree.IsLinkedWorktree && (await Open(Path.Combine(origin, "in-bare"))).IsLinkedWorktree && !(await Open(Path.Combine(bdir, "separate"))).IsLinkedWorktree
            && (await Open(Path.Combine(app, "src"))).Root == at[0].Repo.Root, "ワークツリー・--separate-git-dir・サブフォルダから開ける");
        var hook = Path.Combine(hub, ".bare", "hooks", "pre-commit");
        File.WriteAllText(hook, $"#!/bin/sh\nunset GIT_DIR GIT_INDEX_FILE GIT_WORK_TREE\ngit -C '{origin.Replace('\\', '/')}' rev-parse HEAD\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        tree.ConfigArgs = Array.Empty<string>();
        File.WriteAllText(Path.Combine(tree.Root, "a.txt"), "a");
        await tree.StageAllAsync();
        await tree.CommitAsync("from worktree", amend: false);
        await G(tree.Root, "push", "-q", "origin", "main");
        await G(app, "fetch", "-q", origin, "main");
        Check(await G(app, "log", "-1", "--format=%s", "FETCH_HEAD") == "from worktree", "フックの中で bare リポジトリを使ってもコミットでき、手元の bare のリモートへプッシュ・フェッチできる");
        Check(await GitRepo.OpenAsync(origin) == null && GitRepo.CanOfferInit(await GitRunner.RunAsync(origin, new[] { "-c", "safe.bareRepository=explicit", "rev-parse", "--absolute-git-dir" }))
            && GitRepo.CanOfferInit(await GitRunner.RunAsync(bdir, new[] { "rev-parse", "--absolute-git-dir" }))
            && !GitRepo.CanOfferInit(new GitResult(128, Array.Empty<byte>(), "fatal: detected dubious ownership in repository at '/srv/app'")),
            "bare リポジトリそのものは、リポジトリではないフォルダと同じ案内にする (所有者が違うなどのときは、その理由を出す)");
    }
    catch (Exception ex) { Console.WriteLine("  FAIL 例外: " + ex.Message); failures++; }
    finally { try { Directory.Delete(bdir, true); } catch { } }
}

// ---- 変更ファイルの並び順 (フォルダが先) とツリー・リモートの URL
Console.WriteLine("\n変更ファイルの一覧・リモート");
{
    var files = new[] { "Zeta.txt", "src/b.cs", "README.md", "src/a/x.cs", ".github/ci.yml", "alpha.txt", "src/A.cs" }
        .Select(p => new FileItem { Path = p, Status = 'M' }).ToList();
    var sorted = Edamichi.Views.FileTree.Sort(files).Select(f => f.Path).ToList();
    Check(sorted.SequenceEqual(new[] { ".github/ci.yml", "src/a/x.cs", "src/A.cs", "src/b.cs", "alpha.txt", "README.md", "Zeta.txt" }),
        "並び順: フォルダが先、大文字小文字を区別しない (" + string.Join(", ", sorted) + ")");
    var rows = Edamichi.Views.FileTree.Rows(files, "tree", "u", new HashSet<string>());
    var names = rows.Select(r => r is Edamichi.Views.FolderRow fr ? fr.Name + "/" : ((FileItem)r).FileName).ToList();
    Check(names.SequenceEqual(new[] { ".github/", "ci.yml", "src/", "a/", "x.cs", "A.cs", "b.cs", "alpha.txt", "README.md", "Zeta.txt" }),
        "ツリー: フォルダの行とファイル (" + string.Join(" ", names) + ")");
    var deep = new List<FileItem> { new() { Path = "src/Views/Dialogs/P.cs", Status = 'M' } };
    var deepRows = Edamichi.Views.FileTree.Rows(deep, "tree", "u", new HashSet<string>());
    Check(deepRows[0] is Edamichi.Views.FolderRow { Name: "src/Views/Dialogs" }, "ツリー: ファイルのない 1 段だけのフォルダはまとめる");
    var collapsed = Edamichi.Views.FileTree.Rows(files, "tree", "u", new HashSet<string> { "u:src" });
    Check(collapsed.Count == rows.Count - 4 && Edamichi.Views.FileTree.Expand(collapsed.OfType<Edamichi.Views.FolderRow>().Where(r => r.Path == "src")).Count == 3,
        "ツリー: 閉じたフォルダは中を隠し、選ぶと中の 3 ファイルをまとめて操作");
    Check(GitRepo.MaskUrl("https://deploy:ghp_x1@git.example.com/a.git") == "https://deploy:••••@git.example.com/a.git"
          && GitRepo.MaskUrl("git@github.com:a/b.git") == "git@github.com:a/b.git", "リモートの URL のトークンを伏せる");

    var rdir = Path.Combine(Path.GetTempPath(), "edamichi-remote-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(rdir);
    try
    {
        await GitRunner.RunAsync(rdir, new[] { "init", "-q", "-b", "main" });
        await GitRunner.RunAsync(rdir, new[] { "remote", "add", "origin", "https://github.com/a/b.git" });
        await GitRunner.RunAsync(rdir, new[] { "remote", "add", "up", "https://example.com/x.git" });
        await GitRunner.RunAsync(rdir, new[] { "remote", "set-url", "--push", "up", "git@example.com:x.git" });
        var rr = (await GitRepo.OpenAsync(rdir))!;
        var urls = await rr.RemoteUrlsAsync();
        Check(urls.Count == 2 && urls[0] == ("origin", "https://github.com/a/b.git", "https://github.com/a/b.git")
              && urls[1] == ("up", "https://example.com/x.git", "git@example.com:x.git"), "リモートの URL (フェッチ / 別のプッシュ先) を読む");
    }
    finally { try { Directory.Delete(rdir, true); } catch { } }
}

// ---- 取り込みのプレビュー: すべての組み合わせでフレームを作って補間できる
Console.WriteLine("\n取り込みのプレビュー");
{
    List<(string, string)> C(string p, int n) => Enumerable.Range(1, n).Select(i => ($"{p}{i:0000000}aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", $"{p} {i}")).ToList();
    Edamichi.Views.IntegrateData Data(int mine, int inc, bool withBase = true, int published = 0) => new()
    {
        Cur = "feature/login", Other = "origin/main", OtherRemote = true,
        Mine = C("m", Math.Min(3, mine)), MineCount = mine, Incoming = C("i", Math.Min(3, inc)), IncomingCount = inc,
        Base = withBase ? ("b000000000000000000000000000000000000000", "base") : null,
        CurUpstream = "origin/feature/login", CurUpstreamSha = mine > 0 ? "m0000001aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" : null, Published = published,
    };
    int built = 0;
    bool allOk = true;
    foreach (var (mine, inc, withBase) in new[] { (2, 2, true), (0, 3, true), (5, 0, true), (6, 7, true), (2, 2, false), (0, 0, true) })
    foreach (var goal in new[] { Edamichi.Views.IntegrateGoal.Follow, Edamichi.Views.IntegrateGoal.Deliver })
    foreach (var rebase in new[] { false, true })
    foreach (var mode in new[] { MergeMode.Default, MergeMode.NoFf, MergeMode.Squash })
    {
        try
        {
            var sc = Edamichi.Views.IntegrateScenario.Build(Data(mine, inc, withBase, mine), goal, rebase, mode);
            for (int i = 0; i + 1 < sc.Frames.Count; i++)
                foreach (var t in new[] { 0.0, 0.3, 0.5, 0.8, 1.0 })
                {
                    var f = Edamichi.Views.IntegratePreview.Mix(sc.Frames[i], sc.Frames[i + 1], t);
                    if (f.Nodes.Select(n => n.Id).Distinct().Count() != f.Nodes.Count) throw new Exception("同じ行が 2 つ");
                }
            if (sc.Frames.Count == 0) throw new Exception("フレームがない");
            built++;
        }
        catch (Exception ex) { allOk = false; Console.WriteLine($"  FAIL {mine}/{inc}/{withBase} {goal} rebase={rebase} {mode}: {ex.Message}"); }
    }
    Check(allOk, $"目的・やり方・マージの方法・件数のすべての組み合わせ ({built} 通り)");
    var rb = Edamichi.Views.IntegrateScenario.Build(Data(2, 2, published: 2), Edamichi.Views.IntegrateGoal.Follow, true, MergeMode.Default);
    Check(rb.Chips.Any(c => c.Kind == "bad" && c.Text.Contains("強制プッシュ")) && rb.Frames[^1].Nodes.Any(n => n.Ghost && n.Badges.Any(b => b.Warn)),
        "プッシュ済みをリベース: 抜け殻に強制プッシュの警告");
    var ff = Edamichi.Views.IntegrateScenario.Build(Data(0, 3), Edamichi.Views.IntegrateGoal.Follow, false, MergeMode.Default);
    Check(!ff.Frames[^1].Nodes.Any(n => n.Merge) && ff.Frames[^1].Nodes.First(n => n.Id == "i0").Badges.Any(b => b.Text == "feature/login"),
        "自分のコミットがなければ fast-forward (マージコミットなし、バッジが進む)");
    var mg = Edamichi.Views.IntegrateScenario.Build(Data(2, 2), Edamichi.Views.IntegrateGoal.Follow, false, MergeMode.Default);
    Check(mg.Frames[^1].Nodes.Any(n => n.Merge && n.Badges.Any(b => b.Current && b.Text == "feature/login"))
          && mg.Frames[^1].Nodes.SelectMany(n => n.Badges).Any(b => b.Text == "origin/main" && b.Lock), "追従のマージ: いまのブランチだけが動き、相手は「変わりません」");
    var dr = Edamichi.Views.IntegrateScenario.Build(Data(2, 2), Edamichi.Views.IntegrateGoal.Deliver, true, MergeMode.Default);
    Check(dr.Disabled, "相手をリベースする組み合わせは実行できない");
    var none = Edamichi.Views.IntegrateScenario.Build(Data(2, 0), Edamichi.Views.IntegrateGoal.Follow, false, MergeMode.Default);
    Check(none.Disabled, "取り込むものがなければ実行できない");
}

// ---- コミットの取り消し (リバート / リセット) のプレビュー
Console.WriteLine("\nコミットの取り消し");
{
    Edamichi.Views.UndoData U(int above, bool onBranch = true, bool parent = true, bool pushed = false) => new()
    {
        Branch = "feature/x", Target = ("t000000000000000000000000000000000000000", "直したいコミット"), Added = 12, Deleted = 3,
        Parent = parent ? ("p000000000000000000000000000000000000000", "その前") : null,
        Above = Enumerable.Range(1, Math.Min(3, above)).Select(i => ($"a{i:000}aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", $"上 {i}")).ToList(),
        AboveCount = above, OnBranch = onBranch, TargetPushed = pushed, HeadPushed = pushed, Upstream = "origin/feature/x",
    };
    bool ok = true;
    foreach (var d in new[] { U(0), U(2), U(6), U(0, onBranch: false), U(0, parent: false), U(1, pushed: true) })
        foreach (var sc in new[] { Edamichi.Views.UndoScenario.Revert(d), Edamichi.Views.UndoScenario.Reset(d, true), Edamichi.Views.UndoScenario.Reset(d, false) })
        {
            try
            {
                for (int i = 0; i + 1 < sc.Frames.Count; i++)
                    foreach (var t in new[] { 0.0, 0.5, 1.0 }) Edamichi.Views.IntegratePreview.Mix(sc.Frames[i], sc.Frames[i + 1], t);
            }
            catch (Exception ex) { ok = false; Console.WriteLine("  FAIL " + ex.Message); }
        }
    Check(ok, "リバート / リセットのすべての場合でフレームを作って補間できる");
    var rv = Edamichi.Views.UndoScenario.Revert(U(2));
    Check(rv.Frames[^1].Nodes[0].Subject.StartsWith("↩ Revert", StringComparison.Ordinal) && rv.Frames[^1].Nodes[0].Subject.Contains("−12 +3")
          && rv.Frames[^1].Nodes[0].Badges.Any(b => b.Current), "リバート: 一番上に打ち消すコミット (変更の量は逆) ができ、ブランチが移る");
    var rs = Edamichi.Views.UndoScenario.Reset(U(2), true);
    Check(rs.Frames[^1].Nodes.First(n => n.Id == "P").Badges.Any(b => b.Current) && rs.Frames[^1].Nodes.Count(n => n.Ghost) == 3,
        "リセット: ブランチが 1 つ前に戻り、取り消すコミットと上の 2 件が履歴から外れる");
    Check(Edamichi.Views.UndoScenario.Reset(U(0, onBranch: false), true).Disabled && Edamichi.Views.UndoScenario.Reset(U(0, parent: false), true).Disabled,
        "ブランチの履歴にないコミット・最初のコミットはリセットできない");
    Check(Edamichi.Views.UndoScenario.Reset(U(1, pushed: true), true).Chips.Any(c => c.Kind == "bad" && c.Text.Contains("強制プッシュ")),
        "プッシュ済みをリセット: 強制プッシュが必要と表示");
}

// ---- 旧名 (Sprig) から引き継いだもの
Console.WriteLine("\n旧名からの引き継ぎ");
Check(new StashInfo { Name = "stash@{0}", Sha = "x", Message = "On main: Sprig 退避: main @ 1234abcd (分岐の解決) 2026-01-01 00:00" }.IsBackup
      && new StashInfo { Name = "stash@{1}", Sha = "y", Message = "On main: Edamichi 退避: main @ 1234abcd (分岐の解決) 2026-01-01 00:00" }.IsBackup
      && !new StashInfo { Name = "stash@{2}", Sha = "z", Message = "On main: WIP" }.IsBackup,
    "旧名・新しい名前の「退避」のスタッシュを見分け、普通のスタッシュは退避にしない");
Check(Edamichi.Views.FileModePicker.Modes.Select(m => m.Key).SequenceEqual(new[] { "name", "full", "tree" }),
    "変更ファイルの表示方法は name / full / tree の 3 つ");


Console.WriteLine("\nリポジトリのフォルダ");
{
    var top = Path.Combine(Path.GetTempPath(), "edamichi-scan-" + Guid.NewGuid().ToString("N")[..8]);
    void MakeRepo(string rel) => Directory.CreateDirectory(Path.Combine(top, rel, ".git"));
    MakeRepo(@"work\api");
    MakeRepo(@"work\web");
    MakeRepo(@"work\web\sub");                    // リポジトリの中 (サブモジュールなど) は探さない
    MakeRepo(@"personal\blog");
    MakeRepo(@"node_modules\pkg");                // 無視するフォルダ
    MakeRepo(@".hidden\x");                       // . で始まるフォルダ
    MakeRepo(@"a\b\c\d\e\deep");                  // 深すぎる (既定は 4 階層まで)
    Directory.CreateDirectory(Path.Combine(top, "work", "notes"));   // リポジトリではない
    File.WriteAllText(Path.Combine(top, "wt.git-file"), "");
    Directory.CreateDirectory(Path.Combine(top, "worktree"));
    File.WriteAllText(Path.Combine(top, "worktree", ".git"), "gitdir: ../x");   // ワークツリーの .git ファイル
    var found = Edamichi.Git.RepoScanner.Scan(top).Select(p => Path.GetRelativePath(top, p)).ToList();
    Check(found.SequenceEqual(new[] { @"personal\blog", @"work\api", @"work\web", "worktree" }),
        $"フォルダの中のリポジトリを探す (中には降りない・無視するフォルダ・深さ) ({string.Join(", ", found)})");
    Check(Edamichi.Git.RepoScanner.Scan(Path.Combine(top, "work", "api")).Count == 1, "フォルダ自体がリポジトリならそれだけ");
    Check(Edamichi.Git.RepoScanner.Scan(Path.Combine(top, "missing")).Count == 0, "ないフォルダは空");

    var repos = Edamichi.Git.RepoScanner.Scan(top);
    var tree = Edamichi.RepoFolderNode.Build(top, repos, "");
    Check(tree.IsRoot && tree.Children.Select(c => c.Name).SequenceEqual(new[] { "personal", "work", "worktree" })
          && tree.Children[1].Children.Select(c => c.Name).SequenceEqual(new[] { "api", "web" })
          && tree.Children[2].IsRepo && !tree.Children[0].IsRepo,
        "フォルダの階層どおりのツリー (フォルダが先、名前の順)");
    Check(tree.Children[1].Children[0].Depth == 2 && tree.Children[1].Depth == 1, "字下げの深さ");
    var filtered = Edamichi.RepoFolderNode.Build(top, repos, "WE");
    Check(filtered.Children.Count == 1 && filtered.Children[0].Name == "web" && filtered.Children[0].Desc == "work",
        "絞り込みは一致したリポジトリだけを平らに (大文字小文字を区別しない・親フォルダを添える)");
    try { Directory.Delete(top, true); } catch { }
}

Console.WriteLine("\nWSL の中のパス");
{
    Check(new[] { @"\\wsl.localhost\Ubuntu\home\me\app", @"\\wsl$\Ubuntu\home\me\app", @"\\WSL.LOCALHOST\Ubuntu-24.04", @"\\wsl$\Ubuntu\",
            "//wsl.localhost/Ubuntu/home/me/app", @"\\?\UNC\wsl.localhost\Ubuntu\home" }.All(WslPath.IsWsl),
        "WSL の中のパスを見分ける (wsl.localhost / wsl$・大文字小文字・/ 区切り・\\\\?\\UNC)");
    Check(!new[] { @"C:\Repos\app", @"C:\wsl.localhost\Ubuntu", @"\\server\share\app", @"\\server\wsl$\Ubuntu", @"\\wsl.localhost.example.com\Ubuntu",
            @"\\wsl.localhost", @"\\wsl$\", @"\wsl$\Ubuntu", "/home/me/app", "", null }.Any(WslPath.IsWsl),
        "ドライブ・ほかの共有フォルダ・名前のないものは WSL にしない");

    // WSL の中では WSL の git を動かす (起動のしかたを調べる。WSL がなくても確認できる)
    const string wslRepo = @"\\wsl.localhost\Ubuntu\home\me\my app";
    var psi = GitRunner.CreateStartInfo(wslRepo, new[] { "worktree", "add", @"\\wsl.localhost\ubuntu\home\me\wt", "main" }, env: GitRunner.NonInteractiveEnv);
    var a = psi.ArgumentList.ToList();
    int g = a.IndexOf("git");
    Check(psi.FileName == Path.Combine(Environment.SystemDirectory, "wsl.exe") && a.Take(6).SequenceEqual(new[] { "-d", "Ubuntu", "--cd", "/", "--exec", "env" })
        && a.Skip(g).SequenceEqual(new[] { "git", "-C", "/home/me/my app", "-c", "core.quotepath=false", "-c", "color.ui=false", "worktree", "add", "/home/me/wt", "main" }),
        "WSL の中のフォルダでは、WSL の中の git を動かす (パスは Linux の形で渡す)");
    Check(a.Take(g).Contains("GIT_TERMINAL_PROMPT=0") && a.Take(g).Contains("GIT_EDITOR=true") && a.Take(g).Contains("LANGUAGE=en") && a.Take(g).Contains("GCM_INTERACTIVE=never")
        && psi.Environment["WSLENV"]!.EndsWith("GCM_INTERACTIVE", StringComparison.Ordinal) && !psi.Environment.ContainsKey("GIT_CONFIG_COUNT"),
        "環境変数を WSL の中の git に渡す");
    var oldToken = Environment.GetEnvironmentVariable("GH_ENTERPRISE_TOKEN");
    Environment.SetEnvironmentVariable("GH_ENTERPRISE_TOKEN", "dummy");
    psi = GitRunner.CreateStartInfo(wslRepo, new[] { "credential", "fill" }, env: new Dictionary<string, string>(GitRunner.NonInteractiveEnv) { ["GH_ENTERPRISE_TOKEN"] = "" });
    Environment.SetEnvironmentVariable("GH_ENTERPRISE_TOKEN", oldToken);
    Check(psi.ArgumentList.Contains("GH_ENTERPRISE_TOKEN=") && psi.Environment["GH_ENTERPRISE_TOKEN"] == "" && psi.Environment["WSLENV"]!.Split(':').Contains("GH_ENTERPRISE_TOKEN"),
        "渡さないと決めたトークンは、WSL の中から起動する Windows の gh にも渡さない");
    psi = GitRunner.CreateStartInfo(Path.GetTempPath(), new[] { "status" });
    Check(Path.IsPathFullyQualified(psi.FileName) && Path.GetFileNameWithoutExtension(psi.FileName) == "git" && psi.WorkingDirectory == Path.GetTempPath() && psi.ArgumentList.Last() == "status" && psi.Environment["GIT_EDITOR"] == "true",
        "WSL の外では、これまでどおり Windows の git を動かす");
    var at = WslPath.Parse(wslRepo)!;
    Check(WslPath.ToLinuxArg(@"C:\Users\me\a b", at) == "/mnt/c/Users/me/a b" && WslPath.ToLinuxArg(@"\\wsl$\Ubuntu", at) == "/"
        && new[] { @"\\wsl$\Debian\home", ":(literal)a.txt", "https://github.com/a/b.git", "feature/x", "--exclude=C:/x", "" }.All(s => WslPath.ToLinuxArg(s, at) == s),
        "フルパスの引数だけを Linux の形に直す");
    Check(GitRunner.CreateStartInfo(wslRepo, new[] { "stash", "push", "-m", @"C:\x を直す" }).ArgumentList.Last() == @"C:\x を直す", "メッセージはパスに見えても直さない");
    Check(WslPath.FromGit("/home/me/wt", wslRepo) == @"\\wsl.localhost\Ubuntu\home\me\wt" && WslPath.FromGit("C:/src/app", @"C:\src") == @"C:\src\app",
        "git が返したパスを Windows の形に直す");
    var wts = GitRepo.ParseWorktrees("worktree /home/me/my app\nHEAD 1\nbranch refs/heads/main\n\nworktree /home/me/wt\nHEAD 1\nbranch refs/heads/x\n", @"\\wsl$\Ubuntu\home\me\wt");
    Check(wts[1].IsCurrent && !wts[0].IsCurrent && wts[0].Path == @"\\wsl$\Ubuntu\home\me\my app", "WSL の中のワークツリーの場所と、いま開いているものが分かる");
    Check(WslGit.UsesNetwork(new[] { "-c", "a=b", "fetch", "origin" }) && !WslGit.UsesNetwork(new[] { "status" }) && !WslGit.UsesNetwork(new[] { "-c", "a=fetch" }),
        "資格情報が要るかもしれないコマンドを見分ける");
    Check(WslPath.ExistsOrWsl(@"\\wsl.localhost\Ubuntu\none") && !WslPath.ExistsOrWsl(Path.Combine(dir, "none")) && WslPath.ResolveDrive(dir) == dir,
        "一覧を出すとき、WSL の中は調べない (止まっていると固まるため)");

    // gh (Windows のもの) が中で動かす git には、所有者の確認を外す設定を渡す
    var ghEnv = GhCli.CreateStartInfo(wslRepo, new[] { "repo", "view" }).Environment;
    Check(ghEnv["GIT_CONFIG_COUNT"] is { } gc && ghEnv[$"GIT_CONFIG_KEY_{int.Parse(gc, CultureInfo.InvariantCulture) - 1}"] == "safe.directory", "WSL の中で gh を動かすとき、所有者の確認を外す");
    var env = new Dictionary<string, string?>();
    WslPath.AddGitConfig(env, @"C:\Repos\app");
    WslPath.AddGitConfig(env, @"\\server\share\app");
    Check(env.Count == 0, "WSL の外では gh に渡す設定を変えない");
    env = new() { ["GIT_CONFIG_COUNT"] = "1", ["GIT_CONFIG_KEY_0"] = "user.name", ["GIT_CONFIG_VALUE_0"] = "me" };
    WslPath.AddGitConfig(env, @"\\wsl$\Ubuntu\home\me\app");
    Check(env["GIT_CONFIG_COUNT"] == "2" && env["GIT_CONFIG_KEY_0"] == "user.name" && env["GIT_CONFIG_KEY_1"] == "safe.directory",
        "すでにある GIT_CONFIG_COUNT の設定は残して、後ろに足す");

    // 本物の WSL での確認 (EDAMICHI_TEST_WSL=Ubuntu のように名前を指定したときだけ)
    if (Environment.GetEnvironmentVariable("EDAMICHI_TEST_WSL") is { Length: > 0 } distro)
    {
        var top = $@"\\wsl.localhost\{distro}\var\tmp\edamichi-test-" + Guid.NewGuid().ToString("N")[..8];
        var app = top + @"\my app";
        Directory.CreateDirectory(app);
        async Task<GitResult> W(params string[] c) => await GitRunner.RunAsync(app, c);
        async Task<string> Sh(string script) => (await W("-c", "alias.x=!" + script, "x")).Stdout.Trim();
        try
        {
            Check(await GitRepo.OpenAsync(app) == null && await GitRepo.WslOpenErrorAsync(app) == null, "[WSL] リポジトリではないフォルダは、初期化を提案できる");
            await W("init", "-q", "--bare", "-b", "main", top + @"\bare.git");
            Check(await GitRepo.OpenAsync(top + @"\bare.git") == null && await GitRepo.WslOpenErrorAsync(top + @"\bare.git") == null, "[WSL] bare リポジトリも、エラーではなく同じ案内にする");
            await W("init", "-q", "-b", "main");
            await W("config", "user.name", "Test");
            await W("config", "user.email", "test@example.com");
            await Sh("printf '#!/bin/sh\\necho v1\\n' > run.sh; chmod +x run.sh; ln -s run.sh link");
            var r = await GitRepo.OpenAsync(app);
            Check(r?.Root == app && r.GitDir == app + @"\.git", "[WSL] リポジトリを開ける");
            var repo = r!;
            await repo.StageAllAsync();
            await repo.CommitAsync("#1 日本語 \"引用\" $HOME\n\n本文", amend: false);
            Check((await W("log", "-1", "--format=%B")).Stdout.Trim() == "#1 日本語 \"引用\" $HOME\n\n本文", "[WSL] コミットのメッセージがそのまま入る");
            Check((await W("ls-files", "-s")).Stdout is var ls && ls.Contains("100755") && ls.Contains("120000"), "[WSL] 実行権限とシンボリックリンクを登録できる");
            Check((await repo.MatchPatternAsync(app, "run.*")).Tracked.SequenceEqual(new[] { "run.sh" }), "[WSL] .gitignore のパターンに一致するものを調べる");
            await repo.CreateBranchAsync("other", "main", checkout: true);
            await Sh("printf '#!/bin/sh\\necho v2\\n' > run.sh");
            await repo.StageAllAsync();
            await repo.CommitAsync("v2", amend: false);
            await repo.CheckoutAsync("main");
            Check(await Sh("./run.sh; grep -c \"$(printf '\\r')\" run.sh; stat -c %a run.sh; readlink link") == "v1\n0\n755\nrun.sh", "[WSL] ブランチを切り替えても、改行・実行権限・リンクが変わらない");
            await Sh("echo x >> run.sh");
            await repo.DiscardAsync(new[] { new FileItem { Path = "run.sh", Status = 'M' } });
            Check(await Sh("stat -c %a run.sh") == "755" && (await repo.GetStatusAsync()).Count == 0, "[WSL] 破棄しても実行権限が残り、変更なしに戻る");
            await repo.AddWorktreeAsync(top + @"\wt", "other", null);
            var made = (await repo.GetRefsAsync()).Worktrees.Single(x => !x.IsMain);
            var opened = await GitRepo.OpenAsync(made.Path);
            Check(made.Path == top + @"\wt" && !made.IsPrunable && opened is { IsLinkedWorktree: true }, "[WSL] ワークツリーを追加して開ける");
            Check(await opened!.GitPathAsync("info/exclude") == app + @"\.git\info\exclude", "[WSL] ワークツリーから .git の中のファイルの場所が分かる");
            await repo.RemoveWorktreeAsync(made.Path, false);
            Check(!Directory.Exists(made.Path), "[WSL] ワークツリーを削除できる");
            var clone = await GitRepo.CloneAsync(app, top + @"\clone");
            Check(clone.Ok && await GitRepo.OpenAsync(top + @"\clone") != null, "[WSL] クローンできる");
            var gone = await GitRunner.RunAsync(top + @"\none", new[] { "--version" });   // --version はどこでも成功するので、別の場所で動けば分かる
            Check(!gone.Ok && gone.Stderr.Contains("cannot change to"), "[WSL] フォルダがなければ、別の場所で動かさずに止まる");
        }
        finally { await GitRunner.RunAsync($@"\\wsl.localhost\{distro}\", new[] { "-c", "alias.x=!rm -rf '" + WslPath.Parse(top)!.LinuxPath + "'", "x" }); }
    }
}

Console.WriteLine("\ngit と gh の場所");
{
    var tdir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-tools-" + Guid.NewGuid().ToString("N")[..8]);
    var here = Path.Combine(tdir, "repo");
    var bin = Path.Combine(tdir, "bin");
    var (oldPath, oldDir) = (Environment.GetEnvironmentVariable("PATH"), Environment.CurrentDirectory);
    // Windows では中身が exe ではないので、起動しようとすると失敗する
    static string Tool(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var f = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
        File.WriteAllText(f, "#!/bin/sh\necho planted\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return f;
    }
    static void SetPath(params string?[] folders) => Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, folders));
    try
    {
        Tool(here, "git");
        Tool(here, "gh");
        Tool(Path.Combine(here, "tools"), "gh");
        Environment.CurrentDirectory = here;
        Check((await GitRunner.RunAsync(here, new[] { "--version" })).Stdout.StartsWith("git version", StringComparison.Ordinal), "カレントフォルダに git があっても、PATH の git を動かす");
        SetPath(".", "tools", bin, oldPath);
        var gh = Tool(bin, "gh");
        Check(GhCli.CreateStartInfo(here, new[] { "--version" }).FileName == gh, "gh も PATH のものを絶対パスで動かす (PATH の相対パスの項目は見ない)");

        Check(ToolPath.Folders(Environment.GetEnvironmentVariable("PATH") + Path.PathSeparator + bin).Count(d => d == bin) == 1, "同じフォルダは 1 回だけ調べる");

        SetPath(".", Path.Combine(tdir, "none"));
        var noGit = await GitRunner.RunAsync(here, new[] { "--version" });
        var noGh = await GhCli.StatusAsync(here);
        Check(noGit is { Ok: false, ExitCode: -1 } && noGit.Stderr.StartsWith(Edamichi.Loc.L("git を起動できませんでした: "), StringComparison.Ordinal) && !await GitRunner.IsUsableAsync()
            && !noGh.Installed && noGh.Error!.StartsWith(Edamichi.Loc.L("GitHub CLI (gh) を起動できませんでした: "), StringComparison.Ordinal),
            $"PATH になければ、カレントフォルダのものは使わず「起動できない」にする ({noGit.Stderr})");
        var late = Tool(Path.Combine(tdir, "none"), "git");
        Check(GitRunner.CreateStartInfo(here, new[] { "--version" }).FileName == late, "あとから PATH のフォルダに入れた git を見つける");
        SetPath(Path.GetDirectoryName(late), oldPath);
        var first = GitRunner.CreateStartInfo(here, new[] { "--version" }).FileName;
        File.Delete(late);
        Check(first == late && await GitRunner.IsUsableAsync(), "見つけた git がなくなったら、探し直す");

        // PATH の相対パスの項目から見つけると、エディタもカレントフォルダのものになる
        File.WriteAllText(Path.Combine(Directory.CreateDirectory("bin").FullName, "code.cmd"), "");
        Tool(here, "Code");
        Tool(Path.Combine(here, "bin"), "code");
        SetPath("bin", oldPath);
        Check(Edamichi.ExternalEditors.Installed.All(e => Path.IsPathFullyQualified(e.Exe)), "エディタも PATH の相対パスの項目からは探さない");
    }
    catch (Exception ex) { Console.WriteLine("  FAIL 例外: " + ex.Message); failures++; }
    finally
    {
        Environment.CurrentDirectory = oldDir;
        Environment.SetEnvironmentVariable("PATH", oldPath);
        try { Directory.Delete(tdir, true); } catch { }
    }
}

Console.WriteLine("\nファイルブラウザ");
{
    var files = new[] { "README.md", "src/App.cs", "src/Views/Login.cs", "src/Views/Menu.xaml", "docs/a.png", ".gitignore" };
    var status = new Dictionary<string, string> { ["src/Views/Login.cs"] = "M", ["README.md"] = "?" };
    var roots = Edamichi.Views.FileBrowser.BuildTree(files, status);
    Check(roots.Select(r => r.Name).SequenceEqual(new[] { "docs", "src", ".gitignore", "README.md" }),
        $"フォルダを先に、名前の順 ({string.Join(", ", roots.Select(r => r.Name))})");
    var src = roots.First(r => r.Name == "src");
    Check(src.IsDir && src.Children.Select(c => c.Name).SequenceEqual(new[] { "Views", "App.cs" }) && src.FileCount == 3,
        "フォルダの中もフォルダが先・ファイル数");
    Check(src.Status == "M" && src.Children[0].Status == "M" && src.Children[1].Status == "" && roots.First(r => r.Name == "docs").Status == "",
        "変更のあるファイルを含むフォルダに印");
    Check(src.Children[0].Children[0].Depth == 2 && src.Depth == 0, "字下げの深さ");
    var hits = Edamichi.Views.FileBrowser.BuildFiltered(files, "app");
    Check(hits.Select(h => h.Path).SequenceEqual(new[] { "src/App.cs" }) && hits[0].Desc == "src", "ファイル名で絞り込み");
    var byPath = Edamichi.Views.FileBrowser.BuildFiltered(files, "views");
    Check(byPath.Count == 2, "パスの一部でも絞り込める");
    Check(Edamichi.Views.FileBrowser.LooksBinary(new byte[] { 1, 2, 0, 3 }) && !Edamichi.Views.FileBrowser.LooksBinary(Encoding.UTF8.GetBytes("abc")),
        "NUL を含むものはバイナリ");
    Check(Edamichi.Views.FileBrowser.Decode(Encoding.UTF8.GetBytes("日本語")).Text == "日本語"
          && Edamichi.Views.FileBrowser.Decode(Encoding.GetEncoding(932).GetBytes("日本語")) is ("日本語", "Shift-JIS"),
        "UTF-8 と Shift-JIS を読める");
    Check(Edamichi.Views.FileBrowser.FormatSize(526) == "526 B" && Edamichi.Views.FileBrowser.FormatSize(2048) == "2 KB", "サイズの表示");

    // git から一覧と中身を読む (作業フォルダ / コミット)
    var fdir = Path.Combine(Path.GetTempPath(), "edamichi-files-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(Path.Combine(fdir, "src"));
    await GitRunner.RunAsync(fdir, new[] { "init", "-q" });
    File.WriteAllText(Path.Combine(fdir, "src", "a.txt"), "first");
    File.WriteAllText(Path.Combine(fdir, ".gitignore"), "*.log");
    await GitRunner.RunAsync(fdir, new[] { "add", "-A" });
    await GitRunner.RunAsync(fdir, new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "c1" });
    File.WriteAllText(Path.Combine(fdir, "src", "a.txt"), "second");
    File.WriteAllText(Path.Combine(fdir, "new.txt"), "n");
    File.WriteAllText(Path.Combine(fdir, "x.log"), "ignored");
    var r = await Edamichi.Git.GitRepo.OpenAsync(fdir);
    var working = await r!.ListFilesAsync(null);
    Check(working.OrderBy(x => x).SequenceEqual(new[] { ".gitignore", "new.txt", "src/a.txt" }), $"作業フォルダ: 追跡中 + 未追跡 (無視は除く) ({string.Join(", ", working)})");
    var atHead = await r.ListFilesAsync("HEAD");
    Check(atHead.OrderBy(x => x).SequenceEqual(new[] { ".gitignore", "src/a.txt" }), "コミットの時点のファイル");
    var now = await r.ReadFileAsync(null, "src/a.txt");
    var then = await r.ReadFileAsync("HEAD", "src/a.txt");
    Check(now is { } n1 && Encoding.UTF8.GetString(n1.Bytes) == "second" && then is { } t1 && Encoding.UTF8.GetString(t1.Bytes) == "first",
        "作業フォルダとコミットの中身を読み分ける");
    Check(await r.ReadFileAsync("HEAD", "missing.txt") == null, "ないファイルは null");
    try { Directory.Delete(fdir, true); } catch { }
}

Console.WriteLine("\nファイルの中身: リポジトリの外は読まない");
{
    var top = Path.Combine(Path.GetTempPath(), "edamichi-read-" + Guid.NewGuid().ToString("N")[..8]);
    var inside = new[] { "a.txt", "docs/b.txt", "日本語/メモ.txt", "a..b.txt", "..c.txt" };
    foreach (var f in inside.Select(p => "repo/" + p).Concat(new[] { "x.txt", "repo-evil/x.txt" }))
    {
        var full = Path.Combine(top, f);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, f);
    }
    var root = Path.Combine(top, "repo");
    await GitRunner.RunAsync(root, new[] { "init", "-q" });
    await GitRunner.RunAsync(root, new[] { "add", "-A" });
    await GitRunner.RunAsync(root, new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "c1" });
    var repo = (await GitRepo.OpenAsync(root))!;
    async Task<string?> Read(string? rev, string path) => await repo.ReadFileAsync(rev, path) is { } f ? Encoding.UTF8.GetString(f.Bytes) : null;

    foreach (var p in inside)
        Check(await Read(null, p) == "repo/" + p && await Read("HEAD", p) == "repo/" + p, $"リポジトリの中のファイルは読める ({p})");
    var outside = Path.Combine(top, "x.txt");
    foreach (var (path, what) in new[]
    {
        (outside, "絶対パス"), ("/" + outside.Replace('\\', '/'), "// で始まる絶対パス"),
        ("//edamichi.invalid/share/x.txt", "共有フォルダ //"), (@"\\edamichi.invalid\share\x.txt", @"共有フォルダ \\"),
        ("../x.txt", "親のフォルダ"), ("docs/../../x.txt", "途中の .."), ("../repo-evil/x.txt", "名前の先頭が同じ隣のフォルダ"),
    })
        Check(await Read(null, path) == null, $"リポジトリの外は読まない ({what})");
    var drive = OperatingSystem.IsWindows() ? @"C:\" : "/";
    Check(GitRepo.PathInside(drive, "docs/a.txt") == Path.Combine(drive, "docs", "a.txt"), "ドライブの直下のリポジトリでも読める");
    if (OperatingSystem.IsWindows())
    {
        const string share = @"\\wsl.localhost\Ubuntu\home\me\app";
        Check(GitRepo.PathInside(share, "docs/a.txt") == share + @"\docs\a.txt" && GitRepo.PathInside(share, "../app2/a.txt") == null
              && GitRepo.PathInside(share, "//edamichi.invalid/share/x.txt") == null, "共有フォルダ (WSL) の中のリポジトリでも、中のファイルだけを読む");
        Check(new[] { @"C:x.txt", @"\x.txt", @"D:\x.txt", @"\\edamichi.invalid\share\x.txt", @"\\?\UNC\edamichi.invalid\share\x.txt", @"..\x.txt" }.All(p => GitRepo.PathInside(@"C:\repo", p) == null)
              && GitRepo.PathInside(@"C:\repo", "a.txt") == @"C:\repo\a.txt", "Windows の形の外のパスも読まない");
    }

    // リンクは、リンク先もリポジトリの中のときだけ読む
    var links = new List<FileSystemInfo>();
    try
    {
        void Link(string path, string target, bool isDir = false)
        {
            var full = Path.Combine(root, path);
            links.Add(isDir ? Directory.CreateSymbolicLink(full, target) : File.CreateSymbolicLink(full, target));
        }
        Link("in.txt", "docs/b.txt");
        Link("docs/up.txt", "../a.txt");
        Link("in-abs.txt", Path.Combine(repo.Root, "a.txt"));
        Link("in-dir", "docs", isDir: true);
        Link("in-chain.txt", "in-dir/up.txt");
        Link("out.txt", "../x.txt");
        Link("out-abs.txt", outside);
        Link("out-share.txt", "//edamichi.invalid/share/x.txt");
        Link("out-dir", "..", isDir: true);
        Link("out-dir-abs", Path.Combine(top, "repo-evil"), isDir: true);
        Link("out-chain.txt", "docs/../out-dir/x.txt");
        Link("here", ".", isDir: true);
        Link("loop1", "loop2");
        Link("loop2", "loop1");
        foreach (var (path, want) in new[] { ("in.txt", "docs/b.txt"), ("docs/up.txt", "a.txt"), ("in-abs.txt", "a.txt"), ("in-dir/b.txt", "docs/b.txt"), ("in-chain.txt", "a.txt"), ("here/here/a.txt", "a.txt") })
            Check(await Read(null, path) == "repo/" + want, $"リポジトリの中を指すリンクは読める ({path})");
        foreach (var path in new[] { "out.txt", "out-abs.txt", "out-share.txt", "out-dir/x.txt", "out-dir-abs/x.txt", "out-dir/repo-evil/x.txt", "out-chain.txt", "in-dir/../../x.txt", "here/../x.txt", "loop1", "loop1/a.txt" })
            Check(await Read(null, path) == null, $"リポジトリの外を指すリンク・循環するリンクは読まない ({path})");

        var alias = Path.Combine(top, "alias");
        links.Add(Directory.CreateSymbolicLink(alias, root));
        Check(await (await GitRepo.OpenAsync(alias))!.ReadFileAsync(null, "docs/b.txt") != null, "リポジトリのフォルダ自身がリンクでも読める");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("  SKIP リンクを作れない環境"); }
    finally { foreach (var l in links) l.Delete(); }

    // ファイルの一覧: 外を指す名前は、外に同じファイルがあっても除く
    {
        var blob = (await GitRunner.RunAsync(root, new[] { "rev-parse", "HEAD:a.txt" })).Stdout.Trim();
        foreach (var (target, temp) in new[] { ("../x.txt", 'Y'), (outside, 'Z') })
        {
            var name = new string(temp, Encoding.UTF8.GetByteCount(target));
            await GitRunner.RunAsync(root, new[] { "update-index", "--add", "--cacheinfo", $"100644,{blob},{name}" });
            RenameInIndex(root, name, target);
        }
        var raw = (await GitRunner.RunAsync(root, new[] { "ls-files", "-z" })).Stdout.Split('\0');
        var want = inside.ToList();
        if (!OperatingSystem.IsWindows()) { File.WriteAllText(Path.Combine(root, @"docs/a\b.txt"), ""); want.Add(@"docs/a\b.txt"); }
        var files = await repo.ListFilesAsync(null);
        Check(raw.Contains("../x.txt") && raw.Contains(outside) && files.Order(StringComparer.Ordinal).SequenceEqual(want.Order(StringComparer.Ordinal)),
            $"ファイルの一覧: リポジトリの外を指す名前は除く ({files.Count} 件)");

        var ignore = Path.Combine(top, "repo-evil", ".gitignore");
        File.WriteAllText(ignore, "");
        File.WriteAllText(Path.Combine(root, "docs", ".gitignore"), "");
        var ignoreName = new string('W', ignore.Length - "/.gitignore".Length) + "/.gitignore";
        await GitRunner.RunAsync(root, new[] { "update-index", "--add", "--cacheinfo", $"100644,{blob},{ignoreName}" });
        RenameInIndex(root, ignoreName, ignore.Replace('\\', '/'));
        var rawIgnores = (await GitRunner.RunAsync(root, new[] { "ls-files", "-z", "--", ":(glob)**/.gitignore" })).Stdout.Split('\0');
        var ignores = await repo.ListGitIgnoreFilesAsync();
        Check(rawIgnores.Contains(ignore.Replace('\\', '/')) && ignores.SequenceEqual(new[] { "docs/.gitignore" }), $".gitignore の一覧: リポジトリの外を指す名前は除く ({ignores.Count} 件)");
    }

    // コミットの差分: 名前が外を指していても、git にディスクを調べさせない (調べると「リポジトリの外」として失敗する)
    {
        File.WriteAllText(Path.Combine(root, "a.txt"), "changed\n");
        await GitRunner.RunAsync(root, new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "c2", "a.txt" });
        var failed = new List<string>();
        void OnFinished(string command, GitResult r) { if (!r.Ok) failed.Add(r.Stderr); }
        repo.CommandFinished += OnFinished;
        foreach (var p in new[] { outside, "//edamichi.invalid/share/x.txt" })
            await repo.GetCommitFileDiffAsync("HEAD", "HEAD^", new FileItem { Path = p, Status = 'D' });
        await repo.UnpushedCommitsTouchingAsync("HEAD", outside);
        repo.CommandFinished -= OnFinished;
        Check(failed.Count == 0, $"コミットの差分: リポジトリの外を指す名前を、ディスクで調べない ({string.Join(" / ", failed)})");

        async Task<string> Diff() => Encoding.UTF8.GetString(await repo.GetCommitFileDiffAsync("HEAD", "HEAD^", new FileItem { Path = "a.txt", Status = 'M' }));
        Check((await Diff()).Contains("+changed"), "コミットの差分: 中のファイルの差分は出る");
        if ((await GitRunner.RunAsync(root, new[] { "--attr-source=HEAD", "rev-parse", "HEAD" })).Ok)   // git 2.41 から
        {
            async Task<string> Commit(string message, params string[] files)
            {
                await GitRunner.RunAsync(root, new[] { "add", "-f", "--" }.Concat(files).ToArray());
                await GitRunner.RunAsync(root, new[] { "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message, "--" }.Concat(files).ToArray());
                return (await GitRunner.RunAsync(root, new[] { "rev-parse", "HEAD" })).Stdout.Trim();
            }
            var attributes = Path.Combine(root, ".gitattributes");
            File.WriteAllText(attributes, "*.txt binary\n");
            Check(!(await Diff()).Contains("+changed"), "コミットの差分: ふつうの名前のファイルは、あとから足した作業フォルダの .gitattributes にも従う");
            if (!OperatingSystem.IsWindows())   // Windows では、\ の入った名前のファイルを作れない
            {
                const string share = @"\\edamichi.invalid\share\x.txt";
                File.WriteAllText(Path.Combine(root, share), "in share\n");
                var added = await Commit("c3", share);
                var diff = Encoding.UTF8.GetString(await repo.GetCommitFileDiffAsync(added, added + "^", new FileItem { Path = share, Status = 'A' }));
                Check(diff.Contains("+in share"), "コミットの差分: 名前が共有フォルダの形なら、作業フォルダの .gitattributes を探さない");
                // Windows では、クローンの取り出しに失敗すると、この名前のファイルがステージ済みの削除として一覧に出る
                await GitRunner.RunAsync(root, new[] { "rm", "-q", "--cached", "--", ":(literal)" + share });
                var staged = Encoding.UTF8.GetString(await repo.GetWorkingDiffAsync(new FileItem { Path = share, Status = 'D', Staged = true }));
                Check(staged.Contains("-in share"), "ステージ済みの差分: 名前が共有フォルダの形なら、作業フォルダの .gitattributes を探さない");
                await GitRunner.RunAsync(root, new[] { "reset", "-q" });
            }
            // 取り出しに失敗したクローンと同じく、外を指す名前がコミットにだけあり、インデックスは空。外の .gitattributes に従うと、差分はバイナリ扱いになる
            {
                var far = Path.Combine(top, "far");
                Directory.CreateDirectory(far);
                async Task<string> InFar(byte[]? stdin, params string[] a) => (await GitRunner.RunAsync(far, a, stdin)).Stdout.Trim();
                await InFar(null, "init", "-q");
                var blob = await InFar(Encoding.UTF8.GetBytes("far\n"), "hash-object", "-w", "--stdin");
                var tree = await InFar(Encoding.UTF8.GetBytes($"100644 {top}/x.txt\0").Concat(Convert.FromHexString(blob)).ToArray(), "hash-object", "-t", "tree", "-w", "--literally", "--stdin");
                await InFar(null, "update-ref", "HEAD", await InFar(null, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit-tree", "-m", "far", tree));
                File.WriteAllText(Path.Combine(top, ".gitattributes"), "*.txt binary\n");
                var farRepo = (await GitRepo.OpenAsync(far))!;
                var deleted = (await farRepo.GetStatusAsync()).Where(e => e.HasStaged).Select(e => FileItem.FromStatus(e, staged: true)).Single();
                Check(deleted.Path == top + "/x.txt" && Encoding.UTF8.GetString(await farRepo.GetWorkingDiffAsync(deleted)).Contains("-far"), "ステージ済みの差分: リポジトリの外の .gitattributes を探さない");
                Check(Encoding.UTF8.GetString(await farRepo.GetCommitFileDiffAsync("HEAD", null, new FileItem { Path = deleted.Path, Status = 'A' })).Contains("+far"), "コミットの差分: リポジトリの外の .gitattributes を探さない");
                File.Delete(Path.Combine(top, ".gitattributes"));
            }
            // 取り込む前のプレビュー: 同じ行を変えた 2 つのコミット。union なら、git はコンフリクトにしない
            File.WriteAllText(Path.Combine(root, "a.txt"), "ours\n");
            var ours = await Commit("ours", "a.txt");
            await GitRunner.RunAsync(root, new[] { "checkout", "-q", "--detach", "HEAD^" });
            File.WriteAllText(Path.Combine(root, "a.txt"), "theirs\n");
            var theirs = await Commit("theirs", "a.txt");
            await GitRunner.RunAsync(root, new[] { "checkout", "-q", "--detach", ours });
            File.WriteAllText(attributes, "*.txt merge=union\n");
            Check(await repo.PredictConflictsAsync("HEAD", theirs) is { Supported: true, Files: ["a.txt"] } && await repo.CountChangedFilesAsync("HEAD", theirs) == 1,
                "取り込みのプレビュー: 作業フォルダの .gitattributes を探さない");
            File.Delete(attributes);
        }
    }

    // git show は、コミットにないパスがディスクにあるかを調べる。Windows では、それだけで共有フォルダに接続する
    var trace = Path.Combine(top, "trace.txt");
    var oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE");
    Environment.SetEnvironmentVariable("GIT_TRACE", trace);
    try
    {
        Check(await Read("HEAD", "//edamichi.invalid/share/x.txt") == null && !File.Exists(trace), "コミットのファイルでも、共有フォルダの形のパスは git に渡さない");
        Check(await Read("HEAD", "a.txt") != null && File.Exists(trace), "コミットのファイルは git で読む");
    }
    finally { Environment.SetEnvironmentVariable("GIT_TRACE", oldTrace); }
    try { foreach (var f in Directory.EnumerateFiles(top, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(top, true); } catch { }
}

Console.WriteLine("\nファイルのプレビュー");
Check(Edamichi.Views.FilePreview.KindOf("docs/README.md") == Edamichi.Views.FilePreview.Kind.Markdown
      && Edamichi.Views.FilePreview.KindOf("a/index.HTML") == Edamichi.Views.FilePreview.Kind.Html
      && Edamichi.Views.FilePreview.KindOf("logo.svg") == Edamichi.Views.FilePreview.Kind.Svg
      && Edamichi.Views.FilePreview.KindOf("img/x.PNG") == Edamichi.Views.FilePreview.Kind.Image
      && !Edamichi.Views.FilePreview.CanPreview("src/App.cs"),
    "プレビューできる種類 (Markdown / HTML / SVG / 画像、大文字小文字を区別しない)");
Check(Edamichi.Views.FilePreview.MimeOf("a.svg") == "image/svg+xml" && Edamichi.Views.FilePreview.MimeOf("s.css") == "text/css"
      && Edamichi.Views.FilePreview.MimeOf("x.bin") == "application/octet-stream", "読み込むファイルの種類 (MIME)");

Console.WriteLine("\nメニューのアイコン");
Check(Edamichi.Views.MenuIcons.IconFor("上部にピン留め") == "" && Edamichi.Views.MenuIcons.IconFor("ピン留めを外す") == "", "ピン留め / 外す");
Check(Edamichi.Views.MenuIcons.IconFor("Branch 名をコピー") == "" && Edamichi.Views.MenuIcons.IconFor("ブランチ名をコピー") == "", "コピー (英語・日本語の用語)");
Check(Edamichi.Views.MenuIcons.IconFor("プルリクエスト #12 を開く") == "path:Icon.Merge" && Edamichi.Views.MenuIcons.IconFor("Push…") == ""
      && Edamichi.Views.MenuIcons.IconFor("Pull…") == "", "プルリクエストとプル・プッシュを取り違えない");
Check(Edamichi.Views.MenuIcons.IconFor("ステージ解除") == "" && Edamichi.Views.MenuIcons.IconFor("Unstage") == "", "ステージ解除");
Check(Edamichi.Views.MenuIcons.IconFor("soft — 変更をステージに残す") != null && Edamichi.Views.MenuIcons.IconFor("あいうえお") == null, "当てはまらない文言は空ける");
Check(Edamichi.Views.MenuIcons.IconFor("Unpin") == Edamichi.Views.MenuIcons.IconFor("ピン留めを外す")
      && Edamichi.Views.MenuIcons.IconFor("Copy branch name") == Edamichi.Views.MenuIcons.IconFor("ブランチ名をコピー")
      && Edamichi.Views.MenuIcons.IconFor("Discard changes…") == Edamichi.Views.MenuIcons.IconFor("変更を破棄…")
      && Edamichi.Views.MenuIcons.IconFor("Open in Explorer") == Edamichi.Views.MenuIcons.IconFor("エクスプローラーで開く"), "英語の画面の文言にも同じアイコン");

Console.WriteLine("\n設定の保存");
{
    // 初期値のまま (ウィンドウの位置が NaN) でも保存・読み込みできる
    var fresh = new Edamichi.Settings();
    fresh.TabNames[@"C:\repo"] = "My tab";
    string json = "";
    try { json = System.Text.Json.JsonSerializer.Serialize(fresh, Edamichi.Settings.JsonOptions); } catch { }
    var back = json.Length > 0 ? System.Text.Json.JsonSerializer.Deserialize<Edamichi.Settings>(json, Edamichi.Settings.JsonOptions) : null;
    Check(back != null && double.IsNaN(back.WindowLeft) && back.TabNames.GetValueOrDefault(@"C:\repo") == "My tab",
        "初期値の設定 (ウィンドウの位置が未定) を保存して読み戻せる");
}

Console.WriteLine("\n外部のエディタ");
Check(Edamichi.ExternalEditors.VsCodeArgs.Diff("a.txt", "b.txt").SequenceEqual(new[] { "--diff", "a.txt", "b.txt" })
      && Edamichi.ExternalEditors.VsCodeArgs.OpenFolder(@"C:\r", @"C:\r\x.cs").SequenceEqual(new[] { @"C:\r", "-g", @"C:\r\x.cs" })
      && Edamichi.ExternalEditors.VsCodeArgs.OpenFolder(@"C:\r", null).SequenceEqual(new[] { @"C:\r" }), "VS Code の引数 (差分・フォルダ + ファイル)");
{
    var tmp = Edamichi.ExternalEditors.WriteTemp("a_HEAD", "src/App.cs", Encoding.UTF8.GetBytes("x"));
    Check(Path.GetFileName(tmp) == "a_HEAD_App.cs" && File.ReadAllText(tmp) == "x", "差分用の一時ファイル (ラベル_ファイル名)");
    try { Directory.Delete(Path.GetDirectoryName(tmp)!, true); } catch { }
}

Console.WriteLine("\n.gitignore と Git LFS");
Check(GitIgnore.PatternFor("src/a b.txt", false) == "/src/a b.txt" && GitIgnore.PatternFor("bin", true) == "/bin/"
      && GitIgnore.PatternFor("x[1]*.txt", false) == "/x\\[1]\\*.txt" && GitIgnore.PatternFor("#a ", false) == "/#a\\ ",
    "パスからパターン (ルートに固定・フォルダは / で終わる・記号と末尾の空白は打ち消す)");
Check(GitIgnore.ExtensionPattern("art/a.PSD") == "*.PSD" && GitIgnore.ExtensionPattern("Makefile") == null, "拡張子のパターン");
Check(GitIgnore.PatternsFor(new[] { "a", "a/b", "c" }, new[] { "a/x.txt", "d.txt" }).SequenceEqual(new[] { "/a/", "/c/", "/d.txt" }),
    "選んだフォルダの中のフォルダ・ファイルは外側のフォルダでまとめる");
{
    var text = GitIgnore.Append("obj/\r\n/bin/", new[] { "/bin/", "*.psd", "*.psd" }, out var added);
    Check(text == "obj/\r\n/bin/\r\n*.psd\r\n" && added.SequenceEqual(new[] { "*.psd" }), "既にある行は足さない・改行は元のファイルに合わせる");
    Check(GitIgnore.Append("", new[] { "/a" }, out _) == "/a\n", "空の .gitignore に足す");
}
{
    var ldir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-lfs-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(ldir);
    async Task<GitResult> G(params string[] a) => await GitRunner.RunAsync(ldir, a);
    await G("init", "-q", "-b", "main");
    await G("config", "user.name", "T"); await G("config", "user.email", "t@example.com");
    File.WriteAllText(Path.Combine(ldir, ".gitattributes"), "*.psd filter=lfs diff=lfs merge=lfs -text\n");
    File.WriteAllText(Path.Combine(ldir, "a.psd"), "x");
    Directory.CreateDirectory(Path.Combine(ldir, "dir"));
    File.WriteAllText(Path.Combine(ldir, "dir", "b c.txt"), "y");
    File.WriteAllText(Path.Combine(ldir, "keep.txt"), "z");
    await G("add", "dir", "keep.txt"); await G("commit", "-qm", "base");
    var lrepo = (await GitRepo.OpenAsync(ldir))!;
    var lfs = await lrepo.GetLfsPathsAsync(new[] { "a.psd", "dir/b c.txt" });
    Check(lfs.SetEquals(new[] { "a.psd" }), "filter=lfs のファイルを見分ける (git check-attr)");
    lfs = await lrepo.GetLfsPathsAsync(new[] { "//edamichi.invalid/share/b.psd", "../c.psd", "a.psd" });
    Check(lfs.SetEquals(new[] { "a.psd" }), $"filter=lfs: リポジトリの外を指す名前は git に渡さない ({lfs.Count} 件)");
    var tracked = await lrepo.ListTrackedIgnoredAsync(new[] { "/dir/" });
    Check(tracked.SequenceEqual(new[] { "dir/b c.txt" }), "無視するパターンに一致する追跡中のファイル (git ls-files -ci)");
    try { Directory.Delete(ldir, true); } catch { }
}

Console.WriteLine("\n.gitignore のエディタ");
{
    var src = "# Build output\r\n/bin/\r\n#/obj/\r\n\r\n## 日本語の説明 です\r\n*.log   \r\n!keep.log\r\n";
    var doc = GitIgnoreDocument.Parse(src);
    Check(doc.Render() == src, "読み込んで変えずに書き出すと元のまま (改行・空白・# の数)");
    var types = string.Join(",", doc.Lines.Select(l => l.Type));
    Check(types == "Comment,Rule,Disabled,Blank,Comment,Rule,Rule", $"行の種類 ({types})");
    Check(doc.Lines[5].Text == "*.log" && doc.Lines[2].Text == "/obj/", "末尾の空白を除く・外したパターン");
    doc.Lines[2].Type = GitIgnoreLineType.Rule;
    doc.Lines[1].Type = GitIgnoreLineType.Disabled;
    doc.Lines.Add(new GitIgnoreLine { Type = GitIgnoreLineType.Rule, Text = "/build/" });
    Check(doc.Render() == "# Build output\r\n#/bin/\r\n/obj/\r\n\r\n## 日本語の説明 です\r\n*.log   \r\n!keep.log\r\n/build/\r\n", "有効・無効の切り替えと追加");
    Check(GitIgnoreDocument.Parse("a").Render() == "a" && GitIgnoreDocument.Parse("").Render() == "", "最後の改行がないファイル・空のファイル");
    var units = Edamichi.Views.GitIgnoreEditor.UnitsOf(GitIgnoreDocument.Parse("# A\n# B\n#\n# C\n/bin/\n# D\n\n# E\n#tmp/\n# F\n").Lines);
    var unitText = string.Join(" | ", units.Select(u => string.Join(",", u.Select(l => l.Type == GitIgnoreLineType.Comment ? l.Text : "[" + l.Text + "]"))));
    Check(unitText == "A,B,,C | [/bin/] | D | E | [tmp/] | F", $"続けて書いた # の行は 1 つの見出しにまとめる (空行・パターンで区切る) ({unitText})");
    var hl = Edamichi.Views.GitIgnoreEditor.HeadingLines("\r\n  ビルドの出力 \r\n## 説明\r\n\r\n続き\r\n\r\n");
    Check(string.Join("/", hl) == "ビルドの出力/説明//続き", $"複数行の見出しの入力を # の行に分ける ({string.Join("/", hl)})");
    Check(new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = "" }.Render() == "#", "空の説明の行は # だけ");
    Check(GitIgnore.KindOf("/bin/") == GitIgnoreKind.Folder && GitIgnore.KindOf("*.log") == GitIgnoreKind.Extension
          && GitIgnore.KindOf("**/tmp*") == GitIgnoreKind.Wildcard && GitIgnore.KindOf("!a") == GitIgnoreKind.Negate
          && GitIgnore.KindOf("/a\\*b") == GitIgnoreKind.File, "パターンの種類");

    var cdir = Path.Combine(Path.GetTempPath(), "edamichi-selftest-complete-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(Path.Combine(cdir, "build", "out"));
    Directory.CreateDirectory(Path.Combine(cdir, "Bundle"));
    File.WriteAllText(Path.Combine(cdir, "build.txt"), "");
    File.WriteAllText(Path.Combine(cdir, "readme.md"), "");
    var c1 = await PathCandidate.FindAsync(null, cdir, "/bu");
    Check(string.Join(",", c1.Select(c => c.Rel)) == "build/,Bundle/,build.txt", $"補完: フォルダが先、大文字小文字を区別しない ({string.Join(",", c1.Select(c => c.Rel))})");
    var c2 = await PathCandidate.FindAsync(null, cdir, "build/");
    Check(c2.Count == 1 && c2[0].Rel == "build/out/", "補完: フォルダの中");
    Check((await PathCandidate.FindAsync(null, cdir, "*.md")).Count == 0, "補完: ワイルドカードには出さない");
    Check(PathCandidate.Complete("/bu", c1[0]) == "/build/" && PathCandidate.Complete("!bu", c1[2]) == "!/build.txt"
          && PathCandidate.Complete("build/o", c2[0]) == "build/out/", "補完の確定 (! と先頭の / は入力に合わせる)");
    try { Directory.Delete(cdir, true); } catch { }
}

Console.WriteLine("\n戻る・進む (リポジトリの画面の履歴)");
{
    var h = new Edamichi.Views.ViewNavHistory();
    Check(h.Move(-1) == null && h.Move(1) == null && h.Current == null, "履歴: 空のときは戻る/進むできない");
    h.Visit("history", null);
    h.Visit("history", "aaa");                 // 画面を開いたあと最初に選んだものは、同じ位置に書き込む
    h.Visit("history", "bbb", replace: true);  // 一覧で選び直したときも書き換える (矢印キーで履歴が増えすぎない)
    h.Visit("pulls", "12");
    h.Visit("pulls", "12");                    // 同じ項目の読み直しでは増えない
    h.Visit("pulls", "9");                     // プルリクエストを開き直すと増える
    h.Visit("files", null);
    Check(h.Items.Count == 4 && h.Items[0] == new Edamichi.Views.ViewNavHistory.Entry("history", "bbb") && h.Current?.View == "files",
        "履歴: 画面の切り替えと開いた項目を順に記録 (同じ画面の中の選び直しは書き換え)");
    h.Visit("files", "src/a.cs", replace: true);
    var back = h.Move(-1);
    h.Visit("pulls", "9");                     // 戻った先を開いたときの記録では履歴は変わらない
    Check(back == new Edamichi.Views.ViewNavHistory.Entry("pulls", "9") && h.CanGoForward && h.Items.Count == 4, "履歴: 戻ると 1 つ前 (進む側は残る)");
    Check(h.Move(1) == new Edamichi.Views.ViewNavHistory.Entry("files", "src/a.cs") && !h.CanGoForward && h.Move(1) == null, "履歴: 進むと戻る前の場所。末尾より先へは進まない");
    h.Move(-1); h.Move(-1); h.Move(-1);
    Check(h.Current?.Key == "bbb" && !h.CanGoBack && h.Move(-1) == null, "履歴: 先頭より前へは戻らない");
    h.Visit("changes", null);                  // 戻った状態でほかの場所を開くと、進む側は捨てる (ブラウザと同じ)
    Check(h.Items.Count == 2 && !h.CanGoForward, "履歴: 戻ってから別の場所を開くと進む側を捨てる");
    var small = new Edamichi.Views.ViewNavHistory { Limit = 2 };
    small.Visit("pulls", "1"); small.Visit("pulls", "2"); small.Visit("pulls", "3");
    Check(small.Items.Select(x => x.Key).SequenceEqual(new[] { "2", "3" }), "履歴: 上限を超えたら古いものから捨てる");
    h.Clear();
    Check(h.Current == null && !h.CanGoBack && !h.CanGoForward, "履歴: 消去");
}

Console.WriteLine("\nポップアップの間の WebView2 の隠し方");
{
    var state = new Dictionary<string, bool>();   // 画面 → 隠れているか
    var hider = new Edamichi.Views.PopupWebHider<string>((v, hidden) => state[v] = hidden);
    hider.Hide("tabA");                            // タブ A でクイック起動を開く
    hider.Hide("tabA");                            // 重ねて開いても 1 回だけ
    Check(state["tabA"] && hider.HiddenCount == 1, "ポップアップ: 開いたときのタブの WebView2 を隠す");
    hider.RestoreAll();                            // クイック起動でタブ B に切り替えてから閉じた
    Check(!state["tabA"] && hider.HiddenCount == 0, "ポップアップ: 閉じる前にほかのタブへ切り替えても、隠したタブを戻す (本文が表示されないままにならない)");
    hider.Hide(null);
    hider.RestoreAll();
    Check(state.Count == 1, "ポップアップ: タブがないときは何もしない");
}

Console.WriteLine("\n英語の画面 (訳)");
{
    var en = Edamichi.Loc.LoadEnglish();
    Check(en.Count > 1000, $"訳を読み込める ({en.Count} 件)");
    // 訳の {0} {1} … が元の文言と同じで、値を埋められる
    var holeRe = new System.Text.RegularExpressions.Regex(@"\{(\d+)[^{}]*\}");
    string Holes(string s) => string.Join(",", holeRe.Matches(s.Replace("{{", "").Replace("}}", "")).Select(m => m.Value).Distinct().OrderBy(x => x));
    var badHoles = en.Where(kv => Holes(kv.Key) != Holes(kv.Value)).Select(kv => kv.Key).ToList();
    Check(badHoles.Count == 0, "訳の {0} などが元の文言とそろっている" + (badHoles.Count > 0 ? ": " + badHoles[0] : ""));
    var badFormat = new List<string>();
    foreach (var (k, v) in en)
        if (holeRe.IsMatch(k))
            try { string.Format(CultureInfo.InvariantCulture, v, Enumerable.Range(0, 10).Select(i => (object)i).ToArray()); } catch (FormatException) { badFormat.Add(k); }
    Check(badFormat.Count == 0, "訳に値を埋められる" + (badFormat.Count > 0 ? ": " + badFormat[0] : ""));

    // ソースの L("…") / L($"…") (穴が単純なもの) と XAML の {l:T '…'} に訳がある
    var root = AppContext.BaseDirectory;
    while (root != null && !File.Exists(Path.Combine(root, "Edamichi.sln"))) root = Path.GetDirectoryName(root);
    // ビルド先がリポジトリの外のとき (OutDir を変えたとき) は、カレントディレクトリがリポジトリのルートなら使う
    if (root == null && File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Edamichi.sln"))) root = Directory.GetCurrentDirectory();
    root ??= "";
    var srcDir = Path.Combine(root, "src", "Edamichi");
    // 画面に依存しない部分 (Edamichi.Core) と Linux 版 (Edamichi.Linux) の文言も、同じ訳 (Strings.en.resx) を使うので一緒に調べる
    var srcDirs = new[] { srcDir, Path.Combine(root, "src", "Edamichi.Core"), Path.Combine(root, "src", "Edamichi.Linux") }.Where(Directory.Exists).ToArray();
    if (Directory.Exists(srcDir))
    {
        var plain = new System.Text.RegularExpressions.Regex(@"\bL\(""((?:[^""\\]|\\.)*)""\)");
        var interp = new System.Text.RegularExpressions.Regex(@"\bL\(\$""((?:[^""\\{}]|\\.|\{\{|\}\}|\{[^{}""]*\})*)""\)");
        var xamlT = new System.Text.RegularExpressions.Regex(@"\{l:T '([^']*)'\}");
        var missing = new List<string>();
        int checkedCount = 0;
        IEnumerable<string> Files(string pattern) => srcDirs.SelectMany(d => Directory.EnumerateFiles(d, pattern, SearchOption.AllDirectories))
            .Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\"));
        void Need(string file, string key)
        {
            checkedCount++;
            if (!en.ContainsKey(key)) missing.Add($"{Path.GetFileName(file)}: {key}");
        }
        foreach (var f in Files("*.cs"))
        {
            // コメント (/// の説明など) の中の例は数えない
            var text = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(f), @"^\s*//.*$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
            foreach (System.Text.RegularExpressions.Match m in plain.Matches(text))
                Need(f, System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value));
            foreach (System.Text.RegularExpressions.Match m in interp.Matches(text))
            {
                int n = 0;
                var body = System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, @"\{\{|\}\}|\{([^{}""]*)\}", h =>
                {
                    if (h.Value is "{{" or "}}") return h.Value;
                    // 書式 (:N0 など) と幅 (,5) はそのまま残す。かっこの外の最初の , か : から後ろ
                    var expr = h.Groups[1].Value;
                    int depth = 0, cut = expr.Length;
                    for (int i = 0; i < expr.Length && cut == expr.Length; i++)
                    {
                        if (expr[i] is '(' or '[') depth++;
                        else if (expr[i] is ')' or ']') depth--;
                        else if (depth == 0 && expr[i] is ',' or ':') cut = i;
                    }
                    return "{" + n++ + expr[cut..] + "}";
                });
                Need(f, System.Text.RegularExpressions.Regex.Unescape(body));
            }
        }
        foreach (var f in Files("*.xaml"))
            foreach (System.Text.RegularExpressions.Match m in xamlT.Matches(File.ReadAllText(f)))
                Need(f, System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\\\\", "\\"));
        // 訳のない文言をすべて書き出す (EDAMICHI_MISSING_DUMP にファイルのパス)
        if (Environment.GetEnvironmentVariable("EDAMICHI_MISSING_DUMP") is { Length: > 0 } dump)
            File.WriteAllLines(dump, missing);
        Check(checkedCount > 1000 && missing.Count == 0, $"画面の文言に英語の訳がある ({checkedCount} か所" + (missing.Count > 0 ? $"、訳なし {missing.Count}: {string.Join(" | ", missing.Take(5))}" : "") + ")");
    }

    Edamichi.Loc.Init("en");
    Check(Edamichi.Loc.L("キャンセル") == "Cancel" && Edamichi.Loc.L("訳のない文言") == "訳のない文言", "英語: 訳があれば置き換え、なければそのまま");
    int mins = 3;
    Check(Edamichi.Loc.L($"{mins} 分前") == "3 min ago", "英語: 補間文字列も訳に値を埋める");
    Check(Edamichi.Terms.Tip("Push")?.StartsWith("Push: ", StringComparison.Ordinal) == true, "英語: 用語の説明も英語");
    Edamichi.Loc.Init("ja");
    Check(Edamichi.Loc.L($"{mins} 分前") == "3 分前", "日本語: そのまま");
}
Console.WriteLine(failures == 0 ? "\nすべて成功" : $"\n{failures} 件失敗");
return failures == 0 ? 0 : 1;

/// <summary>テスト用の更新の配布元: 呼ばれた回数を数える。Error があれば一覧の取得で投げる。</summary>
sealed class FakeUpdateSource : Velopack.Sources.IUpdateSource
{
    public int Feeds, Downloads;
    public Exception? Error;

    public Task<Velopack.VelopackAssetFeed> GetReleaseFeed(Velopack.Logging.IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, Velopack.VelopackAsset? latestLocalRelease = null)
    {
        if (Error != null) throw Error;
        Feeds++;
        return Task.FromResult(new Velopack.VelopackAssetFeed());
    }

    public Task DownloadReleaseEntry(Velopack.Logging.IVelopackLogger logger, Velopack.VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
    {
        Downloads++;
        return Task.CompletedTask;
    }
}
