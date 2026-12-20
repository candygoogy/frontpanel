using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private void ApplyPreset(Preset preset)
    {
        var changed = preset.Values.Any(pair => editor.Value(pair.Key) != pair.Value);
        if (!changed)
        {
            ShowHint($"{preset.Name} already matches the form.");
            return;
        }
        editor.ApplyPreset(preset.Name);
        RenderEditor();
        if (editor.InputError == null) ShowHint($"Applied {preset.Name}. Undo restores the previous values.");
    }

    private async void ShowPresets()
    {
        var fields = Project.Fields.ToDictionary(f => f.Id);
        var settings = Project.Rows.SelectMany(row => row).Select(id => fields[id])
            .Where(f => f.Kind is not ("openFile" or "saveFile")).ToArray();
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Presets", body);
        var presets = Project.Presets ?? [];
        dialog.Width = 708;
        dialog.MinWidth = 520;
        void ListPresets()
        {
            body.Children.Clear();
            var add = ActionButton("New preset…", () => Capture(null));
            add.Classes.Add("primary");
            add.IsEnabled = settings.Length > 0;
            body.Children.Add(FormPreview.WithSide(Heading("Saved presets"), add));
            body.Children.Add(Note(settings.Length == 0 ? "Add a field other than a file picker to save settings."
                : "Apply a set of values to this form. Presets are included in the saved design and exported app."));
            foreach (var preset in presets)
            {
                var summary = string.Join("   ·   ", preset.Values.Select(v => $"{fields[v.Key].Label}  {v.Value}"));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                actions.Children.Add(ActionButton("Apply", () => { dialog.Close(); ApplyPreset(preset); }));
                actions.Children.Add(ActionButton("Update…", () => Capture(preset)));
                var remove = ActionButton("Remove", () =>
                {
                    editor.RemovePreset(preset.Name);
                    dialog.Close();
                    RenderEditor();
                    ShowHint($"Removed {preset.Name}. Undo restores the preset.");
                });
                remove.Classes.Add("flat");
                actions.Children.Add(remove);
                body.Children.Add(new Separator());
                var details = Detail(preset.Name, summary);
                details.Margin = new Thickness(0, 0, 12, 0);
                var values = (TextBlock)details.Children[1];
                values.TextWrapping = TextWrapping.Wrap;
                values.MaxLines = 3;
                body.Children.Add(FormPreview.WithSide(details, actions));
            }
            var close = ActionButton("Close", dialog.Close);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            body.Children.Add(close);
        }

        void Capture(Preset? existing)
        {
            body.Children.Clear();
            body.Children.Add(Heading(existing == null ? "New preset" : "Update from current values"));
            var name = new TextBox { Text = existing?.Name, PlaceholderText = "Preset name" };
            body.Children.Add(Labeled("Name", name));
            body.Children.Add(Note("Only checked values are saved and exported. Exclude secrets. File pickers are skipped."));
            var checks = new Dictionary<string, CheckBox>();
            var rows = new StackPanel { Spacing = 8 };
            foreach (var field in settings)
            {
                var value = editor.Value(field.Id);
                var text = new TextBlock { Text = value.Length == 0 ? "(empty)" : value, FontFamily = "Consolas",
                    Foreground = Brush.Parse("#78e7c4"), TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240 };
                ToolTip.SetTip(text, text.Text);
                var label = new TextBlock { Text = field.Label, TextTrimming = TextTrimming.CharacterEllipsis };
                var check = new CheckBox { Content = FormPreview.WithSide(label, text), Tag = field.Id,
                    IsChecked = existing?.Values.ContainsKey(field.Id) ?? field.Kind != "text",
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                Avalonia.Automation.AutomationProperties.SetName(check, $"{field.Label}, {text.Text}");
                rows.Children.Add(check);
                checks.Add(field.Id, check);
            }
            body.Children.Add(new Border { Background = Brush.Parse("#15191e"), CornerRadius = new CornerRadius(7),
                Child = rows, Padding = new Thickness(14, 8) });
            var error = Note("");
            error.IsVisible = false;
            body.Children.Add(error);
            var save = ActionButton(existing == null ? "Save preset" : "Update preset", () =>
            {
                try
                {
                    editor.SavePreset(name.Text ?? "", checks.Where(p => p.Value.IsChecked == true).Select(p => p.Key), existing?.Name);
                    dialog.Close();
                    RenderEditor();
                    ShowHint("Preset saved in this design. Save the design to keep it.");
                }
                catch (FormatException ex) { error.Text = ex.Message; error.IsVisible = true; }
            });
            save.Classes.Add("primary");
            var cancel = ActionButton("Cancel", () => { if (presets.Length == 0) dialog.Close(); else ListPresets(); });
            body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } });
        }

        if (presets.Length == 0 && settings.Length > 0) Capture(null);
        else ListPresets();
        await dialog.ShowDialog(this);
    }
}
