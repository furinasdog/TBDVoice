namespace TBDVoice.RoleStudio.Services;

public sealed record RecentProject(string Directory, string Name, DateTimeOffset OpenedAt)
{
    public string Detail => Directory;
}
public sealed class RecentProjects(string? root = null)
{
    private readonly string _file = Path.Combine(root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TBDVoice.RoleStudio"), "recent.json");
    public IReadOnlyList<RecentProject> List()
    {
        try { return File.Exists(_file) ? JsonFiles.Read<RecentProject[]>(_file).OrderByDescending(x => x.OpenedAt).Take(12).ToArray() : []; }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { return []; }
    }
    public void Touch(string directory, string name)
    {
        directory = Path.GetFullPath(directory);
        JsonFiles.Write(_file, new[] { new RecentProject(directory, name, DateTimeOffset.Now) }
            .Concat(List().Where(x => !x.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase))).Take(12).ToArray());
    }
    public void Remove(string directory) => JsonFiles.Write(_file, List().Where(x => !x.Directory.Equals(directory, StringComparison.OrdinalIgnoreCase)).ToArray());
}
