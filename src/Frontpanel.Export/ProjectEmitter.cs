using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Frontpanel.Core;

namespace Frontpanel.Export;

public static class ProjectEmitter
{
    public static IReadOnlyDictionary<string, string> Icons { get; } = new Dictionary<string, string>
    {
        ["terminal"] = "M0,0H24V18H0Z M2,2V16H22V2Z M5,6L8,9 5,12 6.5,13.5 11,9 6.5,4.5Z M12,11H18V13H12Z",
        ["video"] = "M0,0H24V18H0Z M2,2V16H22V2Z M10,5L16,9 10,13Z",
        ["audio"] = "M1 7H4V13H1Z M6 3H9V17H6Z M11 0H14V20H11Z M16 5H19V15H16Z M21 8H24V12H21Z",
        ["folder"] = "M0 0H9L12 3H24V19H0Z M2 2V17H22V5H11L8 2Z"
    }.ToFrozenDictionary();

    // Only the archive entry is renamed. Build paths, resource URIs and assembly identity stay fixed.
    public static string LauncherName(string title, string tool)
    {
        var stem = new StringBuilder();
        bool space = false;
        foreach (var rune in title.EnumerateRunes())
        {
            if (stem.Length >= 60) break;
            if (Rune.IsLetterOrDigit(rune) || rune.Value is '-' or '_')
            {
                if (space && stem.Length != 0) stem.Append(' ');
                stem.Append(rune);
                space = false;
            }
            else space = true;
        }

        string name = stem.ToString().Trim('-', '_', ' ');
        if (name.Length == 0) name = "Application";
        string upper = name.ToUpperInvariant();
        if (upper is "AUX" or "NUL" or "PRN" or "CON" ||
            (upper.Length == 4 && upper[..3] is "COM" or "LPT" && char.IsAsciiDigit(upper[3])) ||
            name.Equals(tool, StringComparison.OrdinalIgnoreCase) || (name + ".exe").Equals(tool, StringComparison.OrdinalIgnoreCase))
            name += " UI";
        return name + ".exe";
    }

    public static SourceTree Emit(Project project)
    {
        var serialized = ProjectJson.Write(project);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)))[..24];
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var assembly = typeof(ProjectEmitter).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            using var resource = assembly.GetManifestResourceStream(name)!;
            var path = name.Replace('\\', '/');
            if (path.StartsWith("Shared/"))
            {
                if (path.EndsWith(".ttf") || path.EndsWith(".txt"))
                {
                    using var bytes = new MemoryStream();
                    resource.CopyTo(bytes);
                    files.Add("App/" + path[7..], bytes.ToArray());
                    continue;
                }
                var code = new StreamReader(resource).ReadToEnd()
                    .Replace("Frontpanel.Desktop", "GeneratedApp")
                    .Replace("Frontpanel.Core", "GeneratedApp.Core")
                    .Replace("Frontpanel.Runtime", "GeneratedApp.Runtime");
                Add(path[7..], code);
            }
            else if (path.StartsWith("Templates/") && path.EndsWith(".template"))
            {
                var template = new StreamReader(resource).ReadToEnd()
                    .Replace("__ICON__", Icons.GetValueOrDefault(project.Icon, Icons["terminal"]))
                    .Replace("__KEY__", key)
                    .Replace("__ROWS__", Rows(project))
                    .Replace("__WIRE__", Wire(project));
                Add(path["Templates/".Length..^".template".Length], template);
            }
        }
        files.Add("App/Assets/App.ico", WindowsIcon.Create(project.Icon, AccentPalette.Get(project.Accent)));
        Add("Product.cs", $$"""
            using System.Reflection;

            [assembly: AssemblyTitle({{Quote(project.Name)}})]
            [assembly: AssemblyProduct({{Quote(project.Name)}})]
            """);
        Add("FormViewModel.cs", Model(project));
        Add("BuildArguments.cs", Arguments(project));
        return new SourceTree(files, serialized, LauncherName(project.Name, project.Tool));

        void Add(string path, string code) =>
            files.Add("App/" + path, Encoding.UTF8.GetBytes(code.ReplaceLineEndings("\n").TrimEnd() + "\n"));
    }

    // Only numeric ordinals become identifiers. Arbitrary project strings appear in C# literals only.
    internal static string Quote(string value) => JsonSerializer.Serialize(value);
    internal static string Strings(IEnumerable<string> values) => "[" + string.Join(", ", values.Select(Quote)) + "]";
    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "null";
    private static string Initial(Field field) => field.Default.ValueKind switch
    {
        JsonValueKind.String => Quote(field.Default.GetString()!),
        JsonValueKind.Undefined => field.Kind switch
        {
            "choice" => Quote(field.Options![0]),
            "integer" => Number(Math.Clamp(0, field.Min!.Value, field.Max!.Value)),
            "checkbox" => "false",
            _ => "\"\""
        },
        _ => field.Default.GetRawText()
    };

    private static string Model(Project project)
    {
        var properties = new StringBuilder();
        var values = new StringBuilder();
        for (int i = 0; i < project.Fields.Length; i++)
        {
            var field = project.Fields[i];
            var type = field.Kind switch { "integer" => "int", "checkbox" => "bool", _ => "string" };
            var read = type switch
            {
                "int" => $"Field{i + 1}.ToString(CultureInfo.InvariantCulture)",
                "bool" => $"Field{i + 1} ? \"true\" : \"false\"",
                _ => $"Field{i + 1}"
            };
            properties.AppendLine($"    public {type} Field{i + 1} {{ get; set; }} = {Initial(field)};");
            values.AppendLine($"        {Quote(field.Id)} => {read},");
        }
        return $$"""
            using System.Globalization;
            using GeneratedApp.Core;

            namespace GeneratedApp;

            public sealed partial class FormViewModel : RunSource
            {
            {{properties}}
                public override string Value(string id) => id switch
                {
            {{values}}        _ => throw new ArgumentOutOfRangeException(nameof(id))
                };

                public void UpdatePreview()
                {
                    try
                    {
                        Preview = new Command(Tool, BuildArguments());
                        InputError = null;
                    }
                    catch (ProjectValidationException error)
                    {
                        Preview = null;
                        var missing = Design.Fields.FirstOrDefault(f =>
                            f.Kind is "openFile" or "saveFile" && string.IsNullOrWhiteSpace(Value(f.Id)));
                        InputError = missing == null ? error.Message : $"Choose a file for {missing.Label}.";
                    }
                }
            }
            """;
    }

    private static string Arguments(Project project)
    {
        var args = new StringBuilder();
        foreach (var arg in project.Arguments)
        {
            var expression = arg switch
            {
                Argument.Literal l => $"new Argument.Literal({Quote(l.Value)})",
                Argument.Reference { Prefix: { } prefix } r => $"new Argument.Reference({Quote(r.Field)}, {Quote(prefix)})",
                Argument.Reference r => $"new Argument.Reference({Quote(r.Field)})",
                Argument.Conditional c => $"new Argument.Conditional({Quote(c.When)}, {Strings(c.Tokens)})",
                _ => throw new InvalidOperationException()
            };
            args.AppendLine($"            {expression},");
        }
        var presets = project.Presets?.Select(preset =>
        {
            var values = preset.Values.Select(pair => $"[{Quote(pair.Key)}] = {Quote(pair.Value)}");
            return $"new Preset({Quote(preset.Name)}, new() {{ {string.Join(", ", values)} }})";
        });
        var fields = new StringBuilder();
        foreach (var f in project.Fields)
        {
            var options = f.Options == null ? "null" : Strings(f.Options);
            var layout = new List<string>();
            if (f.Section != null) layout.Add($"Section = {Quote(f.Section)}");
            if (f.Wide) layout.Add("Wide = true");
            if (f.ShowWhen is { } rule)
            {
                string option = rule.Option == null ? "" : ", " + Quote(rule.Option);
                layout.Add($"ShowWhen = new VisibilityRule({Quote(rule.Field)}, {Quote(rule.Value)}{option})");
            }
            string initializer = layout.Count == 0 ? "" : " { " + string.Join(", ", layout) + " }";
            fields.AppendLine($"            new Field({Quote(f.Id)}, {Quote(f.Kind)}, {Quote(f.Label)}, " +
                $"{Number(f.Min)}, {Number(f.Max)}, {options}){initializer},");
        }
        return $$"""
            using GeneratedApp.Core;

            namespace GeneratedApp;

            public sealed partial class FormViewModel
            {
                public override Project Design { get; } = new Project(
                    1, {{Quote(project.Name)}}, {{Quote(project.Icon)}}, {{Quote(project.Theme)}}, {{Quote(project.Tool)}},
                    Arguments: [
            {{args}}        ],
                    Fields: [
            {{fields}}        ],
                    Rows: [{{string.Join(", ", project.Rows.Select(Strings))}}])
                    {
                        Accent = {{(project.Accent == null ? "null" : Quote(project.Accent))}},
                        Presets = {{(presets == null ? "null" : "[" + string.Join(", ", presets) + "]")}}
                    };

                public string[] BuildArguments() =>
                    ArgumentBuilder.Build(Design, Design.Fields.ToDictionary(f => f.Id, f => Value(f.Id))).Arguments;
            }
            """;
    }

    private static string Rows(Project project)
    {
        var rows = new StringBuilder();
        var indexes = project.Fields.Select((field, i) => (field.Id, i)).ToDictionary();
        foreach (var row in project.Rows)
        {
            rows.AppendLine("        <Grid RowSpacing=\"18\" ColumnSpacing=\"20\">");
            foreach (var id in row)
            {
                int i = indexes[id];
                int n = i + 1;
                string control = project.Fields[i].Kind switch
                {
                    "choice" => $"<Grid x:Name=\"Choices{n}\"><ComboBox x:Name=\"Input{n}\"/></Grid>",
                    "checkbox" => $"<CheckBox x:Name=\"Input{n}\"/>",
                    "integer" => $$"""
                        <Grid ColumnDefinitions="*,Auto" ColumnSpacing="14">
                          <StackPanel x:Name="Scale{{n}}">
                            <Slider x:Name="Input{{n}}" IsSnapToTickEnabled="True" TickFrequency="1" SmallChange="1" Foreground="{DynamicResource AccentInk}"/>
                            <Grid>
                              <TextBlock Text="{{Number(project.Fields[i].Min)}}" Classes="note"/>
                              <TextBlock Text="{{Number(project.Fields[i].Max)}}" Classes="note" HorizontalAlignment="Right"/>
                            </Grid>
                          </StackPanel>
                          <StackPanel Grid.Column="1" x:Name="Stepper{{n}}" Orientation="Horizontal" VerticalAlignment="Top">
                            <TextBox x:Name="Number{{n}}" Foreground="{DynamicResource AccentInk}"/>
                          </StackPanel>
                        </Grid>
                        """,
                    "openFile" or "saveFile" => $$"""
                        <Grid ColumnDefinitions="*,Auto">
                          <TextBox x:Name="Input{{n}}"/>
                          <Button Grid.Column="1" x:Name="Browse{{n}}"/>
                        </Grid>
                        """,
                    _ => $"<TextBox x:Name=\"Input{n}\"/>"
                };
                const string indent = "          ";
                rows.AppendLine(indent + "<StackPanel Spacing=\"6\">");
                rows.AppendLine(indent + $"  <TextBlock x:Name=\"Label{n}\" Classes=\"label\"/>");
                foreach (var line in control.ReplaceLineEndings("\n").Split('\n'))
                    rows.AppendLine(indent + "  " + line);
                rows.AppendLine(indent + "</StackPanel>");
            }
            rows.AppendLine("        </Grid>");
        }
        return rows.ToString().TrimEnd();
    }

    private static string Wire(Project project)
    {
        var code = new StringBuilder();
        for (int i = 0; i < project.Fields.Length; i++)
        {
            int n = i + 1;
            var kind = project.Fields[i].Kind;
            code.AppendLine($"        Label{n}.Text = model.Design.Fields[{i}].Label;");
            code.AppendLine($"        AutomationProperties.SetName(Input{n}, Label{n}.Text);");
            if (project.Presets?.Any(p => p.Values.ContainsKey(project.Fields[i].Id)) == true)
                code.AppendLine($"        presetInputs.Add(model.Design.Fields[{i}].Id, Input{n});");
            var connect = kind switch
            {
                "integer" => $$"""
                    Input{{n}}.Minimum = model.Design.Fields[{{i}}].Min!.Value;
                    Input{{n}}.Maximum = model.Design.Fields[{{i}}].Max!.Value;
                    Input{{n}}.Value = model.Field{{n}};
                    Number{{n}}.Text = model.Field{{n}}.ToString();
                    FormControls.ConnectSlider(Input{{n}}, Number{{n}}, Scale{{n}}, Stepper{{n}}, Label{{n}}.Text!);
                    Input{{n}}.ValueChanged += (_, _) =>
                    {
                        model.Field{{n}} = (int)Math.Round(Input{{n}}.Value);
                        Number{{n}}.Text = model.Field{{n}}.ToString();
                        Refresh();
                    };
                    Number{{n}}.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == TextBox.TextProperty && int.TryParse(Number{{n}}.Text, out int value)
                            && value >= Input{{n}}.Minimum && value <= Input{{n}}.Maximum)
                            Input{{n}}.Value = value;
                    };
                    Number{{n}}.LostFocus += (_, _) => Number{{n}}.Text = model.Field{{n}}.ToString();
                    """,
                "choice" => $$"""
                    Input{{n}}.ItemsSource = model.Design.Fields[{{i}}].Options;
                    Input{{n}}.SelectedItem = model.Field{{n}};
                    FormControls.ConnectChoice(Choices{{n}}, Input{{n}}, model.Design.Fields[{{i}}].Options!, Label{{n}}.Text!);
                    Input{{n}}.SelectionChanged += (_, _) =>
                    {
                        if (Input{{n}}.SelectedItem is string option) model.Field{{n}} = option;
                        Refresh();
                    };
                    """,
                "checkbox" => $$"""
                    Input{{n}}.IsChecked = model.Field{{n}};
                    Input{{n}}.IsCheckedChanged += (_, _) =>
                    {
                        model.Field{{n}} = Input{{n}}.IsChecked == true;
                        Refresh();
                    };
                    """,
                _ => $$"""
                    Input{{n}}.Text = model.Field{{n}};
                    Input{{n}}.PropertyChanged += (_, e) =>
                    {
                        if (e.Property != TextBox.TextProperty) return;
                        model.Field{{n}} = Input{{n}}.Text ?? "";
                        Refresh();
                    };
                    """
            };
            foreach (var line in connect.ReplaceLineEndings("\n").Split('\n')) code.AppendLine("        " + line);
            if (kind is "openFile" or "saveFile")
                code.AppendLine($"        ConnectFile(model.Design.Fields[{i}].Id, Input{n}, Browse{n}, Label{n}.Text!, {(kind == "saveFile" ? "true" : "false")});");
            code.AppendLine();
        }
        return code.ToString().TrimEnd();
    }
}
