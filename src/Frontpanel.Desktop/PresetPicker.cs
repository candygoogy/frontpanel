using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal sealed class PresetPicker : Grid
{
    private readonly Preset[] presets;
    private readonly RunSource source;
    private readonly ComboBox list = new() { PlaceholderText = "Choose a preset", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button button = new() { MinWidth = 72 };
    private int match = -1;

    public PresetPicker(RunSource source, Preset[] presets, Action<Preset> apply)
    {
        this.source = source;
        this.presets = presets;
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        ColumnSpacing = 8;
        Margin = new Thickness(24, 16, 24, 0);
        list.ItemsSource = presets.Select(p => p.Name).ToArray();
        AutomationProperties.SetName(list, "Preset");
        list.SelectionChanged += (_, _) => UpdateButton();
        button.Click += (_, _) =>
        {
            if (list.SelectedIndex >= 0) apply(presets[list.SelectedIndex]);
        };
        SetColumn(button, 1);
        Children.Add(list);
        Children.Add(button);
        Refresh();
    }

    public void Refresh()
    {
        // Prefer the most specific match when a preset captures only part of the form.
        int next = -1;
        for (int i = 0; i < presets.Length; i++)
        {
            var values = presets[i].Values;
            if (next >= 0 && presets[next].Values.Count >= values.Count) continue;
            if (values.All(pair => source.Value(pair.Key) == pair.Value)) next = i;
        }
        if (match != next)
        {
            match = next;
            list.SelectedIndex = next;
        }
        UpdateButton();
    }

    private void UpdateButton()
    {
        bool active = list.SelectedIndex >= 0 &&
            presets[list.SelectedIndex].Values.All(pair => source.Value(pair.Key) == pair.Value);
        button.Content = active ? "Active" : "Apply";
        button.IsEnabled = list.SelectedIndex >= 0 && !active;
        AutomationProperties.SetName(button, active ? "Preset active" : "Apply preset");
    }
}
