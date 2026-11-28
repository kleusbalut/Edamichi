using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Text;

namespace Edamichi;

/// <summary>
/// 画面の表示言語 (日本語 / 英語)。文言は日本語で書いて L("…") / L($"…{x}…") で包み、
/// 英語のときは .NET のリソース Localization/Strings.en.resx (名前 = 日本語の文言、値 = 英語) の訳に置き換える。訳がなければ日本語のまま。
/// 既定 (日本語) の Strings.resx は空 (日本語の文言はソースに書いてある)。英語の訳はサテライトアセンブリ (en/Edamichi.Core.resources.dll) に入る。
/// 補間文字列は穴を {0} {1} … にした形 (例: "{0} 件のコミット") を鍵にし、訳でも同じ番号で値を埋める。
/// 言語は起動時に一度だけ決める (切り替えたら再起動)。
/// </summary>
public static class Loc
{
    /// <summary>true: 画面を英語で表示する。</summary>
    public static bool English { get; private set; }

    private static Dictionary<string, string> s_en = new();

    /// <summary>訳がなかった文言 (英語表示のとき。テスト・訳の追加用)。</summary>
    public static readonly HashSet<string> Missing = new();

    /// <summary>"ja" / "en" の言語で初期化する。</summary>
    public static void Init(string? language)
    {
        English = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);
        if (English && s_en.Count == 0) s_en = LoadEnglish();
    }

    /// <summary>OS の表示言語から既定の言語を決める (日本語以外は英語)。</summary>
    public static string DetectLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? "ja" : "en";

    /// <summary>リソース (Localization/Strings*.resx)。</summary>
    public static readonly ResourceManager Resources = new("Edamichi.Localization.Strings", typeof(Loc).Assembly);

    /// <summary>英語の訳をすべて読む (Strings.en.resx。毎回 ResourceManager に問い合わせるより速いので、起動時に表にする)。</summary>
    public static Dictionary<string, string> LoadEnglish()
    {
        var map = new Dictionary<string, string>();
        var set = Resources.GetResourceSet(CultureInfo.GetCultureInfo("en"), createIfNotExists: true, tryParents: false);
        if (set == null) return map;
        foreach (DictionaryEntry e in set)
            if (e.Key is string k && e.Value is string v) map[k] = v;
        return map;
    }

    /// <summary>文言を表示言語に (英語の訳がなければそのまま)。</summary>
    public static string L(string ja)
    {
        if (!English || string.IsNullOrEmpty(ja)) return ja;
        if (s_en.TryGetValue(ja, out var en)) return en;
        lock (Missing) Missing.Add(ja);
        return ja;
    }

    /// <summary>同じ日本語でも場所によって訳を変えたいとき (例: 見出しは複数形)。英語の画面なら en、日本語なら ja。</summary>
    public static string Pick(string ja, string en) => English ? en : ja;

    /// <summary>訳があればそれを、なければ null (Terms.T の置き換えより先に使う)。</summary>
    public static string? Find(string ja) => English && s_en.TryGetValue(ja, out var en) ? en : null;

    /// <summary>補間文字列: L($"{n} 件") → 英語なら訳 "{0} items" に値を埋める。</summary>
    public static string L(LocHandler handler) => handler.ToStringAndClear();

    /// <summary>補間文字列の穴を {0} {1} … にした鍵と、値を集める。</summary>
    [InterpolatedStringHandler]
    public ref struct LocHandler
    {
        private readonly StringBuilder _key;
        private readonly List<object?> _args;

        public LocHandler(int literalLength, int formattedCount)
        {
            _key = new StringBuilder(literalLength + formattedCount * 4);
            _args = new List<object?>(formattedCount);
        }

        public void AppendLiteral(string s) => _key.Append(s.Replace("{", "{{").Replace("}", "}}"));

        public void AppendFormatted<T>(T value, int alignment = 0, string? format = null)
        {
            _key.Append('{').Append(_args.Count);
            if (alignment != 0) _key.Append(',').Append(alignment);
            if (format != null) _key.Append(':').Append(format);
            _key.Append('}');
            _args.Add(value);
        }

        public void AppendFormatted(ReadOnlySpan<char> value, int alignment = 0, string? format = null) =>
            AppendFormatted(value.ToString(), alignment, format);

        public string ToStringAndClear()
        {
            var key = _key.ToString();
            var template = key;
            if (English)
            {
                if (s_en.TryGetValue(key, out var en)) template = en;
                else lock (Missing) Missing.Add(key);
            }
            var args = _args.ToArray();
            try { return string.Format(CultureInfo.CurrentCulture, template, args); }
            catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, key, args); }
        }
    }

    /// <summary>テスト用: 訳がなかった文言をファイルに書き出す。</summary>
    public static void WriteMissing(string path)
    {
        lock (Missing) File.WriteAllLines(path, Missing.OrderBy(s => s), Encoding.UTF8);
    }
}
