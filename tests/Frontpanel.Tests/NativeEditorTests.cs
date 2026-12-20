using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Frontpanel.Core;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: AvaloniaTestApplication(typeof(Frontpanel.Tests.NativeEditorTests))]

namespace Frontpanel.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NativeEditorTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new());

    private static async Task InStudio(Action<MainWindow> exercise, bool start = false, string? profile = null)
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(NativeEditorTests).Assembly);
        await session.Dispatch(() =>
        {
            var home = Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME");
            using var temp = new TestProfile(profile);
            Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", temp.Path);
            try
            {
                ExerciseWindow(exercise, start);
            }
            finally { Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", home); }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
    }

    private sealed class TestProfile(string? path = null) : IDisposable
    {
        public string Path { get; } = path ?? Directory.CreateTempSubdirectory("frontpanel-studio-").FullName;
        public void Dispose()
        {
            if (path == null) Directory.Delete(Path, recursive: true);
        }
    }

    private static void ExerciseWindow(Action<MainWindow> exercise, bool start)
    {
        var window = new MainWindow();
        try
        {
            window.Show();
            Layout(window);
            if (!start) Click(window, Find<StartScreen>(window, "Start").FindControl<Button>("TryExample")!);
            exercise(window);
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            Layout(window);
            if (window.IsVisible) window.Close();
            Until(window, () =>
            {
                if (window.OwnedWindows.SingleOrDefault() is { Title: "Unsaved changes" } prompt)
                    Answer(prompt, "Discard");
                return !window.IsVisible;
            });
        }
    }

    private static void Until(Window window, Func<bool> condition) =>
        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            Layout(window);
            return condition();
        }, TimeSpan.FromSeconds(4)), "Studio did not settle.");

    private static void Answer(Window prompt, string choice)
    {
        Layout(prompt);
        Click(prompt, All<Button>(prompt).Single(b => Equals(b.Content, choice)));
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static T Find<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static IEnumerable<T> All<T>(Window window) where T : Control => window.GetVisualDescendants().OfType<T>();
    private static Border Box(Window window, string id) => All<Border>(window).Single(b => Equals(b.Tag, id));
    private static IEnumerable<Button> Tokens(Window window) =>
        Find<Panel>(window, "Tokens").GetVisualDescendants().OfType<Button>();
    private static Button Token(Window window, int index) => Tokens(window).Single(b => Equals(b.Tag, index));
    private static Point Center(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Button button)
    {
        var point = Center(button, window);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Layout(window);
    }

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        if (window.IsVisible)
        {
            window.KeyReleaseQwerty(key, modifiers);
            Layout(window);
        }
    }

    private static void Submit(Window window, string button, string text)
    {
        if (button == "NewCommand") Press(window, PhysicalKey.N, RawInputModifiers.Control);
        else Click(window, Find<Button>(window, button));
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        All<TextBox>(dialog).Single().Text = text;
        Press(dialog, PhysicalKey.Enter, RawInputModifiers.Control);
        Layout(window);
        Assert.IsFalse(window.OwnedWindows.Any(), "Command dialog did not close.");
    }

    private static string Profile => Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME")!;
    private static int TabCount(MainWindow window) => Find<StackPanel>(window, "Tabs").Children.Count;
    private static TextBox Setting(MainWindow window, string value) =>
        Find<StackPanel>(window, "Settings").GetVisualDescendants().OfType<TextBox>().Single(b => b.Text == value);

    [TestMethod]
    public Task TabsKeepSeparatePreviewsHistoryAndStartDrafts() => InStudio(window =>
    {
        var firstRun = All<RunPanel>(window).Single();
        All<Slider>(window).Single().Value = 34;
        Layout(window);
        Assert.IsFalse(window.Title!.StartsWith('*'));
        Setting(window, "Quality (CRF)").Text = "Compression";
        Layout(window);
        Assert.IsTrue(window.Title.StartsWith('*'));
        Click(window, Find<Button>(window, "Compact"));
        Submit(window, "NewCommand", "probe --level 19");
        Assert.AreEqual(2, TabCount(window));
        Assert.AreNotSame(firstRun, All<RunPanel>(window).Single());
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.AreEqual("34", Token(window, 5).Content);
        Assert.AreSame(firstRun, All<RunPanel>(window).Single());
        Assert.IsTrue(Find<Button>(window, "Compact").Classes.Contains("active"));
        Assert.IsNotNull(Setting(window, "Compression"));
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.IsFalse(window.Title.StartsWith('*'));
        Press(window, PhysicalKey.T, RawInputModifiers.Control);
        var start = Find<StartScreen>(window, "Start");
        Assert.IsTrue(start.IsVisible);
        start.FindControl<TextBox>("CommandInput")!.Text = "unfinished";
        Press(window, PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.AreEqual("19", Token(window, 1).Content);
        Click(window, Find<Button>(window, "Home"));
        Assert.AreEqual("unfinished", start.FindControl<TextBox>("CommandInput")!.Text);
        Assert.IsFalse(start.FindControl<StackPanel>("RecoverySection")!.IsVisible);
    });

    [TestMethod]
    public Task ProfileFilesCannotBeReplacedBySaveAs() => InStudio(window =>
    {
        Directory.CreateDirectory(Profile);
        foreach (var name in new[] { "sdk.json", "executable.json", "recent.json", "library.json", "profiles.json" })
        {
            var path = Path.Combine(Profile, name);
            File.WriteAllText(path, "preserve");
            window.PickSavePath = _ => Task.FromResult<string?>(path);
            Press(window, PhysicalKey.S, RawInputModifiers.Control | RawInputModifiers.Shift);
            Until(window, () => Find<Grid>(window, "Designer").IsEnabled);
            Assert.AreEqual("preserve", File.ReadAllText(path), name);
        }
    });

    [TestMethod]
    public Task SaveCopyAfterConflictRequiresAnUnusedDestination() => InStudio(window =>
    {
        string path = Path.Combine(Profile, "original.json"), copy = Path.Combine(Profile, "edited.json");
        var paths = new Queue<string?>([path, path, null, copy]);
        window.PickSavePath = _ => Task.FromResult(paths.Dequeue());
        void WaitForSave() => Until(window, () => Find<Grid>(window, "Designer").IsEnabled);
        Press(window, PhysicalKey.S, RawInputModifiers.Control);
        WaitForSave();
        var original = File.ReadAllText(path);
        Setting(window, "Quality (CRF)").Text = "Local edit";
        File.Delete(path);
        Press(window, PhysicalKey.S, RawInputModifiers.Control);
        WaitForSave();
        var action = Find<Button>(window, "SaveCopy");
        Assert.IsTrue(action.IsVisible);
        File.WriteAllText(path, original);
        for (int i = 0; i < 3; i++)
        {
            Click(window, action);
            WaitForSave();
            Assert.AreEqual(original, File.ReadAllText(path));
            Assert.AreEqual(i < 2, action.IsVisible);
        }
        Assert.Contains("Local edit", File.ReadAllText(copy));
        Assert.IsFalse(window.Title!.StartsWith('*'));
    });

    [TestMethod]
    public Task DiagnosticsOnStartShowsOnlyTheReportAndHandlesClipboardFailure() => InStudio(window =>
    {
        Directory.CreateDirectory(Profile);
        File.WriteAllText(Path.Combine(Profile, "library.json"), "secret-invalid-library");
        var start = Find<StartScreen>(window, "Start");
        start.FindControl<TextBox>("CommandInput")!.Text = "tool --secret sensitive-text";
        window.Width = window.MinWidth;
        Layout(window);
        Click(window, start.FindControl<Button>("DiagnosticsButton")!);
        var dialog = window.OwnedWindows.Single();
        dialog.Width = dialog.MinWidth;
        Layout(dialog);
        var report = All<TextBox>(dialog).Single();
        Assert.Contains("Unavailable", report.Text!);
        window.CopyReport = (_, _) => throw new InvalidOperationException();
        Answer(dialog, "Copy report");
        Assert.IsTrue(All<TextBlock>(dialog).Any(t => t.Text?.StartsWith("Clipboard unavailable") == true));
        string? copied = null;
        window.CopyReport = (_, value) => { copied = value; return Task.CompletedTask; };
        Answer(dialog, "Copy report");
        Assert.AreEqual(report.Text, copied);
        Assert.IsFalse(copied!.Contains("secret") || copied.Contains(Profile));
        Assert.AreEqual("secret-invalid-library", File.ReadAllText(Path.Combine(Profile, "library.json")));
        Answer(dialog, "Close");
    }, start: true);

    [TestMethod]
    public Task DiagnosticsCanRetryRecoveryWithoutSharingPrivateValues() => InStudio(window =>
    {
        Directory.CreateDirectory(Profile);
        var blocked = Path.Combine(Profile, "Recovery");
        File.WriteAllText(blocked, "keep");
        var start = Find<StartScreen>(window, "Start");
        start.FindControl<TextBox>("CommandInput")!.Text = "private-tool --secret secret-value";
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Press(window, PhysicalKey.F1);
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        var report = All<TextBox>(dialog).Single();
        Assert.Contains("Recovery", report.Text!);
        Assert.Contains("Unavailable", report.Text!);
        foreach (var value in new[] { Profile, "private-tool", "secret-value", "--secret" })
            Assert.IsFalse(report.Text!.Contains(value));
        File.Delete(blocked);
        Answer(dialog, "Retry recovery");
        Until(dialog, () => report.Text!.Contains("Recovery") && !report.Text.Contains("Unavailable"));
        Assert.Contains("secret-value", File.ReadAllText(Directory.GetFiles(blocked, "*.json").Single()));
        Answer(dialog, "Close");
        Assert.AreEqual("Unsaved design", Find<TextBlock>(window, "DocumentName").Text);
    }, start: true);

    [TestMethod]
    public Task SaveAsAndDirectSaveRespectDiskChangesAndOtherTabs() => InStudio(window =>
    {
        string a = Path.Combine(Profile, "first.json"), b = Path.Combine(Profile, "second.json");
        var paths = new Queue<string?>([a, b, b, null]);
        window.PickSavePath = _ => Task.FromResult(paths.Dequeue());
        void Save(bool copy)
        {
            Press(window, PhysicalKey.S, RawInputModifiers.Control | (copy ? RawInputModifiers.Shift : 0));
            Until(window, () => Find<Grid>(window, "Designer").IsEnabled);
        }

        Save(false);
        var original = File.ReadAllText(a);
        Setting(window, "Quality (CRF)").Text = "Target";
        Save(true);
        Assert.AreEqual(original, File.ReadAllText(a));
        Assert.Contains("Target", File.ReadAllText(b));
        Setting(window, "Target").Text = "Bitrate";
        Save(false);
        Assert.Contains("Bitrate", File.ReadAllText(b));
        Assert.AreEqual(2, paths.Count);
        Assert.IsFalse(window.Title!.StartsWith('*'));
        Setting(window, "Bitrate").Text = "Local";
        File.WriteAllText(b, original);
        Save(false);
        Assert.AreEqual(original, File.ReadAllText(b));
        Assert.Contains("outside Studio", Find<TextBlock>(window, "StatusLine").Text!);
        Assert.IsTrue(window.Title.StartsWith('*'));

        void OpenRecent(int index)
        {
            Press(window, PhysicalKey.T, RawInputModifiers.Control);
            var recent = Find<StartScreen>(window, "Start").FindControl<StackPanel>("RecentFiles")!;
            Click(window, (Button)recent.Children[index]);
            Until(window, () => Find<Grid>(window, "Designer").IsEnabled);
        }

        OpenRecent(0);
        Assert.AreEqual(1, TabCount(window));
        Assert.IsNotNull(Setting(window, "Local"));
        OpenRecent(1);
        Assert.AreEqual(2, TabCount(window));
        Save(true);
        Assert.Contains("another tab", Find<TextBlock>(window, "StatusLine").Text!);
        Save(true);
        Assert.AreEqual(original, File.ReadAllText(b));
        Assert.IsTrue(window.Title.Contains("first.json"));
    });

    [TestMethod]
    public Task CancelDuringExitKeepsEveryTabAndSaveCancellationKeepsRecovery() => InStudio(window =>
    {
        Submit(window, "NewCommand", "first 1");
        Submit(window, "NewCommand", "second 2");
        window.Close();
        Layout(window);
        Answer(window.OwnedWindows.Single(), "Discard");
        Layout(window);
        Answer(window.OwnedWindows.Single(), "Cancel");
        Layout(window);
        Assert.IsTrue(window.IsVisible);
        Assert.AreEqual(3, TabCount(window));
        window.PickSavePath = _ => Task.FromResult<string?>(null);
        Press(window, PhysicalKey.W, RawInputModifiers.Control);
        Answer(window.OwnedWindows.Single(), "Save");
        Layout(window);
        Assert.AreEqual(3, TabCount(window));
        string folder = Path.Combine(Profile, "Recovery");
        Until(window, () => Directory.GetFiles(folder, "*.json").Length == 2);
        var saved = Path.Combine(Profile, "saved.json");
        window.PickSavePath = _ => Task.FromResult<string?>(saved);
        Press(window, PhysicalKey.W, RawInputModifiers.Control);
        Answer(window.OwnedWindows.Single(), "Save");
        Until(window, () => TabCount(window) == 2);
        Assert.AreEqual("second", ProjectJson.Read(File.ReadAllText(saved)).Tool);
        Assert.AreEqual(1, Directory.GetFiles(folder, "*.json").Length);
    });

    [TestMethod]
    public async Task RecoveryOffersOnlyOrphansAndRestoresAsUnsaved()
    {
        using var temp = new TestProfile();
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Recovery")).FullName;
        var session = new EditorSession();
        session.Import("probe --quality 22");
        var orphan = Path.Combine(folder, $"{Guid.NewGuid():N}.json");
        var locked = Path.Combine(folder, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(orphan, ProjectJson.Write(session.Design));
        File.WriteAllText(locked, ProjectJson.Write(session.Design));
        using var lease = new RecoveryCopy(locked);
        lease.Acquire();
        File.WriteAllText(Path.Combine(folder, "unknown.json"), "{}");
        await InStudio(window =>
        {
            var start = Find<StartScreen>(window, "Start");
            var list = start.FindControl<StackPanel>("RecoveryFiles")!;
            Assert.AreEqual(1, list.Children.Count);
            Click(window, list.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Restore")));
            Until(window, () => !start.IsVisible);
            Assert.AreEqual("22", Token(window, 1).Content);
            Assert.IsTrue(window.Title!.StartsWith('*'));
            Press(window, PhysicalKey.W, RawInputModifiers.Control);
            Answer(window.OwnedWindows.Single(), "Discard");
            Until(window, () => start.IsVisible);
            Assert.IsFalse(File.Exists(orphan));
            Assert.IsTrue(File.Exists(locked));
        }, start: true, profile: temp.Path);
    }

    [TestMethod]
    public Task RecoveryTracksValidEditsAndExcludesSessionValues() => InStudio(window =>
    {
        var label = Setting(window, "Quality (CRF)");
        var max = Setting(window, "51");
        foreach (var invalid in new[] { "", "0", " -1", "1.5", "2147483648", "17", "-4" })
        {
            max.Text = invalid;
            Layout(window);
            Assert.AreEqual(51d, All<Slider>(window).Single().Maximum);
            Assert.IsFalse(window.Title!.StartsWith('*'));
            Assert.IsTrue(All<TextBlock>(window).Any(t => t.IsVisible && t.Text?.Contains("last valid") == true));
        }
        max.Text = "51";
        for (int i = 0; i < 15; i++) label.Text = $"Quality {i}";
        string folder = Path.Combine(Profile, "Recovery");
        Until(window, () => Directory.GetFiles(folder, "*.json").SingleOrDefault() is { } path &&
            File.ReadAllText(path).Contains("Quality 14"));
        var json = File.ReadAllText(Directory.GetFiles(folder, "*.json").Single());
        Assert.IsFalse(json.Contains("input.mp4") || json.Contains("output.mp4"));
        label.Text = "Quality (CRF)";
        Until(window, () => Directory.GetFiles(folder, "*.json").Length == 0);
        Assert.IsFalse(window.Title!.StartsWith('*'));
    });

    [TestMethod]
    public Task ContextActionsTargetTheClickedFieldAndKeepOneTab() => InStudio(window =>
    {
        void Invoke(Control item, string title)
        {
            var action = item.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, title));
            Assert.IsTrue(action.IsEnabled);
            action.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Layout(window);
        }

        Button Layer(int index) => Find<StackPanel>(window, "Layers").Children.OfType<Button>()
            .Single(button => Equals(button.Tag, index));
        Invoke(Layer(3), "Edit field");
        Assert.AreEqual("Codec", Find<TextBlock>(window, "InspectorTitle").Text);
        Invoke(Layer(3), "Move earlier");
        Assert.AreSame(Layer(3), Find<StackPanel>(window, "Layers").Children[0]);
        Invoke(Token(window, 3), "Unbind field");
        Assert.IsFalse(Token(window, 3).Classes.Contains("bound"));
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.IsTrue(Token(window, 3).Classes.Contains("bound"));
        Submit(window, "NewCommand", "probe 1");
        Submit(window, "NewCommand", "probe 2");
        Assert.IsTrue(window.Title!.Contains("probe (2)"));
        Invoke(Find<StackPanel>(window, "Tabs").Children[0], "Close other tabs");
        Answer(window.OwnedWindows.Single(), "Discard");
        Layout(window);
        Answer(window.OwnedWindows.Single(), "Discard");
        Until(window, () => TabCount(window) == 1);
        Assert.AreEqual("Codec", Find<TextBlock>(window, "InspectorTitle").Text);
    });

    [TestMethod]
    public async Task BrokenRecoveryCanBeDiscardedAndUnwritableProfilesStillAllowSave()
    {
        using var temp = new TestProfile();
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Recovery")).FullName;
        var bad = Path.Combine(folder, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(bad, "{");
        await InStudio(window =>
        {
            var start = Find<StartScreen>(window, "Start");
            var list = start.FindControl<StackPanel>("RecoveryFiles")!;
            Button Action(string name) => list.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, name));
            Click(window, Action("Restore"));
            Until(window, () => start.FindControl<TextBlock>("Problem")!.IsVisible);
            Assert.IsTrue(start.IsVisible && File.Exists(bad));
            Click(window, Action("Discard"));
            Answer(window.OwnedWindows.Single(), "Cancel");
            Layout(window);
            Assert.IsTrue(File.Exists(bad));
            Click(window, Action("Discard"));
            Answer(window.OwnedWindows.Single(), "Discard");
            Until(window, () => list.Children.Count == 0);
            Assert.IsFalse(File.Exists(bad));
            Directory.Delete(folder);
            File.WriteAllText(folder, "blocking file");
            start.FindControl<TextBox>("CommandInput")!.Text = "example --help";
            Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.AreEqual("Recovery error", Find<TextBlock>(window, "DocumentName").Text);
            var path = Path.Combine(temp.Path, "manual-save.json");
            window.PickSavePath = _ => Task.FromResult<string?>(path);
            Press(window, PhysicalKey.S, RawInputModifiers.Control);
            Until(window, () => !window.Title!.StartsWith('*'));
            Assert.AreEqual("example", ProjectJson.Read(File.ReadAllText(path)).Tool);
            Assert.AreEqual("manual-save.json", Find<TextBlock>(window, "DocumentName").Text);
        }, start: true, profile: temp.Path);
    }

    [TestMethod]
    public Task StartScreenOnlyImportsOnRequest() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        var input = start.FindControl<TextBox>("CommandInput")!;
        Assert.IsTrue(start.IsVisible && input.IsFocused);
        input.Text = "probe x | unsafe";
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.IsTrue(start.IsVisible && start.FindControl<TextBlock>("Problem")!.IsVisible);
        Assert.AreEqual("|", input.SelectedText);
        input.Text = "probe --tag \"A λ\" --tag \"A λ\"";
        Assert.IsTrue(start.FindControl<TextBlock>("ArgumentCount")!.Text!.StartsWith("4 arguments"));
        Assert.AreEqual(5, start.FindControl<StackPanel>("Arguments")!.Children.Count);
        Assert.IsTrue(start.IsVisible);
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.IsFalse(start.IsVisible);
        Assert.AreEqual(ThemeVariant.Dark, Find<ThemeVariantScope>(window, "FormTheme").ActualThemeVariant);
        Assert.AreEqual("A λ", Token(window, 1).Content);
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    }, start: true);

    private static Window FindAction(Window window, string query)
    {
        Press(window, PhysicalKey.K, RawInputModifiers.Control);
        var actions = window.OwnedWindows.Single();
        Assert.AreEqual("Studio actions", actions.Title);
        Layout(actions);
        var search = All<TextBox>(actions).Single();
        Assert.IsTrue(search.IsFocused);
        search.Text = query;
        Layout(actions);
        return actions;
    }

    [TestMethod]
    public Task ActionSearchPreservesDraftAndNavigatesLibrary() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        var input = start.FindControl<TextBox>("CommandInput")!;
        input.Text = "probe --key private-draft";
        var actions = FindAction(window, "no such action");
        Press(actions, PhysicalKey.Enter);
        Assert.IsTrue(actions.IsVisible);
        Press(actions, PhysicalKey.Escape);
        Layout(window);
        Assert.IsTrue(input.IsFocused);
        Assert.AreEqual("probe --key private-draft", input.Text);
        Click(window, start.FindControl<Button>("FindActions")!);
        actions = window.OwnedWindows.Single();
        Layout(actions);
        All<TextBox>(actions).Single().Text = "templates";
        Press(actions, PhysicalKey.Enter);
        Layout(window);
        var library = window.OwnedWindows.Single();
        Layout(library);
        Assert.AreEqual("Project library", library.Title);
        var search = All<TextBox>(library).Single();
        search.Text = "ffmpeg";
        Press(library, PhysicalKey.ArrowDown);
        Press(library, PhysicalKey.ArrowDown);
        Press(library, PhysicalKey.ArrowUp);
        Assert.IsTrue(search.IsFocused);
        Press(library, PhysicalKey.Enter);
        Layout(window);
        Assert.AreEqual("Extract MP3", Find<TextBlock>(window, "AppTitle").Text);
        Press(window, PhysicalKey.T, RawInputModifiers.Control);
        Assert.AreEqual("probe --key private-draft", input.Text);
        Press(FindAction(window, "switch mp3"), PhysicalKey.Enter);
        Layout(window);
        Assert.IsFalse(start.IsVisible);
        Assert.AreEqual(1, TabCount(window));
    }, start: true);

    [TestMethod]
    public Task ActionSearchJumpsFromPreviewToFieldWithoutChangingValues() => InStudio(window =>
    {
        var path = Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single();
        path.Text = "private clip.mp4";
        Click(window, Find<Button>(window, "PreviewMode"));
        var actions = FindAction(window, "private clip");
        Assert.IsFalse(All<Button>(actions).Any(b => b.Classes.Contains("active")));
        All<TextBox>(actions).Single().Text = "quality -CRF";
        Press(actions, PhysicalKey.Enter);
        Layout(window);
        Assert.IsTrue(Find<Button>(window, "DesignMode").Classes.Contains("active"));
        Assert.IsTrue(Box(window, "quality").Classes.Contains("active"));
        Assert.AreEqual("private clip.mp4", Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single().Text);
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    });

    [TestMethod]
    public Task ActionSearchFindsEveryUseOfALinkedFieldAndSingleSwitches() => InStudio(window =>
    {
        var design = new Project(1, "Linked", "terminal", "dark", "probe",
            [new Argument.Literal("--first"), new Argument.Reference("tag"),
                new Argument.Literal("--second"), new Argument.Reference("tag"), new Argument.Conditional("details", ["--verbose"])],
            [new("tag", "text", "Tag"), new("details", "checkbox", "Details")], [["tag"], ["details"]]);
        new StudioLibrary(Profile).SaveTemplate("Linked", design);
        Press(window, PhysicalKey.L, RawInputModifiers.Control);
        var library = window.OwnedWindows.Single();
        Layout(library);
        All<TextBox>(library).Single().Text = "Linked";
        Press(library, PhysicalKey.Enter);
        Layout(window);
        Press(FindAction(window, "--second"), PhysicalKey.Enter);
        Layout(window);
        Assert.AreEqual("--second   ·   Argument 4", Find<TextBlock>(window, "ArgumentInfo").Text);
        Press(FindAction(window, "--verbose"), PhysicalKey.Enter);
        Layout(window);
        Assert.IsTrue(Box(window, "details").Classes.Contains("active"));
    }, start: true);

    [TestMethod]
    public Task LibrarySearchResetsSelectionAndNeverChoosesRemove() => InStudio(window =>
    {
        var store = new StudioLibrary(Profile);
        File.WriteAllText(store.FileName, """{"Pinned":[],"Templates":[{"Name":"Unreadable","Design":"{}"}]}""");
        Press(window, PhysicalKey.L, RawInputModifiers.Control);
        var library = window.OwnedWindows.Single();
        Layout(library);
        var search = All<TextBox>(library).Single();
        for (int step = 0; step < 8; step++) Press(library, PhysicalKey.ArrowDown);
        Assert.IsTrue(All<ScrollViewer>(library).Any(s => s.Offset.Y > 0));
        search.Text = "Unreadable";
        Layout(library);
        Press(library, PhysicalKey.Enter);
        Assert.IsTrue(library.IsVisible && !library.OwnedWindows.Any());
        Assert.IsTrue(All<ScrollViewer>(library).All(s => s.Offset.Y == 0));
        search.Text = "unknown";
        Answer(library, "Clear search");
        Assert.IsTrue(search.IsFocused);
        Press(library, PhysicalKey.Enter);
        Layout(window);
        Assert.AreEqual("Video Compressor", Find<TextBlock>(window, "AppTitle").Text);
        Assert.AreEqual("Unreadable", store.Read().Templates.Single().Name);
    }, start: true);

    [TestMethod]
    public Task SuggestionsCanBeInspectedWithoutBindingAndProfilesAreReachable() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        start.FindControl<TextBox>("CommandInput")!.Text = "probe --quality 18 --codec h264";
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        var layers = Find<StackPanel>(window, "Layers");
        Assert.AreEqual("Suggested fields", Find<TextBlock>(window, "FieldsHeading").Text);
        Assert.IsFalse(Find<TextBlock>(window, "FieldCount").IsVisible);
        Click(window, layers.Children.OfType<Button>().Single(b => Equals(b.Tag, 3)));
        Assert.IsTrue(Token(window, 3).Classes.Contains("active"));
        Press(FindAction(window, "--quality"), PhysicalKey.Enter);
        Layout(window);
        Assert.IsTrue(Token(window, 1).Classes.Contains("active"));
        Assert.AreEqual("0", Find<TextBlock>(window, "FieldCount").Text);
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        Press(FindAction(window, "manage profiles"), PhysicalKey.Enter);
        Layout(window);
        var library = window.OwnedWindows.Single();
        Layout(library);
        Assert.IsTrue(All<TextBlock>(library).Any(t => t.Text == "No custom profiles yet"));
        Answer(library, "Edit tool profile…");
        Layout(window);
        Assert.AreEqual("Tool profile", window.OwnedWindows.Single().Title);
    }, start: true);

    [TestMethod]
    public Task StartActionsFitAtMinimumSizeAndOpenExample() => InStudio(window =>
    {
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Layout(window);
        var start = Find<StartScreen>(window, "Start");
        var command = start.FindControl<Border>("CommandBox")!;
        var example = start.FindControl<Button>("TryExample")!;
        var import = start.FindControl<Button>("ImportCommand")!;
        Assert.IsTrue(command.Bounds.Right < example.Bounds.Left);
        Assert.IsTrue(import.TranslatePoint(new Point(import.Bounds.Width, 0), command)!.Value.X < command.Bounds.Width);
        Assert.IsTrue(start.FindControl<TextBox>("CommandInput")!.IsFocused);
        var top = Center(command, window).Y;
        start.FindControl<TextBox>("CommandInput")!.Text = "ffmpeg -i input.mp4 output.mp4";
        Layout(window);
        Assert.AreEqual(top, Center(command, window).Y, 1);
        Click(window, example);
        Assert.IsFalse(start.IsVisible);
        Assert.AreEqual("Video Compressor", Find<TextBlock>(window, "AppTitle").Text);
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    }, start: true);

    [TestMethod]
    public async Task RecentDesignsIgnoreMissingFilesUntilChosenAndCanBeCleared()
    {
        var folder = Directory.CreateTempSubdirectory("frontpanel history ");
        string? home = Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME");
        try
        {
            Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", folder.FullName);
            var history = Path.Combine(folder.FullName, "recent.json");
            var missing = Path.Combine(folder.FullName, "Missing design.json");
            File.WriteAllText(history, System.Text.Json.JsonSerializer.Serialize(new[] { missing, missing, "relative.json" }));
            await InStudio(window =>
            {
                var start = Find<StartScreen>(window, "Start");
                var recent = start.FindControl<StackPanel>("RecentFiles")!;
                Assert.AreEqual(1, recent.Children.Count);
                var error = start.FindControl<TextBlock>("Problem")!;
                Assert.IsFalse(error.IsVisible);
                Click(window, (Button)recent.Children.Single());
                Assert.IsTrue(start.IsVisible && error.IsVisible);
                Click(window, start.FindControl<Button>("ClearRecent")!);
                Assert.IsFalse(File.Exists(history));
                Assert.AreEqual(0, recent.Children.Count);
            }, start: true, profile: folder.FullName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", home);
            folder.Delete(true);
        }
    }

    [TestMethod]
    public Task RecentDesignRecoveryRemovesOnlyTheChosenEntry() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        var missing = Path.Combine(Profile, "Moved", "old.json");
        var keep = Path.Combine(Profile, "keep.json");
        File.WriteAllText(keep, ProjectTests.VideoJson);
        start.Remember(keep);
        start.Remember(missing);
        start.ShowRecent();
        var input = start.FindControl<TextBox>("CommandInput")!;
        input.Text = "probe --draft";
        var recent = start.FindControl<StackPanel>("RecentFiles")!;
        Layout(window);
        Click(window, (Button)recent.Children[0]);
        var remove = start.FindControl<Button>("RemoveRecent")!;
        Assert.IsNotNull(remove);
        Assert.IsTrue(remove.IsEffectivelyVisible);
        Click(window, remove);
        CollectionAssert.AreEqual(new[] { keep }, start.ReadRecent());
        Assert.IsFalse(remove.IsEffectivelyVisible);
        Assert.AreEqual("probe --draft", input.Text);
        Assert.IsTrue(File.Exists(keep));
    }, start: true);

    [TestMethod]
    public Task RecentDesignRelocationRequiresASuccessfulOpen() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        string missing = Path.Combine(Profile, "old.json");
        string moved = Path.Combine(Profile, "new.json");
        string broken = Path.Combine(Profile, "broken.json");
        File.WriteAllText(moved, ProjectTests.VideoJson);
        File.WriteAllText(broken, "{}");
        start.Remember(missing);
        start.ShowRecent();
        Layout(window);
        Click(window, (Button)start.FindControl<StackPanel>("RecentFiles")!.Children.Single());
        var locate = start.FindControl<Button>("LocateRecent")!;
        foreach (var choice in new string?[] { null, broken })
        {
            window.PickOpenPath = () => Task.FromResult(choice);
            Click(window, locate);
            Until(window, () => start.IsEnabled);
            CollectionAssert.AreEqual(new[] { missing }, start.ReadRecent());
            Assert.IsTrue(locate.IsEffectivelyVisible);
        }
        window.PickOpenPath = () => Task.FromResult<string?>(moved);
        Click(window, locate);
        Until(window, () => !start.IsVisible && start.IsEnabled);
        CollectionAssert.AreEqual(new[] { moved }, start.ReadRecent());
        Assert.AreEqual("Video Compressor", Find<TextBlock>(window, "AppTitle").Text);
    }, start: true);

    [TestMethod]
    public async Task MissingToolRequiresExplicitReselection()
    {
        using var temp = new TestProfile();
        string exe = Path.Combine(temp.Path, "missing.exe");
        File.WriteAllText(exe, "");
        new ToolSelection(Path.Combine(temp.Path, "executable.json")).Select("ffmpeg", exe);
        File.Delete(exe);
        await InStudio(window =>
        {
            var panel = All<RunPanel>(window).Single();
            Assert.IsFalse(panel.FindControl<Button>("RunButton")!.IsEnabled);
            Assert.AreEqual("Locate tool", panel.FindControl<TextBlock>("ToolAction")!.Text);
            Assert.Contains("missing", panel.FindControl<SelectableTextBlock>("Resolved")!.Text!);
        }, profile: temp.Path);
    }

    [TestMethod]
    public Task StudioStaysDarkAcrossProjectThemes() => InStudio(window =>
    {
        var scope = Find<ThemeVariantScope>(window, "FormTheme");
        Assert.AreEqual(ThemeVariant.Dark, window.ActualThemeVariant);
        Assert.AreEqual(ThemeVariant.Dark, scope.ActualThemeVariant);
        var layers = Find<StackPanel>(window, "Layers");
        Assert.IsTrue(layers.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Integer slider"));
        foreach (var name in new[] { "SaveButton", "ToggleFields", "Appearance", "UndoButton", "RedoButton" })
        {
            var button = Find<Button>(window, name);
            Assert.IsNotNull(ToolTip.GetTip(button));
            Assert.IsFalse(string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(button)));
            Assert.IsTrue(button.Bounds.Width < 48);
        }
        foreach (var theme in new[] { "light", "system", "dark" })
        {
            Click(window, Find<Button>(window, "Appearance"));
            var dialog = window.OwnedWindows.Single();
            Layout(dialog);
            Assert.AreEqual(ThemeVariant.Dark, dialog.ActualThemeVariant);
            All<ComboBox>(dialog).Last().SelectedItem = theme;
            Click(dialog, All<Button>(dialog).Single(b => Equals(b.Content, "Apply")));
            Layout(window);
            var expected = theme == "system" ? Application.Current!.ActualThemeVariant :
                theme == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
            Assert.AreEqual(expected, scope.ActualThemeVariant);
            Assert.AreEqual(expected, All<Slider>(window).Single().ActualThemeVariant);
            Assert.AreEqual(ThemeVariant.Dark, window.ActualThemeVariant);
        }
    });

    [TestMethod]
    public Task HoverLinksFieldsWithoutChangingSelection() => InStudio(window =>
    {
        var title = Find<TextBlock>(window, "InspectorTitle");
        var codec = Token(window, 3);
        var layer = Find<StackPanel>(window, "Layers").Children.OfType<Button>().Single(b => Equals(b.Tag, 3));
        window.MouseMove(Center(codec, window));
        Layout(window);
        Assert.IsTrue(Box(window, "codec").Classes.Contains("related"));
        Assert.IsTrue(layer.Classes.Contains("related"));
        Assert.AreEqual("Quality (CRF)", title.Text);
        Assert.IsTrue(Token(window, 5).Classes.Contains("active"));
        Click(window, codec);
        window.MouseMove(Center(Box(window, "quality"), window));
        Layout(window);
        Assert.IsTrue(Token(window, 5).Classes.Contains("related"));
        Assert.IsFalse(Box(window, "codec").Classes.Contains("related"));
        Assert.AreEqual("Codec", title.Text);
        window.MouseMove(Center(title, window));
        Layout(window);
        Assert.IsFalse(Tokens(window).Any(t => t.Classes.Contains("related")));
        Assert.IsTrue(codec.Classes.Contains("active"));
        Click(window, Token(window, 2));
        Assert.AreEqual("New field", title.Text);
        Assert.IsFalse(codec.Classes.Contains("active"));
        Assert.IsTrue(Token(window, 2).Classes.Contains("active"));
    });

    [TestMethod]
    public Task CompactPairsRespectLiteralBoundariesAndIndependentBindings() => InStudio(window =>
    {
        Submit(window, "NewCommand", "probe --tag same --tag same --gain -3 -- --tag same");
        Click(window, Token(window, 1));
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Bind field")));
        Click(window, Token(window, 3));
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Bind field")));
        window.MouseMove(Center(Token(window, 1), window));
        Layout(window);
        Assert.IsTrue(Token(window, 1).Classes.Contains("related"));
        Assert.IsFalse(Token(window, 3).Classes.Contains("related"));
        Assert.IsTrue(Token(window, 3).Classes.Contains("active"));
        Assert.IsFalse(Find<Button>(window, "NextArgument").IsVisible);

        Click(window, Token(window, 5));
        Assert.AreEqual("--gain   ·   Argument 6", Find<TextBlock>(window, "ArgumentInfo").Text);
        Click(window, Token(window, 8));
        Assert.AreEqual("#9   ·   Argument 9", Find<TextBlock>(window, "ArgumentInfo").Text);
    });

    [TestMethod]
    public Task LongStripWrapsWholePairsAndScrollsToSelectedField() => InStudio(window =>
    {
        window.Width = 840;
        Layout(window);
        string[] args = Enumerable.Range(0, 24).SelectMany(i => new[] { $"--option{i}", $"value{i}" }).ToArray();
        Submit(window, "NewCommand", "probe " + string.Join(" ", args));
        var scroll = Find<ScrollViewer>(window, "ArgumentScroll");
        CollectionAssert.AreEqual(args, Tokens(window).Select(t => (string)t.Content!).ToArray());
        Assert.IsTrue(scroll.Extent.Height > scroll.Viewport.Height);
        var lines = Tokens(window).Select(t => Center(t, window).Y).Distinct().ToArray();
        Assert.IsTrue(lines.Length > 2);
        Assert.AreEqual(2, lines.Count(y => y < Center(scroll, window).Y + scroll.Bounds.Height / 2));
        for (int i = 0; i < args.Length; i += 2)
            Assert.AreEqual(Center(Token(window, i), window).Y, Center(Token(window, i + 1), window).Y);

        var last = Token(window, args.Length - 1);
        last.BringIntoView();
        Layout(window);
        Click(window, last);
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Bind field")));
        Click(window, Find<Button>(window, "ToggleFields"));
        Assert.IsTrue(Find<Border>(window, "Sidebar").IsVisible);
        scroll.Offset = default;
        Layout(window);
        Click(window, Find<StackPanel>(window, "Layers").Children.OfType<Button>().Single());
        Assert.IsTrue(scroll.Offset.Y > 0);
        Assert.IsTrue(Token(window, args.Length - 1).Classes.Contains("active"));
        window.Width = 1320;
        Layout(window);
        window.Width = 840;
        Layout(window);
        var selected = Token(window, args.Length - 1);
        double bottom = selected.TranslatePoint(new Point(0, selected.Bounds.Height), scroll)!.Value.Y;
        Assert.IsTrue(bottom <= scroll.Viewport.Height + 1, $"Selected value ended at {bottom}.");
    });

    [TestMethod]
    public Task SelectionRailsFollowTheFieldWithoutMovingControls() => InStudio(window =>
    {
        var layers = Find<StackPanel>(window, "Layers");
        Button Layer(int index) => layers.Children.OfType<Button>().Single(b => Equals(b.Tag, index));
        bool HasRail(Control control) => control.GetVisualDescendants().OfType<Border>()
            .Any(b => b.Classes.Contains("selectionRail") && b.IsVisible && b.Bounds.Height > 0);
        void CheckSelection(int index)
        {
            foreach (var (position, id) in new[] { (5, "quality"), (3, "codec") })
            {
                Assert.AreEqual(position == index, HasRail(Layer(position)));
                Assert.AreEqual(position == index, HasRail(Box(window, id)));
                Assert.AreEqual(position == index, Token(window, position).Classes.Contains("active"));
            }
        }

        CheckSelection(5);
        var slider = All<Slider>(window).Single();
        var origin = Center(slider, window);
        Click(window, Layer(3));
        CheckSelection(3);
        Assert.AreEqual(origin, Center(slider, window));
        Click(window, Token(window, 5));
        CheckSelection(5);
        Click(window, Find<Button>(window, "PreviewMode"));
        Assert.IsFalse(HasRail(Box(window, "quality")));
        Click(window, Find<Button>(window, "DesignMode"));
        CheckSelection(5);
    });

    [TestMethod]
    public Task CompactReflowKeepsTheSelectedFieldInView() => InStudio(window =>
    {
        var canvas = Find<ScrollViewer>(window, "CanvasScroll");
        canvas.Height = 320;
        Layout(window);
        Click(window, Token(window, 5));
        Click(window, Find<Button>(window, "Compact"));
        var field = Box(window, "quality");
        var top = field.TranslatePoint(default, canvas)!.Value.Y;
        Assert.IsTrue(top >= 0 && top + field.Bounds.Height <= canvas.Bounds.Height + 1,
            $"Quality spans {top} to {top + field.Bounds.Height} in a {canvas.Bounds.Height} px viewport.");
    });

    [TestMethod]
    public Task WideDesignerRemembersCollapsedFields() => InStudio(window =>
    {
        var sidebar = Find<Border>(window, "Sidebar");
        var toggle = Find<Button>(window, "ToggleFields");
        Assert.IsTrue(sidebar.IsVisible && toggle.IsVisible);
        Click(window, toggle);
        Assert.IsFalse(sidebar.IsVisible);
        Click(window, Find<Button>(window, "PreviewMode"));
        Click(window, Find<Button>(window, "DesignMode"));
        Assert.IsFalse(sidebar.IsVisible);
        Click(window, toggle);
        Assert.IsTrue(sidebar.IsVisible);
    });

    [TestMethod]
    public Task LiveInspectorKeepsFocusAndGroupsHistory() => InStudio(window =>
    {
        TextBox Input(string text) => Find<StackPanel>(window, "Settings").GetVisualDescendants()
            .OfType<TextBox>().Single(b => b.Text == text);
        bool Label(string text) => Box(window, "quality").GetVisualDescendants()
            .OfType<TextBlock>().Any(t => t.Text == text);

        var label = Input("Quality (CRF)");
        label.Focus();
        label.Text = "C";
        label.Text = "Compression quality";
        Layout(window);
        Assert.IsTrue(Label("Compression quality"));
        Assert.IsTrue(label.IsFocused);
        Assert.IsTrue(Find<StackPanel>(window, "Layers").GetVisualDescendants()
            .OfType<TextBlock>().Any(t => t.Text == "Compression quality"));

        var max = Input("51");
        max.Focus();
        max.Text = "";
        max.Text = "2";
        Layout(window);
        Assert.AreEqual(51d, All<Slider>(window).Single().Maximum);
        max.Text = "45";
        max.Text = "46";
        Layout(window);
        Assert.AreEqual(46d, All<Slider>(window).Single().Maximum);
        Assert.AreEqual("23", Token(window, 5).Content);
        Assert.IsTrue(max.IsFocused);

        Press(window, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.AreEqual(51d, All<Slider>(window).Single().Maximum);
        Assert.IsTrue(Label("Compression quality"));
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.IsTrue(Label("Quality (CRF)"));
        Click(window, Find<Button>(window, "RedoButton"));
        Assert.IsTrue(Label("Compression quality"));
    });

    private static Window ProfileDialog(MainWindow window)
    {
        Find<MenuItem>(window, "ProfileMenu").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Layout(window);
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        return dialog;
    }

    [TestMethod]
    public async Task DamagedToolProfilesLeaveOrdinaryImportAvailable()
    {
        using var home = new TestProfile();
        string file = Path.Combine(home.Path, "profiles.json");
        File.WriteAllText(file, "{broken");
        await InStudio(window =>
        {
            var start = Find<StartScreen>(window, "Start");
            Assert.Contains("profiles.json", start.FindControl<TextBlock>("Problem")!.Text!);
            start.FindControl<TextBox>("CommandInput")!.Text = "probe --gain 12";
            Layout(window);
            Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.AreEqual("Suggestions (1)", Find<TextBlock>(window, "SuggestionCount").Text);
            Find<MenuItem>(window, "ProfileMenu").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Layout(window);
            Assert.Contains("profiles.json", Find<TextBlock>(window, "StatusLine").Text!);
            Assert.AreEqual("{broken", File.ReadAllText(file));
        }, start: true, profile: home.Path);
    }

    [TestMethod]
    public async Task ToolProfileSurvivesRestartAndKeepsAppliedFieldsIndependent()
    {
        using var home = new TestProfile();
        await InStudio(window =>
        {
            Submit(window, "NewCommand", "probe --gain=7");
            Click(window, Find<Button>(window, "SuggestFields"));
            Answer(window.OwnedWindows.Single(), "Add 1 field");
            Layout(window);
            var dialog = ProfileDialog(window);
            Answer(dialog, "Use design fields");
            Answer(dialog, "Edit…");
            var edit = dialog.OwnedWindows.Single();
            Layout(edit);
            var inputs = All<TextBox>(edit).Where(b => b.IsEffectivelyVisible).ToArray();
            inputs.Single(b => b.Text == "Gain").Text = "Signal gain";
            inputs.Single(b => b.Text == "100").Text = "32";
            Answer(edit, "Update rule");
            Layout(dialog);
            Answer(dialog, "Add rule…");
            var add = dialog.OwnedWindows.Single();
            Layout(add);
            All<TextBox>(add).Single(b => b.PlaceholderText == "--quality").Text = "/v";
            All<TextBox>(add).Single(b => b.PlaceholderText == "Quality").Text = "Verbose";
            All<ComboBox>(add).Single(c => c.Items.Contains("Checkbox switch")).SelectedItem = "Checkbox switch";
            Answer(add, "Add rule");
            Layout(dialog);
            Answer(dialog, "Save profile");
            Layout(window);
            Assert.AreEqual(100d, All<Slider>(window).Single().Maximum);
        }, profile: home.Path);

        await InStudio(window =>
        {
            var start = Find<StartScreen>(window, "Start");
            start.FindControl<TextBox>("CommandInput")!.Text = "PROBE.exe /v --gain 12";
            Layout(window);
            Assert.Contains("2 suggestions", start.FindControl<TextBlock>("ArgumentCount")!.Text!);
            Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.AreEqual("0", Find<TextBlock>(window, "FieldCount").Text);
            Click(window, Find<Button>(window, "SuggestFields"));
            var review = window.OwnedWindows.Single();
            Layout(review);
            Assert.AreEqual(2, All<TextBlock>(review).Count(t => t.Text == "Tool profile"));
            Answer(review, "Add 2 fields");
            Layout(window);
            Assert.AreEqual(32d, All<Slider>(window).Single().Maximum);
            Assert.IsTrue(All<TextBlock>(window).Any(t => t.Text == "Signal gain"));
            var dialog = ProfileDialog(window);
            Click(dialog, All<Button>(dialog).First(b => Equals(b.Content, "Remove")));
            Answer(dialog, "Remove");
            Answer(dialog, "Cancel");
            Assert.AreEqual(2, new ToolProfiles(home.Path).For("probe").Count);
            dialog = ProfileDialog(window);
            Click(dialog, All<Button>(dialog).First(b => Equals(b.Content, "Remove")));
            Answer(dialog, "Remove");
            Answer(dialog, "Delete profile");
            Layout(window);
            Assert.AreEqual(0, new ToolProfiles(home.Path).For("probe").Count);
            Assert.AreEqual(32d, All<Slider>(window).Single().Maximum);
            Click(window, Find<Button>(window, "UndoButton"));
            Assert.AreEqual("0", Find<TextBlock>(window, "FieldCount").Text);
            Click(window, Find<Button>(window, "SuggestFields"));
            review = window.OwnedWindows.Single();
            Layout(review);
            Assert.IsFalse(All<TextBlock>(review).Any(t => t.Text is "Tool profile" or "Signal gain" or "Verbose"));
            Answer(review, "Cancel");
        }, start: true, profile: home.Path);
    }

    [TestMethod]
    public Task AdvancedProfileRulesCanBeAuthoredAppliedAndToggled() => InStudio(window =>
    {
        Submit(window, "NewCommand", "probe pack -v --log=report source");
        var profile = ProfileDialog(window);
        void Add(string flag, string label, string type, bool conditional = false)
        {
            Answer(profile, "Add rule…");
            var edit = profile.OwnedWindows.Single();
            Layout(edit);
            var boxes = All<TextBox>(edit).ToArray();
            boxes.Single(b => b.PlaceholderText == "All commands").Text = "pack";
            boxes.Single(b => b.PlaceholderText == "--quality").Text = flag;
            boxes.Single(b => b.PlaceholderText == "Quality").Text = label;
            All<ComboBox>(edit).Single(c => c.Items.Contains("Checkbox switch")).SelectedItem = type;
            if (conditional) All<ComboBox>(edit).Single(c => c.Items.Contains("Always")).SelectedItem = "-v";
            Answer(edit, "Add rule");
            Layout(profile);
            Assert.AreEqual(0, profile.OwnedWindows.Count);
        }
        Add("-v", "Verbose", "Checkbox switch");
        Add("--log", "Log label", "Text", true);
        Add("#1", "Source", "Text");
        Answer(profile, "Export…");
        var export = profile.OwnedWindows.Single();
        Layout(export);
        var driver = All<CheckBox>(export).Single(c => Equals(c.Tag, "pack -v"));
        driver.Focus();
        Press(export, PhysicalKey.Space);
        Assert.IsFalse(All<Button>(export).Single(b => Equals(b.Content, "Export selected…")).IsEnabled);
        Answer(export, "Cancel");
        Answer(profile, "Save profile");
        Layout(window);
        Assert.AreEqual("Suggestions (3)", Find<TextBlock>(window, "SuggestionCount").Text);
        Click(window, Find<Button>(window, "SuggestFields"));
        var review = window.OwnedWindows.Single();
        Layout(review);
        var parent = All<CheckBox>(review).Single(c => Equals(c.Tag, 1));
        parent.Focus();
        Press(review, PhysicalKey.Space);
        Assert.IsFalse(All<Button>(review).Single(b => Equals(b.Content, "Add 2 fields")).IsEnabled);
        Press(review, PhysicalKey.Space);
        Answer(review, "Add 3 fields");
        Layout(window);
        Click(window, Find<Button>(window, "PreviewMode"));
        var toggle = All<CheckBox>(window).Single(b => b.IsEffectivelyVisible);
        toggle.IsChecked = false;
        Layout(window);
        Assert.IsFalse(Box(window, "field2").IsEffectivelyVisible);
        Assert.IsTrue(Token(window, 2).Opacity < 1);
        toggle.IsChecked = true;
        Layout(window);
        Assert.IsTrue(Box(window, "field2").IsEffectivelyVisible);
        Assert.AreEqual(1d, Token(window, 2).Opacity);
    });

    [TestMethod]
    public Task SuggestedFieldsAreOptionalSelectiveAndUndoable() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        start.FindControl<TextBox>("CommandInput")!.Text =
            "ffmpeg -i \"input clip.mp4\" -c:v libx264 -crf 23 -preset medium demo.mp4";
        Layout(window);
        Assert.Contains("5 suggestions", start.FindControl<TextBlock>("ArgumentCount")!.Text!);
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.AreEqual("0", Find<TextBlock>(window, "FieldCount").Text);
        Assert.IsTrue(Token(window, 1).Classes.Contains("active"));
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Review fields")));
        Answer(window.OwnedWindows.Single(), "Cancel");
        Layout(window);
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        Press(window, PhysicalKey.I, RawInputModifiers.Control);
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        var checks = All<CheckBox>(dialog).Where(c => c.Tag is int).ToArray();
        Assert.AreEqual(5, checks.Length);
        Assert.IsTrue(checks.All(c => c.IsChecked == true));
        var all = All<CheckBox>(dialog).Single(c => Equals(c.Content, "Select all"));
        void Toggle(CheckBox check)
        {
            check.Focus();
            Press(dialog, PhysicalKey.Space);
        }
        Toggle(all);
        Assert.IsTrue(checks.All(c => c.IsChecked == false));
        Assert.IsFalse(All<Button>(dialog).Single(b => Equals(b.Content, "Add 0 fields")).IsEnabled);
        Toggle(all);
        Toggle(checks[3]);
        Answer(dialog, "Add 4 fields");
        Layout(window);
        Assert.AreEqual("4", Find<TextBlock>(window, "FieldCount").Text);
        Assert.AreEqual(51d, All<Slider>(window).Single().Maximum);
        Assert.IsFalse(Token(window, 7).Classes.Contains("bound"));
        Assert.AreEqual("Suggestions (1)", Find<TextBlock>(window, "SuggestionCount").Text);
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.AreEqual("0", Find<TextBlock>(window, "FieldCount").Text);
        Click(window, Find<Button>(window, "RedoButton"));
        Assert.AreEqual("4", Find<TextBlock>(window, "FieldCount").Text);
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    }, start: true);

    [TestMethod]
    public Task AttachedOptionUsesOnlyTheEditableValueInTheInspector() => InStudio(window =>
    {
        Submit(window, "NewCommand", "probe --gain=-3 --tag=alpha /out:result.txt");
        Click(window, Token(window, 0));
        Assert.IsNotNull(Setting(window, "Gain"));
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Bind field")));
        All<Slider>(window).Single().Value = 15;
        Layout(window);
        Assert.AreEqual("--gain=15", Token(window, 0).Content);
        Click(window, Find<Button>(window, "SuggestFields"));
        Answer(window.OwnedWindows.Single(), "Add 2 fields");
        Layout(window);
        Assert.AreEqual("3", Find<TextBlock>(window, "FieldCount").Text);
        Assert.IsFalse(Find<Button>(window, "SuggestFields").IsVisible);
        Click(window, Find<Button>(window, "ExportButton"));
        var export = window.OwnedWindows.Single();
        Layout(export);
        Assert.IsTrue(All<SelectableTextBlock>(export).Any(t => t.Text == "--gain="));
        Assert.IsFalse(All<SelectableTextBlock>(export).Any(t => t.Text == "alpha" || t.Text == "result.txt"));
        export.Close();
    });

    [TestMethod]
    public Task PasteBindAndEditSlider() => InStudio(window =>
    {
        const string video = "ffmpeg -i input.mp4 -c:v libx264 -crf 23 -preset medium output.mp4";
        Submit(window, "NewCommand", video);
        Click(window, Token(window, 5));
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Bind field")));
        var slider = All<Slider>(window).Single();
        Assert.AreEqual(23d, slider.Value);
        slider.Focus();
        for (int step = 0; step < 5; step++) Press(window, PhysicalKey.ArrowRight);
        Assert.AreEqual("28", Token(window, 5).Content);
        Submit(window, "EditCommand", video.Replace("23", "21"));
        Assert.AreEqual(21d, All<Slider>(window).Single().Value);
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.AreEqual(28d, All<Slider>(window).Single().Value);
    });

    [TestMethod]
    public Task CompactDesignerAndExampleKeepTheCurrentForm() => InStudio(window =>
    {
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        window.Width = 840;
        Layout(window);
        Assert.IsFalse(Find<Border>(window, "Sidebar").IsVisible);
        Click(window, Find<Button>(window, "ToggleFields"));
        Assert.IsTrue(Find<Border>(window, "Sidebar").IsVisible);
        Click(window, Find<Button>(window, "ToggleFields"));
        Submit(window, "NewCommand", "probe --tag A --tag A");
        Click(window, Token(window, 3));
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Bind field")));
        Find<MenuItem>(window, "Example").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Layout(window);
        Assert.AreEqual("23", Token(window, 5).Content);
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        Press(window, PhysicalKey.W, RawInputModifiers.Control);
        Assert.AreEqual("A", Token(window, 3).Content);
        Assert.IsTrue(Token(window, 3).Classes.Contains("bound"));

        Click(window, Find<Button>(window, "EditCommand"));
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        var text = All<TextBox>(dialog).Single();
        text.Text = "probe \"invalid";
        Press(dialog, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.IsTrue(dialog.IsVisible);
        Assert.IsTrue(All<TextBlock>(dialog).Any(t => t.Text?.Contains("Unclosed") == true));
        Assert.AreEqual("\"", text.SelectedText);
        text.Text = "probe --tag A";
        Press(dialog, PhysicalKey.Enter, RawInputModifiers.Control);
        All<ComboBox>(dialog).Single().SelectedIndex = 2;
        Click(dialog, All<Button>(dialog).Single(b => Equals(b.Content, "Apply mapping")));
        Layout(window);
        Assert.IsTrue(Token(window, 1).Classes.Contains("active"));
        Assert.IsTrue(Token(window, 1).Classes.Contains("bound"));
    });

    [TestMethod]
    public Task RunBarStaysPutAndExplainsEmptyOutput() => InStudio(window =>
    {
        var bar = All<RunPanel>(window).Single();
        var toggle = bar.FindControl<Button>("ToggleOutput")!;
        var before = Center(toggle, window);
        Click(window, toggle);
        Assert.AreEqual(before.X, Center(toggle, window).X, 0.01);
        Assert.AreEqual(before.Y, Center(toggle, window).Y, 0.01);
        Assert.IsTrue(bar.FindControl<TextBlock>("EmptyOutput")!.IsVisible);
        Assert.IsFalse(bar.FindControl<Button>("CopyOutput")!.IsEnabled);
        Assert.IsFalse(bar.FindControl<Button>("ClearOutput")!.IsEnabled);
        Click(window, toggle);
        Assert.IsFalse(bar.FindControl<Border>("Drawer")!.IsVisible);
    });

    [TestMethod]
    public async Task RunGuidancePreservesOutputWhenAFileNeedsCorrection()
    {
        using var temp = new TestProfile();
        new ToolSelection(Path.Combine(temp.Path, "executable.json")).Select("ffmpeg", ProcessRunnerTests.ProbePath);
        await InStudio(window =>
        {
            var panel = All<RunPanel>(window).Single();
            var input = Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single();
            var output = Box(window, "output").GetVisualDescendants().OfType<TextBox>().Single();
            string source = Path.Combine(Profile, "clip.mp4");
            string target = Path.Combine(Profile, "movie.mp4");
            File.WriteAllText(source, "source");
            input.Text = source;
            output.Text = target;
            var run = panel.FindControl<Button>("RunButton")!;
            var log = panel.FindControl<SelectableTextBlock>("Output")!;
            Layout(window);
            Click(window, run);
            Until(window, () => !panel.IsRunning && run.IsVisible);
            var previous = log.Text;
            Assert.Contains("clip.mp4", previous!);
            File.WriteAllText(target, "keep");
            File.WriteAllText(Path.Combine(Profile, "movie (2).mp4"), "also keep");
            Click(window, run);
            Assert.AreEqual(previous, log.Text);
            Assert.IsTrue(output.IsFocused);
            Assert.IsFalse(panel.IsRunning);
            Assert.AreEqual("keep", File.ReadAllText(target));
            Assert.AreEqual("Last run", panel.FindControl<TextBlock>("LogHeading")!.Text);
            var action = panel.FindControl<Button>("FileAction")!;
            Until(window, () => Equals(action.Content, "Use movie (3).mp4"));
            var taken = Path.Combine(Profile, "movie (3).mp4");
            File.WriteAllText(taken, "taken");
            Click(window, action);
            Until(window, () => Equals(action.Content, "Use movie (4).mp4"));
            Assert.AreEqual(target, output.Text);
            Click(window, action);
            var proposed = Path.Combine(Profile, "movie (4).mp4");
            Until(window, () => output.Text == proposed);
            Assert.AreEqual("taken", File.ReadAllText(taken));
            Assert.IsFalse(File.Exists(proposed));
            Assert.AreEqual(previous, log.Text);
            Assert.IsFalse(action.IsVisible);
            Assert.AreEqual("Output", panel.FindControl<TextBlock>("LogHeading")!.Text);
            Click(window, Find<Button>(window, "UndoButton"));
            Assert.AreEqual(target, Box(window, "output").GetVisualDescendants().OfType<TextBox>().Single().Text);
        }, profile: temp.Path);
    }

    [TestMethod]
    public async Task RunGuidanceFollowsEmptyFieldsAndClearsAfterEdits()
    {
        using var temp = new TestProfile();
        new ToolSelection(Path.Combine(temp.Path, "executable.json")).Select("ffmpeg", ProcessRunnerTests.ProbePath);
        await InStudio(window =>
        {
            var panel = All<RunPanel>(window).Single();
            var file = panel.FindControl<Button>("FileAction")!;
            var run = panel.FindControl<Button>("RunButton")!;
            var input = Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single();
            var output = Box(window, "output").GetVisualDescendants().OfType<TextBox>().Single();
            input.Text = output.Text = "";
            Layout(window);
            Assert.IsFalse(run.IsEnabled);
            Assert.AreEqual("input", file.Tag);
            Click(window, file);
            Assert.IsTrue(input.IsFocused);
            input.Text = Path.Combine(Profile, "missing.mp4");
            Assert.AreEqual("output", file.Tag);
            output.Text = Path.Combine(Profile, "new.mp4");
            Layout(window);
            Assert.IsFalse(file.IsVisible);
            Click(window, run);
            Assert.IsTrue(input.IsFocused);
            Assert.Contains("existing file", panel.FindControl<SelectableTextBlock>("Resolved")!.Text!);
            Assert.IsFalse(panel.FindControl<Border>("Drawer")!.IsVisible);
            input.Text = Path.Combine(Profile, "changed.mp4");
            Assert.IsFalse(file.IsVisible);
            Assert.IsTrue(run.IsEnabled);
        }, profile: temp.Path);
    }

    [TestMethod]
    public Task RunDrawerKeepsResultsUntilClearedAndSurfacesFailure() => InStudio(_ =>
    {
        var root = Directory.CreateTempSubdirectory("frontpanel-run-");
        var panel = new RunPanel();
        var window = new Window { Content = panel, Width = 480, Height = 360 };
        try
        {
            var editor = new EditorSession();
            editor.Import("probe hello " + string.Join(" ", Enumerable.Repeat("record", 240)));
            var tools = new ToolSelection(Path.Combine(root.FullName, "tool.json"));
            tools.Select(editor.Tool, ProcessRunnerTests.ProbePath);
            panel.Connect(editor, tools);
            panel.Refresh();
            window.Show();
            Layout(window);
            Button Button(string id) => panel.FindControl<Button>(id)!;
            var output = panel.FindControl<SelectableTextBlock>("Output")!;
            var outcome = panel.FindControl<TextBlock>("Outcome")!;
            void Run()
            {
                Click(window, Button("RunButton"));
                Assert.IsTrue(SpinWait.SpinUntil(() =>
                {
                    Layout(window);
                    return Button("RunButton").IsVisible;
                }, TimeSpan.FromSeconds(5)));
            }
            Run();
            Assert.AreEqual("Succeeded · Exit 0", outcome.Text);
            Assert.Contains("hello", output.Text!);
            Assert.IsTrue(Button("CopyOutput").IsEnabled);
            var scroll = panel.FindControl<ScrollViewer>("OutputScroll")!;
            Layout(window);
            Assert.IsTrue(scroll.ScrollBarMaximum.Y > 0);
            Assert.AreEqual(scroll.ScrollBarMaximum.Y, scroll.Offset.Y, 1);
            scroll.Offset = default;
            Layout(window);
            Assert.IsTrue(Button("JumpToEnd").IsVisible);
            Click(window, Button("JumpToEnd"));
            Assert.AreEqual(scroll.ScrollBarMaximum.Y, scroll.Offset.Y, 1);
            Assert.IsFalse(Button("JumpToEnd").IsVisible);
            Click(window, Button("ToggleOutput"));
            Click(window, Button("ToggleOutput"));
            Assert.Contains("hello", output.Text!);
            Click(window, Button("ClearOutput"));
            Assert.IsTrue(string.IsNullOrEmpty(output.Text));
            Assert.AreEqual("No runs yet", outcome.Text);
            editor.Import("probe --probe-exit");
            panel.Refresh();
            Run();
            Assert.AreEqual("Failed · Exit 7", outcome.Text);
            Assert.IsTrue(panel.FindControl<TextBlock>("EmptyOutput")!.IsVisible);
            Assert.IsFalse(Button("CopyOutput").IsEnabled);
            Assert.IsTrue(Button("ClearOutput").IsEnabled);
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }
    });

    [TestMethod]
    public Task ExportReviewShowsPortableDataOnly() => InStudio(window =>
    {
        window.Width = 840;
        Layout(window);
        var button = Find<Button>(window, "ExportButton");
        var mode = Find<Button>(window, "DesignMode");
        var redo = Find<Button>(window, "RedoButton");
        Assert.IsTrue(Center(redo, window).X + redo.Bounds.Width / 2 <= Center(mode, window).X - mode.Bounds.Width / 2);
        var input = Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single();
        input.Text = "private-session-path.mp4";
        All<Slider>(window).Single().Value = 28;
        Layout(window);
        Click(window, button);
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        string Review() => string.Join("\n", Find<StackPanel>(dialog, "Review").GetVisualDescendants()
            .OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("Field", Review());
        Assert.Contains("libx264 · libx265", Review());
        foreach (var view in new[] { "ExactValues", "ByField" })
        {
            Click(dialog, Find<Button>(dialog, view));
            string review = Review();
            Assert.Contains(view == "ExactValues" ? "[\"libx264\",\"libx265\"]" : "libx264 · libx265", review);
            Assert.IsTrue(review.Contains("-crf") && review.Contains("23"));
            Assert.IsFalse(review.Contains("private-session-path") || review.Contains("output.mp4") || review.Contains("28"));
        }
        var publish = Find<Button>(dialog, "Publish");
        Assert.IsFalse(publish.IsEnabled);
        Click(dialog, Find<Button>(dialog, "SourceMode"));
        Assert.AreEqual("Export source", publish.Content);
        Assert.IsTrue(Find<Grid>(dialog, "FolderRow").IsVisible);
        Find<TextBox>(dialog, "Destination").Text = Path.GetTempPath();
        var folder = Find<TextBox>(dialog, "FolderName");
        foreach (var invalid in new[] { "", ".", "..", "folder/escape", "../escape", "name." })
        {
            folder.Text = invalid;
            Assert.IsFalse(publish.IsEnabled, invalid);
        }
        folder.Text = Guid.NewGuid().ToString();
        Assert.IsTrue(publish.IsEnabled);
        Click(dialog, Find<Button>(dialog, "DesktopMode"));
        Assert.IsFalse(publish.IsEnabled);
        Assert.AreEqual("Export ZIP", publish.Content);
        Assert.IsFalse(Find<Grid>(dialog, "FolderRow").IsVisible);
        Click(dialog, Find<Button>(dialog, "Cancel"));
        Assert.IsFalse(window.OwnedWindows.Any());
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    });

    [TestMethod]
    public Task ExportCanLocateSdkWithoutAffectingOfflineSourceExport() => InStudio(window =>
    {
        var settings = Path.Combine(Profile, "sdk.json");
        var project = ProjectJson.Read(ProjectTests.VideoJson);
        var dialog = new ExportDialog { Width = 490, DetectSdk = () => null };
        _ = dialog.ShowFor(window, project, new ToolSelection(settings));
        Layout(dialog);
        var publish = Find<Button>(dialog, "Publish");
        var locate = Find<Button>(dialog, "LocateSdk");
        Find<TextBox>(dialog, "Destination").Text = Path.Combine(Profile, "sample.zip");
        Assert.IsFalse(publish.IsEnabled);
        Assert.IsTrue(locate.IsVisible);
        Click(dialog, Find<Button>(dialog, "SourceMode"));
        Assert.IsFalse(locate.IsVisible);
        var destination = Find<TextBox>(dialog, "Destination");
        var folder = Find<TextBox>(dialog, "FolderName");
        destination.Text = Path.GetTempPath();
        Layout(dialog);
        Assert.IsTrue(Center(folder, dialog).Y > Center(destination, dialog).Y + destination.Bounds.Height / 2);
        Assert.IsTrue(destination.Bounds.Width > 340);
        dialog.Width = 710;
        Layout(dialog);
        Assert.IsTrue(Center(folder, dialog).X > Center(destination, dialog).X + destination.Bounds.Width / 2);
        Find<TextBox>(dialog, "FolderName").Text = Guid.NewGuid().ToString();
        Assert.IsTrue(publish.IsEnabled);
        Click(dialog, Find<Button>(dialog, "DesktopMode"));
        Assert.AreEqual(Path.Combine(Profile, "sample.zip"), Find<TextBox>(dialog, "Destination").Text);
        Assert.IsFalse(publish.IsEnabled);
        dialog.PickSdk = () => Task.FromResult<string?>(ProcessRunnerTests.ProbePath);
        Click(dialog, locate);
        Assert.IsFalse(publish.IsEnabled);
        Assert.IsFalse(File.Exists(settings));
        dialog.PickSdk = () => Task.FromResult(Export.PublishingSdk.FindHost());
        Click(dialog, locate);
        Assert.IsTrue(publish.IsEnabled);
        Assert.AreEqual(Export.PublishingSdk.FindHost(), new ToolSelection(settings).Resolve("dotnet"));
        dialog.Close();
    });

    [TestMethod]
    public Task ExportReviewKeepsLongArgumentsAndSwitchesAtMinimumWidth() => InStudio(window =>
    {
        var path = @"D:\Media\" + new string('w', 120) + ".wav";
        var project = new Project(1, "Sample", "video", "dark", "ffmpeg",
            [new Argument.Literal(path), new Argument.Conditional("mute", ["-an", ""])],
            [new Field("mute", "checkbox", "Mute audio")], [["mute"]]);
        var dialog = new ExportDialog { Width = 490 };
        _ = dialog.ShowFor(window, project);
        Layout(dialog);
        var review = Find<StackPanel>(dialog, "Review");
        var cells = review.GetVisualDescendants().OfType<SelectableTextBlock>();
        var literal = cells.Single(t => t.Text == path);
        Assert.IsTrue(literal.TranslatePoint(new Point(literal.Bounds.Width, 0), review)!.Value.X <= review.Bounds.Width);
        Assert.IsTrue(cells.Any(t => t.Text == "Switch · Mute audio"));
        Assert.Contains("path", Find<TextBlock>(dialog, "ReviewHint").Text!);
        Click(dialog, Find<Button>(dialog, "ExactValues"));
        Assert.IsTrue(cells.Any(t => t.Text == "[\"-an\",\"\"]"));
        Assert.IsTrue(cells.Any(t => t.Text == System.Text.Json.JsonSerializer.Serialize(path)));
        dialog.Close();
    });

    [TestMethod]
    public Task ExportOffersUnusedNamesOnlyOnConflictAndRechecksAcceptance() => InStudio(window =>
    {
        var root = Directory.CreateTempSubdirectory("frontpanel-names-");
        try
        {
            Click(window, Find<Button>(window, "ExportButton"));
            var dialog = window.OwnedWindows.Single();
            var destination = Find<TextBox>(dialog, "Destination");
            var publish = Find<Button>(dialog, "Publish");
            var use = Find<Button>(dialog, "UseSuggestion");
            void ExpectSuggestion(string label)
            {
                Assert.IsTrue(SpinWait.SpinUntil(() =>
                {
                    Layout(dialog);
                    return use.IsVisible && Equals(label, use.Content);
                }, TimeSpan.FromSeconds(3)), label);
                Assert.IsFalse(publish.IsEnabled);
            }
            string Zip(string suffix) => Path.Combine(root.FullName, $"My.video{suffix}.zip");
            File.WriteAllText(Zip(""), "keep");
            Directory.CreateDirectory(Zip(" 2"));
            destination.Text = Zip("");
            ExpectSuggestion("Use My.video 3.zip");
            File.WriteAllText(Zip(" 3"), "taken");
            Click(dialog, use);
            ExpectSuggestion("Use My.video 4.zip");
            Click(dialog, use);
            Assert.AreEqual(Zip(" 4"), destination.Text);
            Assert.IsTrue(publish.IsEnabled);
            Assert.IsFalse(use.IsVisible);
            Assert.IsFalse(Path.Exists(Zip(" 4")));
            Assert.AreEqual("keep", File.ReadAllText(Zip("")));
            Click(dialog, Find<Button>(dialog, "SourceMode"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "AppSource"));
            File.WriteAllText(Path.Combine(root.FullName, "AppSource 2"), "keep");
            destination.Text = root.FullName;
            ExpectSuggestion("Use AppSource 3");
            Click(dialog, use);
            Assert.AreEqual("AppSource 3", Find<TextBox>(dialog, "FolderName").Text);
            Assert.IsTrue(publish.IsEnabled);
            Assert.IsFalse(Path.Exists(Path.Combine(root.FullName, "AppSource 3")));

            File.WriteAllText(Zip(" 4"), "later");
            Click(dialog, Find<Button>(dialog, "DesktopMode"));
            Assert.AreEqual(Zip(" 4"), destination.Text);
            ExpectSuggestion("Use My.video 5.zip");
            Directory.CreateDirectory(Path.Combine(root.FullName, "AppSource 3"));
            Click(dialog, Find<Button>(dialog, "SourceMode"));
            Assert.AreEqual(root.FullName, destination.Text);
            ExpectSuggestion("Use AppSource 4");
            Assert.AreEqual("later", File.ReadAllText(Zip(" 4")));
            Click(dialog, Find<Button>(dialog, "Cancel"));
        }
        finally { root.Delete(recursive: true); }
    });

    [TestMethod]
    public Task AppearancePreviewMatchesSavedDesignAndUndo() => InStudio(window =>
    {
        var path = Path.Combine(Profile, "custom.json");
        window.PickSavePath = _ => Task.FromResult<string?>(path);
        string Colour() => ((Avalonia.Media.ISolidColorBrush)Find<PathIcon>(window, "AppIcon").Foreground!).Color.ToString();
        var original = Colour();
        Click(window, Find<Button>(window, "Appearance"));
        var appearance = window.OwnedWindows.Single();
        Layout(appearance);
        var swatch = All<Button>(appearance).Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Violet");
        Click(appearance, swatch);
        Assert.IsTrue(All<TextBlock>(appearance).Any(t => t.Text == "Video Compressor.exe"));
        Assert.AreEqual(original, Colour());
        Answer(appearance, "Apply");
        Layout(window);
        Assert.AreEqual(Avalonia.Media.Color.Parse("#cf9aff").ToString(), Colour());
        Press(window, PhysicalKey.S, RawInputModifiers.Control);
        Until(window, () => !window.Title!.StartsWith('*'));
        Assert.AreEqual("violet", ProjectJson.Read(File.ReadAllText(path)).Accent);
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.AreEqual(original, Colour());
        Assert.IsTrue(window.Title!.StartsWith('*'));
        Click(window, Find<Button>(window, "RedoButton"));
        Assert.IsFalse(window.Title.StartsWith('*'));
        Click(window, Find<Button>(window, "ExportButton"));
        var export = window.OwnedWindows.Single();
        Layout(export);
        Assert.Contains("Video Compressor.exe", Find<TextBlock>(export, "Dependency").Text!);
        Assert.AreEqual(Colour(), ((Avalonia.Media.ISolidColorBrush)Find<PathIcon>(export, "ProjectIcon").Foreground!).Color.ToString());
        export.Close();
    });

    [TestMethod]
    public Task FileDropAndAppearanceStayInTheDesigner() => InStudio(window =>
    {
        var path = ProcessRunnerTests.ProbePath;
        var input = Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single();
        using var file = window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult();
        Assert.IsNotNull(file);
        using var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        input.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, input, default, KeyModifiers.None));
        Layout(window);
        Assert.AreEqual(path, input.Text);
        Click(window, Find<Button>(window, "Appearance"));
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        All<TextBox>(dialog).Single(box => box.Text == "Video Compressor").Text = "Local demo";
        var lists = All<ComboBox>(dialog).ToArray();
        lists[0].SelectedItem = "audio";
        lists[1].SelectedItem = "dark";
        Click(dialog, All<Button>(dialog).Single(b => Equals(b.Content, "Apply")));
        Layout(window);
        Assert.IsTrue(Find<Border>(window, "Frame").Classes.Contains("dark"));
        Assert.AreEqual("Local demo", Find<TextBlock>(window, "AppTitle").Text);
        Click(window, Find<Button>(window, "PreviewMode"));
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.AreEqual("Video Compressor", Find<TextBlock>(window, "AppTitle").Text);
        Assert.AreEqual(path, Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single().Text);
    });

    [TestMethod]
    public Task StepperStaysInSyncWithTypingBoundsAndUndo() => InStudio(window =>
    {
        Button Step(string direction) => Box(window, "quality").GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains(direction));
        Click(window, Step("increase"));
        Assert.AreEqual("24", Token(window, 5).Content);
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.AreEqual("23", Token(window, 5).Content);
        var number = Box(window, "quality").GetVisualDescendants().OfType<TextBox>().Single();
        number.Focus();
        number.Text = "51";
        Layout(window);
        Assert.IsFalse(Step("increase").IsEnabled);
        Click(window, Step("decrease"));
        Assert.AreEqual("50", number.Text);
        number.Text = "0";
        Layout(window);
        Assert.IsFalse(Step("decrease").IsEnabled);
        Assert.AreEqual(0d, All<Slider>(window).Single().Value);
    });

    [TestMethod]
    public Task ShortChoicesAndAttachedFileButtonsWorkInBothWidths() => InStudio(window =>
    {
        foreach (var size in new[] { "Wide", "Compact" })
        {
            Click(window, Find<Button>(window, size));
            var codec = Box(window, "codec");
            var options = codec.GetVisualDescendants().OfType<RadioButton>().ToArray();
            Assert.AreEqual(2, options.Length);
            Assert.IsFalse(codec.GetVisualDescendants().OfType<ComboBox>().Single().IsVisible);
            Click(window, options[1]);
            Assert.AreEqual("libx265", Token(window, 3).Content);
            Press(window, PhysicalKey.ArrowLeft);
            Assert.AreEqual("libx264", Token(window, 3).Content);
            foreach (var id in new[] { "input", "output" })
            {
                var controls = Box(window, id).GetVisualDescendants();
                var text = controls.OfType<TextBox>().Single();
                var browse = controls.OfType<Button>().Single(b => b.Classes.Contains("browseFile"));
                Assert.IsNotNull(ToolTip.GetTip(browse));
                Assert.IsTrue(Math.Abs(text.Bounds.Right - browse.Bounds.Left) < 1);
            }
        }
    });

    [TestMethod]
    public Task ChoiceMenuAdaptsToOptionCountTextAndAvailableWidth() => InStudio(window =>
    {
        Click(window, Token(window, 7));
        var options = Find<StackPanel>(window, "Settings").GetVisualDescendants().OfType<TextBox>()
            .Single(b => b.AcceptsReturn);
        bool ShowsMenu()
        {
            Layout(window);
            var menu = Box(window, "speed").GetVisualDescendants().OfType<ComboBox>().Single();
            Assert.AreEqual("medium", menu.SelectedItem);
            return menu.IsVisible;
        }

        options.Focus();
        options.Text = "fast\nmedium\nslow\nslower";
        Assert.IsTrue(ShowsMenu());
        options.Text = "medium\nvery slow with extra compression";
        Assert.IsTrue(ShowsMenu());
        options.Text = "fast\nmedium\nslow";
        Assert.IsFalse(ShowsMenu());
        options.Text = "medium\nWWWWWWWWWWWWWWW";
        var frame = Find<Border>(window, "Frame");
        frame.MaxWidth = 602;
        Assert.IsTrue(ShowsMenu());
        frame.MaxWidth = 601;
        Assert.IsFalse(ShowsMenu());
        frame.MaxWidth = 602;
        Assert.IsTrue(ShowsMenu());
    });

    [TestMethod]
    public Task DragKeyboardAndBreakpointRetainOrder() => InStudio(window =>
    {
        string[] Arguments() => Tokens(window)
            .Select(b => (string)b.Content!).ToArray();
        var expected = Arguments();
        var speed = Box(window, "speed").GetVisualDescendants().OfType<RadioButton>().Single(b => b.IsChecked == true);
        speed.Focus();
        Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.IsTrue(Center(Box(window, "speed"), window).Y > Center(Box(window, "codec"), window).Y);
        Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Assert.AreEqual(Center(Box(window, "speed"), window).Y, Center(Box(window, "codec"), window).Y);
        CollectionAssert.AreEqual(expected, Arguments());
        Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        var from = Center(Box(window, "grip-speed"), window);
        var to = Center(Box(window, "codec"), window);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        Assert.AreEqual(2d, Box(window, "codec").BorderThickness.Top);
        window.MouseUp(to, MouseButton.Left);
        Layout(window);
        var frame = Find<Border>(window, "Frame");
        foreach (var width in new[] { 600, 599, 600 })
        {
            frame.MaxWidth = width + 2;
            Layout(window);
            var first = Box(window, "codec");
            var second = Box(window, "speed");
            Assert.AreEqual(width == 600, Center(first, window).Y == Center(second, window).Y);
            Assert.IsTrue(second.IsKeyboardFocusWithin);
            CollectionAssert.AreEqual(expected, Arguments());
        }
        Click(window, Find<Button>(window, "PreviewMode"));
        Assert.IsFalse(Find<Border>(window, "Inspector").IsVisible);
        CollectionAssert.AreEqual(expected, Arguments());
    });

    [TestMethod]
    public Task LayoutDialogGroupsRowsAndPreviewReflowsWithoutLosingValues() => InStudio(window =>
    {
        Click(window, Find<Button>(window, "Wide"));
        Click(window, Token(window, 7));
        var edit = All<Button>(window).Single(b => Equals(b.Content, "Layout and visibility…"));
        edit.BringIntoView();
        Layout(window);
        Click(window, edit);
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        All<TextBox>(dialog).Single(t => t.PlaceholderText == "No section").Text = "Encoding";
        var menus = All<ComboBox>(dialog).ToArray();
        menus[1].SelectedIndex = 1;
        menus[2].SelectedIndex = 2;
        menus[3].SelectedIndex = 1;
        menus[4].SelectedIndex = 0;
        Answer(dialog, "Apply");
        Layout(window);
        bool Grouped() => All<TextBlock>(window).Any(t => t.Text == "Encoding");
        Assert.IsTrue(Grouped());
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.IsFalse(Grouped());
        Click(window, Find<Button>(window, "RedoButton"));
        Assert.IsTrue(Grouped());
        Click(window, Find<Button>(window, "PreviewMode"));
        var codec = Box(window, "codec");
        var speed = Box(window, "speed");
        Assert.IsTrue(speed.Bounds.Width > 1.8 * codec.Bounds.Width);
        var choices = codec.GetVisualDescendants().OfType<ComboBox>().Single();
        choices.SelectedIndex = 1;
        Layout(window);
        Assert.IsFalse(speed.IsVisible);
        Assert.IsTrue(codec.Bounds.Width > 500);
        choices.SelectedIndex = 0;
        Layout(window);
        Assert.IsTrue(speed.IsVisible);
        Assert.AreEqual("medium", speed.GetVisualDescendants().OfType<ComboBox>().Single().SelectedItem);
        var header = All<Button>(window).Single(b => Equals(ToolTip.GetTip(b), "Encoding"));
        Click(window, header);
        Assert.IsFalse(codec.IsEffectivelyVisible);
        Assert.IsFalse(Box(window, "quality").IsEffectivelyVisible);
        Assert.IsTrue(Box(window, "output").IsEffectivelyVisible);
        Click(window, header);
        Click(window, Find<Button>(window, "Compact"));
        Assert.IsTrue(Center(Box(window, "speed"), window).Y > Center(Box(window, "codec"), window).Y);
    });

    [TestMethod]
    public Task EmptySectionsDisappearAndFileSectionsCanBeCleared() => InStudio(window =>
    {
        void Configure(int index, string title, bool conditional)
        {
            Click(window, Token(window, index));
            var edit = All<Button>(window).Single(b => Equals(b.Content, "Layout and visibility…"));
            edit.BringIntoView();
            Layout(window);
            Click(window, edit);
            var dialog = window.OwnedWindows.Single();
            Layout(dialog);
            All<TextBox>(dialog).Single(t => t.PlaceholderText == "No section").Text = title;
            var menus = All<ComboBox>(dialog).ToArray();
            if (conditional) menus[2].SelectedIndex = 1;
            else Assert.AreEqual(2, menus.Length);
            Answer(dialog, "Apply");
            Layout(window);
            Assert.IsFalse(window.OwnedWindows.Any());
        }

        Configure(1, "Source", false);
        Configure(5, "Quality settings", true);
        Click(window, Find<Button>(window, "PreviewMode"));
        var header = All<Button>(window).Single(b => Equals(ToolTip.GetTip(b), "Quality settings"));
        var codec = Box(window, "codec").GetVisualDescendants().OfType<ComboBox>().Single();
        Assert.IsTrue(header.IsVisible);
        codec.SelectedIndex = 1;
        Layout(window);
        Assert.IsFalse(header.IsVisible);
        Assert.IsFalse(Box(window, "quality").IsEffectivelyVisible);
        Click(window, Find<Button>(window, "DesignMode"));
        Assert.IsTrue(Box(window, "quality").IsEffectivelyVisible);
        Configure(1, "", false);
        Assert.IsFalse(All<TextBlock>(window).Any(t => t.Text == "Source"));
    });

    [TestMethod]
    public Task LibraryProfileTransferReviewsChangesAndUpdatesStartScreen() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        start.FindControl<TextBox>("CommandInput")!.Text = "pack /v --level 4";
        Layout(window);
        var store = new ToolProfiles(Profile);
        var color = new ToolRule("--color", "choice", "Color", Options: ["red", "blue"]);
        store.Save("pack", [new("--level", "text", "Local"), color, new("--local", "text", "Unshared")]);
        string input = Path.Combine(Profile, "input.json"), output = Path.Combine(Profile, "out.json");
        var profile = new PortableProfile("PACK.exe", [new("/v", "checkbox", "Verbose"),
            new("--level", "integer", "Level", 1, 10), color]);
        File.WriteAllBytes(input, profile.Encode());
        window.PickProfilePath = (_, suggested) => Task.FromResult<string?>(suggested == null ? input : output);
        Click(window, start.FindControl<Button>("LibraryButton")!);
        var library = window.OwnedWindows.Single();
        Answer(library, "Profiles");
        Window Review()
        {
            Answer(library, "Import profile…");
            Until(library, () => library.OwnedWindows.Count == 1);
            var prompt = library.OwnedWindows.Single();
            Layout(prompt);
            return prompt;
        }
        CheckBox Rule(Window prompt, string flag) => All<CheckBox>(prompt).Single(c => Equals(c.Tag, flag));
        var review = Review();
        Assert.IsFalse(Rule(review, "--color").IsEnabled);
        Assert.IsFalse(Rule(review, "--level").IsChecked);
        Assert.IsTrue(Rule(review, "/v").IsChecked);
        Answer(review, "Cancel");
        Assert.AreEqual(3, new ToolProfiles(Profile).For("pack").Count);
        review = Review();
        Rule(review, "--level").Focus();
        Press(review, PhysicalKey.Space);
        Assert.IsTrue(All<TextBlock>(review).Any(t => t.Text!.Contains("1 to replace")));
        Answer(review, "Import selected");
        Layout(library);
        var saved = new ToolProfiles(Profile).For("pack");
        Assert.AreEqual(4, saved.Count);
        Assert.AreEqual("integer", saved["--level"].Kind);
        Assert.AreEqual("Unshared", saved["--local"].Label);
        review = Review();
        Assert.IsFalse(All<Button>(review).Single(b => Equals(b.Content, "Import selected")).IsEnabled);
        Assert.IsTrue(All<TextBlock>(review).Any(t => t.Text?.Contains("No changes are needed") == true));
        Answer(review, "Close");
        All<TextBox>(library).Single().Text = "Verbose";
        Layout(library);
        Answer(library, "Export…");
        review = library.OwnedWindows.Single();
        Layout(review);
        Rule(review, "--local").Focus();
        Press(review, PhysicalKey.Space);
        Answer(review, "Export selected…");
        Until(library, () => library.OwnedWindows.Count == 0);
        var shared = PortableProfile.Decode(File.ReadAllBytes(output));
        Assert.AreEqual(3, shared.Rules.Length);
        Assert.IsFalse(File.ReadAllText(output).Contains("Unshared"));
        Assert.AreEqual(4, new ToolProfiles(Profile).For("pack").Count);
        Answer(library, "Close");
        Layout(window);
        start.Submit();
        Layout(window);
        Assert.AreEqual("0", Find<TextBlock>(window, "FieldCount").Text);
        Click(window, Find<Button>(window, "SuggestFields"));
        Answer(window.OwnedWindows.Single(), "Add 2 fields");
        Layout(window);
        Assert.AreEqual(10d, All<Slider>(window).Single().Maximum);
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    }, start: true);

    [TestMethod]
    public Task ProfileImportPreservesConcurrentEditsAndRecoversFromInvalidFiles() => InStudio(window =>
    {
        string input = Path.Combine(Profile, "external.json");
        Directory.CreateDirectory(Profile);
        File.WriteAllText(input, "null");
        window.PickProfilePath = (_, _) => Task.FromResult<string?>(input);
        var start = Find<StartScreen>(window, "Start");
        Click(window, start.FindControl<Button>("LibraryButton")!);
        var library = window.OwnedWindows.Single();
        Answer(library, "Profiles");
        Answer(library, "Import profile…");
        Until(library, () => All<TextBlock>(library).Any(t => t.Text?.Contains("version 1") == true));
        Assert.IsFalse(File.Exists(Path.Combine(Profile, "profiles.json")));
        File.WriteAllBytes(input, new PortableProfile("custom", [new("-v", "checkbox", "Incoming")]).Encode());
        Answer(library, "Import profile…");
        Until(library, () => library.OwnedWindows.Count == 1);
        var review = library.OwnedWindows.Single();
        new ToolProfiles(Profile).Save("custom", [new("-v", "checkbox", "Other window")]);
        Answer(review, "Import selected");
        Assert.IsTrue(All<TextBlock>(review).Any(t => t.Text?.Contains("another window") == true));
        Assert.AreEqual("Other window", new ToolProfiles(Profile).For("custom")["-v"].Label);
        Answer(review, "Cancel");
        Answer(library, "Close");
    }, start: true);

    [TestMethod]
    public Task ToolProfileDraftExportsWithoutSavingOrOverwriting() => InStudio(window =>
    {
        Submit(window, "NewCommand", "probe --gain=7 --token private");
        Click(window, Find<Button>(window, "SuggestFields"));
        Answer(window.OwnedWindows.Single(), "Add 2 fields");
        Layout(window);
        var dialog = ProfileDialog(window);
        Answer(dialog, "Use design fields");
        var file = Path.Combine(Profile, "probe.frontpanel-profile.json");
        File.WriteAllText(file, "existing");
        window.PickProfilePath = (_, name) => Task.FromResult<string?>(Path.Combine(Profile, name!));
        Answer(dialog, "Export…");
        var review = dialog.OwnedWindows.Single();
        Answer(review, "Export selected…");
        Assert.AreEqual("existing", File.ReadAllText(file));
        Assert.IsTrue(All<TextBlock>(review).Any(t => t.Text?.Contains("already exists") == true));
        File.Delete(file);
        Answer(review, "Export selected…");
        Until(dialog, () => dialog.OwnedWindows.Count == 0);
        Assert.AreEqual("--gain", PortableProfile.Decode(File.ReadAllBytes(file)).Rules.Single().Flag);
        Assert.IsFalse(File.ReadAllText(file).Contains("private"));
        Answer(dialog, "Cancel");
        Assert.AreEqual(0, new ToolProfiles(Profile).For("probe").Count);
    });

    [TestMethod]
    public Task LibraryOpensNonMediaTemplatesByToolName() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        foreach (var (query, expected) in new[] { ("7-Zip", "Create ZIP"), ("Windows Sort", "Sort lines"), ("ripgrep", "Search file with ripgrep") })
        {
            Click(window, start.FindControl<Button>("LibraryButton")!);
            var dialog = window.OwnedWindows.Single();
            Layout(dialog);
            if (TabCount(window) > 0) Answer(dialog, "Templates");
            All<TextBox>(dialog).Single(t => t.PlaceholderText == "Search the library").Text = query;
            Layout(dialog);
            Answer(dialog, "Use");
            Layout(window);
            Assert.AreEqual(expected, Find<TextBlock>(window, "AppTitle").Text);
            Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
            Click(window, Find<Button>(window, "Home"));
        }
    }, start: true);

    [TestMethod]
    public Task LibrarySearchAndTemplateCopyLeaveTheOriginalUntouched() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        Click(window, start.FindControl<Button>("LibraryButton")!);
        var library = window.OwnedWindows.Single();
        Layout(library);
        var search = All<TextBox>(library).Single(t => t.PlaceholderText == "Search the library");
        search.Text = "mp3";
        Layout(library);
        Answer(library, "Use");
        Layout(window);
        Assert.AreEqual("Extract MP3", Find<TextBlock>(window, "AppTitle").Text);
        var path = Path.Combine(Profile, "Audio.json");
        window.PickSavePath = _ => Task.FromResult<string?>(path);
        Press(window, PhysicalKey.S, RawInputModifiers.Control);
        Until(window, () => File.Exists(path) && Find<Grid>(window, "Designer").IsEnabled);
        var original = File.ReadAllText(path);
        Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single().Text = "private clip.mp4";
        Press(window, PhysicalKey.L, RawInputModifiers.Control);
        library = window.OwnedWindows.Single();
        Layout(library);
        Answer(library, "Pin");
        Assert.AreEqual(path, new StudioLibrary(Profile).Read().Pinned.Single());
        Assert.AreEqual(1, All<Button>(library).Count(b => Equals(b.Content, "Switch")));
        Answer(library, "Save as template…");
        var save = library.OwnedWindows.Single();
        Layout(save);
        All<TextBox>(save).Single().Text = "Podcast";
        Answer(save, "Save template");
        Until(library, () => All<TextBlock>(library).Any(t => t.Text == "Podcast"));
        var entry = new StudioLibrary(Profile).Read().Templates.Single();
        Assert.IsFalse(entry.Design.Contains("private clip"));
        All<TextBox>(library).Single(t => t.PlaceholderText == "Search the library").Text = "podcast";
        Answer(library, "Use");
        Layout(window);
        Assert.AreEqual(2, TabCount(window));
        Assert.IsTrue(string.IsNullOrEmpty(Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single().Text));
        Assert.AreEqual(original, File.ReadAllText(path));
        Assert.IsFalse(All<RunPanel>(window).Single().IsRunning);
    }, start: true);

    [TestMethod]
    public Task PresetCaptureAndPreviewApplyKeepFilePathsAndUndo() => InStudio(window =>
    {
        Click(window, Find<Button>(window, "PresetsButton"));
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        All<TextBox>(dialog).Single().Text = "Balanced";
        Assert.AreEqual(3, All<CheckBox>(dialog).Count(c => c.Tag is string && c.IsChecked == true));
        Answer(dialog, "Save preset");
        Layout(window);
        Assert.IsTrue(window.Title!.StartsWith('*'));
        Click(window, Find<Button>(window, "ExportButton"));
        var export = window.OwnedWindows.Single();
        Layout(export);
        Assert.IsTrue(All<SelectableTextBlock>(export).Any(t => t.Text == "Balanced"));
        export.Close();
        Layout(window);
        Click(window, Find<Button>(window, "PreviewMode"));
        var quality = Box(window, "quality").GetVisualDescendants().OfType<Slider>().Single();
        quality.Value = 34;
        Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single().Text = "another.mp4";
        var picker = All<ComboBox>(window).Single(b => b.PlaceholderText == "Choose a preset");
        picker.SelectedIndex = 0;
        Layout(window);
        Click(window, All<Button>(window).Single(b => Equals(b.Content, "Apply")));
        Assert.AreEqual("23", Token(window, 5).Content);
        Assert.AreEqual("another.mp4", Token(window, 1).Content);
        Click(window, Find<Button>(window, "UndoButton"));
        Assert.AreEqual("34", Token(window, 5).Content);
        Press(window, PhysicalKey.P, RawInputModifiers.Control);
        dialog = window.OwnedWindows.Single();
        Layout(dialog);
        Answer(dialog, "Remove");
        Layout(window);
        Assert.IsFalse(All<ComboBox>(window).Any(b => b.PlaceholderText == "Choose a preset"));
    });

    [TestMethod]
    public Task JobQueueAddsFilesRunsAndRecoversAfterOutputConflict() => InStudio(_ =>
    {
        Directory.CreateDirectory(Profile);
        var first = Path.Combine(Profile, "First shot.mp4");
        var second = Path.Combine(Profile, "Second shot.mp4");
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");
        var editor = new EditorSession();
        editor.LoadExample();
        var tools = new ToolSelection(Path.Combine(Profile, "probe.json"));
        tools.Select(editor.Tool, ProcessRunnerTests.ProbePath);
        var panel = new RunPanel();
        panel.Connect(editor, tools);
        panel.Refresh();
        var owner = new Window { Width = 480, Height = 360, Content = panel };
        try
        {
            owner.Show();
            Layout(owner);
            var open = panel.FindControl<Button>("QueueButton")!;
            Assert.IsTrue(Center(panel.FindControl<Button>("RunButton")!, owner).X < owner.Width - 38);
            Click(owner, open);
            var dialog = (QueueWindow)owner.OwnedWindows.Single();
            Layout(dialog);
            dialog.PickInputs = () => Task.FromResult(new[] { first, second });
            Click(dialog, Find<Button>(dialog, "AddFiles"));
            var setup = dialog.OwnedWindows.Single();
            Answer(setup, "Add to queue");
            Layout(dialog);
            var summary = Find<TextBlock>(dialog, "Summary");
            Assert.Contains("2 pending", summary.Text!);
            Assert.IsTrue(Find<SelectableTextBlock>(dialog, "CommandText").IsVisible);
            var collision = Path.Combine(Profile, "First shot-out.mp4");
            File.WriteAllText(collision, "reserved");
            Click(dialog, Find<Button>(dialog, "RunQueue"));
            Until(dialog, () => !panel.IsRunning);
            Assert.Contains("1 succeeded", summary.Text!);
            Assert.Contains("1 to review", summary.Text!);
            Click(dialog, Find<StackPanel>(dialog, "Rows").Children.OfType<Button>().First());
            var log = Find<SelectableTextBlock>(dialog, "Log");
            Assert.IsTrue(log.IsVisible);
            Assert.Contains("already exists", log.Text!);
            Click(dialog, Find<Button>(dialog, "CommandView"));
            Assert.IsFalse(log.IsVisible);
            Click(dialog, Find<Button>(dialog, "OutputView"));
            Assert.IsTrue(log.IsVisible);
            Click(dialog, Find<Button>(dialog, "Retry"));
            Assert.Contains("First shot-out (2).mp4", Find<SelectableTextBlock>(dialog, "CommandText").Text!);
            Click(dialog, Find<Button>(dialog, "RunQueue"));
            Until(dialog, () => !panel.IsRunning);
            Assert.Contains("2 succeeded", summary.Text!);
            Assert.AreEqual("reserved", File.ReadAllText(collision));
            Click(dialog, Find<Button>(dialog, "Dismiss"));
            Layout(owner);
            Assert.AreEqual("Queue (2)", open.Content);
            Click(owner, open);
            var reopened = owner.OwnedWindows.Single();
            Layout(reopened);
            Click(reopened, Find<Button>(reopened, "ClearDone"));
            Assert.IsTrue(Find<StackPanel>(reopened, "Empty").IsVisible);
            reopened.Close();
        }
        finally { owner.Close(); }
    });
}
