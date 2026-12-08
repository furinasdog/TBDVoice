using Microsoft.Win32;
using System.ComponentModel;
using System.Windows.Input;
using TBDVoice.RoleStudio.Services;
using TBDVoice.RoleStudio.Views;

namespace TBDVoice.RoleStudio;

public sealed class MainWindow : Window
{
    private readonly RecentProjects _recent;
    private readonly ContentControl _page = new();
    private readonly TextBlock _projectTitle = Ui.Muted("角色制作器", 13), _state = Ui.Muted("就绪", 12), _cursor = Ui.Muted("", 12);
    private readonly Button _save, _export, _issues;
    private EditorView? _editor;
    private WizardView? _wizard;
    private string? _notice;
    public MainWindow(RecentProjects? recent = null)
    {
        _recent = recent ?? new(); Title = "TBDVoice · 角色制作器"; Width = 1280; Height = 850; MinWidth = 960; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(247, 248, 250)) };
        _save = Ui.Button("保存", Save, "check"); _save.ToolTip = "保存全部  Ctrl + S";
        _export = Ui.Button("导出角色包", Export, "download", true); _export.ToolTip = "导出 ZIP  Ctrl + Shift + E";
        _projectTitle.VerticalAlignment = VerticalAlignment.Center; _projectTitle.Margin = new Thickness(18, 0, 0, 0); _projectTitle.TextTrimming = TextTrimming.CharacterEllipsis; _projectTitle.TextWrapping = TextWrapping.NoWrap;
        var toolbar = new DockPanel { Margin = new Thickness(12, 7, 10, 7) };
        var right = new StackPanel { Orientation = Orientation.Horizontal }; right.Children.Add(_save); right.Children.Add(_export); DockPanel.SetDock(right, Dock.Right); toolbar.Children.Add(right);
        var left = new StackPanel { Orientation = Orientation.Horizontal }; left.Children.Add(Ui.Button("开始", ShowHome, "users-round")); left.Children.Add(Ui.Button("新建", Create, "message-square-plus")); left.Children.Add(Ui.Button("打开", OpenFolder, "folder-open")); DockPanel.SetDock(left, Dock.Left); toolbar.Children.Add(left); toolbar.Children.Add(_projectTitle);
        var top = Ui.Line(toolbar); DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        var status = new DockPanel { Margin = new Thickness(12, 2, 12, 2) };
        _issues = Ui.Button("", () => _editor?.ToggleProblems()); _issues.Padding = new Thickness(8, 2, 8, 2); _issues.MinHeight = 24; _issues.Background = Brushes.Transparent; _issues.ToolTip = "显示或收起问题列表";
        DockPanel.SetDock(_issues, Dock.Left); status.Children.Add(_issues); DockPanel.SetDock(_cursor, Dock.Right); _cursor.VerticalAlignment = VerticalAlignment.Center; status.Children.Add(_cursor); _state.VerticalAlignment = VerticalAlignment.Center; status.Children.Add(_state);
        var bottom = Ui.Line(status, background: "#F0EDF5"); DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom); root.Children.Add(_page);
        Content = root; ShowHomeCore(); Closing += OnClosing; PreviewKeyDown += OnKeyDown;
    }
    private bool CanLeave()
    {
        if (_editor?.IsBusy == true || _wizard?.IsBusy == true) return false;
        if (_wizard?.HasChanges == true) return Ui.DiscardQuestion(this);
        if (_editor is null || !_editor.HasChanges) return true;
        var answer = Ui.SaveQuestion(this, _editor.Project.TryManifest()?.Name ?? "角色");
        if (answer is null) return false;
        if (answer == true) return SaveCore();
        return true;
    }
    private void ReleasePage()
    {
        _editor?.Dispose(); _wizard?.Dispose(); _editor = null; _wizard = null; _notice = null;
    }
    public void ShowHome() { if (!CanLeave()) return; ShowHomeCore(); }
    private void ShowHomeCore()
    {
        ReleasePage(); _page.Content = new HomeView(_recent, Create, OpenFolder, OpenProject, ImportZip); UpdateState();
    }
    public void Create()
    {
        if (!CanLeave()) return;
        ReleasePage(); _wizard = new WizardView(UseProject, ShowHome); _page.Content = _wizard; UpdateState();
    }
    public void OpenFolder()
    {
        if (!CanLeave()) return;
        var picker = new OpenFolderDialog { Title = "打开角色目录" };
        if (picker.ShowDialog(this) == true) OpenProjectCore(picker.FolderName);
    }
    public void OpenProject(string directory) { if (CanLeave()) OpenProjectCore(directory); }
    private void OpenProjectCore(string directory) => Try(() => UseProject(RoleProject.Open(directory)));
    internal void UseProject(RoleProject project)
    {
        ReleasePage(); _editor = new EditorView(project, ShowHome); _editor.StateChanged += UpdateState;
        _page.Content = _editor; Remember(project); UpdateState();
    }
    private void Remember(RoleProject project)
    {
        try { _recent.Touch(project.Root, project.TryManifest()?.Name ?? Path.GetFileName(project.Root)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _notice = "无法更新最近记录：" + ex.Message; }
    }
    private void ImportZip()
    {
        if (!CanLeave()) return;
        var picker = new OpenFileDialog { Title = "导入角色包", Filter = "角色包|*.zip" };
        if (picker.ShowDialog(this) != true) return;
        var folder = new OpenFolderDialog { Title = "选择解包后的角色保存位置" };
        if (folder.ShowDialog(this) != true) return;
        Try(() => UseProject(RoleProject.Open(new RoleLibrary(folder.FolderName).Import(picker.FileName).Directory)));
    }
    public void Save() => SaveCore();
    private bool SaveCore()
    {
        if (_editor is null) return true;
        try { _editor.PrepareSave(); _editor.Project.Save(); _editor.Saved(); Remember(_editor.Project); _notice = "已保存"; UpdateState(); return true; }
        catch (Exception ex) { Ui.Error(this, ex.Message); return false; }
    }
    private void Export()
    {
        if (_editor is null) return;
        Try(() =>
        {
            _editor.PrepareSave();
            var manifest = _editor.Project.Manifest();
            var picker = new SaveFileDialog { Title = "导出角色包", Filter = "角色包 ZIP|*.zip", FileName = manifest.Id + ".zip", DefaultExt = ".zip", AddExtension = true, OverwritePrompt = true };
            if (picker.ShowDialog(this) != true) return;
            _editor.Project.Export(picker.FileName); _editor.Saved(); _notice = "已导出：" + picker.FileName; UpdateState();
        });
    }
    private void UpdateState()
    {
        _save.IsEnabled = _export.IsEnabled = _editor is not null && !_editor.IsBusy;
        _issues.Visibility = _editor is null ? Visibility.Collapsed : Visibility.Visible;
        var name = _editor?.Project.TryManifest()?.Name ?? (_wizard is null ? "角色制作器" : "创建角色");
        _projectTitle.Text = name; _projectTitle.ToolTip = _editor?.Project.Root; Title = (_editor?.HasChanges == true ? "● " : "") + name + " · TBDVoice 角色制作器";
        if (_editor is null) { _state.Text = _wizard is null ? "就绪" : "创建向导"; _cursor.Text = ""; return; }
        _issues.Content = _editor.ValidationStatus;
        _state.Text = _editor.IsBusy ? "正在导入音频…" : _editor.HasChanges ? "未保存" : _notice ?? "已保存";
        _cursor.Text = _editor.CursorStatus;
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (App.IsVerification) { ReleasePage(); return; }
        if (!CanLeave()) { e.Cancel = true; return; } ReleasePage();
    }
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        switch (e.Key)
        {
            case Key.S: Save(); e.Handled = true; break;
            case Key.N: Create(); e.Handled = true; break;
            case Key.O: OpenFolder(); e.Handled = true; break;
            case Key.E when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): Export(); e.Handled = true; break;
        }
    }
    private void Try(Action action) { try { action(); } catch (Exception ex) { Ui.Error(this, ex.Message); } }
    internal EditorView? Editor => _editor;
}
