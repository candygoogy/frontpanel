using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Frontpanel.Core;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

internal static class GeneratedAppChecks
{
    internal static void Set(object model, int index, object value) =>
        model.GetType().GetProperty($"Field{index}")!.SetValue(model, value);

    internal static async Task DotNet(string target, params string[] arguments)
    {
        var rootPath = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));
        var start = new ProcessStartInfo(Path.Combine(rootPath, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"))
        {
            WorkingDirectory = target, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--disable-build-servers");
        using var build = Process.Start(start)!;
        var log = Task.WhenAll(build.StandardOutput.ReadToEndAsync(), build.StandardError.ReadToEndAsync());
        try { await build.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3)); }
        finally { if (!build.HasExited) build.Kill(true); }
        Assert.AreEqual(0, build.ExitCode, string.Join("\n", await log));
    }

    internal static async Task Verify(string target, string[] expected, string label, Action<object> configure,
        Action<Window>? inspect = null)
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            string dll = Path.Combine(target, "App/bin/Release/net10.0/App.dll");
            var app = context.LoadFromStream(new MemoryStream(await File.ReadAllBytesAsync(dll)));
            Assert.IsFalse(app.GetReferencedAssemblies().Any(a => a.Name!.StartsWith("Frontpanel")));
            var model = Activator.CreateInstance(app.GetType("GeneratedApp.FormViewModel")!)!;
            configure(model);
            var args = (string[])model.GetType().GetMethod("BuildArguments")!.Invoke(model, null)!;
            CollectionAssert.AreEqual(expected, args);
            var result = await ProcessRunner.RunAsync(ProcessRunnerTests.ProbePath, args, null, default);
            Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
            CollectionAssert.AreEqual(expected, JsonSerializer.Deserialize<string[]>(string.Concat(result.Output.Select(c => c.Text))));
            var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(GeneratedAppChecks).Assembly);
            await session.Dispatch(() =>
            {
                string? previous = Environment.GetEnvironmentVariable("FRONTPANEL_DATA_HOME");
                Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", Path.Combine(target, "local"));
                Window? window = null;
                try
                {
                    window = (Window)Activator.CreateInstance(app.GetType("GeneratedApp.MainWindow")!)!;
                    window.Show();
                    window.UpdateLayout();
                    var run = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RunButton");
                    Assert.AreEqual(window.ActualThemeVariant, run.ActualThemeVariant, "Run controls must follow the app theme.");
                    Assert.IsTrue(window.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == label));
                    Assert.IsNotNull(window.Icon);
                    inspect?.Invoke(window);
                    if (window.Title == "Video Compressor")
                    {
                        if (label == "Quality (CRF)")
                            Assert.AreEqual(Color.Parse("#cf9aff"), ((ISolidColorBrush)window.Resources["AccentInk"]!).Color);
                        CheckCommand(window, expected);
                    }
                }
                finally
                {
                    window?.Close();
                    Environment.SetEnvironmentVariable("FRONTPANEL_DATA_HOME", previous);
                }
            }, default).WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            context.Unload();
        }
    }

    private static void CheckCommand(Window window, string[] expected)
    {
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.UpdateLayout();
        var queue = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "QueueButton");
        queue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var jobs = window.OwnedWindows.Single();
        jobs.UpdateLayout();
        Assert.IsFalse(jobs.FindControl<Button>("RunQueue")!.IsEnabled);
        Assert.IsFalse(jobs.FindControl<Button>("AddFiles")!.IsEnabled);
        jobs.Close();
        var review = window.FindControl<Button>("Review")!;
        Assert.IsFalse(review.IsEnabled);
        window.FindControl<TextBox>("Input1")!.Text = expected[1];
        window.FindControl<Slider>("Input3")!.Value = 28;
        window.FindControl<TextBox>("Input5")!.Text = expected[8];
        window.UpdateLayout();
        Assert.IsTrue(review.IsEnabled);
        var run = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RunButton");
        Assert.IsFalse(run.IsEnabled, "Review must not trust an executable.");
        review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = window.OwnedWindows.Single();
        try
        {
            dialog.UpdateLayout();
            var text = dialog.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.IsTrue(text.IsReadOnly);
            Assert.IsTrue(dialog.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Copy command")));
            var parsed = CommandLine.Parse(text.Text!);
            Assert.AreEqual("ffmpeg", parsed.Tool);
            CollectionAssert.AreEqual(expected, parsed.Arguments);
        }
        finally { dialog.Close(); }
        window.FindControl<TextBox>("Input1")!.Text = "";
        Assert.IsFalse(review.IsEnabled);
    }
}
