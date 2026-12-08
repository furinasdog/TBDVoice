namespace TBDVoice.RoleStudio;

public partial class App : Application
{
    internal static bool IsVerification { get; private set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args.FirstOrDefault() is "--verify" or "--render-preview")
        {
            IsVerification = true;
            var root = e.Args.Length > 1 ? Path.GetFullPath(e.Args[1]) : Path.Combine(AppContext.BaseDirectory, "checks");
            Directory.CreateDirectory(root);
            try { StudioChecks.Run(root); Shutdown(0); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(root, "checks.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        var window = new MainWindow(); MainWindow = window; ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
        if (e.Args.Length == 1) window.OpenProject(File.Exists(e.Args[0]) ? Path.GetDirectoryName(Path.GetFullPath(e.Args[0]))! : e.Args[0]);
    }
}
