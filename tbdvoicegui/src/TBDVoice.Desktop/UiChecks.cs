using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TBDVoice.Core;
using TBDVoice.Desktop.Services;

namespace TBDVoice.Desktop;

internal static class UiChecks
{
    public static int Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var report = new StringBuilder(); var failed = 0;
        void Check(bool condition, string message)
        { report.AppendLine((condition ? "PASS " : "FAIL ") + message); if (!condition) failed++; }
        foreach (var key in new object[] { typeof(Button), "Primary" })
        {
            var button = new Button { Content = "保存", Style = (Style)Application.Current.FindResource(key) };
            var neighbour = new Button { Content = "取消" };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(button); panel.Children.Add(neighbour); Layout(panel, 500, 80);
            var before = neighbour.TranslatePoint(new Point(), panel).X;
            var contentBefore = Descendants(button).OfType<ContentPresenter>().First().TranslatePoint(new Point(), panel);
            // Apply the exact setters from the live template's focus branch without taking desktop focus.
            foreach (var trigger in button.Template.Triggers.OfType<Trigger>().Where(t => t.Property == UIElement.IsKeyboardFocusedProperty && Equals(t.Value, true)))
                foreach (var setter in trigger.Setters.OfType<Setter>())
                {
                    var target = setter.TargetName is { Length: > 0 } name ? button.Template.FindName(name, button) as DependencyObject : button;
                    target?.SetValue(setter.Property, setter.Value);
                }
            Layout(panel, 500, 80);
            var delta = neighbour.TranslatePoint(new Point(), panel).X - before;
            var contentAfter = Descendants(button).OfType<ContentPresenter>().First().TranslatePoint(new Point(), panel);
            Check(Math.Abs(delta) < .01 && (contentAfter - contentBefore).Length < .01,
                $"{key} focus layout: neighbour delta={delta:F2}, content delta={(contentAfter - contentBefore).Length:F2}");
            var transitions = button.Template.Triggers.OfType<Trigger>()
                .SelectMany(t => t.EnterActions.OfType<BeginStoryboard>()).Select(x => x.Storyboard).ToArray();
            Check(transitions.Length >= 2 && transitions.SelectMany(x => x.Children).OfType<DoubleAnimation>().All(x =>
                x.EasingFunction is CubicEase && Storyboard.GetTargetProperty(x).Path == "Opacity"),
                $"{key} pointer and press transitions use easing on opacity only");
            if (SystemParameters.ClientAreaAnimation)
            {
                var hover = transitions.First(); hover.Begin(button, button.Template, HandoffBehavior.SnapshotAndReplace, true);
                hover.SeekAlignedToLastTick(button, TimeSpan.FromMilliseconds(70), TimeSeekOrigin.BeginTime);
                Layout(panel, 500, 80);
                var opacity = ((Border)button.Template.FindName("HoverLayer", button)).Opacity;
                Check(opacity > .025 && opacity < .05 && Math.Abs(neighbour.TranslatePoint(new Point(), panel).X - before) < .01,
                    $"{key} halfway hover is eased without layout shift: opacity={opacity:F4}");
                hover.Remove(button);
            }
        }
        var role = new RoleLibrary(Path.Combine(AppContext.BaseDirectory, "roles")).List().First();
        foreach (var width in new[] { 740, 1060 })
        {
            var main = new MainWindow(role);
            Check(main.FontSize == 14 && Controls.Motion.GetWindowEntrance(main), $"main window at width {width} uses the shared typography and entrance behavior");
            var root = Detach(main);
            Layout(root, width, 540);
            var scroll = (ScrollViewer)main.FindName("ConversationScroll");
            var list = (ItemsControl)main.FindName("MessageList");
            var viewport = scroll.ViewportWidth; var left = list.TranslatePoint(new Point(), root).X;
            var messages = (ObservableCollection<ConversationMessage>)list.ItemsSource;
            for (var i = 0; i < 30; i++) messages.Add(new("你", "这是用于检查滚动布局的长对话内容。", true));
            Layout(root, width, 540);
            Check(scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Visible && Math.Abs(scroll.ViewportWidth - viewport) < .01 &&
                Math.Abs(list.TranslatePoint(new Point(), root).X - left) < .01,
                $"conversation overflow at width {width}: viewport delta={scroll.ViewportWidth - viewport:F2}, left delta={list.TranslatePoint(new Point(), root).X - left:F2}");
            var input = (TextBox)main.FindName("MessageInput");
            var inputLeft = input.TranslatePoint(new Point(), root).X; var inputWidth = input.ActualWidth;
            main.SetMicrophoneState(true); Layout(root, width, 540);
            Check(Math.Abs(input.TranslatePoint(new Point(), root).X - inputLeft) < .01 && Math.Abs(input.ActualWidth - inputWidth) < .01,
                $"microphone state at width {width} does not move or resize input");
            input.Text = string.Join('\n', Enumerable.Repeat("多行输入滚动检查", 40));
            Layout(root, width, 540); input.ScrollToEnd(); Layout(root, width, 540);
            var inputScroll = (ScrollViewer)input.Template.FindName("PART_ContentHost", input);
            Check(input.VerticalScrollBarVisibility == ScrollBarVisibility.Hidden && inputScroll.ComputedVerticalScrollBarVisibility == Visibility.Collapsed &&
                inputScroll.ScrollableHeight > 0 && inputScroll.VerticalOffset > 0,
                $"input scrollbar hidden at width {width} while long text remains scrollable: offset={inputScroll.VerticalOffset:F2}");
            Check(((Button)main.FindName("MicButton")).ActualHeight == 44 && ((Button)main.FindName("StopButton")).ActualHeight == 44,
                $"composer actions at width {width} retain their height for multiline input");
            input.Clear(); main.BeginSpeechInput(); main.ApplySpeechPreview("今天"); main.ApplySpeechPreview("今天聊什么");
            Check(input.Text == "今天聊什么" && main.FindName("LiveTranscriptBorder") is null, $"ASR at width {width} updates the composer with no separate speech panel");
            main.ApplySpeechPreview("");
            Check(input.Text == "今天聊什么" && main.CompleteSpeechInput("今天聊什么？") == "今天聊什么？", "empty preview does not erase speech and final text replaces the cumulative preview");
            input.Text = "我想问"; main.BeginSpeechInput(); main.ApplySpeechPreview("天气");
            Check(input.Text == "我想问 天气", "speech preserves an existing typed prefix");
            input.Text = "手动修改后的消息"; main.ApplySpeechPreview("今天的天气");
            Check(input.Text == "手动修改后的消息" && main.CompleteSpeechInput("今天的天气怎么样") is null, "manual editing freezes ASR replacement and prevents automatic sending");
        }
        var draft = new VoiceInputDraft(); draft.Begin(""); draft.Preview("你好"); draft.Suppress();
        Check(draft.Preview("你好呀") is null && draft.Commit("你好呀") is null, "manual send suppresses late previews and duplicate final sending");
        draft.Begin(""); Check(draft.Commit("下一句话") == "下一句话", "the next speech segment starts a fresh composer draft");
        var setup = new SetupWindow(new SettingsStore(Path.Combine(directory, "isolated-profile")), new RoleLibrary(Path.Combine(AppContext.BaseDirectory, "roles")),
            new AppSettings { WorkspaceUrl = "https://example.cn-beijing.maas.aliyuncs.com" }, "sk-ui-check-only", false);
        var setupRoot = Detach(setup); Layout(setupRoot, 700, 820);
        Check(setup.FontSize == 14 && Controls.Motion.GetWindowEntrance(setup), "settings window uses the shared typography and entrance behavior");
        Check(setup.FindName("TtsModelInput") is ComboBox, "TTS model is a dropdown");
        var microphone = (ComboBox)setup.FindName("MicInput"); microphone.ApplyTemplate();
        Check(Descendants(microphone).OfType<FrameworkElement>().Any(x => x.Name == "FieldChrome"), "device dropdown uses the application field template");
        var tts = (ComboBox)setup.FindName("TtsModelInput");
        tts.SelectedItem = "cosyvoice-v3-plus";
        Check(setup.ReadSettings().TtsModel == "cosyvoice-v3-plus", "selected TTS model reaches saved settings");
        var acceleration = (ComboBox)setup.FindName("AsrExecutionInput");
        acceleration.SelectedValue = TBDVoice.Core.Speech.AsrExecutionMode.Cuda;
        Check(setup.ReadSettings().AsrExecution == TBDVoice.Core.Speech.AsrExecutionMode.Cuda, "selected CUDA acceleration reaches saved settings");
        var custom = new SetupWindow(new SettingsStore(Path.Combine(directory, "custom-profile")), new RoleLibrary(Path.Combine(AppContext.BaseDirectory, "roles")),
            new AppSettings { WorkspaceUrl = "https://example.cn-beijing.maas.aliyuncs.com", TtsModel = "existing-custom-model" }, "sk-ui-check-only", false);
        Check(custom.ReadSettings().TtsModel == "existing-custom-model", "existing custom TTS model is preserved");
        string[] icons = ["message-square-plus", "users-round", "audio-lines", "settings-2", "mic", "mic-off", "square", "send", "folder-open", "plug-zap", "arrow-right", "check", "download", "upload", "messages-square"];
        Check(icons.All(name => Application.Current.TryFindResource("Lucide." + name) is Geometry geometry && !geometry.Bounds.IsEmpty &&
            geometry.Bounds.Left >= 0 && geometry.Bounds.Top >= 0 && geometry.Bounds.Right <= 24 && geometry.Bounds.Bottom <= 24),
            "all action icons have non-empty Lucide geometry within their 24-unit view box");
        var roles = new RolesWindow(new RoleLibrary(Path.Combine(AppContext.BaseDirectory, "roles")), role.Manifest.Id);
        Check(roles.FontSize == 14 && Controls.Motion.GetWindowEntrance(roles), "role window uses the shared typography and entrance behavior");
        foreach (var control in new Control[] { new TextBox { Text = "设置" }, new PasswordBox(), new ComboBox { ItemsSource = new[] { "模型" }, SelectedIndex = 0 }, new CheckBox { Content = "朗读角色回复" } })
        {
            var next = new Button { Content = "后续控件" }; var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(control); panel.Children.Add(next); Layout(panel, 600, 100);
            var before = next.TranslatePoint(new Point(), panel).X;
            foreach (var trigger in control.Template.Triggers.OfType<Trigger>().Where(t => (t.Property == UIElement.IsKeyboardFocusedProperty || t.Property == UIElement.IsKeyboardFocusWithinProperty) && Equals(t.Value, true)))
                foreach (var setter in trigger.Setters.OfType<Setter>())
                {
                    var target = setter.TargetName is { Length: > 0 } name ? control.Template.FindName(name, control) as DependencyObject : control;
                    target?.SetValue(setter.Property, setter.Value);
                }
            Layout(panel, 600, 100);
            Check(Math.Abs(next.TranslatePoint(new Point(), panel).X - before) < .01, control.GetType().Name + " focus does not shift adjacent controls");
        }
        File.WriteAllText(Path.Combine(directory, "ui-checks.txt"), report.ToString());
        return failed;
    }
    internal static Border Detach(Window window)
    {
        var content = (FrameworkElement)window.Content; window.Content = null;
        var root = new Border { Background = window.Background, Child = content };
        System.Windows.Documents.TextElement.SetFontFamily(root, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(root, window.FontSize);
        return root;
    }
    internal static void Layout(FrameworkElement root, double width, double height)
    { root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout(); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
