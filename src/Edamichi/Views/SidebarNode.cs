using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using Edamichi.Git;

namespace Edamichi.Views;

public enum NodeKind { Section, Folder, Remote, LocalBranch, RemoteBranch, Tag, Stash, Worktree, Submodule }

public sealed class SidebarNode : INotifyPropertyChanged
{
    private bool _isExpanded;

    public SidebarNode(string name, NodeKind kind, int depth, string key)
    {
        Name = name;
        Kind = kind;
        Depth = depth;
        Key = key;
    }

    public string Name { get; }
    public NodeKind Kind { get; }
    public int Depth { get; }
    public string Key { get; }
    public ObservableCollection<SidebarNode> Children { get; } = new();

    public BranchInfo? Branch { get; init; }
    /// <summary>このブランチのオープンなプルリクエスト (G1)。</summary>
    public int? PrNumber { get; init; }
    public string? PrTitle { get; init; }
    public string PrText => PrNumber is { } n ? "#" + n : "";
    public Visibility PrVisibility => PrNumber != null ? Visibility.Visible : Visibility.Collapsed;
    public string PrTip => PrNumber is { } n ? L($"プルリクエスト #{n} {PrTitle}\nクリックで開く") : "";
    public StashInfo? Stash { get; init; }
    public WorktreeInfo? Worktree { get; init; }
    public SubmoduleInfo? Submodule { get; init; }
    /// <summary>ピン留めしたブランチ (セクションの一番上に表示)。</summary>
    public bool IsPinned { get; init; }
    public Visibility PinVisibility => IsPinned ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>このブランチをチェックアウトしている、ほかのワークツリー (ローカルブランチのとき)。</summary>
    public WorktreeInfo? CheckedOutIn { get; init; }
    public string? Sha => Branch?.Sha ?? Stash?.Sha ?? Worktree?.Head;
    public int Count { get; set; }

    public GridLength Indent => new(Depth * 12);
    public bool IsCurrent => Branch?.IsCurrent == true || Worktree?.IsCurrent == true;
    public FontWeight Weight => Kind == NodeKind.Section ? FontWeights.SemiBold : IsCurrent ? FontWeights.Bold : FontWeights.Normal;
    public bool IsSection => Kind == NodeKind.Section;
    /// <summary>いまのローカルブランチに、プッシュ / プルするコミットがある (右の ↑↓ の数を目立たせる)。</summary>
    public bool EmphasizeSync => Kind == NodeKind.LocalBranch && Branch is { IsCurrent: true } b && (b.Ahead > 0 || b.Behind > 0);

    public string Glyph => Kind switch
    {
        NodeKind.Submodule => "",
        NodeKind.Folder => "",
        NodeKind.Remote => "",
        NodeKind.Tag => "",
        NodeKind.Stash => "",
        NodeKind.Worktree => "",
        _ => "",
    };
    public bool UsesBranchIcon => Kind is NodeKind.LocalBranch or NodeKind.RemoteBranch;

    public string Extra
    {
        get
        {
            if (Kind == NodeKind.Section) return Count > 0 ? Count.ToString(CultureInfo.InvariantCulture) : "";
            if (Worktree != null) return "";   // ワークツリーのブランチは名前のすぐ後ろ (WorktreeDetail。長ければ省略)
            if (Submodule is { } sm) return SubmoduleStateText(sm);
            if (Branch == null) return "";
            var s = CheckedOutIn != null ? "⧉ " : "";
            if (Branch.Ahead > 0) s += $"↑{Branch.Ahead} ";
            if (Branch.Behind > 0) s += $"↓{Branch.Behind}";
            return s.Trim();
        }
    }

    /// <summary>ワークツリーの行で、名前の後ろに薄く出すもの (ブランチ。幅が足りなければ省略して、名前を優先する)。</summary>
    public string WorktreeDetail => Worktree is { } w
        ? w.IsPrunable ? L("フォルダなし") : w.Branch ?? (w.IsBare ? "bare" : w.Head is { Length: >= 7 } h ? h[..7] : "")
        : "";

    /// <summary>サブモジュールの行の右に出す状態。</summary>
    public static string SubmoduleStateText(SubmoduleInfo s) => s.State switch
    {
        SubmoduleState.Nested => L("未登録"),
        SubmoduleState.Unregistered => L("登録が不完全"),
        SubmoduleState.NotCheckedOut => L("未取得"),
        SubmoduleState.Moved => L("記録と違うコミット"),
        SubmoduleState.Dirty => L($"変更 {s.InnerChanges}"),
        _ => "",
    };

    /// <summary>セクション見出しの説明 (Git 用語の補足)。</summary>
    public string? TipText { get; init; }

    public string ToolTipText => Kind switch
    {
        NodeKind.Section => TipText ?? Name,
        _ when IsPinned => (Branch!.Upstream != null ? $"{Branch.Name} → {Branch.Upstream}" : Branch.Name) + L("\n📌 ピン留め中 (右クリックで外せます)"),
        NodeKind.LocalBranch when CheckedOutIn != null =>
            L($"{Branch!.Name}{(Branch.Upstream != null ? " → " + Branch.Upstream : "")}\nワークツリー {CheckedOutIn.Name} でチェックアウト中 ({CheckedOutIn.Path})\nダブルクリックでそのワークツリーを開きます"),
        NodeKind.LocalBranch when Branch?.Upstream != null => $"{Branch.Name} → {Branch.Upstream}",
        NodeKind.Worktree => Name + (WorktreeDetail.Length > 0 ? "  (" + WorktreeDetail + ")" : "") + "\n" + Worktree!.Path
            + (Worktree.IsMain ? L("\nメインのワークツリー") : "")
            + (Worktree.IsCurrent ? L("\nいま開いているワークツリー") : L("\nダブルクリックでタブで開きます"))
            + (Worktree.IsLocked ? L("\nロック中 (git worktree lock)") : "")
            + (Worktree.IsPrunable ? L("\nフォルダが見つかりません。右クリック →「記録を整理」で消せます") : ""),
        NodeKind.Submodule => SubmoduleTip(Submodule!),
        NodeKind.Stash when Stash!.IsBackup => Stash.Message + L("\n(分岐の解決などの前に記録したブランチの状態です。右クリックで、この状態に戻せます)"),
        NodeKind.Stash => Stash!.Name + ": " + Stash.Message,
        _ => Name,
    };

    private static string SubmoduleTip(SubmoduleInfo s) =>
        s.Path + (s.Url != null ? "\n" + s.Url : "")
        + "\n" + (s.State switch
        {
            SubmoduleState.Nested => L("親に登録していない、別の Git リポジトリです。右クリックでサブモジュールとして登録できます"),
            SubmoduleState.Unregistered => L("親にコミットの記録はありますが、.gitmodules に登録がありません (ほかの人は中身を取得できません)。右クリックで登録できます"),
            SubmoduleState.NotCheckedOut => L("中身をまだ取得していません。右クリックで取得できます"),
            SubmoduleState.Moved => L($"中のコミット ({SubmoduleInfo.Short(s.InnerHead)}) が、親の記録 ({SubmoduleInfo.Short(s.IndexSha)}) と違います"),
            SubmoduleState.Dirty => L($"中に未コミットの変更が {s.InnerChanges} 件あります"),
            _ => L("親の記録と同じコミットで、変更はありません"),
        })
        + (s.HasRepo ? (s.InnerBranch != null ? L($"\nブランチ: {s.InnerBranch}") : L("\nブランチなし (コミットを直接チェックアウト中。サブモジュールではふつうです)")) + L("\nダブルクリックでタブで開きます") : "");

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            ExpansionCallback?.Invoke(this);
        }
    }

    public Action<SidebarNode>? ExpansionCallback { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
}
