using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TBDVoice.Core;
using TBDVoice.Desktop.Services;

namespace TBDVoice.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args.FirstOrDefault() is "--verify-release" or "--verify-release-cuda")
        {
            var path = Path.GetFullPath(e.Args[1]); Directory.CreateDirectory(path);
            try { await ReleaseChecks.RunAsync(path, e.Args[0] == "--verify-release-cuda", e.Args.Length > 2 ? e.Args[2] : null); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(path, "release-checks.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        if (e.Args.FirstOrDefault() == "--verify-ui")
        {
            var directory = Path.GetFullPath(e.Args[1]); Directory.CreateDirectory(directory);
            try { Shutdown(UiChecks.Run(directory) == 0 ? 0 : 1); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(directory, "ui-checks.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        if (e.Args.FirstOrDefault() is "--verify-local" or "--verify-cuda")
        {
            var path = Path.GetFullPath(e.Args[1]); Directory.CreateDirectory(path);
            try { await DesktopChecks.RunAsync(path, e.Args[0] == "--verify-cuda"); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(path, "desktop-checks.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        if (e.Args.FirstOrDefault() == "--render-preview")
        {
            var output = Path.GetFullPath(e.Args[1]);
            Directory.CreateDirectory(output);
            var library = new RoleLibrary(Path.Combine(AppContext.BaseDirectory, "roles"));
            foreach (var role in library.List())
            {
                var window = new MainWindow(role);
                SavePreview(window, Path.Combine(output, role.Manifest.Id + ".png"), 1060, 760);
            }
            var sampleRole = library.List().First();
            var composer = new MainWindow(sampleRole);
            composer.MessageInput.Text = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"第 {i} 行：这是一条多行消息，用于检查输入框滚动。"));
            SavePreview(composer, Path.Combine(output, "composer-overflow.png"), 1060, 760, () => composer.MessageInput.ScrollToEnd());
            var compact = new MainWindow(sampleRole);
            compact.SetMicrophoneState(true); compact.BeginSpeechInput();
            compact.ApplySpeechPreview("今天有什么安排？我们一起聊聊吧。");
            SavePreview(compact, Path.Combine(output, "compact-voice.png"), 740, 540);
            var setup = new SetupWindow(new SettingsStore(Path.Combine(output, "isolated-user")), library, null, "", true);
            SavePreview(setup, Path.Combine(output, "oobe.png"), 700, 820);
            var settings = new SetupWindow(new SettingsStore(Path.Combine(output, "isolated-settings")), library,
                new AppSettings { WorkspaceUrl = "https://example.cn-beijing.maas.aliyuncs.com", ModelDirectory = SettingsStore.FindModels() }, "", false);
            settings.ModelsExpander.IsExpanded = true;
            SavePreview(settings, Path.Combine(output, "settings.png"), 700, 820, () =>
            {
                var top = settings.ChatModelInput.TranslatePoint(new Point(), (UIElement)settings.SettingsScroll.Content).Y;
                settings.SettingsScroll.ScrollToVerticalOffset(Math.Max(0, top - 24));
            });
            var popup = (System.Windows.Controls.Primitives.Popup)settings.TtsModelInput.Template.FindName("PART_Popup", settings.TtsModelInput);
            var dropdown = (FrameworkElement)popup.Child;
            var popupWidth = settings.TtsModelInput.ActualWidth;
            dropdown.Measure(new Size(popupWidth, double.PositiveInfinity));
            dropdown.Arrange(new Rect(0, 0, popupWidth, dropdown.DesiredSize.Height)); dropdown.UpdateLayout();
            SaveVisual(dropdown, Path.Combine(output, "tts-dropdown.png"), (int)Math.Ceiling(popupWidth), (int)Math.Ceiling(dropdown.ActualHeight));
            SavePreview(new RolesWindow(library, "bronya"), Path.Combine(output, "roles.png"), 760, 640);
            Shutdown(); return;
        }
        try
        {
            var store = new SettingsStore(); var settings = store.Load(); var key = store.ReadKey();
            var library = store.InstallRoles();
            if (settings is null || key.Length == 0)
            {
                var setup = new SetupWindow(store, library, settings, key, true);
                if (setup.ShowDialog() != true) { Shutdown(); return; }
                settings = setup.Result!; key = setup.ApiKey;
            }
            var window = new MainWindow(store, library, settings, key); MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose; window.Show();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Security.Cryptography.CryptographicException or InvalidDataException or System.Text.Json.JsonException)
        { MessageBox.Show("无法打开配置或角色资源：" + ex.Message, "TBDVoice", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(); }
    }
    private static void SavePreview(Window window, string path, int width, int height, Action? afterLayout = null)
    {
        var content = (FrameworkElement)window.Content; window.Content = null;
        var root = new System.Windows.Controls.Border { Background = window.Background, Child = content };
        System.Windows.Documents.TextElement.SetFontFamily(root, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(root, window.FontSize);
        System.Windows.Documents.TextElement.SetForeground(root, window.Foreground);
        root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
        afterLayout?.Invoke(); root.UpdateLayout();
        SaveVisual(root, path, width, height);
    }
    private static void SaveVisual(Visual visual, string path, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); encoder.Save(file);
    }
}
