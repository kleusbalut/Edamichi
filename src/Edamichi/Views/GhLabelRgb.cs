using System.Globalization;

namespace Edamichi.Views;

/// <summary>ラベルの色の計算 (画面に依存しない部分)。見せ方は GitHub と同じ: ライトは色をそのまま背景に、ダークは薄く敷いて文字を明るくする。</summary>
public static class GhLabelRgb
{
    public static (byte R, byte G, byte B) Parse(string? hex) =>
        int.TryParse((hex ?? "").TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) && hex!.TrimStart('#').Length == 6
            ? ((byte)(v >> 16), (byte)(v >> 8), (byte)v) : ((byte)0x88, (byte)0x88, (byte)0x88);

    private static double Luminance((byte R, byte G, byte B) c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    /// <summary>背景の上で読める文字の色。</summary>
    public static (byte R, byte G, byte B) Foreground(string? hex, bool dark)
    {
        var c = Parse(hex);
        if (!dark) return Luminance(c) > 0.55 ? ((byte)0x1F, (byte)0x23, (byte)0x28) : ((byte)255, (byte)255, (byte)255);
        // ダーク: 暗い色は明るくして、背景の上でも読めるようにする
        double t = Math.Clamp(0.72 - Luminance(c), 0, 0.72);
        byte Mix(byte v) => (byte)(v + (255 - v) * t);
        return (Mix(c.R), Mix(c.G), Mix(c.B));
    }
}
