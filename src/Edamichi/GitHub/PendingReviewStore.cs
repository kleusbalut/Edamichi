using System.Text.Json;

namespace Edamichi.GitHub;

/// <summary>
/// まだ送信していないレビューの行コメントを設定フォルダ (%APPDATA%\Edamichi\pending-reviews.json) に保存する。
/// Edamichi を閉じても残り、次に同じプルリクエストを開いたときに続きから書ける。
/// キーは「ホスト/オーナー/リポジトリ#番号」。
/// </summary>
public sealed class PendingReviewStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private Dictionary<string, List<PendingReviewComment>> _data;

    public PendingReviewStore(string path)
    {
        _path = path;
        _data = Read(path);
    }

    /// <summary>アプリで共有する 1 つ (テスト時は一時フォルダに置き、本物の設定を汚さない)。</summary>
    public static PendingReviewStore Shared => _shared ??= new PendingReviewStore(DefaultPath);
    private static PendingReviewStore? _shared;

    public static string DefaultPath => AppEnv.TestMode
        ? Path.Combine(Path.GetTempPath(), "Edamichi-test", "pending-reviews.json")
        : Path.Combine(Settings.Dir, "pending-reviews.json");

    public static string Key(GitHubRepoRef repo, int number) => $"{repo.Host}/{repo.FullName}#{number}".ToLowerInvariant();

    /// <summary>その PR の未送信コメント (変更したら <see cref="Save"/> を呼ぶ)。</summary>
    public List<PendingReviewComment> Get(string key) =>
        _data.TryGetValue(key, out var l) ? l : _data[key] = new();

    /// <summary>件数だけを見る (空の項目を作らない)。</summary>
    public int Count(string key) => _data.TryGetValue(key, out var l) ? l.Count : 0;

    public void Remove(string key)
    {
        if (_data.Remove(key)) Save();
    }

    public int CountAll => _data.Values.Sum(l => l.Count);

    public void Save()
    {
        try
        {
            foreach (var k in _data.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList()) _data.Remove(k);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            if (_data.Count == 0) { if (File.Exists(_path)) File.Delete(_path); return; }
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_data, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* 保存できなくても、開いている間は使える */ }
    }

    /// <summary>ファイルから読み直す (別のタブ・ウィンドウでの変更を取り込む)。</summary>
    public void Reload() => _data = Read(_path);

    private static Dictionary<string, List<PendingReviewComment>> Read(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, List<PendingReviewComment>>>(File.ReadAllText(path)) ?? new();
        }
        catch { }
        return new();
    }
}
