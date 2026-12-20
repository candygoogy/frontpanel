using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Interactivity;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private static Window Dialog(string title, StackPanel body)
    {
        var dialog = new Window
        {
            Title = title, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 620, MinWidth = 390, MinHeight = 250, MaxHeight = 620, SizeToContent = SizeToContent.Height,
            Content = new ScrollViewer { Content = body }
        };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        return dialog;
    }

    private async void ShowJson()
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Portable design", body);
        body.Children.Add(Heading("Portable design"));
        body.Children.Add(Note("Literal arguments, defaults and presets are included. Review them for sensitive data."));
        body.Children.Add(new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, Text = ProjectJson.Write(Project),
            Height = 400, FontFamily = "Consolas", TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(ActionButton("Close", dialog.Close));
        await dialog.ShowDialog(this);
    }

    private async void ShowCommand(bool fresh)
    {
        var selectedField = fresh ? null : SelectedId;
        var target = fresh ? new EditorSession() : editor;
        var title = fresh ? "New command" : "Edit command";
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog(title, body);
        var text = new TextBox
        {
            Text = fresh ? "" : target.CommandText, PlaceholderText = "Paste one command, including the executable",
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, FontFamily = "Consolas", Height = 104
        };
        var message = Note(fresh ? "Opens a new tab with local recovery. Remove secrets before importing." : "Edit values or map fields to new arguments.");
        var mapping = new StackPanel { Spacing = 10 };
        var destinations = new Dictionary<string, ComboBox>();
        var confirm = new Button { Content = fresh ? "Import" : "Apply", HorizontalAlignment = HorizontalAlignment.Stretch };
        confirm.Click += (_, _) => Apply();
        confirm.Classes.Add("primary");
        var cancel = ActionButton("Discard", dialog.Close);
        body.Children.Add(Heading(title));
        body.Children.Add(text);
        body.Children.Add(message);
        body.Children.Add(mapping);
        body.Children.Add(Pair(cancel, confirm));
        text.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            mapping.Children.Clear();
            destinations.Clear();
            target.DiscardDraft();
            message.Text = "";
            confirm.Content = fresh ? "Import" : "Apply";
        };
        dialog.Opened += (_, _) => { text.Focus(); text.SelectAll(); };
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                Apply();
            }
        }, RoutingStrategies.Tunnel);
        bool accepted = false;
        await dialog.ShowDialog(this);
        if (!accepted) target.DiscardDraft();
        else
        {
            if (fresh)
            {
                AddDocument(target);
                return;
            }
            else if (selectedField != null) selected = target.Position(selectedField);
            preview = false;
            RenderEditor();
        }

        void Apply()
        {
            try
            {
                if (fresh) target.Import(text.Text ?? "");
                else if (target.Status == DraftStatus.NeedsMapping)
                    target.ResolveDraft(destinations.ToDictionary(pair => pair.Key, pair => pair.Value.SelectedIndex - 1));
                else target.ApplyDraft(text.Text ?? "");
            }
            catch (FormatException error)
            {
                if (error is CommandSyntaxException syntax) StartScreen.SelectProblem(text, syntax.Offset);
                message.Text = error.Message;
                message.Foreground = Brush.Parse("#ff9e99");
                return;
            }
            if (target.Status == DraftStatus.Valid)
            {
                accepted = true;
                dialog.Close();
                return;
            }
            message.Foreground = Brush.Parse("#ff9e99");
            message.Text = target.DraftError;
            if (target.DraftErrorOffset is int offset) StartScreen.SelectProblem(text, offset);
            if (target.Pending is not { } pending || destinations.Count > 0) return;
            confirm.Content = "Apply mapping";
            var options = pending.Arguments.Select((arg, i) => $"#{i + 1}   {arg}").Prepend("Remove binding").ToArray();
            foreach (var field in Project.Fields)
            {
                var choice = new ComboBox { ItemsSource = options, PlaceholderText = "Select argument" };
                destinations.Add(field.Id, choice);
                mapping.Children.Add(Labeled($"{field.Label}   ·   #{target.Position(field.Id) + 1}", choice));
            }
        }
    }
}
