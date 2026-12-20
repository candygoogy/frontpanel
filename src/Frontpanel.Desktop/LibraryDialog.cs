using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public sealed partial class MainWindow
{
    private StudioLibrary library = null!;

    private async Task<LibraryItems?> SaveTemplate(Window owner, Project design)
    {
        var panel = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Save as template", panel);
        var name = new TextBox { Text = design.Name, PlaceholderText = "Template name" };
        panel.Children.Add(Labeled("Template name", name));
        panel.Children.Add(Detail(design.Name, LibrarySummary(design)));
        panel.Children.Add(Note("Studio saves a local copy with fixed arguments, defaults and presets. Check these for secrets. Current preview values and executable paths stay out."));
        var error = Note("");
        error.IsVisible = false;
        panel.Children.Add(error);
        var save = ActionButton("Save template", () =>
        {
            try { dialog.Close(library.SaveTemplate(name.Text ?? "", design)); }
            catch (Exception ex) when (FileError(ex)) { error.Text = ex.Message; error.IsVisible = true; }
        });
        save.Classes.Add("primary");
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { ActionButton("Cancel", dialog.Close), save } });
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        var result = await dialog.ShowDialog<LibraryItems?>(owner);
        if (result != null && owner == this) ShowHint("Template saved. Open Library (Ctrl+L) to use it.");
        return result;
    }

    private static string LibrarySummary(Project project)
    {
        var fields = project.Fields.Length == 1 ? "1 field" : $"{project.Fields.Length} fields";
        string presets = project.Presets?.Length switch
        {
            null or 0 => "",
            1 => "   ·   1 preset",
            var count => $"   ·   {count} presets"
        };
        var tool = project.Tool switch
        {
            "7z" => "7-Zip (7z)",
            "sort" => "Windows Sort",
            "rg" => "ripgrep (rg)",
            _ => project.Tool
        };
        return $"{tool}   ·   {fields}{presets}";
    }

    private enum LibrarySection { Default, Templates, Profiles }

    private async void ShowLibrary(LibrarySection section = LibrarySection.Default)
    {
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        var dialog = Dialog("Project library", body);
        dialog.Width = 712;
        dialog.MinWidth = 560;
        var problem = Note("");
        problem.IsVisible = false;
        void Error(Exception ex)
        {
            problem.Text = ex.Message;
            problem.IsVisible = true;
        }

        LibraryItems items = new([], []);
        try { items = library.Read(); }
        catch (Exception ex) when (FileError(ex)) { Error(ex); }
        string? libraryError = problem.IsVisible ? problem.Text : null;
        var recent = Start.ReadRecent();
        var builtIns = StudioLibrary.BuiltIns().ToArray();
        var results = new SearchResults("Search the library", 346);
        var search = results.Search;
        var rows = results.Rows;
        string profileHome = Path.GetDirectoryName(library.FileName)!;
        ToolProfiles? profiles = null;
        var projects = new Button { Content = "Projects" };
        var copies = new Button { Content = "Templates" };
        var shared = new Button { Content = "Profiles" };
        var tab = section switch
        {
            LibrarySection.Profiles => shared,
            LibrarySection.Templates => copies,
            _ => documents.Count == 0 && items.Pinned.Length == 0 && recent.Length == 0 ? copies : projects
        };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { projects, copies, shared } };
        var open = ActionButton("Open design…", () => { dialog.Close(); OpenDesign(); });
        var import = new Button { Content = "Import profile…" };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { open, import } };
        body.Children.Add(FormPreview.WithSide(tabs, tools));
        body.Children.Add(search);
        body.Children.Add(problem);
        body.Children.Add(results.View);
        var hint = Note("");
        body.Children.Add(FormPreview.WithSide(hint, ActionButton("Close", dialog.Close)));

        var cached = new Dictionary<SavedTemplate, Project?>();
        projects.Click += (_, _) => Switch(projects);
        copies.Click += (_, _) => Switch(copies);
        shared.Click += (_, _) => Switch(shared);
        import.Click += async (_, _) =>
        {
            problem.IsVisible = false;
            import.IsEnabled = false;
            try
            {
                if (await PickProfilePath(dialog, null) is not string path) return;
                var profile = await PortableProfile.ReadAsync(path);
                if (!dialog.IsVisible || tab != shared) return;
                var current = new ToolProfiles(profileHome);
                if (!await ReviewProfile(dialog, profile, current)) return;
                profiles = current;
                search.Text = "";
                Refresh();
                hint.Text = $"Imported rules for {profile.Tool}.";
            }
            catch (Exception ex) when (FileError(ex)) { Error(ex); }
            finally { import.IsEnabled = true; }
        };

        void Switch(Button next)
        {
            tab = next;
            problem.Text = libraryError;
            problem.IsVisible = tab != shared && libraryError != null;
            if (tab == shared)
            {
                profiles = null;
                try { profiles = new ToolProfiles(profileHome); }
                catch (Exception ex) when (FileError(ex)) { Error(ex); }
            }
            if (string.IsNullOrEmpty(search.Text)) Refresh();
            else search.Text = "";
            search.Focus();
        }

        void Use(Project project)
        {
            var session = new EditorSession();
            session.Open(project);
            dialog.Close();
            AddDocument(session);
            ShowHint("New copy from a template. Save it as a separate design.");
        }

        void Row(string title, string subtitle, string action, Action? invoke, params Button[] extras)
        {
            var text = Detail(title, subtitle);
            text.Margin = new Thickness(0, 0, 8, 0);
            var main = new Button { Content = text, Classes = { "flat" }, Padding = new Thickness(8, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(main, title);
            main.Margin = new Thickness(0, 0, 8, 0);
            if (invoke != null) results.Register(main, invoke);
            else main.IsEnabled = false;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center };
            foreach (var extra in extras)
            {
                extra.Classes.Add("flat");
                AutomationProperties.SetName(extra, $"{extra.Content} {title}");
                actions.Children.Add(extra);
            }
            if (invoke != null)
            {
                var button = ActionButton(action, invoke);
                button.MinWidth = 84;
                AutomationProperties.SetName(button, $"{action} {title}");
                actions.Children.Add(button);
            }
            rows.Children.Add(new Border
            {
                BorderBrush = Brush.Parse("#2b323a"), BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 1, 0, 4), Child = FormPreview.WithSide(main, actions)
            });
        }

        void Empty(string title, string guidance)
        {
            var message = new StackPanel { Spacing = 8, Margin = new Thickness(12, 72, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Center };
            var heading = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center };
            message.Children.Add(heading);
            var help = Note(guidance);
            help.TextWrapping = TextWrapping.Wrap;
            help.MaxWidth = 390;
            help.TextAlignment = TextAlignment.Center;
            message.Children.Add(help);
            if (!string.IsNullOrWhiteSpace(search.Text))
                message.Children.Add(ActionButton("Clear search", () => { search.Text = ""; search.Focus(); }));
            else if (tab == projects)
                message.Children.Add(ActionButton("Browse templates", () => Switch(copies)));
            else if (tab == shared && CanEditProfile)
                message.Children.Add(ActionButton("Edit tool profile…", () => { dialog.Close(); ShowToolProfile(); }));
            rows.Children.Add(message);
        }

        void Group(string name)
        {
            var heading = Heading(name);
            heading.Margin = new Thickness(8, 8, 0, 4);
            rows.Children.Add(heading);
        }

        bool Match(string value) => value.Contains(search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
        Button PinButton(string path, bool pinned) => ActionButton(pinned ? "Unpin" : "Pin", () =>
        {
            try { items = library.Pin(path, !pinned); problem.IsVisible = false; Refresh(); }
            catch (Exception ex) when (FileError(ex)) { Error(ex); }
        });

        void OpenRow(StudioDocument doc, bool pinned)
        {
            var save = ActionButton("Save as template…", async () =>
            {
                if (await SaveTemplate(dialog, doc.Editor.Design) is { } updated)
                {
                    items = updated;
                    Switch(copies);
                }
            });
            Button[] actions = doc.FileName == null ? [save] : [save, PinButton(doc.FileName, pinned)];
            Row(doc.Caption, doc.FileName ?? LibrarySummary(doc.Editor.Design), "Switch",
                () => { dialog.Close(); ActivateDocument(doc); }, actions);
        }

        void ProjectRow(string path, bool pinned)
        {
            if (FindOpen(path) is { } doc) OpenRow(doc, pinned);
            else Row(Path.GetFileName(path), path, "Open", () => { dialog.Close(); OpenDesign(path); }, PinButton(path, pinned));
        }

        async void Remove(SavedTemplate entry)
        {
            var panel = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
            var confirm = Dialog("Remove template", panel);
            confirm.MinHeight = 160;
            panel.Children.Add(Heading("Remove this local template?"));
            panel.Children.Add(Note(entry.Name));
            panel.Children.Add(Note("Saved designs and open tabs stay unchanged."));
            panel.Children.Add(Pair(ActionButton("Cancel", confirm.Close), ActionButton("Remove", () => confirm.Close(true))));
            if (!await confirm.ShowDialog<bool>(dialog)) return;
            try { items = library.Remove(entry); Refresh(); }
            catch (Exception ex) when (FileError(ex)) { Error(ex); }
        }

        void Refresh()
        {
            results.Clear();
            projects.Classes.Set("primary", tab == projects);
            copies.Classes.Set("primary", tab == copies);
            shared.Classes.Set("primary", tab == shared);
            open.IsVisible = tab != shared;
            import.IsVisible = tab == shared;
            if (tab == shared)
            {
                hint.Text = "Profiles suggest controls when you import a command.";
                foreach (string tool in profiles?.Tools ?? [])
                {
                    var rules = profiles!.For(tool).Values.ToArray();
                    if (!Match(tool) && !rules.Any(r => Match(r.Key) || Match(r.Label))) continue;
                    string count = rules.Length == 1 ? "1 rule" : $"{rules.Length} rules";
                    Row(tool, count + "   ·   " + string.Join("  ", rules.Select(r => r.Key)), "Export…", async () =>
                    {
                        if (await ReviewProfile(dialog, new(tool, rules))) hint.Text = $"Exported rules for {tool}.";
                    });
                }
                if (rows.Children.Count == 0 && profiles != null)
                {
                    if (string.IsNullOrWhiteSpace(search.Text))
                        Empty("No custom profiles yet", CanEditProfile
                            ? "Define rules for this tool or import a shared profile."
                            : "Import a shared profile or choose File → Tool profile… in a design that uses a custom tool.");
                    else Empty("No matching profiles", "Try a tool, flag or label.");
                }
                return;
            }
            hint.Text = tab == copies ? "Use a template to start a new, independent design."
                : "Pinned files stay here when you clear recent designs.";
            if (tab == copies)
            {
                bool personal = false;
                foreach (var item in items.Templates)
                {
                    if (!cached.TryGetValue(item, out var design))
                    {
                        try { design = ProjectJson.Read(item.Design); }
                        catch (FormatException) { }
                        cached[item] = design;
                    }
                    if (!Match(item.Name) && !Match(design?.Tool ?? "")) continue;
                    if (!personal) Group("My templates");
                    personal = true;
                    if (design == null)
                    {
                        Row(item.Name, "Unreadable in this version of Studio", "", null, ActionButton("Remove…", () => Remove(item)));
                        continue;
                    }
                    Row(item.Name, LibrarySummary(design), "Use", () => Use(design), ActionButton("Remove…", () => Remove(item)));
                }
                var built = builtIns.Where(p => Match(p.Name) || Match(p.Tool) || Match(LibrarySummary(p))).ToArray();
                if (built.Length > 0) Group("Built-in templates");
                foreach (var project in built) Row(project.Name, LibrarySummary(project), "Use", () => Use(project));
            }
            else
            {
                var pinned = items.Pinned.Where(p => Match(p) ||
                    (FindOpen(p) is { } doc && Match(doc.Editor.Design.Tool))).ToArray();
                if (pinned.Length > 0) Group("Pinned");
                foreach (var path in pinned) ProjectRow(path, true);
                var openTabs = documents.Where(d => (Match(d.FileName ?? d.Caption) || Match(d.Editor.Design.Tool))
                    && !items.Pinned.Contains(d.FileName, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (openTabs.Length > 0) Group("Open tabs");
                foreach (var doc in openTabs) OpenRow(doc, false);
                var files = recent.Except(items.Pinned, StringComparer.OrdinalIgnoreCase)
                    .Where(p => FindOpen(p) == null && Match(p)).ToArray();
                if (files.Length > 0) Group("Recent designs");
                foreach (var path in files) ProjectRow(path, false);
            }
            if (rows.Children.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(search.Text)) Empty("No projects yet", "Open a design or start from a template.");
                else Empty("No matches", "Try another name or tool.");
            }
        }

        search.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Refresh(); };
        Switch(tab);
        dialog.Opened += (_, _) => search.Focus();
        await dialog.ShowDialog(this);
    }
}
