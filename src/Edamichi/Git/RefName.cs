namespace Edamichi.Git;

/// <summary>ブランチ・タグの名前。</summary>
public static class RefName
{
    /// <summary>使えない名前なら、その説明 (使えるなら null)。</summary>
    public static string? Validate(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return L("名前を入力してください。");
        if (s.Any(char.IsWhiteSpace) || s.IndexOfAny(new[] { '~', '^', ':', '?', '*', '[', '\\' }) >= 0 || s.Contains("..")
            || s.StartsWith('-') || s.StartsWith('/') || s.EndsWith('/') || s.EndsWith(".lock", StringComparison.Ordinal) || s.EndsWith('.'))
            return L("名前に使用できない文字が含まれています (空白, ~ ^ : ? * [ \\ .. など)。");
        return null;
    }
}
