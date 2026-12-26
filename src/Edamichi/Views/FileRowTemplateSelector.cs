using System.Windows;
using System.Windows.Controls;

namespace Edamichi.Views;

/// <summary>ファイルの行とフォルダの行でテンプレートを切り替える。</summary>
public sealed class FileRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? FileTemplate { get; set; }
    public DataTemplate? FolderTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is FolderRow ? FolderTemplate : FileTemplate;
}
