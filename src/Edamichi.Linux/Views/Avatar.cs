using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Edamichi.Linux.Views;

/// <summary>
/// アカウントの丸いアイコン。まず頭文字 (名前から決まる色) を出し、github.com のアカウントなら
/// プロフィール画像を取得して差し替える (1 日キャッシュ)。Windows 版の Avatar と同じ。
/// </summary>
public static class Avatar
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly Dictionary<string, Task<Bitmap?>> Cache = new();
    private static readonly string[] Colors = { "#3B82F6", "#10B981", "#F59E0B", "#EF4444", "#8B5CF6", "#EC4899", "#14B8A6", "#64748B" };

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Edamichi");
        return h;
    }

    /// <param name="login">null = 未ログイン (人のアイコン)</param>
    /// <param name="ring">縁取り (リポジトリごとに決めたアカウントのとき)</param>
    public static Control Create(string? login, string host, double size, IBrush? ring = null)
    {
        var panel = new Panel { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (login == null)
        {
            panel.Children.Add(new Ellipse { Fill = Palette.Bg3 });
            panel.Children.Add(Icons.Create("person", size * 0.55, Palette.TextDim));
            return panel;
        }
        // 同じ頭文字でも見分けやすいように、名前全体から色を決める
        uint h = 2166136261;
        foreach (var c in login.ToLowerInvariant()) h = (h ^ c) * 16777619;
        var circle = new Ellipse { Fill = Palette.Of(Colors[h % (uint)Colors.Length]) };
        var text = new TextBlock
        {
            Text = login[..1].ToUpperInvariant(), FontSize = size * 0.48, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(circle);
        panel.Children.Add(text);
        if (ring != null) panel.Children.Add(new Ellipse { Stroke = ring, StrokeThickness = Math.Max(1.5, size / 14), Margin = new Thickness(-2.5) });
        if (host == "github.com" && !AppEnv.TestMode) _ = LoadAsync(login, circle, text);   // テストでは外部に問い合わせない
        return panel;
    }

    private static async Task LoadAsync(string login, Ellipse circle, TextBlock text)
    {
        if (!Cache.TryGetValue(login, out var t)) Cache[login] = t = FetchAsync(login);
        if (await t is not { } image) return;
        circle.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        text.IsVisible = false;
    }

    private static async Task<Bitmap?> FetchAsync(string login)
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Edamichi", "avatars");
            var file = System.IO.Path.Combine(dir, string.Concat(login.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) + ".png");
            if (!File.Exists(file) || DateTime.Now - File.GetLastWriteTime(file) > TimeSpan.FromDays(1))
            {
                var bytes = await Http.GetByteArrayAsync($"https://github.com/{Uri.EscapeDataString(login)}.png?size=96");
                Directory.CreateDirectory(dir);
                await File.WriteAllBytesAsync(file, bytes);
            }
            return new Bitmap(file);
        }
        catch { return null; }   // オフラインなど: 頭文字のまま
    }
}
