using System.Windows;
using System.Windows.Controls;

namespace Edamichi.Views;

/// <summary>
/// 「フォルダ/ファイル名」を横に並べるパネル。幅が足りないときは前 (フォルダ) を省略 (…) し、ファイル名は必ず全部見せる。
/// 子要素: [0] = フォルダ (TextTrimming 付きの TextBlock)、[1] = ファイル名。
/// </summary>
public sealed class PathPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count < 2) return default;
        var prefix = InternalChildren[0];
        var name = InternalChildren[1];
        name.Measure(new Size(double.PositiveInfinity, available.Height));
        var rest = double.IsInfinity(available.Width) ? double.PositiveInfinity : Math.Max(0, available.Width - name.DesiredSize.Width);
        prefix.Measure(new Size(rest, available.Height));
        var width = prefix.DesiredSize.Width + name.DesiredSize.Width;
        return new Size(double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width),
                        Math.Max(prefix.DesiredSize.Height, name.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count < 2) return final;
        var prefix = InternalChildren[0];
        var name = InternalChildren[1];
        var nameW = name.DesiredSize.Width;
        var preW = Math.Min(prefix.DesiredSize.Width, Math.Max(0, final.Width - nameW));
        prefix.Arrange(new Rect(0, 0, preW, final.Height));
        name.Arrange(new Rect(preW, 0, Math.Min(nameW, final.Width), final.Height));
        return final;
    }
}
