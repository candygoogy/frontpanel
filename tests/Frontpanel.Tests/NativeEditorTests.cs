using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: AvaloniaTestApplication(typeof(Frontpanel.Tests.NativeEditorTests))]

namespace Frontpanel.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NativeEditorTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new());

    private static async Task InStudio(Action<MainWindow> exercise)
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(NativeEditorTests).Assembly);
        await session.Dispatch(() =>
        {
            var window = new MainWindow();
            try
            {
                window.Show();
                Layout(window);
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
    private static Button Token(Window window, int index) =>
        Find<StackPanel>(window, "Tokens").Children.OfType<Button>().Single(b => Equals(b.Tag, index));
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
        Click(window, Find<Button>(window, button));
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        All<TextBox>(dialog).Single().Text = text;
        Press(dialog, PhysicalKey.Enter, RawInputModifiers.Control);
        Layout(window);
        Assert.IsFalse(window.OwnedWindows.Any(), "Command dialog did not close.");
    }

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
        Click(window, Find<Button>(window, "Example"));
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
    public Task ExportReviewShowsPortableDataOnly() => InStudio(window =>
    {
        window.Width = 840;
        Layout(window);
        var button = Find<Button>(window, "ExportButton");
        var mode = Find<Button>(window, "PreviewMode");
        var undo = Find<Button>(window, "UndoButton");
        Assert.IsTrue(Center(undo, window).X - undo.Bounds.Width / 2 >= Center(mode, window).X + mode.Bounds.Width / 2);
        var input = Box(window, "input").GetVisualDescendants().OfType<TextBox>().Single();
        input.Text = "private-session-path.mp4";
        All<Slider>(window).Single().Value = 28;
        Layout(window);
        Click(window, button);
        var dialog = window.OwnedWindows.Single();
        Layout(dialog);
        var review = Find<TextBox>(dialog, "Review").Text!;
        Assert.IsTrue(review.Contains("-crf") && review.Contains("23") && review.Contains("libx265"));
        Assert.IsFalse(review.Contains("private-session-path") || review.Contains("output.mp4"));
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
    public Task DragKeyboardAndBreakpointRetainOrder() => InStudio(window =>
    {
        string[] Arguments() => Find<StackPanel>(window, "Tokens").Children.OfType<Button>()
            .Select(b => (string)b.Content!).ToArray();
        var expected = Arguments();
        var speed = Box(window, "speed").GetVisualDescendants().OfType<ComboBox>().Single();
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
