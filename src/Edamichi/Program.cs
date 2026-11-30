using Velopack;

namespace Edamichi;

/// <summary>
/// 起動の入口。WPF の App より先に Velopack の処理を行う (インストール・更新・アンインストールの途中で起動されたときは、そこで処理して終了する)。
/// VelopackApp の呼び出しは、この exe の Main に直接書くこと (vpk pack が、ここで呼んでいるかを確かめる)。
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            // ダウンロード済みの更新を起動時に勝手に適用しない (更新はユーザーが「更新して再起動」を押したときだけ)
            VelopackApp.Build().SetArgs(args).SetAutoApplyOnStartup(false).Run();
        }
        catch
        {
            // 開発中のビルドなど、Velopack で入れていないときも起動は続ける
        }
        // 動作確認用 (画面なし): 更新の確認・適用だけをして終了する (tools/ci の更新のテストで使う)
        if (args.Length >= 2 && args[0] == "--update-selftest")
        {
            var (ok, log) = Updates.AppUpdater.SelfTestAsync(apply: args.Contains("--apply")).GetAwaiter().GetResult();
            File.WriteAllText(args[1], log);
            Environment.ExitCode = ok ? 0 : 1;
            return;
        }
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
