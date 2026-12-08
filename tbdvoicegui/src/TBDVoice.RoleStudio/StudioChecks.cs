using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using TBDVoice.RoleStudio.Controls;
using TBDVoice.RoleStudio.Services;
using TBDVoice.RoleStudio.Views;

namespace TBDVoice.RoleStudio;

internal static class StudioChecks
{
    internal static void Run(string output)
    {
        var report = new StringBuilder();
        var root = Path.Combine(output, "fixture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); report.AppendLine("PASS " + message); }
        void Reject(Action action, string message)
        {
            try { action(); } catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException) { Check(true, message); return; }
            throw new InvalidOperationException(message);
        }
        var legacyFolder = Path.Combine(root, "legacy"); Directory.CreateDirectory(legacyFolder);
        File.WriteAllText(Path.Combine(legacyFolder, "role.toml"), "name=\"Legacy\"\nprompt=\"prompt.md\"\nprompt_template=\"jinja2\"\n");
        File.WriteAllText(Path.Combine(legacyFolder, "prompt.md"), "角色设定。");
        var legacyProject = RoleProject.Open(legacyFolder);
        Check(!File.Exists(Path.Combine(legacyFolder, "role.toml")) && File.Exists(Path.Combine(legacyFolder, "role.json")) && !legacyProject.HasChanges,
            "opening a legacy role migrates it once and edits only role.json");
        Check(File.Exists(Path.Combine(legacyFolder, ".role-migration", "role.toml.bak")), "studio retains a lossless legacy backup outside active configuration");
        var audio = Path.Combine(root, "source.wav");
        using (var writer = new WaveFileWriter(audio, new WaveFormat(16000, 16, 1))) writer.Write(new byte[16000 * 2 * 6], 0, 16000 * 2 * 6);
        var sourceBytes = File.ReadAllBytes(audio); var clip = ReferenceAudio.Import(audio);
        using (var wave = new WaveFileReader(new MemoryStream(clip.Data)))
            Check(wave.WaveFormat.SampleRate == 24000 && wave.WaveFormat.Channels == 1 && wave.WaveFormat.BitsPerSample == 16 && Math.Abs(clip.Seconds - 6) < .01, "reference import normalizes to 24 kHz mono PCM16 without changing duration");
        using var custom = JsonDocument.Parse("""{"enabled":true,"tags":["one","two"]}""");
        var manifest = new RoleManifest { Id = "studio-test", Name = "测试角色", Source = "原创角色", Author = "测试作者", License = "测试素材", Description = "用来检查角色制作流程",
            Hotwords = ["测试角色"], Parameters = new() { ["scene"] = "观景车厢" }, AdditionalProperties = new() { ["customMetadata"] = custom.RootElement.Clone() } };
        var prompt = "# 角色设定\n\n你是测试角色，来自原创世界。\n\n## 说话方式\n\n- 自然地接话\n- 记住当前场景是 {{ scene }}\n\n**不要编造未知经历。**\n";
        var project = RoleProject.Create(root, manifest, prompt, [clip]);
        Check(!project.HasChanges && RoleLibrary.Load(project.Root).Manifest.Source == manifest.Source, "new role is a valid v2 package with source metadata");
        Check(new Role(project.Root, manifest).SystemPrompt().Contains("观景车厢", StringComparison.Ordinal), "created prompt supports client template variables");
        Reject(() => RoleProject.Create(root, manifest, prompt, []), "creation never overwrites an existing role directory");
        Check(File.ReadAllBytes(audio).SequenceEqual(sourceBytes), "reference import never modifies its source file");
        project.PromptText += "\n补充：保持轻松的语气。"; Check(project.HasChanges, "Markdown edits mark the project dirty"); project.Save();
        Check(File.ReadAllText(Path.Combine(project.Root, "prompt.md")) == project.PromptText && !project.HasChanges, "save writes Markdown and clears dirty state");
        project.UpdateManifest(project.Manifest() with { Greeting = "准备好出发了吗？" }); project.Save();
        Check(RoleLibrary.Load(project.Root).Manifest.AdditionalProperties!["customMetadata"].GetProperty("enabled").GetBoolean(), "structured updates preserve unknown JSON fields");
        var archive = Path.Combine(root, "test-role.zip"); project.Export(archive);
        var imported = new RoleLibrary(Path.Combine(root, "imported")).Import(archive);
        Check(imported.Manifest.Source == manifest.Source && imported.Manifest.Author == manifest.Author && imported.Manifest.License == manifest.License, "ZIP import preserves source, author and license");
        Check(RoleLibrary.ReferenceFiles(imported).Count() == 1 && File.ReadAllBytes(imported.FilePath(clip.Path, true)).SequenceEqual(clip.Data), "exported reference audio is directly importable by the client");
        using (var zip = ZipFile.OpenRead(archive)) Check(zip.Entries.Count == 4 && zip.Entries.All(x => !x.FullName.Contains("studio-save", StringComparison.Ordinal)), "ZIP contains only manifest, prompt, credits and reference audio");
        var savedJson = project.JsonText;
        project.JsonText = "{ broken json"; Reject(project.Save, "invalid JSON cannot overwrite saved files");
        Check(File.ReadAllText(Path.Combine(project.Root, "role.json")) == savedJson, "invalid save leaves the original manifest intact");
        project.JsonText = savedJson.Replace("\"name\":", "\"name\":\"duplicate\", \"name\":", StringComparison.Ordinal); Reject(project.Save, "duplicate JSON fields are rejected");
        project.JsonText = savedJson; project.PromptText += "\n{{ missing }}";
        Reject(project.Save, "undefined prompt variables block exportable saves");
        project.PromptText = File.ReadAllText(Path.Combine(project.Root, "prompt.md"));
        Reject(() => project.Export(Path.Combine(project.Root, "role.json")), "export cannot overwrite project files");
        Reject(() => project.UpdateManifest(project.Manifest() with { Prompt = "../outside.md" }), "prompt paths cannot escape the role directory");
        var revision = project.Manifest().VoiceRevision;
        var replacement = clip with { Path = "references/replacement.wav" };
        project.AddReference(replacement); project.RemoveReference(clip.Path);
        Check(project.HasChanges && File.Exists(project.Root + "/" + clip.Path), "audio removal is staged until save");
        project.Save();
        Check(!File.Exists(project.Root + "/" + clip.Path) && project.ReferencePaths.Single() == replacement.Path && project.Manifest().VoiceRevision != revision,
            "saving reference replacement updates assets and invalidates the client voice revision");
        var jsonBeforeConflict = File.ReadAllText(Path.Combine(project.Root, "role.json"));
        File.AppendAllText(Path.Combine(project.Root, "prompt.md"), "\n外部编辑内容"); project.PromptText += "\n未保存的新内容";
        Reject(project.Save, "external file edits are detected before committing");
        Check(File.ReadAllText(Path.Combine(project.Root, "role.json")) == jsonBeforeConflict && File.ReadAllText(Path.Combine(project.Root, "prompt.md")).EndsWith("外部编辑内容", StringComparison.Ordinal),
            "conflict protection preserves externally edited files");
        project = RoleProject.Open(project.Root);
        var recent = new RecentProjects(Path.Combine(root, "recent")); recent.Touch(project.Root, "测试角色"); recent.Touch(project.Root, "测试角色更新");
        Check(recent.List().Count == 1 && recent.List()[0].Name == "测试角色更新", "recent projects are persisted and deduplicated");
        recent.Remove(project.Root); Check(recent.List().Count == 0, "recent entry removal leaves the project intact");
        Check(Directory.Exists(project.Root), "recent removal does not delete role data");
        var preview = MarkdownPreview.Render("# 标题\n\n**加粗**与普通文本。\n\n- 项目一\n- 项目二\n\n> 引用\n\n<script>doNotRun()</script>");
        Check(preview.Blocks.OfType<Paragraph>().Any(x => x.FontSize == 26) && preview.Blocks.OfType<System.Windows.Documents.List>().Any(), "native Markdown preview renders headings and lists without a browser");
        var shell = new MainWindow(recent);
        Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "home.png"), 1240, 780);
        RoleProject? wizardProject = null;
        using (var wizard = new WizardView(x => wizardProject = x, () => { }))
        {
            Snapshot(wizard, Path.Combine(output, "wizard-information.png"), 1180, 740);
            var inputs = Logical<TextBox>(wizard).ToArray();
            inputs[0].Text = "向导角色"; inputs[2].Text = "原创世界";
            Click(wizard, "下一步");
            var setting = Logical<TextBox>(wizard).First(x => x.AcceptsReturn); setting.Text = "# 角色设定\n\n你是向导角色，语气轻松。";
            Snapshot(wizard, Path.Combine(output, "wizard-prompt.png"), 1180, 740);
            Click(wizard, "上一步"); Check(Logical<TextBox>(wizard).First().Text == "向导角色", "wizard back navigation preserves entered identity");
            Click(wizard, "下一步"); Check(Logical<TextBox>(wizard).First(x => x.AcceptsReturn).Text.Contains("语气轻松", StringComparison.Ordinal), "wizard preserves the edited prompt across steps");
            Click(wizard, "下一步"); Snapshot(wizard, Path.Combine(output, "wizard-audio.png"), 1180, 740);
            Click(wizard, "下一步"); Logical<TextBox>(wizard).Single().Text = root;
            Click(wizard, "创建并开始编辑");
            Check(wizardProject is not null && RoleLibrary.Load(wizardProject.Root).Manifest.Source == "原创世界", "OOBE creates a complete role project and reaches the editor callback");
        }
        shell.UseProject(project);
        var editor = shell.Editor!; Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "editor-fields.png"), 1280, 800);
        editor.PromptEditor.Text += "\n编辑器回归测试。";
        Check(project.PromptText.EndsWith("编辑器回归测试。", StringComparison.Ordinal) && editor.HasChanges, "Markdown editor writes into the project buffer");
        shell.Save(); Check(!editor.HasChanges, "save action commits current editor buffers");
        editor.ConfigModes.SelectedIndex = 1;
        editor.JsonEditor.Text = RoleProject.Serialize(project.Manifest() with { Greeting = "源码修改后的开场白" });
        editor.ConfigModes.SelectedIndex = 0;
        Check(Logical<TextBox>(editor).Any(x => Equals(x.ToolTip, "greeting") && x.Text == "源码修改后的开场白"), "JSON source edits synchronize back into the fixed field editor");
        var sourceField = Logical<TextBox>(editor).Single(x => Equals(x.ToolTip, "source")); sourceField.Text = "编辑后的来源";
        Check(project.Manifest().Source == "编辑后的来源" && editor.JsonEditor.Text.Contains("编辑后的来源", StringComparison.Ordinal), "field edits synchronize into role.json source");
        shell.Save(); editor.ConfigModes.SelectedIndex = 1; Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "editor-json.png"), 1280, 800);
        editor.SelectFile(1); Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "editor-markdown.png"), 1380, 840);
        var editorOrigin = editor.PromptEditor.TranslatePoint(new Point(), (UIElement)shell.Content);
        Check(editorOrigin.Y < 110 && editorOrigin.X < 310, "bottom Markdown tabs leave the editor top and left edges unobstructed");
        var modes = editor.MarkdownModes[0];
        Check(modes.TabStripPlacement == Dock.Bottom, "Markdown view tabs are placed at the bottom");
        var beforeModeSwitch = editor.PromptEditor.Text;
        var document = editor.PromptEditor.Editor.Document;
        document.Insert(document.TextLength, "\n切换视图后的撤销测试。");
        editor.PromptEditor.Editor.CaretOffset = document.TextLength;
        var caretOffset = editor.PromptEditor.Editor.CaretOffset;
        modes.SelectedIndex = 0; Check(editor.PromptEditor.Visibility == Visibility.Visible, "edit mode keeps the source editor visible");
        modes.SelectedIndex = 2; Check(editor.PromptEditor.Visibility == Visibility.Collapsed, "preview mode dedicates the workspace to Markdown preview");
        Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "editor-preview.png"), 1280, 800);
        modes.SelectedIndex = 1;
        Check(editor.PromptEditor.Editor.Document == document && editor.PromptEditor.Editor.CaretOffset == caretOffset && document.UndoStack.CanUndo && editor.PromptEditor.Visibility == Visibility.Visible,
            "view switching preserves document, undo history and caret position");
        document.UndoStack.Undo(); Check(editor.PromptEditor.Text == beforeModeSwitch, "undo still works after switching between edit, split and preview");
        shell.Save();
        Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "editor-narrow.png"), 960, 680);
        editor.SelectFile(3); Snapshot((FrameworkElement)shell.Content, Path.Combine(output, "editor-audio.png"), 1280, 800);
        Check(editor.PromptEditor.Editor.ShowLineNumbers && editor.JsonEditor.Editor.SyntaxHighlighting is not null, "code editors include line numbers, syntax highlighting and search");
        Check(!Directory.EnumerateFiles(AppContext.BaseDirectory, "*.onnx").Any() && !File.Exists(Path.Combine(AppContext.BaseDirectory, "onnxruntime.dll")), "role studio runs independently of ASR models and ONNX Runtime");
        editor.Dispose();
        report.AppendLine("Screenshots and isolated role fixtures: " + output);
        File.WriteAllText(Path.Combine(output, "checks.txt"), report.ToString());
    }
    private static void Click(DependencyObject root, string label)
    {
        var button = Logical<Button>(root).Single(x => Label(x) == label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static string Label(Button button) => button.Content is StackPanel panel ? string.Concat(panel.Children.OfType<TextBlock>().Select(x => x.Text)) : button.Content?.ToString() ?? "";
    internal static IEnumerable<T> Logical<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T item) yield return item;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var nested in Logical<T>(child)) yield return nested;
    }
    private static void Snapshot(FrameworkElement view, string path, int width, int height)
    {
        view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
}
