using System.Text;
using YamlDotNet.Serialization;

namespace Edamichi.GitHub;

/// <summary>Issue フォーム (.yml) の入力欄 1 つ。type: markdown / input / textarea / dropdown / checkboxes。</summary>
public sealed class IssueFormField
{
    public string Type { get; init; } = "";
    public string? Id { get; init; }
    public string Label { get; init; } = "";
    public string? Description { get; init; }
    public string? Placeholder { get; init; }
    /// <summary>初期値 (input / textarea) または markdown の本文。</summary>
    public string? Value { get; init; }
    /// <summary>textarea: 入力をコードブロックにする言語 (例: shell)。</summary>
    public string? Render { get; init; }
    public bool Required { get; init; }
    public bool Multiple { get; init; }
    /// <summary>dropdown の選択肢。</summary>
    public List<string> Options { get; init; } = new();
    /// <summary>dropdown の既定の選択 (0 始まり)。</summary>
    public int? Default { get; init; }
    /// <summary>checkboxes の項目 (必須のものは送信前にチェックが必要)。</summary>
    public List<(string Label, bool Required)> Checks { get; init; } = new();
}

/// <summary>Issue テンプレート (.github/ISSUE_TEMPLATE の .md または .yml)。</summary>
public sealed class IssueTemplate
{
    public string FileName { get; init; } = "";
    public string Name { get; init; } = "";
    public string About { get; init; } = "";
    public string Title { get; init; } = "";
    public List<string> Labels { get; init; } = new();
    public List<string> Assignees { get; init; } = new();
    /// <summary>Markdown テンプレートの本文。</summary>
    public string Body { get; init; } = "";
    /// <summary>Issue フォーム (.yml) の入力欄。null なら Markdown テンプレート。</summary>
    public List<IssueFormField>? Form { get; init; }
    public bool IsForm => Form != null;
}

public sealed record IssueContactLink(string Name, string Url, string About);

/// <summary>リポジトリの Issue テンプレート一式 (config.yml の設定を含む)。</summary>
public sealed class IssueTemplateSet
{
    public List<IssueTemplate> Templates { get; init; } = new();
    /// <summary>テンプレートを使わない「空の Issue」を許可するか (config.yml の blank_issues_enabled)。</summary>
    public bool BlankIssuesEnabled { get; init; } = true;
    public List<IssueContactLink> ContactLinks { get; init; } = new();
    /// <summary>どこから読んだか (例: sample-org/sample-app の .github/ISSUE_TEMPLATE)。</summary>
    public string Source { get; init; } = "";
    public bool IsEmpty => Templates.Count == 0 && ContactLinks.Count == 0;
}

/// <summary>Issue テンプレートの解析と、フォームの入力から本文を組み立てる処理 (GitHub と同じ形式)。</summary>
public static class IssueTemplateParser
{
    private static readonly IDeserializer Yaml = new DeserializerBuilder().Build();

    private static object? Load(string yaml)
    {
        try { return Yaml.Deserialize<object>(yaml); }
        catch (YamlDotNet.Core.YamlException) { return null; }
    }

    private static object? Get(object? map, string key) =>
        map is Dictionary<object, object> d && d.TryGetValue(key, out var v) ? v : null;

    private static string Str(object? v) => v switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        _ => v.ToString() ?? "",
    };

    /// <summary>labels / assignees は「a, b」の文字列でも配列でもよい。</summary>
    private static List<string> StrList(object? v) => v switch
    {
        List<object> l => l.Select(Str).Where(s => s.Length > 0).ToList(),
        string s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        _ => new(),
    };

    private static bool Bool(object? v) => v is bool b ? b : Str(v).Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Markdown テンプレート: 先頭の --- で囲まれた前付け (YAML) と本文。</summary>
    public static IssueTemplate? ParseMarkdown(string fileName, string text)
    {
        text = text.Replace("\r\n", "\n");
        object? front = null;
        var body = text;
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            int end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                front = Load(text[4..end]);
                int after = text.IndexOf('\n', end + 4);
                body = after < 0 ? "" : text[(after + 1)..];
            }
        }
        var name = Str(Get(front, "name"));
        return new IssueTemplate
        {
            FileName = fileName,
            Name = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(fileName),
            About = Str(Get(front, "about")),
            Title = Str(Get(front, "title")),
            Labels = StrList(Get(front, "labels")),
            Assignees = StrList(Get(front, "assignees")),
            Body = body.TrimStart('\n'),
        };
    }

    /// <summary>Issue フォーム (.yml)。読めない場合は null。</summary>
    public static IssueTemplate? ParseForm(string fileName, string yaml)
    {
        var root = Load(yaml);
        if (root is not Dictionary<object, object> || Get(root, "body") is not List<object> body) return null;
        var fields = new List<IssueFormField>();
        foreach (var item in body)
        {
            var type = Str(Get(item, "type"));
            var attr = Get(item, "attributes");
            var required = Bool(Get(Get(item, "validations"), "required"));
            var options = Get(attr, "options") as List<object> ?? new();
            fields.Add(new IssueFormField
            {
                Type = type,
                Id = Str(Get(item, "id")) is { Length: > 0 } id ? id : null,
                Label = Str(Get(attr, "label")),
                Description = Str(Get(attr, "description")) is { Length: > 0 } desc ? desc : null,
                Placeholder = Str(Get(attr, "placeholder")) is { Length: > 0 } ph ? ph : null,
                Value = Str(Get(attr, "value")) is { Length: > 0 } val ? val : null,
                Render = Str(Get(attr, "render")) is { Length: > 0 } r ? r : null,
                Required = required,
                Multiple = Bool(Get(attr, "multiple")),
                Default = int.TryParse(Str(Get(attr, "default")), out var def) ? def : null,
                Options = type == "dropdown" ? options.Select(Str).ToList() : new(),
                Checks = type == "checkboxes"
                    ? options.Select(o => (Str(Get(o, "label")), Bool(Get(Get(o, "validations"), "required")) || Bool(Get(o, "required")))).ToList()
                    : new(),
            });
        }
        var name = Str(Get(root, "name"));
        return new IssueTemplate
        {
            FileName = fileName,
            Name = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(fileName),
            About = Str(Get(root, "description")),
            Title = Str(Get(root, "title")),
            Labels = StrList(Get(root, "labels")),
            Assignees = StrList(Get(root, "assignees")),
            Form = fields,
        };
    }

    /// <summary>config.yml: blank_issues_enabled と contact_links。</summary>
    public static (bool BlankEnabled, List<IssueContactLink> Links) ParseConfig(string yaml)
    {
        var root = Load(yaml);
        var blank = Get(root, "blank_issues_enabled") is { } b ? Bool(b) : true;
        var links = (Get(root, "contact_links") as List<object> ?? new())
            .Select(l => new IssueContactLink(Str(Get(l, "name")), Str(Get(l, "url")), Str(Get(l, "about"))))
            .Where(l => l.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)).ToList();
        return (blank, links);
    }

    /// <summary>
    /// フォームの入力から Issue の本文を作る (GitHub と同じ形式)。
    /// 各項目は「### ラベル」+ 値、未入力は _No response_、チェックボックスはタスクリスト、render 指定はコードブロック。
    /// values: 項目の添字 → 入力 (input / textarea / dropdown は文字列、checkboxes は選択状態の配列)。
    /// </summary>
    public static string ComposeBody(IReadOnlyList<IssueFormField> fields, IReadOnlyDictionary<int, object> values)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            if (f.Type == "markdown") continue;   // 説明文は本文に入らない
            sb.Append("### ").Append(f.Label).Append("\n\n");
            var v = values.GetValueOrDefault(i);
            switch (f.Type)
            {
                case "checkboxes":
                    var states = v as IReadOnlyList<bool> ?? Array.Empty<bool>();
                    for (int k = 0; k < f.Checks.Count; k++)
                        sb.Append(k < states.Count && states[k] ? "- [x] " : "- [ ] ").Append(f.Checks[k].Label).Append('\n');
                    break;
                default:
                    var text = (v as string ?? "").TrimEnd();
                    if (text.Trim().Length == 0) sb.Append("_No response_\n");
                    else if (f.Type == "textarea" && f.Render != null) sb.Append("```").Append(f.Render).Append('\n').Append(text).Append("\n```\n");
                    else sb.Append(text).Append('\n');
                    break;
            }
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>必須項目の確認。問題があれば説明を返す。</summary>
    public static string? Validate(IReadOnlyList<IssueFormField> fields, IReadOnlyDictionary<int, object> values)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            var v = values.GetValueOrDefault(i);
            if (f.Type == "checkboxes")
            {
                var states = v as IReadOnlyList<bool> ?? Array.Empty<bool>();
                for (int k = 0; k < f.Checks.Count; k++)
                    if (f.Checks[k].Required && !(k < states.Count && states[k]))
                        return L($"「{f.Label}」の「{f.Checks[k].Label}」にチェックを入れてください。");
            }
            else if (f.Required && f.Type != "markdown" && string.IsNullOrWhiteSpace(v as string))
                return L($"「{f.Label}」は必須です。");
        }
        return null;
    }
}
