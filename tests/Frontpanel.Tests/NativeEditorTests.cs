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

    private static async Task InStudio(Action<MainWindow> exercise, bool start = false)
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(NativeEditorTests).Assembly);
        await session.Dispatch(() =>
        {
            var window = new MainWindow();
            try
            {
                window.Show();
                Layout(window);
                if (!start) Click(window, Find<StartScreen>(window, "Start").FindControl<Button>("TryExample")!);
                exercise(window);
            }
            finally { window.Close(); }
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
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

    [TestMethod]
    public Task StartScreenOnlyImportsOnRequest() => InStudio(window =>
    {
        var start = Find<StartScreen>(window, "Start");
        var input = start.FindControl<TextBox>("CommandInput")!;
        Assert.IsTrue(start.IsVisible && input.IsFocused);
        input.Text = "probe x | unsafe";
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.IsTrue(start.IsVisible && start.FindControl<TextBlock>("Problem")!.IsVisible);
        input.Text = "probe --tag \"A λ\" --tag \"A λ\"";
        Assert.IsTrue(start.FindControl<TextBlock>("ArgumentCount")!.Text!.StartsWith("4 arguments"));
        Assert.AreEqual(5, start.FindControl<StackPanel>("Arguments")!.Children.Count);
        Assert.IsTrue(start.IsVisible);
        Press(window, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.IsFalse(start.IsVisible);
        Assert.AreEqual(ThemeVariant.Dark, Find<ThemeVariantScope>(window, "FormTheme").ActualThemeVariant);
        Assert.AreEqual("A λ", Token(window, 1).Content);
        Assert.IsFalse(Find<Button>(window, "UndoButton").IsEnabled);
        Assert.IsFalse(Find<RunPanel>(window, "Execution").IsRunning);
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
        Assert.IsFalse(Find<RunPanel>(window, "Execution").IsRunning);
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
            }, start: true);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", home);
            folder.Delete(true);
        }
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
        Click(window, Find<Button>(window, "UndoButton"));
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
        var bar = Find<RunPanel>(window, "Execution");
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
        Assert.IsFalse(Find<RunPanel>(window, "Execution").IsRunning);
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
            Click(dialog, Find<Button>(dialog, "Cancel"));
        }
        finally { root.Delete(recursive: true); }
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
        Assert.IsFalse(Find<RunPanel>(window, "Execution").IsRunning);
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
}
