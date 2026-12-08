using TBDVoice.RoleStudio.Services;

namespace TBDVoice.RoleStudio.Views;

public sealed class HomeView : UserControl
{
    public HomeView(RecentProjects recent, Action create, Action open, Action<string> reopen, Action import)
    {
        var columns = new Grid { MaxWidth = 1000, Margin = new Thickness(64, 60, 64, 40), HorizontalAlignment = HorizontalAlignment.Stretch };
        columns.ColumnDefinitions.Add(new() { Width = new GridLength(0.9, GridUnitType.Star) }); columns.ColumnDefinitions.Add(new() { Width = new GridLength(1.15, GridUnitType.Star) });
        var start = new StackPanel { Margin = new Thickness(0, 0, 54, 0) }; columns.Children.Add(start);
        var title = Ui.Text("角色制作器", 32, "#292735"); title.FontWeight = FontWeights.SemiBold; title.Margin = new Thickness(0, 0, 0, 12); start.Children.Add(title);
        start.Children.Add(Ui.Muted("编写设定，整理声音，制作可导入的角色包。", 14));
        var actions = new StackPanel { Margin = new Thickness(0, 36, 0, 0), HorizontalAlignment = HorizontalAlignment.Left }; start.Children.Add(actions);
        foreach (var button in new[] { Ui.Button("创建角色", create, "users-round", true), Ui.Button("打开角色目录", open, "folder-open"), Ui.Button("从 ZIP 导入", import, "upload") })
        { button.Margin = new Thickness(0, 0, 0, 12); button.MinWidth = 210; button.Padding = new Thickness(18, 13, 18, 13); actions.Children.Add(button); }
        var shortcuts = Ui.Muted("Ctrl + N  创建角色\nCtrl + O  打开目录\nCtrl + S  保存全部\nCtrl + Shift + E  导出角色包"); shortcuts.LineHeight = 25; shortcuts.Margin = new Thickness(0, 30, 0, 0); start.Children.Add(shortcuts);
        var right = new DockPanel { Margin = new Thickness(0, 8, 0, 0) }; Grid.SetColumn(right, 1); columns.Children.Add(right);
        var heading = Ui.Text("最近打开", 16, "#393644"); heading.FontWeight = FontWeights.SemiBold; heading.Margin = new Thickness(12, 0, 0, 18); DockPanel.SetDock(heading, Dock.Top); right.Children.Add(heading);
        var entries = recent.List();
        if (entries.Count == 0)
        {
            var empty = new StackPanel { Margin = new Thickness(12, 12, 0, 0) }; empty.Children.Add(Ui.Text("还没有打开过的角色", 14, "#5C5968"));
            var hint = Ui.Muted("创建一个角色，或打开含有 role.json 的文件夹。\n之后可以从这里继续编辑。"); hint.Margin = new Thickness(0, 10, 0, 0); hint.LineHeight = 22; empty.Children.Add(hint); right.Children.Add(empty);
        }
        else
        {
            var list = new StackPanel();
            foreach (var entry in entries)
            {
                var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
                var remove = Ui.Button("", () => { recent.Remove(entry.Directory); list.Children.Remove(row); }, "x"); remove.ToolTip = "从最近记录移除"; DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
                var openButton = Ui.Button("", () => reopen(entry.Directory)); openButton.Background = Brushes.Transparent; openButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var text = new StackPanel(); var name = Ui.Text(entry.Name, 15, "#51446F"); text.Children.Add(name);
                var path = Ui.Muted(entry.Directory); path.TextWrapping = TextWrapping.NoWrap; path.TextTrimming = TextTrimming.CharacterEllipsis; path.Margin = new Thickness(0, 4, 0, 0); path.ToolTip = entry.Directory; text.Children.Add(path);
                openButton.Content = text; row.Children.Add(openButton); list.Children.Add(row);
            }
            right.Children.Add(Ui.Scroll(list));
        }
        Content = Ui.Scroll(columns);
    }
}
