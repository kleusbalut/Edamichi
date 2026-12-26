using System.Text;

namespace Edamichi.Views;

/// <summary>ファイルの中身を表示するための判定と変換 (画面に依存しない部分)。</summary>
public static class FileText
{
    public static string FormatSize(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024.0:0.#} MB";

    /// <summary>NUL を含むものはバイナリとみなす (git と同じく先頭 8000 バイトを見る)。</summary>
    public static bool LooksBinary(byte[] bytes) => bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>UTF-8 (BOM あり / なし) として読み、読めなければ Shift-JIS。</summary>
    public static (string Text, string Encoding) Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8 (BOM)");
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16");
        try { return (StrictUtf8.GetString(bytes), "UTF-8"); }
        catch (DecoderFallbackException) { return (Encoding.GetEncoding(932).GetString(bytes), "Shift-JIS"); }
    }

    public static bool IsImage(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".webp" or ".tif" or ".tiff";
}
