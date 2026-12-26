using Avalonia.Controls;
using Edamichi.Git;
using Edamichi.Linux.Views;
using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>.gitignore への追加と、.gitignore のエディタ。</summary>
public sealed partial class RepoView
{
    private GitIgnoreWindow? _ignoreEditor;

    internal static bool IsGitIgnoreFile(string path) => Path.GetFileName(path.TrimEnd('/')) == ".gitignore";

    /// <summary>設定でダブルクリックをエディタにしていれば、.gitignore をエディタで開いて true。</summary>
    internal async Task<bool> OpenGitIgnoreOnDoubleTapAsync(string path)
    {
        if (!IsGitIgnoreFile(path) || !Program.AppSettings.OpenGitIgnoreInEditor) return false;
        await OpenGitIgnoreEditorAsync(path);
        return true;
    }

    /// <summary>.gitignore のエディタを開く (開いていれば前に出す)。path: ルートからのパス (null ならルートの .gitignore)。</summary>
    internal async Task OpenGitIgnoreEditorAsync(string? path, IReadOnlyCollection<string>? select = null)
    {
        if (_ignoreEditor == null)
        {
            _ignoreEditor = new GitIgnoreWindow(_repo, RefreshStatusAsync);
            _ignoreEditor.Closed += (_, _) => _ignoreEditor = null;
            _ignoreEditor.Show(_window);
        }
        else _ignoreEditor.Activate();
        await _ignoreEditor.OpenAsync(path, select);
    }

    private static string Preview(IReadOnlyCollection<string> patterns) =>
        string.Join(", ", patterns.Take(3)) + (patterns.Count > 3 ? L($" ほか {patterns.Count - 3} 件") : "");

    /// <summary>右クリックの「.gitignore に追加 ▸」(選んだもの・フォルダごと・同じ拡張子)。</summary>
    private MenuItem? IgnoreMenu(ListBox list)
    {
        var rows = list.SelectedItems!.OfType<object>().ToList();
        var folders = rows.OfType<FolderRow>().Select(r => r.Path).ToList();
        var files = rows.OfType<FileItem>().ToList();
        var selected = GitIgnore.PatternsFor(folders, files.Select(f => f.Path));
        if (selected.Count == 0) return null;
        // パターンは訳さない (Terms.T を通さない)
        MenuItem Pattern(string header, List<string> patterns)
        {
            var mi = new MenuItem { Header = new TextBlock { Text = header } };
            ToolTip.SetTip(mi, string.Join("\n", patterns));
            mi.Click += async (_, _) => await IgnorePatternsAsync(patterns, refresh: true);
            return mi;
        }
        var items = new List<Control> { Pattern(selected.Count == 1 ? selected[0] : L($"選んだ {selected.Count} 件 ({Preview(selected)})"), selected) };
        if (folders.Count == 0)
        {
            var dirs = files.Select(f => f.Directory).Where(x => x.Length > 0).Distinct().ToList();
            if (dirs.Count is > 0 and <= 5 && GitIgnore.PatternsFor(dirs, Array.Empty<string>()) is var p) items.Add(Pattern(L($"フォルダごと ({Preview(p)})"), p));
            var exts = files.Select(f => GitIgnore.ExtensionPattern(f.Path)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (exts.Count is > 0 and <= 5) items.Add(Pattern(L($"同じ拡張子のファイルすべて ({Preview(exts)})"), exts));
        }
        items.Add(new Separator());
        items.Add(Item(L(".gitignore を編集…"), () => OpenGitIgnoreEditorAsync(null)));
        return new MenuItem { Header = new TextBlock { Text = L(".gitignore に追加") }, ItemsSource = items };
    }

    /// <summary>
    /// ルートの .gitignore にパターンを足す (既にある行は足さない)。
    /// 一致するファイルを追跡中なら、追跡をやめるか確かめる (やめないと無視されない)。
    /// </summary>
    private async Task<bool> IgnorePatternsAsync(List<string> patterns, bool refresh)
    {
        var path = Path.Combine(_repo.Root, ".gitignore");
        List<string> added;
        try
        {
            var text = GitIgnore.Append(File.Exists(path) ? await File.ReadAllTextAsync(path) : "", patterns, out added);
            if (added.Count > 0) await File.WriteAllTextAsync(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialog.ShowMessageAsync(_window, L(".gitignore に追加"), ex.Message);
            return false;
        }
        var tracked = await _repo.ListTrackedIgnoredAsync(patterns);
        if (tracked.Count > 0)
        {
            var names = string.Join("\n", tracked.Take(8).Select(p => L("・") + p)) + (tracked.Count > 8 ? L($"\n… ほか {tracked.Count - 8} 件") : "");
            if (await Dialog.ConfirmAsync(_window, L("追跡をやめる"),
                    L($"次のファイルは追跡中のため、.gitignore に書いても無視されません。\nリポジトリから外しますか？ (作業フォルダのファイルは残り、次のコミットで「削除」として記録されます)\n\n{names}"), L("リポジトリから外す"))
                && !await RunOp(L("追跡を解除"), () => _repo.RemoveCachedAsync(tracked), full: false)) return false;
        }
        if (refresh) await RefreshStatusAsync();
        ShowNotice(L($".gitignore に {added.Count} 件のパターンを追加しました ({Preview(patterns)})"), (L("編集…"), () => OpenGitIgnoreEditorAsync(null, patterns)));
        return true;
    }
}
