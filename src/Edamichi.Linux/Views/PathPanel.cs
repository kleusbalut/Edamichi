using Avalonia;
using Avalonia.Controls;

namespace Edamichi.Linux.Views;

/// <summary>
/// 「フォルダ/ファイル名」を横に並べるパネル (Windows 版の PathPanel と同じ)。幅が足りないときは前 (フォルダ) を省略し、ファイル名は必ず全部見せる。
/// 子要素: [0] = フォルダ (TextTrimming 付きの TextBlock)、[1] = ファイル名。
/// </summary>
public sealed class PathPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        var (prefix, name) = (Children[0], Children[1]);
        name.Measure(new Size(double.PositiveInfinity, available.Height));
        prefix.Measure(new Size(Math.Max(0, available.Width - name.DesiredSize.Width), available.Height));
        return new Size(Math.Min(prefix.DesiredSize.Width + name.DesiredSize.Width, available.Width), Math.Max(prefix.DesiredSize.Height, name.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (prefix, name) = (Children[0], Children[1]);
        var nameW = name.DesiredSize.Width;
        var preW = Math.Min(prefix.DesiredSize.Width, Math.Max(0, final.Width - nameW));
        prefix.Arrange(new Rect(0, 0, preW, final.Height));
        name.Arrange(new Rect(preW, 0, Math.Min(nameW, final.Width), final.Height));
        return final;
    }
}
