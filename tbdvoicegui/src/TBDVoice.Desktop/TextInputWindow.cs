using System.Windows;
using System.Windows.Controls;

namespace TBDVoice.Desktop;

public sealed class TextInputWindow : Window
{
    private readonly TextBox _input;
    public string Value => _input.Text.Trim();
    public TextInputWindow(string title, string label, string value)
    {
        Title = title; Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(28) }; panel.Children.Add(new TextBlock { Text = label });
        _input = new TextBox { Text = value }; panel.Children.Add(_input);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true }; var save = new Button { Content = "保存", IsDefault = true, Style = (Style)Application.Current.FindResource("Primary") };
        save.Click += (_, _) => DialogResult = true; actions.Children.Add(cancel); actions.Children.Add(save); panel.Children.Add(actions); Content = panel;
    }
}
