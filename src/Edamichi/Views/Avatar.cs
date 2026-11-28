using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Edamichi.Views;

/// <summary>
/// アカウントの丸いアイコン。まず頭文字 (名前から決まる色) を出し、github.com のアカウントなら
/// GitHub のプロフィール画像を取得して差し替える (%LOCALAPPDATA%\Edamichi\avatars に 1 日キャッシュ)。
/// </summary>
public static class Avatar
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly Dictionary<string, Task<BitmapImage?>> Cache = new();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Edamichi");
        return h;
    }

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0xEF, 0x44, 0x44),
        Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0xEC, 0x48, 0x99), Color.FromRgb(0x14, 0xB8, 0xA6), Color.FromRgb(0x64, 0x74, 0x8B),
    };

    /// <param name="login">null = 未ログイン (人のアイコン)</param>
    /// <param name="ring">リポジトリごとに決めたアカウントのときの縁取り (null = なし)</param>
    public static FrameworkElement Create(string? login, string host, double size, Brush? ring = null)
    {
        var grid = new Grid { Width = size, Height = size };
        if (login == null)
        {
            grid.Children.Add(new Ellipse { Fill = (Brush)Application.Current.FindResource("Bg3") });
            grid.Children.Add(new TextBlock
            {
                Text = char.ConvertFromUtf32(0xE77B),   // Contact
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = size * 0.5,
                Foreground = (Brush)Application.Current.FindResource("TextDim"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            return grid;
        }
        // 名前から色を決める (同じ頭文字でも見分けやすいように、名前全体から)
        uint h = 2166136261;
        foreach (var c in login.ToLowerInvariant()) h = (h ^ c) * 16777619;
        var circle = new Ellipse { Fill = new SolidColorBrush(Palette[(int)(h % (uint)Palette.Length)]) };
        var text = new TextBlock
        {
            Text = login[..1].ToUpperInvariant(),
            FontSize = size * 0.48,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(circle);
        grid.Children.Add(text);
        if (ring != null) grid.Children.Add(new Ellipse { Stroke = ring, StrokeThickness = Math.Max(1.5, size / 14), Margin = new Thickness(-2.5) });
        // テスト時は取得しない (外部に問い合わせない)
        if (host == "github.com" && !App.TestMode) _ = LoadAsync(login, circle, text);
        return grid;
    }

    private static async Task LoadAsync(string login, Ellipse circle, TextBlock text)
    {
        Task<BitmapImage?> t;
        lock (Cache) { if (!Cache.TryGetValue(login, out t!)) Cache[login] = t = FetchAsync(login); }
        var img = await t;
        if (img == null) return;
        circle.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        text.Visibility = Visibility.Collapsed;
    }

    private static async Task<BitmapImage?> FetchAsync(string login)
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Edamichi", "avatars");
            var file = System.IO.Path.Combine(dir, string.Concat(login.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) + ".png");
            byte[] bytes;
            if (File.Exists(file) && DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromDays(1))
                bytes = await File.ReadAllBytesAsync(file);
            else
            {
                bytes = await Http.GetByteArrayAsync($"https://github.com/{Uri.EscapeDataString(login)}.png?size=96");
                Directory.CreateDirectory(dir);
                await File.WriteAllBytesAsync(file, bytes);
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.DecodePixelWidth = 96;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }   // オフラインなど: 頭文字のまま
    }
}
