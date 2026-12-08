using Microsoft.Win32;
using System.Text.RegularExpressions;
using TBDVoice.RoleStudio.Services;

namespace TBDVoice.RoleStudio.Views;

public sealed class WizardView : UserControl, IDisposable
{
    private readonly Action<RoleProject> _created;
    private readonly Action _cancel;
    private readonly TextBox _name = Ui.Input(), _id = Ui.Input(), _source = Ui.Input(), _description = Ui.Input(), _author = Ui.Input(), _license = Ui.Input();
    private readonly TextBox _setting = Ui.Input("", true, 10), _greeting = Ui.Input("你好，今天想聊些什么？"), _parent = Ui.Input(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TBDVoiceRoles"));
    private readonly List<ReferenceClip> _clips = [];
    private readonly ReferencePlayer _player = new();
    private readonly ContentControl _body = new();
    private readonly TextBlock _error = Ui.Text("", 13, "#A52B3A");
    private readonly ListBox _steps = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), IsHitTestVisible = false, Focusable = false };
    private readonly Button _back, _next;
    private int _step; private bool _idEdited, _settingEdited, _busy, _updatingId;
    public bool IsBusy => _busy;
    public bool HasChanges => new[] { _name, _id, _source, _description, _author, _license }.Any(x => x.Text.Length > 0) || _settingEdited;
    public WizardView(Action<RoleProject> created, Action cancel)
    {
        _created = created; _cancel = cancel;
        Background = new SolidColorBrush(Color.FromRgb(247, 248, 250));
        var root = new Grid { Margin = new Thickness(36, 28, 36, 28) };
        root.ColumnDefinitions.Add(new() { Width = new GridLength(216) }); root.ColumnDefinitions.Add(new());
        var left = new StackPanel { Margin = new Thickness(0, 4, 24, 0) }; left.Children.Add(Ui.Text("创建角色", 24, "#292735"));
        _steps.Margin = new Thickness(0, 30, 0, 0); foreach (var step in new[] { "1   角色信息", "2   角色设定", "3   参考音频", "4   保存位置" }) _steps.Items.Add(step); left.Children.Add(_steps); root.Children.Add(left);
        var right = new DockPanel { MaxWidth = 800 }; Grid.SetColumn(right, 1); root.Children.Add(right);
        var footer = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false }; DockPanel.SetDock(footer, Dock.Bottom); right.Children.Add(footer);
        var cancelButton = Ui.Button("取消", () => { _player.Stop(); _cancel(); }); footer.Children.Add(cancelButton);
        _next = Ui.Button("下一步", Next, "arrow-right", true); DockPanel.SetDock(_next, Dock.Right); footer.Children.Add(_next);
        _back = Ui.Button("上一步", () => { _player.Stop(); _step--; Render(); }); DockPanel.SetDock(_back, Dock.Right); footer.Children.Add(_back);
        _error.Margin = new Thickness(0, 10, 0, 0); DockPanel.SetDock(_error, Dock.Bottom); right.Children.Add(_error); right.Children.Add(_body);
        _name.TextChanged += (_, _) =>
        {
            if (!_idEdited) { _updatingId = true; _id.Text = Regex.Replace(_name.Text.Trim().ToLowerInvariant(), @"[^\p{L}\p{N}_-]+", "-").Trim('-'); _updatingId = false; }
        };
        _id.TextChanged += (_, _) => { if (!_updatingId) _idEdited = true; };
        _setting.TextChanged += (_, _) => _settingEdited = true;
        Content = root; Render();
    }
    private void Render()
    {
        foreach (var field in new[] { _name, _id, _source, _description, _author, _license, _setting, _greeting, _parent })
            if (field.Parent is Panel old) old.Children.Remove(field);
        _error.Text = ""; _steps.SelectedIndex = _step; _back.Visibility = _step == 0 ? Visibility.Collapsed : Visibility.Visible;
        ((TextBlock)((StackPanel)_next.Content).Children[^1]).Text = _step == 3 ? "创建并开始编辑" : "下一步";
        var panel = new StackPanel { Margin = new Thickness(8, 0, 18, 0) };
        var title = Ui.Text(new[] { "先认识一下这个角色", "定义角色如何对话", "添加参考音频", "准备好开始编辑" }[_step], 23, "#292735"); title.Margin = new Thickness(0, 0, 0, 10); panel.Children.Add(title);
        var hint = Ui.Muted(new[] { "这些信息会写入角色配置，之后仍可修改。", "角色设定会保存为 prompt.md，可继续在 Markdown 编辑器中完善。", "导入清晰、无伴奏的自然人声。参考音频可稍后添加。", "每个角色独立保存到一个文件夹，可导出为 ZIP 导入客户端。" }[_step], 13); hint.Margin = new Thickness(0, 0, 0, 24); panel.Children.Add(hint);
        if (_step == 0)
        {
            Ui.Field(panel, "角色名字 *", _name); Ui.Field(panel, "角色 ID *", _id, "文件夹和角色包的唯一标识，可使用中文、字母、数字、下划线及连字符。");
            Ui.Field(panel, "角色来源 *", _source, "作品、世界观，或填写原创角色。"); Ui.Field(panel, "简短介绍", _description); Ui.Field(panel, "制作人", _author); Ui.Field(panel, "许可或使用说明", _license);
        }
        else if (_step == 1)
        {
            if (!_settingEdited) { _setting.Text = $"# 角色设定\n\n你是{_name.Text.Trim()}，来自{_source.Text.Trim()}。\n\n## 性格与说话方式\n\n在这里补充性格、称呼习惯与说话方式。\n\n## 角色背景\n\n在这里补充已知经历和人物关系。\n\n## 对话约定\n\n保持角色身份，使用自然的中文对话。不编造未知设定。\n"; _settingEdited = false; }
            Ui.Field(panel, "角色设定 *", _setting); Ui.Field(panel, "开场白", _greeting);
        }
        else if (_step == 2)
        {
            panel.Children.Add(Ui.Button("导入音频", ImportAudio, "upload"));
            var list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, MinHeight = 180, Margin = new Thickness(0, 18, 0, 12) };
            foreach (var clip in _clips) list.Items.Add(clip);
            panel.Children.Add(list);
            panel.Children.Add(Ui.Toolbar(Ui.Button("试听", () => { if (list.SelectedItem is ReferenceClip clip) Try(() => _player.Play(clip)); }, "audio-lines"), Ui.Button("停止", _player.Stop, "square"),
                Ui.Button("移除", () => { if (list.SelectedItem is ReferenceClip clip) { _player.Stop(); _clips.Remove(clip); Render(); } }, "x")));
            panel.Children.Add(Ui.Muted(_clips.Count == 0 ? "未添加参考音频，客户端将使用默认音色。" : $"{_clips.Count} 段音频，合计 {_clips.Sum(x => x.Seconds):0.0} 秒（要求 5–60 秒）"));
            var note = Ui.Muted("导入时仅转换为 24 kHz、单声道 PCM WAV，保留原始音高。不会上传或修改源文件。"); note.Margin = new Thickness(0, 18, 0, 0); panel.Children.Add(note);
        }
        else
        {
            Ui.Field(panel, "保存到", _parent);
            panel.Children.Add(Ui.Button("选择文件夹", () => { var picker = new OpenFolderDialog { Title = "选择角色保存位置" }; if (picker.ShowDialog(Window.GetWindow(this)) == true) _parent.Text = picker.FolderName; }, "folder-open"));
            var summary = Ui.Text($"{_name.Text.Trim()}\n{_source.Text.Trim()}\n\nrole.json\nprompt.md\nCREDITS.md\n{_clips.Count} 段参考音频", 14, "#5C5968"); summary.LineHeight = 26; summary.Margin = new Thickness(0, 26, 0, 0); panel.Children.Add(summary);
        }
        _body.Content = Ui.Scroll(panel);
    }
    private void Next()
    {
        if (_busy) return;
        Try(() =>
        {
            if (_step == 0)
            {
                RoleLibrary.ValidateManifest(new() { Id = _id.Text.Trim(), Name = _name.Text.Trim() });
                if (string.IsNullOrWhiteSpace(_source.Text)) throw new InvalidDataException("请填写角色来源。");
            }
            if (_step == 1 && string.IsNullOrWhiteSpace(_setting.Text)) throw new InvalidDataException("请填写角色设定。");
            if (_step == 2 && _clips.Count > 0 && (_clips.Sum(x => x.Seconds) < 5 || _clips.Sum(x => x.Seconds) > 60)) throw new InvalidDataException("参考音频总长需要在 5–60 秒之间。");
            _player.Stop();
            if (_step < 3) { _step++; Render(); return; }
            var manifest = new RoleManifest { Id = _id.Text.Trim(), Name = _name.Text.Trim(), Source = _source.Text.Trim(), Description = _description.Text.Trim(), Author = _author.Text.Trim(),
                License = _license.Text.Trim(), Greeting = _greeting.Text, Hotwords = [_name.Text.Trim()], VoiceRevision = _clips.Count > 0 ? "reference-v1" : "" };
            _created(RoleProject.Create(_parent.Text.Trim(), manifest, _setting.Text, _clips));
        });
    }
    private async void ImportAudio()
    {
        if (_busy) return;
        var picker = new OpenFileDialog { Title = "导入参考音频", Filter = "音频文件|*.wav;*.mp3;*.flac;*.m4a;*.aif;*.aiff", Multiselect = true };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        _busy = true; IsEnabled = false;
        try { var clips = await Task.Run(() => picker.FileNames.Select(ReferenceAudio.Import).ToArray()); _clips.AddRange(clips); Render(); }
        catch (Exception ex) { _error.Text = "音频导入失败：" + ex.Message; }
        finally { _busy = false; IsEnabled = true; }
    }
    private void Try(Action action) { try { action(); } catch (Exception ex) { _error.Text = ex.Message; } }
    public void Dispose() => _player.Dispose();
}
