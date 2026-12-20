// Also compiled by the Windows packaging script. Keep the imports explicit for PowerShell.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace Frontpanel.Export;

public static class DependencyNotices
{
    // Use the published dependency list. The restore graph includes platforms we don't ship.
    public static void Write(string payload, string application, string assetsFile)
    {
        using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsFile));
        var roots = assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(p => p.Name).ToArray();
        using var deps = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(payload, application + ".deps.json")));
        var notices = Directory.CreateDirectory(Path.Combine(payload, "Notices")).FullName;
        var mit = new List<string> { "The following packages also use the MIT license." };
        string terms = "";

        foreach (var library in deps.RootElement.GetProperty("libraries").EnumerateObject())
        {
            var kind = library.Value.GetProperty("type").GetString();
            if (kind == "project") continue;
            bool runtime = kind == "runtimepack";
            var relative = runtime && library.Name.StartsWith("runtimepack.", StringComparison.Ordinal)
                ? library.Name.Substring("runtimepack.".Length)
                : library.Value.GetProperty("path").GetString() ?? "";
            var parts = relative.Split('/');
            if (parts.Length != 2 || parts.Any(p => p.Length == 0 || p == "." || p == ".." ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidOperationException($"Unexpected package path for {library.Name}.");
            var folder = roots.Select(root => Path.Combine(root, relative)).FirstOrDefault(Directory.Exists)
                ?? throw new IOException($"Missing package: {relative}");
            bool hasLicense = false;
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                string name = Path.GetFileName(file).ToUpperInvariant();
                if (name.EndsWith(".TXT", StringComparison.Ordinal)) name = Path.GetFileNameWithoutExtension(name);
                if (name != "LICENSE" && name != "THIRD-PARTY-NOTICES") continue;
                File.Copy(file, Path.Combine(notices, $"{parts[0]}-{parts[1]}-{name}.txt"));
                if (name != "LICENSE") continue;
                hasLicense = true;
                if (runtime) terms = File.ReadAllText(file);
            }
            if (hasLicense) continue;

            // Some NuGet packages provide only a license expression and copyright.
            var spec = Directory.EnumerateFiles(folder, "*.nuspec").Single();
            var metadata = XDocument.Load(spec).Descendants().Single(e => e.Name.LocalName == "metadata");
            var ns = metadata.Name.Namespace;
            var copyright = metadata.Element(ns + "copyright")?.Value;
            if (metadata.Element(ns + "license")?.Value != "MIT" || string.IsNullOrWhiteSpace(copyright))
                throw new InvalidOperationException($"Review license for {library.Name}.");
            mit.Add($"{library.Name}  {copyright}");
        }

        if (!terms.Contains("The MIT License (MIT)"))
            throw new InvalidOperationException("Review runtime license terms.");
        mit.Add("");
        mit.Add(terms);
        File.WriteAllLines(Path.Combine(notices, "MIT.txt"), mit);
    }
}
