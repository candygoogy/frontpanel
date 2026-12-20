using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private void SetBusy(bool value)
    {
        busy = value;
        TabBar.IsEnabled = Designer.IsEnabled = Start.IsEnabled = !value;
    }

    private static bool FileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException;

    private void Report(string message)
    {
        if (active == null) Start.ShowError(message);
        else ShowHint(message, error: true);
    }

    private string DesignPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (string.Equals(Path.GetDirectoryName(full), Path.GetDirectoryName(library.FileName), StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(full).ToLowerInvariant() is "library.json" or "profiles.json" or "sdk.json" or "executable.json" or "recent.json")
            throw new IOException("This file stores Studio settings. Choose another file.");
        if (string.Equals(Path.GetDirectoryName(full), recoveryFolder, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use Restore for recovery copies and save designs outside the recovery folder.");
        return full;
    }

    private StudioDocument? FindOpen(string path) =>
        documents.Find(d => string.Equals(d.FileName, path, StringComparison.OrdinalIgnoreCase));

    internal Func<Task<string?>> PickOpenPath { get; set; } = null!;

    private async Task<string?> PickOpenPathAsync()
    {
        using var file = (await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Open design", FileTypeFilter = [DesignType]
        })).FirstOrDefault();
        return file?.TryGetLocalPath();
    }

    private async void OpenDesign(string? recent = null, string? replaceRecent = null)
    {
        if (busy || !Toolbar.IsEnabled) return;
        SetBusy(true);
        try
        {
            if ((recent ?? await PickOpenPath()) is not string path) return;
            path = DesignPath(path);
            if (FindOpen(path) is { } existing) ActivateDocument(existing);
            else
            {
                var session = new EditorSession();
                session.Open(await ProjectStore.OpenAsync(path));
                AddDocument(session, path);
            }
            Start.Remember(path, replaceRecent);
        }
        catch (Exception ex) when (FileError(ex))
        {
            lastProblem = Problem.Open;
            bool missing = ex is FileNotFoundException or DirectoryNotFoundException;
            if (active == null && (replaceRecent ?? recent) is string previous &&
                (missing || replaceRecent != null) && Start.ReadRecent().Contains(previous, StringComparer.OrdinalIgnoreCase))
            {
                Start.ShowError(missing ? $"Couldn’t find {Path.GetFileName(previous)}."
                    : "Couldn’t open that file. Choose a valid Frontpanel design.", previous);
            }
            else Report(missing ? "Design not found. Use Open design to locate the file."
                : "Could not open this design. Choose a valid Frontpanel JSON file. " + ex.Message);
        }
        finally { SetBusy(false); }
    }

    private async void SaveDesign(bool saveAs = false, bool copyOnly = false)
    {
        if (busy || !Toolbar.IsEnabled || active == null) return;
        SetBusy(true);
        try { await SaveAsync(active, saveAs, copyOnly); }
        finally { SetBusy(false); }
    }

    internal Func<string, Task<string?>> PickSavePath { get; set; } = null!;

    private async Task<string?> PickSavePathAsync(string suggestedName)
    {
        using var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Save portable design", SuggestedFileName = suggestedName,
            DefaultExtension = "json", FileTypeChoices = [DesignType], ShowOverwritePrompt = true
        });
        return file?.TryGetLocalPath();
    }

    private async Task<bool> SaveAsync(StudioDocument doc, bool saveAs, bool copyOnly = false)
    {
        bool Failed(string message, Problem issue = Problem.Save)
        {
            lastProblem = issue;
            Report(message);
            SaveCopy.IsVisible = active == doc;
            return false;
        }

        try
        {
            string? path = doc.FileName;
            if (saveAs || path == null)
            {
                var suggestion = path == null ? "design.frontpanel.json" : doc.Caption;
                if (copyOnly)
                {
                    const string extension = ".frontpanel.json";
                    var stem = suggestion.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                        ? suggestion[..^extension.Length] : Path.GetFileNameWithoutExtension(suggestion);
                    suggestion = $"{stem} copy{extension}";
                }
                string? chosen = await PickSavePath(suggestion);
                if (chosen == null) return false;
                path = DesignPath(chosen);
                if (FindOpen(path) is { } other && other != doc)
                    return Failed("That file is open in another tab. Choose a different name.");
                if (copyOnly && (Path.Exists(path) || path.Equals(doc.FileName, StringComparison.OrdinalIgnoreCase)))
                    return Failed("Choose a new filename to keep both versions.");
            }
            else if (!File.Exists(path) || ProjectJson.Write(await ProjectStore.OpenAsync(path)) != doc.SavedJson)
                return Failed("This file changed or moved outside Studio. Save your edits in a separate file.", Problem.FileConflict);
            await ProjectStore.SaveAsync(path, doc.Editor.Design, overwrite: !copyOnly);
            doc.Saved(path);
            Start.Remember(path);
            UpdateCaption();
            ShowHint("Design saved. Preview values and tool selection stay local.");
            return true;
        }
        catch (Exception ex) when (FileError(ex))
        {
            return Failed("Could not save. " + ex.Message);
        }
    }

    private enum Decision { Cancel, Save, Discard }

    private Task<Decision> ConfirmClose(string caption, bool recovery = false)
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        var dialog = Dialog(recovery ? "Discard recovery copy" : "Unsaved changes", body);
        dialog.Width = 480;
        dialog.MinHeight = 180;
        body.Children.Add(Heading(recovery ? "Delete this recovery copy?" : "Save changes before closing?"));
        var name = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(name, caption);
        body.Children.Add(name);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = ActionButton("Cancel", () => dialog.Close(Decision.Cancel));
        buttons.Children.Add(cancel);
        buttons.Children.Add(ActionButton("Discard", () => dialog.Close(Decision.Discard)));
        if (!recovery)
        {
            var save = ActionButton("Save", () => dialog.Close(Decision.Save));
            save.Classes.Add("primary");
            buttons.Children.Add(save);
        }
        body.Children.Add(buttons);
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<Decision>(this);
    }

    private async void CloseDocuments(StudioDocument[] targets, bool exit = false)
    {
        if (busy || !Toolbar.IsEnabled) return;
        SetBusy(true);
        try
        {
            foreach (var doc in targets.Where(d => d.Dirty))
            {
                ActivateDocument(doc);
                var decision = await ConfirmClose(doc.FileName ?? doc.Caption);
                if (decision == Decision.Cancel || (decision == Decision.Save && !await SaveAsync(doc, false))) return;
            }

            // Defer all discards until every prompt (including Save as) has succeeded.
            int index = active == null ? -1 : documents.IndexOf(active);
            try
            {
                foreach (var doc in targets)
                {
                    await doc.Recovery.RemoveAsync();
                    documents.Remove(doc);
                }
            }
            finally
            {
                if (active != null && !documents.Contains(active))
                    ActivateDocument(documents.Count == 0 ? null : documents[Math.Min(index, documents.Count - 1)]);
                else RefreshTabs();
            }
            if (exit) Dispatcher.UIThread.Post(Close);
            else if (active == null) Dispatcher.UIThread.Post(() => Start.CommandInput.Focus());
        }
        catch (Exception ex) when (FileError(ex)) { Report("Could not clear the recovery copy. " + ex.Message); }
        finally { SetBusy(false); }
    }

    private void ShowRecovery()
    {
        Start.RecoveryFiles.Children.Clear();
        try
        {
            foreach (var path in RecoveryCopy.Available(recoveryFolder))
            {
                string name;
                try { name = ProjectJson.Read(File.ReadAllText(path)).Name; }
                catch (Exception ex) when (FileError(ex)) { name = "Unreadable design"; }
                var caption = $"{name}   ·   {File.GetLastWriteTime(path):g}";
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
                var label = new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(label, caption);
                var restore = ActionButton("Restore", () => Recover(path, caption, false));
                restore.Foreground = Brush.Parse("#78e7c4");
                var discard = ActionButton("Discard", () => Recover(path, caption, true));
                Grid.SetColumn(restore, 1);
                Grid.SetColumn(discard, 2);
                line.Children.Add(label);
                line.Children.Add(restore);
                line.Children.Add(discard);
                Start.RecoveryFiles.Children.Add(line);
            }
        }
        catch (Exception ex) when (FileError(ex)) { Start.ShowError("Cannot read local recovery copies. " + ex.Message); }
        Start.RecoverySection.IsVisible = Start.RecoveryFiles.Children.Count != 0;
    }

    private async void Recover(string path, string caption, bool discard)
    {
        if (busy) return;
        SetBusy(true);
        var copy = new RecoveryCopy(path);
        try
        {
            copy.Acquire();
            if (discard)
            {
                if (await ConfirmClose(caption, true) != Decision.Discard) return;
                await copy.RemoveAsync();
                Start.Problem.IsVisible = false;
                ShowRecovery();
                return;
            }
            var session = new EditorSession();
            session.Open(await ProjectStore.OpenAsync(path));
            AddDocument(session, copy: copy);
            ShowHint("Recovered a local copy. Save it to choose a destination.");
        }
        catch (Exception ex) when (FileError(ex)) { Report("Could not access this recovery copy. " + ex.Message); }
        finally
        {
            if (active?.Recovery != copy) copy.Dispose();
            SetBusy(false);
        }
    }
}
