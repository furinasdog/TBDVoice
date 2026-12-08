using System.Windows.Input;
using TBDVoice.Desktop.Controls;

namespace TBDVoice.RoleStudio.Views;

internal static class Ui
{
    public static TextBlock Text(string text, double size = 14, string? color = null) => new()
    { Text = text, FontSize = size, Foreground = color is null ? Brushes.Black : new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), TextWrapping = TextWrapping.Wrap };
    public static TextBlock Muted(string text, double size = 12) => Text(text, size, "#72707E");
    public static Button Button(string text, Action action, string? icon = null, bool primary = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null) content.Children.Add(new Icon { Kind = icon, Margin = new Thickness(0, 0, string.IsNullOrEmpty(text) ? 0 : 8, 0) });
        if (text.Length > 0) content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, Style = (Style)Application.Current.FindResource(primary ? "CompactPrimary" : "Compact") };
        button.Click += (_, _) => action(); return button;
    }
    public static TextBox Input(string text = "", bool multiline = false, int lines = 4)
    {
        return new TextBox { Text = text, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? lines * 24 : 42, VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Visible : ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, Margin = new Thickness(0, 6, 0, 18) };
    }
    public static void Field(Panel parent, string title, FrameworkElement input, string? detail = null)
    {
        parent.Children.Add(Text(title, 13, "#393644"));
        if (detail is not null) { var hint = Muted(detail); hint.Margin = new Thickness(0, 4, 0, 0); parent.Children.Add(hint); }
        parent.Children.Add(input);
    }
    public static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    public static Border Line(UIElement content, Thickness? padding = null, string background = "#FFFFFF") => new()
    { Child = content, Padding = padding ?? new Thickness(0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(background)), BorderBrush = new SolidColorBrush(Color.FromRgb(224, 223, 230)), BorderThickness = new Thickness(0, 0, 0, 1) };
    public static DockPanel Toolbar(params UIElement[] children)
    {
        var dock = new DockPanel { LastChildFill = false, Margin = new Thickness(16, 8, 10, 8) };
        foreach (var child in children) dock.Children.Add(child); return dock;
    }
    public static void Error(Window? owner, string message) => Message(owner, "操作未完成", message);
    public static void Message(Window? owner, string title, string message)
    {
        var dialog = Dialog(owner, title, message); var close = Button("关闭", () => dialog.DialogResult = true, primary: true);
        ((StackPanel)((DockPanel)dialog.Content).Children[0]).Children.Add(close); dialog.ShowDialog();
    }
    public static bool? SaveQuestion(Window owner, string name)
    {
        var dialog = Dialog(owner, "保存更改", $"“{name}”有未保存的更改。离开前是否保存？"); bool? answer = null;
        var buttons = (StackPanel)((DockPanel)dialog.Content).Children[0];
        buttons.Children.Add(Button("取消", () => { answer = null; dialog.Close(); }));
        buttons.Children.Add(Button("放弃更改", () => { answer = false; dialog.Close(); }));
        buttons.Children.Add(Button("保存", () => { answer = true; dialog.Close(); }, primary: true));
        dialog.ShowDialog(); return answer;
    }
    public static bool DiscardQuestion(Window owner)
    {
        var dialog = Dialog(owner, "放弃创建角色", "已填写的内容还未保存。确定离开创建向导？"); var discard = false;
        var buttons = (StackPanel)((DockPanel)dialog.Content).Children[0];
        buttons.Children.Add(Button("继续创建", () => dialog.Close()));
        buttons.Children.Add(Button("放弃创建", () => { discard = true; dialog.Close(); }, primary: true));
        dialog.ShowDialog(); return discard;
    }
    private static Window Dialog(Window? owner, string title, string message)
    {
        var dialog = new Window { Title = title, Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = owner, WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var dock = new DockPanel { Margin = new Thickness(26) }; var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); dock.Children.Add(buttons); dock.Children.Add(Text(message)); dialog.Content = dock;
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); }; return dialog;
    }
}
