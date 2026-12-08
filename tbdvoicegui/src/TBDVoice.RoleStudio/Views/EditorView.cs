using Microsoft.Win32;
using System.Text.Json;
using System.Windows.Threading;
using TBDVoice.Desktop.Controls;
using TBDVoice.RoleStudio.Controls;
using TBDVoice.RoleStudio.Services;

namespace TBDVoice.RoleStudio.Views;

public sealed class EditorView : UserControl, IDisposable
{
    public RoleProject Project { get; }
    public event Action? StateChanged;
    public bool IsBusy { get; private set; }
    public bool HasChanges => Project.HasChanges || _formError is not null;
    public string CursorStatus { get; private set; } = "角色配置";
    public string ValidationStatus { get; private set; } = "";
    private readonly CodeEditor _json = new(true), _prompt = new(false), _credits = new(false);
    private readonly TabControl _tabs = new(), _configModes = new();
    private readonly ListBox _files = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ListBox _audioList = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly StackPanel _form = new() { MaxWidth = 760, Margin = new Thickness(26, 24, 28, 30) };
    private readonly TextBlock _audioSummary = Ui.Muted("");
    private readonly ReferencePlayer _player = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly Grid _layout = new(), _workspace = new();
    private readonly ColumnDefinition _explorerColumn = new() { Width = new GridLength(232), MinWidth = 150, MaxWidth = 400 };
    private readonly RowDefinition _problemsRow = new() { Height = new GridLength(0) };
    private readonly ListBox _problems = new() { BorderThickness = new Thickness(0), Background = Brushes.White };
    private readonly TabItem _configTab = new(), _promptTab = new(), _creditsTab = new(), _audioTab = new();
    private readonly Dictionary<string, TextBox> _fields = [];
    internal List<TabControl> MarkdownModes { get; } = [];
    private bool _updating, _problemsOpen;
    private string? _formError;
    private RoleManifest _formManifest = new();
    public EditorView(RoleProject project, Action home)
    {
        Project = project;
        _layout.ColumnDefinitions.Add(new() { Width = new GridLength(52) });
        _layout.ColumnDefinitions.Add(_explorerColumn); _layout.ColumnDefinitions.Add(new() { Width = new GridLength(1) }); _layout.ColumnDefinitions.Add(new());
        var rail = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(236, 234, 240)) };
        foreach (var (icon, hint, action) in new (string, string, Action)[]
        {
            ("folder-open", "切换资源管理器", () => { _explorerColumn.MinWidth = _explorerColumn.Width.Value > 0 ? 0 : 150; _explorerColumn.Width = _explorerColumn.Width.Value > 0 ? new GridLength(0) : new GridLength(232); }),
            ("settings-2", "角色配置", () => _tabs.SelectedIndex = 0), ("messages-square", "提示词", () => _tabs.SelectedIndex = 1),
            ("audio-lines", "参考音频", () => _tabs.SelectedIndex = 3), ("users-round", "返回开始", home)
        })
        {
            var button = Ui.Button("", action, icon); button.Style = (Style)Application.Current.FindResource("RailButton"); button.ToolTip = hint; rail.Children.Add(button);
        }
        _layout.Children.Add(rail);
        var explorer = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(247, 246, 249)) };
        Grid.SetColumn(explorer, 1); _layout.Children.Add(explorer);
        var header = new StackPanel { Margin = new Thickness(16, 18, 12, 16) };
        header.Children.Add(Ui.Muted("资源管理器", 12)); var name = Ui.Text(project.TryManifest()?.Name ?? Path.GetFileName(project.Root), 15, "#393644"); name.FontWeight = FontWeights.SemiBold; name.Margin = new Thickness(0, 12, 0, 0); header.Children.Add(name);
        header.ToolTip = project.Root; DockPanel.SetDock(header, Dock.Top); explorer.Children.Add(header);
        var addAudio = Ui.Button("导入音频", ImportAudio, "upload"); addAudio.Margin = new Thickness(12, 12, 12, 18); DockPanel.SetDock(addAudio, Dock.Bottom); explorer.Children.Add(addAudio);
        explorer.Children.Add(_files);
        var splitter = new GridSplitter { Width = 1, HorizontalAlignment = HorizontalAlignment.Stretch }; Grid.SetColumn(splitter, 2); _layout.Children.Add(splitter);
        _workspace.RowDefinitions.Add(new()); _workspace.RowDefinitions.Add(_problemsRow); Grid.SetColumn(_workspace, 3); _layout.Children.Add(_workspace);
        _workspace.Children.Add(_tabs);
        _configTab.Header = "role.json"; _configTab.Content = Configuration(); _tabs.Items.Add(_configTab);
        _promptTab.Content = MarkdownPane(_prompt, "角色提示词"); _tabs.Items.Add(_promptTab);
        _creditsTab.Content = MarkdownPane(_credits, "资源来源与使用说明"); _tabs.Items.Add(_creditsTab);
        _audioTab.Header = "参考音频"; _audioTab.Content = AudioPane(); _tabs.Items.Add(_audioTab);
        var problemsPanel = new DockPanel { Background = Brushes.White, LastChildFill = true };
        var problemHeader = Ui.Line(Ui.Toolbar(Ui.Text("问题", 13, "#393644"), Ui.Button("收起", ToggleProblems, "x"))); DockPanel.SetDock(problemHeader, Dock.Top); problemsPanel.Children.Add(problemHeader); problemsPanel.Children.Add(_problems);
        Grid.SetRow(problemsPanel, 1); _workspace.Children.Add(problemsPanel);
        _problems.MouseDoubleClick += (_, _) => { if (_problems.SelectedItem is ListBoxItem { Tag: ProjectIssue issue }) _tabs.SelectedIndex = issue.File == "role.json" ? 0 : issue.File == "CREDITS.md" ? 2 : issue.File.StartsWith("references", StringComparison.OrdinalIgnoreCase) ? 3 : 1; };
        _updating = true; _json.Text = project.JsonText; _prompt.Text = project.PromptText; _credits.Text = project.CreditsText; _updating = false;
        BuildForm(); RefreshFiles(); RefreshAudio();
        _json.Editor.TextChanged += (_, _) => { if (!_updating) { Project.JsonText = _json.Text; _formError = null; Changed(); } };
        _prompt.Editor.TextChanged += (_, _) => { if (!_updating) { Project.PromptText = _prompt.Text; Changed(); } };
        _credits.Editor.TextChanged += (_, _) => { if (!_updating) { Project.CreditsText = _credits.Text; Changed(); } };
        foreach (var (editor, kind) in new[] { (_json, "JSON"), (_prompt, "Markdown"), (_credits, "Markdown") })
            editor.Editor.TextArea.Caret.PositionChanged += (_, _) => { CursorStatus = $"行 {editor.Editor.TextArea.Caret.Line}，列 {editor.Editor.TextArea.Caret.Column}   {kind}   UTF-8"; StateChanged?.Invoke(); };
        _files.SelectionChanged += (_, _) => { if (!_updating && _files.SelectedItem is ListBoxItem { Tag: FileEntry file }) { _tabs.SelectedIndex = file.Tab; if (file.Tab == 3 && file.Path is not null) _audioList.SelectedItem = _audioList.Items.Cast<ListBoxItem>().FirstOrDefault(x => (string?)x.Tag == file.Path); } };
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != _tabs) return;
            _player.Stop();
            CursorStatus = _tabs.SelectedIndex switch { 0 => _configModes.SelectedIndex == 0 ? "角色配置" : "JSON   UTF-8", 3 => "WAV   参考音频", _ => "Markdown   UTF-8" };
            StateChanged?.Invoke();
        };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RefreshIssues(); };
        _tabs.SelectedIndex = 0; Content = _layout; RefreshIssues();
    }
    private UIElement Configuration()
    {
        _configModes.Items.Add(new TabItem { Header = "字段编辑", Content = Ui.Scroll(_form) });
        var raw = new DockPanel();
        var toolbar = Ui.Toolbar(Ui.Button("格式化 JSON", () =>
        {
            try { using var json = JsonDocument.Parse(_json.Text); _json.Text = JsonSerializer.Serialize(json.RootElement, JsonFiles.Options); }
            catch (JsonException ex) { Ui.Error(Window.GetWindow(this), ex.Message); }
        }, "settings-2"), Ui.Muted("Ctrl + F 查找    Ctrl + S 保存"));
        var header = Ui.Line(toolbar); DockPanel.SetDock(header, Dock.Top); raw.Children.Add(header); raw.Children.Add(_json);
        _configModes.Items.Add(new TabItem { Header = "JSON 源码", Content = raw }); _configModes.SelectedIndex = 0;
        _configModes.SelectionChanged += (_, e) =>
        {
            if (e.Source != _configModes || _updating) return;
            if (_configModes.SelectedIndex == 0)
            {
                if (Project.TryManifest() is null) { _configModes.SelectedIndex = 1; Ui.Error(Window.GetWindow(this), "JSON 尚未有效，请先在源码中修正语法或字段类型。"); return; }
                BuildForm();
            }
            else if (_formError is not null)
            {
                _updating = true; _configModes.SelectedIndex = 0; _updating = false;
                Ui.Error(Window.GetWindow(this), "请先修正字段编辑中的错误，再切换到 JSON 源码。");
            }
        };
        return _configModes;
    }
    private void BuildForm()
    {
        var manifest = Project.TryManifest();
        if (manifest is null) { _configModes.SelectedIndex = 1; return; }
        _updating = true;
        try
        {
            _formManifest = manifest; _form.Children.Clear(); _fields.Clear();
            var title = Ui.Text("角色配置", 23, "#292735"); title.Margin = new Thickness(0, 0, 0, 8); _form.Children.Add(title);
            var hint = Ui.Muted("按固定结构编辑 role.json。高级字段与自定义扩展会保留。"); hint.Margin = new Thickness(0, 0, 0, 24); _form.Children.Add(hint);
            AddField("name", "角色名字", manifest.Name); AddField("id", "角色 ID", manifest.Id);
            AddField("source", "角色来源", manifest.Source); AddField("description", "简短介绍", manifest.Description, true);
            AddField("author", "制作人", manifest.Author); AddField("license", "许可或使用说明", manifest.License);
            AddField("greeting", "开场白", manifest.Greeting, true);
            AddField("hotwords", "识别热词", string.Join("\n", manifest.Hotwords ?? []), true, "每行一个，或用中文 / 英文逗号分隔。");
            AddField("accent", "强调色", manifest.Accent, false, "十六进制颜色，例如 #62548B。");
            AddField("voiceRevision", "参考音频修订号", manifest.VoiceRevision, false, "导入或移除音频时会自动更新。");
            AddField("parameters", "提示词变量", string.Join("\n", (manifest.Parameters ?? []).Select(x => x.Key + "=" + x.Value)), true, "每行 name=value；提示词中使用 {{ name }}。date 和 time 自动提供。");
            AddField("dialogue", "对话方式", manifest.PromptOverrides?.GetValueOrDefault("dialogue") ?? "", true, "留空时使用客户端默认对话规则。");
            AddField("output", "输出规则", manifest.PromptOverrides?.GetValueOrDefault("output") ?? "", true, "留空时使用客户端默认输出规则。");
            _form.Children.Add(Ui.Muted($"格式版本：{manifest.FormatVersion}     提示词文件：{manifest.Prompt}\n如需修改路径或兼容媒体字段，请切换到 JSON 源码。"));
        }
        finally { _updating = false; }
    }
    private void AddField(string key, string label, string? value, bool multi = false, string? detail = null)
    {
        var input = Ui.Input(value ?? "", multi, 3); input.ToolTip = key; _fields[key] = input;
        Ui.Field(_form, label, input, detail); input.TextChanged += (_, _) => { if (!_updating) CommitForm(); };
    }
    private void CommitForm()
    {
        try
        {
            var variables = new Dictionary<string, string>();
            foreach (var line in _fields["parameters"].Text.Split('\n').Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var split = line.IndexOf('=');
                if (split < 1) throw new InvalidDataException("提示词变量使用 name=value 格式。");
                var key = line[..split].Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(key, @"^\w+$") || key is "date" or "time" || !variables.TryAdd(key, line[(split + 1)..].TrimEnd('\r')))
                    throw new InvalidDataException("变量名需要唯一，仅含字母、数字或下划线；date、time 为内置变量。");
            }
            var overrides = new Dictionary<string, string>(_formManifest.PromptOverrides ?? []);
            foreach (var key in new[] { "dialogue", "output" }) { if (_fields[key].Text.Length == 0) overrides.Remove(key); else overrides[key] = _fields[key].Text; }
            Project.UpdateManifest(_formManifest with
            {
                Name = _fields["name"].Text, Id = _fields["id"].Text, Source = _fields["source"].Text, Description = _fields["description"].Text,
                Author = _fields["author"].Text, License = _fields["license"].Text, Greeting = _fields["greeting"].Text,
                Accent = _fields["accent"].Text, VoiceRevision = _fields["voiceRevision"].Text,
                Hotwords = _fields["hotwords"].Text.Split(['\n', '\r', ',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                Parameters = variables, PromptOverrides = overrides
            });
            _updating = true; _json.Text = Project.JsonText; _updating = false; _formError = null; Changed();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { _updating = false; _formError = ex.Message; RefreshIssues(); }
    }
    private UIElement MarkdownPane(CodeEditor editor, string title)
    {
        var modes = new TabControl { Style = (Style)Application.Current.FindResource("EditorModes"), ItemContainerStyle = (Style)Application.Current.FindResource("EditorModeItem"), ToolTip = title };
        MarkdownModes.Add(modes);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new() { Width = new GridLength(1) }); var previewColumn = new ColumnDefinition(); grid.ColumnDefinitions.Add(previewColumn);
        var preview = new FlowDocumentScrollViewer { IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Background = Brushes.White };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        timer.Tick += (_, _) => { timer.Stop(); preview.Document = MarkdownPreview.Render(editor.Text); };
        editor.Editor.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        grid.Children.Add(editor); var split = new GridSplitter { Width = 1, HorizontalAlignment = HorizontalAlignment.Stretch }; Grid.SetColumn(split, 1); grid.Children.Add(split);
        Grid.SetColumn(preview, 2); grid.Children.Add(preview);
        foreach (var label in new[] { "编辑", "分栏", "预览" }) modes.Items.Add(new TabItem { Header = label });
        void Update()
        {
            var mode = modes.SelectedIndex;
            editor.Visibility = mode == 2 ? Visibility.Collapsed : Visibility.Visible;
            grid.ColumnDefinitions[0].Width = mode == 2 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            previewColumn.Width = mode == 0 ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            preview.Visibility = mode == 0 ? Visibility.Collapsed : Visibility.Visible;
            split.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
            grid.ColumnDefinitions[1].Width = new GridLength(mode == 1 ? 1 : 0);
            if (mode != 0) preview.Document = MarkdownPreview.Render(editor.Text);
        }
        TabItem? current = null;
        modes.SelectionChanged += (_, e) =>
        {
            if (e.Source != modes) return;
            // Keep the same editor and document across modes, including undo history and caret position.
            if (current is not null) current.Content = null;
            current = (TabItem)modes.SelectedItem; current.Content = grid; Update();
        };
        modes.SelectedIndex = 1;
        modes.Loaded += (_, _) => Update();
        Unloaded += (_, _) => timer.Stop();
        return modes;
    }
    private UIElement AudioPane()
    {
        var root = new DockPanel { Margin = new Thickness(26, 22, 26, 24) };
        var header = new StackPanel();
        var title = Ui.Text("参考音频", 23, "#292735"); title.Margin = new Thickness(0, 0, 0, 10); header.Children.Add(title);
        header.Children.Add(Ui.Muted("合计 5–60 秒的清晰人声。导入时转换为 24 kHz 单声道 WAV，保留原始音高。", 13));
        header.Children.Add(Ui.Toolbar(Ui.Button("导入音频", ImportAudio, "upload"), Ui.Button("试听", () => Try(() => { if (_audioList.SelectedItem is ListBoxItem { Tag: string path }) _player.Play(Project.Reference(path)); }), "audio-lines"),
            Ui.Button("停止", _player.Stop, "square"), Ui.Button("移除", () => { if (_audioList.SelectedItem is ListBoxItem { Tag: string path }) { _player.Stop(); Project.RemoveReference(path); SyncReferenceChange(); } }, "x")));
        _audioSummary.Margin = new Thickness(0, 6, 0, 18); header.Children.Add(_audioSummary); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var note = Ui.Muted("文件更改将在保存后写入角色目录。客户端开启朗读时自动上传参考音频，制作器无需填写 API Key。"); note.Margin = new Thickness(0, 16, 0, 0); DockPanel.SetDock(note, Dock.Bottom); root.Children.Add(note); root.Children.Add(_audioList);
        return root;
    }
    private async void ImportAudio()
    {
        if (IsBusy) return;
        var picker = new OpenFileDialog { Title = "导入参考音频", Filter = "音频文件|*.wav;*.mp3;*.flac;*.m4a;*.aif;*.aiff", Multiselect = true };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        IsBusy = true; IsEnabled = false; StateChanged?.Invoke();
        try
        {
            var clips = await Task.Run(() => picker.FileNames.Select(ReferenceAudio.Import).ToArray());
            var existing = Project.ReferencePaths.Sum(x => Project.Reference(x).Seconds);
            if (existing + clips.Sum(x => x.Seconds) > 60.05) throw new InvalidDataException("参考音频总长不能超过 60 秒，请先移除部分音频。");
            foreach (var clip in clips) Project.AddReference(clip);
            SyncReferenceChange(); _tabs.SelectedIndex = 3;
        }
        catch (Exception ex) { Ui.Error(Window.GetWindow(this), "音频导入失败：" + ex.Message); }
        finally { IsBusy = false; IsEnabled = true; StateChanged?.Invoke(); }
    }
    private void SyncReferenceChange()
    {
        _updating = true; _json.Text = Project.JsonText; _updating = false; BuildForm(); RefreshAudio(); RefreshFiles(); Changed();
    }
    private void RefreshFiles()
    {
        _updating = true; _files.Items.Clear();
        foreach (var file in new[] { new FileEntry("role.json", 0, "role.json"), new FileEntry(Project.TryManifest()?.Prompt ?? "prompt.md", 1, null), new FileEntry("CREDITS.md", 2, "CREDITS.md"), new FileEntry("references", 3, null) }
            .Concat(Project.ReferencePaths.Select(x => new FileEntry("    " + Path.GetFileName(x), 3, x))))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (file.Tab == 3) row.Children.Add(new Icon { Kind = file.Path is null ? "folder-open" : "audio-lines", Width = 15, Height = 15, Foreground = new SolidColorBrush(Color.FromRgb(125, 105, 143)) });
            else row.Children.Add(Ui.Text(file.Tab == 0 ? "{ }" : "#", 13, "#7D698F"));
            var label = Ui.Text(file.Name, 13, "#514C5C"); label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis; label.Margin = new Thickness(10, 0, 0, 0); row.Children.Add(label);
            _files.Items.Add(new ListBoxItem { Content = row, Tag = file, ToolTip = file.Path ?? file.Name });
        }
        _updating = false;
    }
    private void RefreshAudio()
    {
        _audioList.Items.Clear(); double total = 0;
        foreach (var path in Project.ReferencePaths)
        {
            var row = new StackPanel(); row.Children.Add(Ui.Text(Path.GetFileName(path), 14, "#393644"));
            try { var clip = Project.Reference(path); total += clip.Seconds; var detail = Ui.Muted(clip.Detail); detail.Margin = new Thickness(0, 5, 0, 0); row.Children.Add(detail); }
            catch (Exception) { row.Children.Add(Ui.Text("音频格式无效，请重新导入", 12, "#A52B3A")); }
            _audioList.Items.Add(new ListBoxItem { Content = row, Tag = path });
        }
        _audioSummary.Text = _audioList.Items.Count == 0 ? "未添加参考音频，将使用客户端默认音色。" : $"{_audioList.Items.Count} 段音频，合计 {total:0.0} 秒";
    }
    private void Changed() { _refreshTimer.Stop(); _refreshTimer.Start(); UpdateHeaders(); StateChanged?.Invoke(); }
    private void UpdateHeaders()
    {
        _configTab.Header = "role.json" + (Project.JsonChanged || _formError is not null ? "  ●" : "");
        _promptTab.Header = (Project.TryManifest()?.Prompt ?? "prompt.md") + (Project.PromptChanged ? "  ●" : "");
        _creditsTab.Header = "CREDITS.md" + (Project.CreditsChanged ? "  ●" : "");
        _audioTab.Header = "参考音频" + (Project.ReferencesChanged ? "  ●" : "");
    }
    private void RefreshIssues()
    {
        var issues = Project.Issues().ToList(); if (_formError is not null) issues.Insert(0, new("role.json", _formError));
        _problems.Items.Clear();
        foreach (var issue in issues)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Text(issue.Label + "   ", 12, issue.IsError ? "#A52B3A" : "#7C683C"));
            row.Children.Add(Ui.Muted(issue.File + "   " + issue.Message));
            _problems.Items.Add(new ListBoxItem { Content = row, Tag = issue });
        }
        var errors = issues.Count(x => x.IsError); var notes = issues.Count - errors;
        ValidationStatus = errors == 0 ? notes == 0 ? "校验通过" : $"{notes} 条提示" : $"{errors} 个错误，{notes} 条提示";
        UpdateHeaders(); StateChanged?.Invoke();
    }
    public void ToggleProblems()
    {
        _problemsOpen = !_problemsOpen; _problemsRow.Height = new GridLength(_problemsOpen ? 170 : 0); RefreshIssues();
    }
    public void PrepareSave()
    {
        if (IsBusy) throw new InvalidOperationException("请等待音频导入完成。");
        if (_formError is not null) throw new InvalidDataException(_formError);
    }
    public void Saved() { RefreshFiles(); RefreshIssues(); }
    public void SelectFile(int tab) => _tabs.SelectedIndex = tab;
    internal CodeEditor PromptEditor => _prompt;
    internal CodeEditor JsonEditor => _json;
    internal TabControl ConfigModes => _configModes;
    private void Try(Action action) { try { action(); } catch (Exception ex) { Ui.Error(Window.GetWindow(this), ex.Message); } }
    public void Dispose() { _refreshTimer.Stop(); _player.Dispose(); }
    private sealed record FileEntry(string Name, int Tab, string? Path);
}
