using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TBDVoice.Core;

namespace TBDVoice.Desktop;

public partial class RolesWindow : Window
{
    private readonly RoleLibrary _library;
    public Role? SelectedRole => (RoleList.SelectedItem as Entry)?.Role;
    public RolesWindow(RoleLibrary library, string selected)
    {
        InitializeComponent(); _library = library; Refresh(selected);
    }
    private void Refresh(string selected)
    {
        var entries = _library.List().Select(r => new Entry(r, r.Manifest.Name, r.Manifest.Description)).ToArray();
        RoleList.ItemsSource = entries; RoleList.SelectedItem = entries.FirstOrDefault(r => r.Role.Manifest.Id == selected) ?? entries.FirstOrDefault();
    }
    private void RoleChanged(object sender, SelectionChangedEventArgs e) => ChooseButton.IsEnabled = SelectedRole is not null;
    private void Choose(object sender, RoutedEventArgs e) { if (SelectedRole is not null) DialogResult = true; }
    private void ImportRole(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "导入角色包", Filter = "角色包 (*.zip)|*.zip" };
        if (picker.ShowDialog(this) != true) return;
        try { var role = _library.Import(picker.FileName); Refresh(role.Manifest.Id); }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException or Tomlyn.TomlException or System.Text.Json.JsonException)
        { MessageBox.Show(this, ex.Message, "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void ExportRole(object sender, RoutedEventArgs e)
    {
        if (SelectedRole is not { } role) return;
        var picker = new SaveFileDialog { Title = "导出角色包", Filter = "角色包 (*.zip)|*.zip", FileName = role.Manifest.Id + ".zip", OverwritePrompt = false };
        if (picker.ShowDialog(this) != true) return;
        try { RoleLibrary.Export(role, picker.FileName); MessageBox.Show(this, "角色包已导出。", "TBDVoice", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch (IOException ex) { MessageBox.Show(this, "无法导出，请选择未使用的文件名。\n" + ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private sealed record Entry(Role Role, string Name, string Description);
}
