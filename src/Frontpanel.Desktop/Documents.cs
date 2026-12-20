using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private readonly List<StudioDocument> documents = [];
    private StudioDocument? active;
    private ToolSelection tools = null!;
    private string recoveryFolder = "";
    private bool busy;
    private bool closeAfterRun;

    private void ConfigureDocuments(string local)
    {
        PickOpenPath = PickOpenPathAsync;
        PickSavePath = PickSavePathAsync;
        tools = new ToolSelection(Path.Combine(local, "executable.json"));
        recoveryFolder = Path.Combine(local, "Recovery");
        ShowRecovery();
        Home.Click += (_, _) => ActivateDocument(null);
        StartMenu.Click += (_, _) => ActivateDocument(null);
        AddTab.Click += (_, _) => ShowCommand(true);
        SaveMenu.Click += (_, _) => SaveDesign();
        SaveAs.Click += (_, _) => SaveDesign(true);
        CloseTab.Click += (_, _) => CloseDocuments([active!]);
        Closing += (_, e) =>
        {
            if (busy) { e.Cancel = true; return; }
            if (active?.Execution.IsRunning == true)
            {
                e.Cancel = true;
                closeAfterRun = true;
                Execution.Stop();
            }
            else if (documents.Count > 0)
            {
                e.Cancel = true;
                CloseDocuments(documents.ToArray(), exit: true);
            }
        };
    }

    private void AddDocument(EditorSession session, string? path = null, bool example = false, RecoveryCopy? copy = null)
    {
        session.Profiles = Start.Profiles;
        var doc = new StudioDocument(session, copy ?? RecoveryCopy.Create(recoveryFolder), path, example);
        if (path == null)
            while (documents.Any(d => d.Caption == doc.Caption)) doc.CopyNumber++;
        doc.Recovery.StatusChanged += () =>
        {
            if (active == doc) UpdateCaption();
            if (doc.Recovery.Error != null)
            {
                lastProblem = Problem.Recovery;
                Report($"{doc.Caption} · {doc.Recovery.Error} Press F1 to retry.");
            }
        };
        doc.Execution.Connect(session, tools);
        doc.Execution.InvalidFile += id => { if (active == doc) form.FocusField(id); };
        doc.Execution.OutputSelected += (id, value) => { if (active == doc) form.SetOutput(id, value); };
        doc.Execution.RunningChanged += running =>
        {
            TabBar.IsEnabled = Toolbar.IsEnabled = CommandBar.IsEnabled = Workspace.IsEnabled = !running;
            if (!running && closeAfterRun)
            {
                closeAfterRun = false;
                Close();
            }
        };
        documents.Add(doc);
        ActivateDocument(doc);
    }

    private void ActivateDocument(StudioDocument? next)
    {
        if (active == next) return;
        if (active != null)
        {
            active.Selection = selected;
            active.Preview = preview;
            active.Width = Frame.MaxWidth - 2;
            active.Editor.EndEdit();
        }
        active = next;
        FindActions.IsVisible = next != null;
        ExecutionHost.Content = next?.Execution;
        if (next == null)
        {
            Title = "Frontpanel Studio";
            Designer.IsVisible = false;
            PreviewHost.Content = null;
            form = null!;
            Tokens.Children.Clear();
            argumentButtons.Clear();
            suggestions.Clear();
            Layers.Children.Clear();
            Settings.Children.Clear();
            selected = -1;
            Start.IsVisible = true;
            Start.ShowRecent();
            ShowRecovery();
            Start.CommandInput.Focus();
        }
        else
        {
            selected = next.Selection;
            preview = next.Preview;
            Resize(next.Width);
            RenderEditor();
        }
        RefreshTabs();
    }

    private void UpdateCaption()
    {
        var doc = active!;
        Title = $"{(doc.Dirty ? "* " : "")}{doc.Caption} · Frontpanel Studio";
        DocumentName.Text = doc.FileName == null
            ? doc.Dirty ? "Unsaved design" : "Video Compressor example"
            : doc.Caption + (doc.Dirty ? " •" : "");
        var recoveryError = doc.Dirty || doc.Recovery.InUse ? doc.Recovery.Error : null;
        if (recoveryError != null) DocumentName.Text = "Recovery error";
        DocumentName.Classes.Set("error", recoveryError != null);
        ToolTip.SetTip(DocumentName, recoveryError ?? doc.FileName ?? DocumentName.Text);
        foreach (var tab in Tabs.Children.OfType<Border>())
            if (tab.Tag == doc) UpdateTab(tab, doc);
    }

    private static void UpdateTab(Border tab, StudioDocument doc)
    {
        var row = (StackPanel)tab.Child!;
        var button = (Button)row.Children[0];
        var text = (TextBlock)button.Content!;
        text.Text = (doc.Dirty ? "●  " : "") + doc.Caption;
        var title = (doc.FileName ?? doc.Caption) + (doc.Dirty ? " (unsaved changes)" : "");
        ToolTip.SetTip(button, title);
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetName(row.Children[1], "Close " + doc.Caption);
    }

    private void RefreshTabs()
    {
        Tabs.Children.Clear();
        TabBar.IsVisible = documents.Count != 0;
        Home.Classes.Set("active", active == null);
        foreach (var doc in documents)
        {
            bool current = doc == active;
            var caption = new TextBlock { MaxWidth = 185, TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 13, Foreground = Brush.Parse(current ? "#78e7c4" : "#c0cad6") };
            var button = new Button { Content = caption, Classes = { "flat" }, Padding = new Thickness(12, 4, 8, 4) };
            button.Click += (_, _) => ActivateDocument(doc);
            var close = ActionButton("×", () => CloseDocuments([doc]));
            close.Classes.Add("flat");
            close.Width = 30;
            close.Padding = new Thickness(0);
            close.Content = new Avalonia.Controls.Shapes.Path
            {
                Width = 12, Height = 12, StrokeThickness = 1.4, Stroke = Brush.Parse("#c0cad6"),
                Data = Geometry.Parse("M2 2L10 10 M2 10L10 2")
            };
            ToolTip.SetTip(close, current ? "Close tab (Ctrl+W)" : "Close tab");
            var tab = new Border
            {
                Tag = doc, BorderThickness = new Thickness(0, 0, 0, 2),
                BorderBrush = current ? Brush.Parse("#78e7c4") : Brushes.Transparent,
                Background = current ? Brush.Parse("#20262e") : Brushes.Transparent,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { button, close } },
                ContextMenu = new ContextMenu { Items =
                {
                    Item("Save as…", () => { ActivateDocument(doc); SaveDesign(true); }),
                    Item("Close tab", () => CloseDocuments([doc])),
                    Item("Close other tabs", () => CloseDocuments(documents.Where(d => d != doc).ToArray()), documents.Count > 1)
                } }
            };
            UpdateTab(tab, doc);
            Tabs.Children.Add(tab);
            if (current) Dispatcher.UIThread.Post(() => tab.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private static MenuItem Item(string title, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    private ContextMenu ArgumentMenu(int index)
    {
        var menu = new ContextMenu();
        string? id = EditorSession.Binding(Project.Arguments[index]);
        menu.Items.Add(Item(id == null ? "Set up field…" : "Edit field", () =>
        {
            if (preview) SetMode(false);
            Select(index);
            Settings.Children.OfType<StackPanel>().SelectMany(p => p.Children).OfType<TextBox>().FirstOrDefault()?.Focus();
        }));
        menu.Items.Add(Item("Edit command…", () => ShowCommand(false)));
        if (id == null) return menu;
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Layout and visibility…", () => ShowLayout(id)));
        menu.Items.Add(Item("Move earlier", () => { editor.Shift(id, -1); AfterMove(id); }, Project.Rows[0][0] != id));
        menu.Items.Add(Item("Move later", () => { editor.Shift(id, 1); AfterMove(id); }, Project.Rows[^1][^1] != id));
        menu.Items.Add(Item("Unbind field", () => { editor.Unbind(index); RenderEditor(); }));
        return menu;
    }
}
