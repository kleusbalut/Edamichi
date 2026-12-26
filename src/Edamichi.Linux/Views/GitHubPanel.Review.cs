using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.GitHub;

namespace Edamichi.Linux.Views;

/// <summary>プルリクエストの変更ファイルと、行へのコメント・レビューの送信。書きかけのコメントは PendingReviewStore に保存する。</summary>
public sealed partial class GitHubPanel
{
    private sealed record FileRowItem(GhFile File)
    {
        public char Status => File.Status switch { "added" => 'A', "removed" => 'D', "renamed" => 'R', _ => 'M' };
    }

    private readonly DockPanel _filesPanel = new() { IsVisible = false };
    private readonly ListBox _fileList = new() { SelectionMode = SelectionMode.Single, Background = Palette.Bg1 };
    private readonly DiffPanel _fileDiff = new();
    private readonly TextBlock _reviewText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private readonly Button _review = new() { Classes = { "accent" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private Button _discard = null!;
    private List<FileRowItem>? _fileRows;
    /// <summary>変更ファイルで開く場所 (ファイル・行の側・行番号)。</summary>
    private (string Path, string? Side, int? Line)? _goto;

    private static PendingReviewStore Store => PendingReviewStore.Shared;
    private string PendingKey => _svc != null && _current != null ? PendingReviewStore.Key(_svc.Repo, _current.Number) : "";
    private List<PendingReviewComment> Pending => _current is { IsPull: true } ? Store.Get(PendingKey) : new();

    internal DiffPanel FileDiff => _fileDiff;

    private Control BuildFiles()
    {
        _review.Click += async (_, _) => await SubmitReviewAsync();
        _discard = Palette.SmallButton(L("未送信のコメントを破棄"), async () => await DiscardPendingAsync());
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Children = { _discard, _review } };
        DockPanel.SetDock(buttons, Dock.Right);
        var bar = new Border { Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 5), Child = new DockPanel { Children = { buttons, _reviewText } } };
        DockPanel.SetDock(bar, Dock.Top);
        _filesPanel.Children.Add(bar);
        _fileList.ItemTemplate = new FuncDataTemplate<FileRowItem>((r, _) => r == null ? new Panel() : FileRow(r), supportsRecycling: false);
        _fileList.SelectionChanged += (_, _) => ShowFile();
        _fileDiff.LineMenu = LineMenu;
        _fileDiff.LinkOpened = url => _ = Window.OpenUrlAsync(url);
        _fileDiff.ViewModeChanged += Window.SetDiffSideBySide;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,5,*") };
        grid.ColumnDefinitions[0].MinWidth = 180;
        var split = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Columns };
        SetColumn(split, 1);
        SetColumn(_fileDiff, 2);
        grid.Children.Add(_fileList);
        grid.Children.Add(split);
        grid.Children.Add(_fileDiff);
        _filesPanel.Children.Add(grid);
        return _filesPanel;
    }

    private Control FileRow(FileRowItem r)
    {
        var f = r.File;
        var badge = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(3), Background = Palette.StatusBrush(r.Status), Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock { Text = r.Status.ToString(), FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Palette.StatusBadgeFg, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
        };
        int comments = _reviewComments.Count(c => c.Path == f.Filename) + Pending.Count(p => p.Path == f.Filename);
        var right = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 5, Margin = new Thickness(8, 0, 0, 0) };
        if (comments > 0) right.Children.Add(Palette.Label($"💬{comments}", 11, Palette.TextDim));
        right.Children.Add(Palette.Label($"+{f.Additions}", 11, Palette.DiffAddFg));
        right.Children.Add(Palette.Label($"−{f.Deletions}", 11, Palette.DiffDelFg));
        DockPanel.SetDock(badge, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        int slash = f.Filename.LastIndexOf('/') + 1;
        var row = new DockPanel
        {
            Height = 28, Margin = new Thickness(10, 0), Background = Brushes.Transparent,
            Children = { badge, right, new PathPanel { Children = { Palette.Label(f.Filename[..slash], 13, Palette.TextDim), Palette.Label(f.Filename[slash..]) } } },
        };
        ToolTip.SetTip(row, f.PreviousFilename is { } old ? $"{old} → {f.Filename}" : f.Filename);
        return row;
    }

    private async Task LoadFilesAsync()
    {
        if (_svc == null || _current is not { IsPull: true } pr) return;
        if (_fileRows != null) { ApplyGoto(); return; }
        var req = _detailReq;
        if (_fileList.ItemCount == 0) _fileDiff.Clear(L("読み込んでいます…"));
        try
        {
            var files = await (await _svc.GetClientAsync()).ListPullFilesAsync(pr.Number);
            if (req != _detailReq) return;
            _fileRows = files.Select(f => new FileRowItem(f)).ToList();
            var target = _goto is { } g ? _fileRows.FirstOrDefault(r => r.File.Filename == g.Path) : null;
            _fileList.ItemsSource = _fileRows;
            _fileList.SelectedItem = target ?? _fileRows.FirstOrDefault();
            if (files.Count == 0) _fileDiff.Clear(L("変更されたファイルはありません"));
        }
        catch (GitHubException ex) { if (req == _detailReq) _fileDiff.Clear(ex.Message); }
    }

    private void ApplyGoto()
    {
        if (_goto is not { } g) return;
        if (_fileRows?.FirstOrDefault(r => r.File.Filename == g.Path) is not { } row) { _goto = null; return; }
        if (_fileList.SelectedItem is FileRowItem now && now == row) ShowFile();
        else _fileList.SelectedItem = row;
    }

    /// <summary>API の patch (@@ から始まる) に diff の見出しを付けて、差分ビューアで表示する。</summary>
    private void ShowFile()
    {
        if (_fileList.SelectedItem is not FileRowItem row) return;
        var f = row.File;
        if (string.IsNullOrEmpty(f.Patch)) { _fileDiff.Clear(L("差分を表示できません (バイナリ、または大きすぎるファイルです)")); return; }
        var old = f.PreviousFilename ?? f.Filename;
        var patch = $"diff --git a/{old} b/{f.Filename}\n--- a/{old}\n+++ b/{f.Filename}\n" + f.Patch.Replace("\r\n", "\n") + (f.Patch.EndsWith('\n') ? "" : "\n");
        _fileDiff.Show(new FileItem { Path = f.Filename, OrigPath = f.PreviousFilename, Status = row.Status }, Encoding.UTF8.GetBytes(patch));
        ApplyNotes();
        if (_goto is not { } g || g.Path != f.Filename) return;
        _goto = null;
        if (g.Line is { } line && FindLine(g.Side, line) is { } dl) _fileDiff.ScrollTo(dl);
    }

    // ---- 行のコメント

    /// <summary>差分の行 → API の位置 (LEFT = 変更前の行番号 / RIGHT = 変更後の行番号)。</summary>
    private static (string Side, int Line)? PositionOf(DiffLine l) => l.Kind switch
    {
        DiffLineKind.Delete when l.OldNo is { } o => ("LEFT", o),
        DiffLineKind.Add or DiffLineKind.Context when l.NewNo is { } n => ("RIGHT", n),
        _ => null,
    };

    private DiffLine? FindLine(string? side, int line) => side == "LEFT"
        ? _fileDiff.CurrentLines.FirstOrDefault(l => l.Kind is DiffLineKind.Delete or DiffLineKind.Context && l.OldNo == line)
        : _fileDiff.CurrentLines.FirstOrDefault(l => l.Kind is DiffLineKind.Add or DiffLineKind.Context && l.NewNo == line);

    /// <summary>表示中のファイルの行に、送信済みのスレッドと未送信のコメントを付ける。</summary>
    private void ApplyNotes()
    {
        if (_fileList.SelectedItem is not FileRowItem row) return;
        var path = row.File.Filename;
        foreach (var l in _fileDiff.CurrentLines) l.Notes = null;
        static void Add(DiffLine? l, DiffNote n) { if (l != null) (l.Notes ??= new()).Add(n); }
        var replies = _reviewComments.Where(c => c.InReplyToId != null).ToLookup(c => c.InReplyToId!.Value);
        foreach (var root in _reviewComments.Where(c => c.InReplyToId == null && c.Path == path && c.Line != null).OrderBy(c => c.CreatedAt))
        {
            var line = FindLine(root.Side, root.Line!.Value);
            Add(line, new DiffNote { Author = root.User?.Login ?? "", At = root.CreatedAt, Body = root.Body, Tag = root });
            foreach (var r in replies[root.Id].OrderBy(c => c.CreatedAt))
                Add(line, new DiffNote { Author = r.User?.Login ?? "", At = r.CreatedAt, Body = r.Body, IsReply = true, Tag = root });
        }
        foreach (var p in Pending.Where(p => p.Path == path))
            Add(FindLine(p.Side, p.Line), new DiffNote { Author = _me ?? L("自分"), Body = p.Body, IsPending = true, Tag = p });
        _fileDiff.RefreshNotes();
    }

    private void UpdatePending()
    {
        int n = Pending.Count;
        _discard.IsVisible = n > 0;
        _reviewText.Text = n > 0
            ? L($"未送信の行コメント {n} 件 (Edamichi を閉じても保存されます) — 「レビューを送信」で、コメント / 承認 / 変更を要求 としてまとめて送ります")
            : L("行を右クリック →「この行にコメント」でレビューのコメントを書けます (Shift / Ctrl + クリックで複数行を選ぶと範囲に)");
        _reviewText.Foreground = n > 0 ? Palette.Text : Palette.TextDim;
        _review.Content = n > 0 ? L($"レビューを送信 ({n})") : L("レビュー");
    }

    /// <summary>未送信のコメントが変わった: 保存して、差分・ファイルの一覧・PR の一覧の印を更新する。</summary>
    private void PendingChanged()
    {
        Store.Save();
        ApplyNotes();
        UpdatePending();
        // 一覧の行の数字を作り直す (選択は保つ)
        if (_fileRows != null)
        {
            int at = _fileList.SelectedIndex;
            _fileList.ItemsSource = _fileRows = _fileRows.Select(r => new FileRowItem(r.File)).ToList();
            _fileList.SelectedIndex = at;
        }
        if (_current is { } cur && _shown.FirstOrDefault(IsShown) is { } item)
        {
            SetDrafts(item);
            _shown[_shown.IndexOf(item)] = item;
            SyncListSelection();
            SetDrafts(cur);
        }
    }

    /// <summary>差分の行の右クリックに出す項目。</summary>
    private IEnumerable<Control> LineMenu(DiffLine line, IReadOnlyList<DiffLine> selected)
    {
        if (_current is not { IsPull: true } || _fileList.SelectedItem is not FileRowItem row) yield break;
        if (PositionOf(line) != null)
        {
            // 同じハンク内で複数行を選んでいれば範囲へのコメント
            var range = selected.Where(l => PositionOf(l) != null).ToList();
            if (range.Count < 2 || !range.Contains(line) || range.Any(l => l.HunkIndex != line.HunkIndex)) range = new() { line };
            yield return RepoView.Item(range.Count > 1 ? L($"選択した {range.Count} 行にコメント") : L("この行にコメント"), () => AddLineCommentAsync(row.File.Filename, range));
        }
        foreach (var n in line.Notes ?? new())
        {
            if (n.Tag is GhReviewComment root && !n.IsReply) yield return RepoView.Item(L($"{root.User?.Login} さんのコメントに返信"), () => ReplyAsync(root));
            else if (n.Tag is PendingReviewComment p)
            {
                yield return RepoView.Item(L("未送信のコメントを編集"), () => EditPendingAsync(p));
                yield return RepoView.Item(L("未送信のコメントを削除"), () => { Pending.Remove(p); PendingChanged(); return Task.CompletedTask; });
            }
        }
    }

    private static Func<string?> NotEmpty(MarkdownBox box, string message) => () => string.IsNullOrWhiteSpace(box.Text) ? message : null;

    /// <summary>行 (または範囲) へのコメントを書く。既定はレビューに追加 (まとめて送信)、すぐに送ることもできる。</summary>
    private async Task AddLineCommentAsync(string path, IReadOnlyList<DiffLine> range)
    {
        if (_current is not { IsPull: true } pr || _svc == null) return;
        var (first, last) = (PositionOf(range[0])!.Value, PositionOf(range[^1])!.Value);
        var comment = new PendingReviewComment
        {
            Path = path, Line = last.Line, Side = last.Side,
            StartLine = range.Count > 1 ? first.Line : null, StartSide = range.Count > 1 ? first.Side : null,
        };
        var d = new Dialog(L("行にコメント"), L("レビューに追加"), 720);
        d.AddText($"{path}   {comment.LineText}", dim: true, mono: true);
        d.AddText(string.Join("\n", range.Select(l => l.Prefix + l.Text).Take(6)) + (range.Count > 6 ? "\n…" : ""), dim: true, mono: true);
        var box = d.AddMarkdown(_svc.Repo, "", 170, L("コメントを書く (Markdown が使えます。```suggestion で修正案も書けます)"));
        var now = d.AddCheckBox(L("すぐに送信する (レビューにまとめず、このコメントだけを送る)"), false);
        now.IsCheckedChanged += (_, _) => d.OkButton.Content = now.IsChecked == true ? L("コメントを送信") : L("レビューに追加");
        d.AddValidator(NotEmpty(box, L("コメントを入力してください。")));
        if (!await d.ShowAsync(Window)) return;
        comment.Body = box.Text.Trim();
        if (now.IsChecked == true)
        {
            if (!await SendAsync(L("行へのコメント"), c => c.SubmitReviewAsync(pr.Number, pr.Head?.Sha ?? "", "COMMENT", "", new[] { comment }))) return;
            _view.Notify(L($"✓ {pr.NumberText} の {path} にコメントしました"));
            await ReloadAsync();
            return;
        }
        Store.Get(PendingReviewStore.Key(_svc.Repo, pr.Number)).Add(comment);
        PendingChanged();
    }

    private async Task EditPendingAsync(PendingReviewComment p)
    {
        var d = new Dialog(L("未送信のコメントを編集"), L("保存"), 720);
        d.AddText($"{p.Path}   {p.LineText}", dim: true, mono: true);
        var box = d.AddMarkdown(_svc?.Repo, p.Body, 170);
        d.AddValidator(NotEmpty(box, L("コメントを入力してください。")));
        if (!await d.ShowAsync(Window)) return;
        p.Body = box.Text.Trim();
        PendingChanged();
    }

    private async Task ReplyAsync(GhReviewComment root)
    {
        if (_current is not { IsPull: true } pr || _svc == null) return;
        var d = new Dialog(L("コメントに返信"), L("返信する"), 720);
        d.AddText($"{root.Path}   {root.LineText}", dim: true, mono: true);
        d.AddText($"{root.User?.Login}: {root.Body}", dim: true).MaxHeight = 120;
        var box = d.AddMarkdown(_svc.Repo, "", 150);
        d.AddValidator(NotEmpty(box, L("返信を入力してください。")));
        if (!await d.ShowAsync(Window) || !await SendAsync(L("返信"), c => c.ReplyReviewCommentAsync(pr.Number, root.Id, box.Text.Trim()))) return;
        _view.Notify(L($"✓ {root.User?.Login} さんのコメントに返信しました"));
        await ReloadAsync();
    }

    private static string FirstLine(string s)
    {
        var l = s.Split('\n')[0].Trim();
        return l.Length > 40 ? l[..40] + "…" : l;
    }

    /// <summary>レビューを送信 (コメント / 承認 / 変更を要求)。未送信の行コメントもまとめて送る。</summary>
    private async Task SubmitReviewAsync()
    {
        if (_current is not { IsPull: true } pr || _svc is not { } svc) return;
        var pending = Pending.ToList();
        var d = new Dialog(L($"レビューを送信 — {pr.NumberText}"), L("レビューを送信"), 720);
        if (pending.Count > 0)
        {
            d.AddText(L($"未送信の行コメント {pending.Count} 件も一緒に送ります:"));
            d.AddText(string.Join("\n", pending.Select(p => $"{p.Path}  {p.LineText}  {FirstLine(p.Body)}")), dim: true, mono: true);
        }
        else d.AddText(L("行へのコメントはありません (「変更ファイル」で行を右クリック →「この行にコメント」で追加できます)"), dim: true);
        d.AddLabel(L("まとめのコメント"));
        var box = d.AddMarkdown(svc.Repo, "", 130, L("全体へのコメント (承認のときは省略できます)"), document: true);
        var choice = d.AddRadios(new[]
        {
            (L("コメント"), L("承認や変更の要求はせずに、意見だけを伝えます")),
            (L("承認"), L("このまま取り込んでよいと伝えます (Approve)")),
            (L("変更を要求"), L("取り込む前に修正が必要だと伝えます (Request changes)。マージを止める設定のリポジトリもあります")),
        }, 0, translate: false);
        if (_me != null && pr.User?.Login == _me)
        {
            d.LastRadios[1].IsEnabled = d.LastRadios[2].IsEnabled = false;
            d.AddText(L("自分のプルリクエストは、承認・変更の要求はできません (GitHub の仕様)。コメントとして送れます。"), dim: true);
        }
        d.AddValidator(() => choice() switch
        {
            0 when string.IsNullOrWhiteSpace(box.Text) && pending.Count == 0 => L("まとめのコメントを書くか、行にコメントを追加してください。"),
            2 when string.IsNullOrWhiteSpace(box.Text) => L("変更を要求するときは、まとめのコメントに理由を書いてください。"),
            _ => null,
        });
        if (!await d.ShowAsync(Window)) return;
        var state = "";
        if (!await SendAsync(L("レビューの送信"), async c =>
                state = (await c.SubmitReviewAsync(pr.Number, pr.Head?.Sha ?? "", choice() switch { 1 => "APPROVE", 2 => "REQUEST_CHANGES", _ => "COMMENT" }, box.Text.Trim(), pending)).StateText)) return;
        Store.Remove(PendingReviewStore.Key(svc.Repo, pr.Number));
        UpdatePending();   // 読み直しを待たずに、送ったことが分かるように
        _view.Notify(L($"✓ {pr.NumberText} にレビューを送信しました ({state})"));
        await ReloadAsync();
        if (_shown.FirstOrDefault(IsShown) is { } item) SetDrafts(item);
    }

    private async Task DiscardPendingAsync()
    {
        if (Pending.Count == 0) return;
        if (!await Dialog.ConfirmAsync(Window, L("未送信のコメントを破棄"), L($"まだ送信していない行コメント {Pending.Count} 件を破棄します。"), L("破棄"), danger: true)) return;
        Pending.Clear();
        PendingChanged();
    }
}
