using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Frontpanel.Export;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private ToolSelection sdk = null!;
    private enum Problem { None, Open, Save, FileConflict, Recovery, Export }
    private Problem lastProblem;
    internal Func<Window, string, Task> CopyReport { get; set; } = async (window, text) =>
    {
        if (window.Clipboard == null) throw new InvalidOperationException();
        await window.Clipboard.SetTextAsync(text);
    };

    private bool CanWriteRecovery()
    {
        try
        {
            Directory.CreateDirectory(recoveryFolder);
            var path = Path.Combine(recoveryFolder, $"{Guid.NewGuid():N}.probe");
            using var probe = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1, FileOptions.DeleteOnClose);
            probe.WriteByte(0);
            probe.Flush();
            return true;
        }
        catch (Exception ex) when (FileError(ex)) { return false; }
    }

    private async void ShowDiagnostics()
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Studio diagnostics", body);
        dialog.Width = 560;
        dialog.MinWidth = 440;
        var report = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, FontFamily = "Consolas", FontSize = 13,
            TextWrapping = TextWrapping.Wrap, Padding = new Thickness(14, 12)
        };
        AutomationProperties.SetName(report, "Diagnostic report");
        var guidance = Note("");
        var status = Note("Only the boxed text is copied. Nothing is sent automatically.");
        var copy = ActionButton("Copy report", async () =>
        {
            try
            {
                await CopyReport(dialog, report.Text!);
                status.Text = "Report copied.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException or ExternalException)
            {
                status.Text = "Clipboard unavailable. Select the report text to copy it manually.";
            }
        });
        copy.Classes.Add("primary");
        var check = new Button();
        var close = ActionButton("Close", dialog.Close);
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(close, 2);
        Grid.SetColumn(copy, 3);
        actions.Children.Add(check);
        actions.Children.Add(close);
        actions.Children.Add(copy);
        body.Children.Add(Heading("Studio diagnostics"));
        body.Children.Add(report);
        body.Children.Add(guidance);
        body.Children.Add(status);
        body.Children.Add(actions);

        static bool NeedsRetry(StudioDocument doc) => doc.Recovery.Error != null && (doc.Dirty || doc.Recovery.InUse);

        void Refresh()
        {
            var host = sdk.Resolve("dotnet");
            bool publishing = PublishingSdk.IsSupported(host) || PublishingSdk.FindHost() != null;
            bool failed = documents.Any(NeedsRetry);
            bool recovery = !failed && CanWriteRecovery();
            bool readable = true;
            try { library.Read(); }
            catch (Exception ex) when (FileError(ex)) { readable = false; }
            var executable = active?.Execution.Executable;
            var tool = active == null ? "No active tab" : executable == null ? "Not selected" :
                File.Exists(executable) ? "Selected" : "Missing";
            // Only version numbers, counts and fixed states belong in the shareable report.
            report.Text = $"""
                Studio          {typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}
                Windows         {Environment.OSVersion.Version} / {RuntimeInformation.ProcessArchitecture}
                .NET runtime    {Environment.Version}
                ZIP export      {(publishing ? ".NET 10 SDK found" : "SDK not found")}
                Selected tool   {tool}
                Library         {(readable ? "Readable" : "Unavailable")}
                Recovery        {(recovery ? "Writable" : "Unavailable")}
                Open tabs       {documents.Count} ({documents.Count(d => d.Dirty)} unsaved)
                Last issue      {lastProblem}
                """;
            guidance.Text = !recovery ? "Save unsaved designs manually. Check free space and write access to the recovery folder, then try again."
                : !readable ? "Studio can’t read the library. Your project files can still be opened with Open design."
                : executable != null && !File.Exists(executable) ? "Use Change tool in Preview to select the executable again."
                : !publishing ? "For app ZIPs, use Locate SDK in the export dialog. You can still design and export source offline."
                : "Current checks passed. Last issue covers this session only.";
            check.Content = failed ? "Retry recovery" : "Check again";
        }

        check.Click += async (_, _) =>
        {
            actions.IsEnabled = false;
            var retry = documents.Where(NeedsRetry).ToArray();
            foreach (var doc in retry)
                await doc.Recovery.RetryAsync(doc.Dirty ? doc.Editor.Design : null);
            if (retry.Length > 0 && !retry.Any(NeedsRetry))
            {
                if (active == null) ShowRecovery();
                else ShowHint("Local recovery is available again.");
            }
            Refresh();
            status.Text = "Checks updated. Only the boxed text is copied.";
            actions.IsEnabled = true;
        };
        Refresh();
        await dialog.ShowDialog(this);
    }
}
