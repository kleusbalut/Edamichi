using System.Windows.Controls;

namespace Edamichi.Views;

/// <summary>ファイルの右クリックメニューに「VS Code で開く」などを足す (インストールされているエディタだけ)。</summary>
public static class EditorMenu
{
    /// <param name="root">リポジトリのルート (「(フォルダ)」で開くフォルダ)。</param>
    /// <param name="fullPath">ファイルの絶対パス。</param>
    public static void Add(ItemsControl menu, string root, string fullPath, Action<Exception>? onError = null)
    {
        foreach (var ed in ExternalEditors.Installed)
        {
            Item(menu, L($"{ed.Name} で開く"), L("このファイルだけを開きます"), () => ed.OpenFile(fullPath), onError);
            Item(menu, L($"{ed.Name} で開く (フォルダ)"), L("リポジトリのフォルダを開き、このファイルを表示します"), () => ed.OpenFolder(root, fullPath), onError);
        }
    }

    private static void Item(ItemsControl menu, string header, string tip, Action run, Action<Exception>? onError)
    {
        var mi = new MenuItem { Header = header, ToolTip = tip };
        mi.Click += (_, _) =>
        {
            try { run(); }
            catch (Exception ex) { onError?.Invoke(ex); }
        };
        menu.Items.Add(mi);
    }
}
