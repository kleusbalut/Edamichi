using System.Windows;
using System.Windows.Controls;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// フェッチでタグが拒否されたとき (would clobber existing tag): 手元のタグとリモートのタグが別のコミットを指している。
/// 考えられる原因を説明し、「GitHub 側 (リモート側) のタグで置き換えますか？」と聞く。置き換えたら、フェッチをやり直す。
/// </summary>
public partial class RepoView
{
    /// <summary>テスト用: リモートのタグのコミットを調べる処理を差し替える (撮影でネットワークに出ない)。</summary>
    private Func<ClobberedTag, Task<string?>>? _remoteTagLookupForTest;

    /// <summary>拒否されたタグごとの、手元とリモートのコミット。</summary>
    private sealed record TagClobberRow(ClobberedTag Tag, string? Local, string? LocalSubject, string? Remote, string? RemoteSubject);

    /// <summary>フェッチの出力からタグの食い違いを読み取り、ダイアログで置き換えるかを聞く。</summary>
    private async Task ResolveTagClobberAsync(string output)
    {
        var tags = TagClobber.Parse(output, DefaultRemote());
        if (tags.Count == 0) return;
        var rows = new List<TagClobberRow>();
        foreach (var t in tags)
        {
            var local = await Repo.TagCommitAsync(t.Name);
            var remote = _remoteTagLookupForTest != null ? await _remoteTagLookupForTest(t) : await Repo.RemoteTagCommitAsync(t.Source, t.Name);
            rows.Add(new TagClobberRow(t, local, local == null ? null : await Repo.CommitSubjectAsync(local),
                remote, remote == null ? null : await Repo.CommitSubjectAsync(remote)));
        }
        var d = BuildTagClobberDialog(rows, out var keepLocal);
        if (!await ShowDialogAsync(d)) return;

        var keep = keepLocal();
        await RunOp(L("タグの置き換え"), async () =>
        {
            foreach (var row in rows)
            {
                if (keep && row.Local != null)
                {
                    var name = row.Tag.Name + "-local";
                    for (int i = 2; await Repo.TagCommitAsync(name) != null; i++) name = $"{row.Tag.Name}-local{i}";
                    await Repo.ExecAsync("tag", name, row.Local);
                }
                await Repo.ReplaceTagFromRemoteAsync(row.Tag.Source, row.Tag.Name);
            }
            await Repo.FetchAsync();   // 止まっていたフェッチをやり直す
        });
    }

    /// <summary>「～が考えられます。GitHub 側のタグで置き換えますか？」のダイアログ。</summary>
    private PromptDialog BuildTagClobberDialog(List<TagClobberRow> rows, out Func<bool> keepLocal)
    {
        var gitHub = rows.All(r => TagClobber.IsGitHub(r.Tag.Source));
        var side = gitHub ? L("GitHub 側") : L("リモート側");
        var names = string.Join(", ", rows.Select(r => r.Tag.Name));
        var d = new PromptDialog(Owner, L("タグが食い違っています"), L($"{side}のタグで置き換える"), width: 600);
        d.AddText(L($"手元のタグ {names} と、{side}の同じ名前のタグが、別のコミットを指しているため、フェッチが止まりました。"));

        static string Short(string? sha) => sha is { Length: >= 7 } ? sha[..7] : L("(不明)");
        static string Subject(string? s) => string.IsNullOrEmpty(s) ? "" : s;
        foreach (var r in rows)
        {
            var box = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("Bg2"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 2, 0, 6),
            };
            // タグの名前と、手元 / リモートのコミット (ラベルの列をそろえる)
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Cell(int row, int col, string text, bool mono = false, bool bold = false, bool dim = false)
            {
                var t = new TextBlock { Text = text, Margin = new Thickness(0, 1, 12, 1), TextTrimming = TextTrimming.CharacterEllipsis };
                if (mono) t.FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont");
                if (bold) t.FontWeight = FontWeights.SemiBold;
                if (dim) t.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                Grid.SetRow(t, row);
                Grid.SetColumn(t, col);
                if (row == 0) Grid.SetColumnSpan(t, 3);
                grid.Children.Add(t);
            }
            Cell(0, 0, r.Tag.Name, bold: true);
            Cell(1, 0, L("手元"), dim: true);
            Cell(1, 1, Short(r.Local), mono: true);
            Cell(1, 2, Subject(r.LocalSubject));
            Cell(2, 0, side, dim: true);
            Cell(2, 1, Short(r.Remote), mono: true);
            Cell(2, 2, r.Remote != null && r.RemoteSubject == null ? L("(手元にないコミット)") : Subject(r.RemoteSubject), dim: r.RemoteSubject == null);
            box.Child = grid;
            d.AddElement(box);
        }

        d.AddText(L("次のことが考えられます。"));
        d.AddText(L($"・{side}でタグを付け直した (リリースのやり直しなど)") + "\n"
                  + L("・手元で同じ名前のタグを、別のコミットに付けた (まだプッシュしていないタグなど)"), dim: true);
        d.AddText(L($"{side}のタグで置き換えますか？")).FontWeight = FontWeights.SemiBold;
        var keep = d.AddCheckBox(L($"置き換える前に、手元のタグを「{rows[0].Tag.Name}-local」のような名前で残す"), false);
        d.AddText(L("置き換えたあと、フェッチをもう一度実行します。手元のタグが正しいときはキャンセルしてください (そのタグをプッシュするには、強制プッシュが必要です)。"), dim: true);
        keepLocal = () => keep.IsChecked == true;
        return d;
    }

    /// <summary>テスト用: タグの食い違いのダイアログを出す (リモートのコミットは、手元の別のタグのコミットにする)。</summary>
    public Task ShowTagClobberForTestAsync(string tag, string otherTag)
    {
        _remoteTagLookupForTest = _ => Repo.TagCommitAsync(otherTag);
        var output = $"From https://github.com/example/app\n ! [rejected]        {tag}     -> {tag}  (would clobber existing tag)\n";
        return ResolveTagClobberAsync(output);
    }
}
