using Avalonia;
using Avalonia.Controls;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>コミットしていない変更でプルが止まるときの選択肢 (プルの画面と、止まったあとの確認で使う)。</summary>
internal sealed class PullLocalOptions
{
    private readonly StackPanel _panel, _messageGroup;
    private readonly TextBlock _reason, _files;
    private readonly IReadOnlyList<RadioButton> _radios;
    private readonly Func<int> _choice;
    private readonly TextBox _message = new() { PlaceholderText = L("例: 作業途中の変更"), Margin = new Thickness(24, 0, 0, 10) };

    public PullLocalOptions(Dialog d)
    {
        TextBlock reason = null!, files = null!;
        Func<int> choice = null!;
        StackPanel message = null!;
        IReadOnlyList<RadioButton> radios = null!;
        _panel = d.AddGroup(() =>
        {
            reason = d.AddText("");
            reason.Foreground = Palette.StModified;
            files = d.AddText("", dim: true, mono: true);
            choice = d.AddRadios(PullOptions.Local.Select(o => (o.Label, o.Desc)).ToList(), 0, _ => Update());
            radios = d.LastRadios;
            message = d.AddGroup(() => d.Add(_message));
        });
        (_reason, _files, _choice, _radios, _messageGroup) = (reason, files, choice, radios, message);
        Update();
        d.AddValidator(() => Action == PullLocalAction.Commit && CommitMessage.Length == 0 ? Terms.T(L("コミットメッセージを入力してください。")) : null);
    }

    public PullLocalAction Action => _panel.IsVisible ? Selected : PullLocalAction.None;
    public string CommitMessage => _message.Text?.Trim() ?? "";
    private PullLocalAction Selected => PullOptions.Local[_choice()].Action;

    public void Hide() => _panel.IsVisible = false;

    /// <param name="files">プルを止めているファイル。</param>
    /// <param name="commitAllowed">「コミットしてから」を選べるか (--ff-only では、コミットすると分岐して中止されるので選べない)。</param>
    public void Show(IReadOnlyList<string> files, string? reason, bool commitAllowed)
    {
        _panel.IsVisible = true;
        _reason.Text = Terms.T(reason ?? "");
        _reason.IsVisible = reason != null;
        _files.Text = string.Join("\n", files.Take(8)) + (files.Count > 8 ? L($"\n… ほか {files.Count - 8} ファイル") : "");
        _files.IsVisible = files.Count > 0;
        var commit = _radios[Array.FindIndex(PullOptions.Local, o => o.Action == PullLocalAction.Commit)];
        commit.IsEnabled = commitAllowed;
        if (!commitAllowed && commit.IsChecked == true) _radios[0].IsChecked = true;
    }

    private void Update()
    {
        if (_messageGroup == null) return;
        _messageGroup.IsVisible = Selected == PullLocalAction.Commit;
    }
}
