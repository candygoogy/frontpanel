using System.Text;
using System.Text.Json;
using Frontpanel.Desktop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class PortableProfileTests
{
    [TestMethod]
    public void AllControlTypesRoundTripWithoutChangingChoicesOrCase()
    {
        foreach (var tool in new[] { "pack", "PACK.exe", "my converter", "計測.exe" })
        foreach (var label in new[] { "Speed", "crème brûlée", "明るさ 🎛", "Name \"A\" & B" })
        foreach (int min in new[] { -30, 0, 100 })
        {
            ToolRule[] rules =
            [
                new("-q", "integer", label, min, 100), new("-Q", "checkbox", "Quiet"),
                new("/out", "saveFile", label), new("--source", "openFile", label),
                new("--name", "text", label), new("--mode", "choice", label, Options: ["a b", "a", "A", "α", ""])
            ];
            var original = new PortableProfile(tool, rules);
            var bytes = original.Encode();
            var decoded = PortableProfile.Decode(bytes);
            Assert.AreEqual(tool, decoded.Tool);
            Assert.AreEqual(JsonSerializer.Serialize(rules), JsonSerializer.Serialize(decoded.Rules));
            CollectionAssert.AreEqual(bytes, decoded.Encode());
            Assert.AreEqual(JsonSerializer.Serialize(rules), JsonSerializer.Serialize(
                PortableProfile.Decode([0xef, 0xbb, 0xbf, .. bytes]).Rules));
        }
    }

    [TestMethod]
    public void RejectsUnsupportedOrAmbiguousDocuments()
    {
        const string rule = """{"flag":"--speed","kind":"integer","label":"Speed","min":1,"max":9}""";
        const string prefix = """{"format":"frontpanel.tool-profile","version":1,"tool":"pack","rules":[""";
        string valid = prefix + rule + "]}";
        Assert.AreEqual("pack", PortableProfile.Decode(Encoding.UTF8.GetBytes(valid)).Tool);
        foreach (string bad in new[]
        {
            "{}", "null", "{", valid.Replace("tool-profile", "design"), valid.Replace("\"version\":1", "\"version\":3"),
            valid.Replace("pack", @"D:\\tools\\pack.exe"), valid.Replace("pack", "RG.EXE"), valid.Replace("pack", "sort"),
            valid.Replace("pack", @"pa\u202Eck"), valid.Replace("pack", @"pa\u0000ck"),
            valid.Replace("pack", "pack\",\"tool\":\"other"), valid.Replace(rule, "null"), valid.Replace(rule, ""),
            valid.Replace(rule, rule + "," + rule), valid.Replace("--speed", "--api-key"), valid.Replace("--speed", "--token"),
            valid.Replace("integer", "script"), valid.Replace("\"min\":1", "\"min\":10"),
            valid.Replace("\"min\":1", "\"default\":2,\"min\":1"), valid.Replace("\"max\":9", "\"max\":9,\"max\":10"),
            valid.Replace("\"tool\":", "\"executable\":\"tool.exe\",\"tool\":"),
            valid.Replace("Speed", @"\uD800"), valid.Replace("Speed", @"\u202Evalue"),
            valid.Replace("\"rules\":[", "\"rules\":null,\"other\":["),
            """{"Version":1,"Profiles":[]}"""
        })
            Assert.Throws<FormatException>(() => PortableProfile.Decode(Encoding.UTF8.GetBytes(bad)), bad);
        Assert.Throws<FormatException>(() => PortableProfile.Decode([0xff, 0xfe, 0]));
        Assert.Throws<FormatException>(() => new PortableProfile("pack", []).Encode());
        Assert.Throws<FormatException>(() => new PortableProfile("pack", Enumerable.Range(0, 257)
            .Select(i => new ToolRule("--flag" + i, "text", "Field")).ToArray()).Encode());
    }

    [TestMethod]
    public void MergeIsSelectiveAndPreservesLocalOrderAndOtherTools()
    {
        var home = Directory.CreateTempSubdirectory("fp shared ");
        try
        {
            var profiles = new ToolProfiles(home.FullName);
            ToolRule[] local = [new("-q", "integer", "Local", 0, 100), new("--only-local", "text", "Keep"),
                new("--color", "choice", "Color", Options: ["blue", "red"])];
            profiles.Save("Pack", local);
            profiles.Save("another", [local[1]]);
            var incoming = PortableProfile.Decode(new PortableProfile("PACK.exe", [
                local[2], new("-q", "text", "Incoming"), new("-Q", "checkbox", "Quiet")
            ]).Encode());
            var changes = incoming.Compare(profiles.For(incoming.Tool));
            CollectionAssert.AreEqual(new[] { RuleChange.Identical, RuleChange.Conflict, RuleChange.New },
                changes.Select(c => c.Change).ToArray());
            var keep = incoming.Merge(profiles.For(incoming.Tool), ["-Q"]);
            Assert.AreEqual(local[0], keep[0]);
            var merged = incoming.Merge(profiles.For(incoming.Tool), ["-q", "-Q"]);
            profiles.Save(incoming.Tool, merged);
            var next = new ToolProfiles(home.FullName);
            CollectionAssert.AreEqual(new[] { "-q", "--only-local", "--color", "-Q" }, next.For("pack").Keys.ToArray());
            Assert.AreEqual("Incoming", next.For("pack")["-q"].Label);
            Assert.AreEqual("Keep", next.For("another")["--only-local"].Label);
            Assert.IsTrue(incoming.Compare(next.For("pack")).All(c => c.Change == RuleChange.Identical));
        }
        finally { home.Delete(true); }
    }

    [TestMethod]
    public async Task ExportsAreAtomicAndBounded()
    {
        var home = Directory.CreateTempSubdirectory("fp transfer ");
        try
        {
            var file = Path.Combine(home.FullName, "shared é.frontpanel-profile.json");
            var profile = new PortableProfile("pack", [new("--speed", "text", "Speed")]);
            await profile.WriteAsync(file);
            await Assert.ThrowsAsync<IOException>(() => (profile with { Tool = "other" }).WriteAsync(file));
            Assert.AreEqual("pack", (await PortableProfile.ReadAsync(file)).Tool);
            Assert.AreEqual(1, home.GetFiles().Length);
            using (var stream = File.OpenWrite(file)) stream.SetLength(1024 * 1024 + 1);
            await Assert.ThrowsAsync<FormatException>(() => PortableProfile.ReadAsync(file));
        }
        finally { home.Delete(true); }
    }
}
