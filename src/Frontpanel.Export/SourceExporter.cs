using System.Globalization;
using System.Text;
using Frontpanel.Core;

namespace Frontpanel.Export;

public static class SourceExporter
{
    public static Task ExportAsync(SourceTree tree, string destination, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var design = ProjectJson.Read(tree.DesignJson);
        var cases = ArgumentCase(design, alternate: false);
        if (design.Fields.Length > 0)
            cases += "\n\n" + ArgumentCase(design, alternate: true);
        var tests = Template("ArgumentTests.cs.template").Replace("__CASES__", cases);
        return tree.WriteNewAsync(destination, new Dictionary<string, byte[]>
        {
            ["Tests/ArgumentTests.cs"] = Encoding.UTF8.GetBytes(tests),
            ["Tests/Tests.csproj"] = Encoding.UTF8.GetBytes(Template("Tests.csproj.template")),
            ["README.md"] = Encoding.UTF8.GetBytes(Template("README.md")),
            ["THIRD-PARTY-NOTICES.md"] = Encoding.UTF8.GetBytes(Template("THIRD-PARTY-NOTICES.md"))
        }, cancellation);
    }

    private static string Template(string name)
    {
        using var stream = typeof(SourceExporter).Assembly.GetManifestResourceStream("Developer/" + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    // Freeze expected arguments at export time, independent of subsequent edits to the app.
    private static string ArgumentCase(Project design, bool alternate)
    {
        var values = new Dictionary<string, string>();
        var assignments = new StringBuilder();
        for (int i = 0; i < design.Fields.Length; i++)
        {
            var field = design.Fields[i];
            string value = field.Kind switch
            {
                "integer" => (alternate ? field.Max : field.Min)!.Value.ToString(CultureInfo.InvariantCulture),
                "checkbox" => alternate ? "true" : "false",
                "choice" => alternate ? field.Options![^1] : field.Options![0],
                "openFile" => $"Input files/clip {i + 1}.mp4",
                "saveFile" => $"Output files/result {i + 1}.mp4",
                _ => alternate ? $"Text {i + 1} \"é\"" : ""
            };
            values.Add(field.Id, value);
            string literal = field.Kind is "integer" or "checkbox" ? value : ProjectEmitter.Quote(value);
            assignments.AppendLine($"            Field{i + 1} = {literal},");
        }
        var expected = ArgumentBuilder.Build(design, values).Arguments;
        var method = alternate ? "AlternateValuesPreserveOrder" : "ArgumentsMatchExportedDesign";
        return $$"""
                [TestMethod]
                public void {{method}}()
                {
                    var model = new FormViewModel
                    {
            {{assignments}}        };
                    string[] expected = {{ProjectEmitter.Strings(expected)}};
                    CollectionAssert.AreEqual(expected, model.BuildArguments());
                }
            """.ReplaceLineEndings("\n");
    }
}
