using System.Text.Json.Nodes;
using Frontpanel.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class ProjectTests
{
    internal static string VideoJson => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "video-compressor.frontpanel.json"));

    internal static Dictionary<string, string> VideoValues => new()
    {
        ["input"] = @"C:\Video files\caffè.mp4",
        ["quality"] = "28",
        ["output"] = @"D:\Exports\clip.mp4"
    };

    internal static readonly string[] Expected =
        ["-i", @"C:\Video files\caffè.mp4", "-c:v", "libx264", "-crf", "28", "-preset", "medium", @"D:\Exports\clip.mp4"];

    internal const string Tags = """
        {
          "version":1,"name":"Tags","icon":"video","theme":"dark","tool":"probe",
          "arguments":["--tag",{"field":"tag"},"--tag",{"field":"tag"},{"when":"fast","tokens":["--mode","fast"]}],
          "fields":[{"id":"tag","kind":"text","label":"Tag","default":"A"},
                    {"id":"fast","kind":"checkbox","label":"Fast","default":false}],
          "rows":[["tag","fast"]]
        }
        """;

    [TestMethod]
    public void VideoCommandMatchesSpec()
    {
        var video = ProjectJson.Read(VideoJson);
        var command = ArgumentBuilder.Build(video, VideoValues);
        Assert.AreEqual("ffmpeg", command.Tool);
        CollectionAssert.AreEqual(Expected, command.Arguments);
        var saved = ProjectJson.Write(video with { Rows = video.Rows.Reverse().ToArray() });
        Assert.IsFalse(saved.Contains("Video files") || saved.Contains("Exports"));
        var reopened = ProjectJson.Read(saved);
        CollectionAssert.AreEqual(Expected, ArgumentBuilder.Build(reopened, VideoValues).Arguments);
        Assert.AreEqual("output", reopened.Rows[0][0]);
        Assert.AreEqual(saved, ProjectJson.Write(reopened));
        var values = VideoValues;
        values.Remove("quality");
        Assert.AreEqual("23", ArgumentBuilder.Build(reopened, values).Arguments[5]);
    }

    [TestMethod]
    public void ConditionalTokensStayTogether()
    {
        var tags = ProjectJson.Read(Tags);
        var saved = ProjectJson.Write(tags);
        Assert.AreEqual(saved, ProjectJson.Write(ProjectJson.Read(saved)));
        var values = new Dictionary<string, string>();
        CollectionAssert.AreEqual(new[] { "--tag", "A", "--tag", "A" }, ArgumentBuilder.Build(tags, values).Arguments);
        values["fast"] = "true";
        values["tag"] = "";
        CollectionAssert.AreEqual(new[] { "--tag", "", "--tag", "", "--mode", "fast" },
            ArgumentBuilder.Build(tags, values).Arguments);
        values["fast"] = "True";
        Assert.ThrowsExactly<ProjectValidationException>(() => ArgumentBuilder.Build(tags, values));
    }

    [TestMethod]
    public void InvalidDesignDoesNotLoad()
    {
        Action<JsonNode>[] mutations =
        [
            p => p["version"] = 2,
            p => p["tool"] = @"C:\local\ffmpeg.exe",
            p => p["theme"] = "unknown",
            p => p["fields"]![0]!["id"] = "quality",
            p => p["fields"]![0]!["kind"] = "command",
            p => p["fields"]![0]!["default"] = @"C:\local\input.mp4",
            p => p["fields"]![1]!["default"] = "unknown",
            p => p["fields"]![1]!["options"]![1] = "libx264",
            p => p["fields"]![2]!["default"] = "23",
            p => p["fields"]![2]!["default"] = 52,
            p => p["fields"]![2]!["max"] = -1,
            p => p["fields"]![2]!["min"] = null,
            p => p["fields"]![1] = null,
            p => p["arguments"]![1]!["field"] = "missing",
            p => p["arguments"]![1]!["when"] = "input",
            p => p["arguments"]![1] = JsonNode.Parse("""{"when":"input","tokens":["--verbose"]}"""),
            p => p["arguments"]![0] = "a\0b",
            p => p["rows"]![0] = null,
            p => p["rows"]!.AsArray().RemoveAt(0),
            p => p["rows"]![0]![0] = "speed",
            p => p["rows"]![0]![0] = "missing",
            p => p["rows"]![1]!.AsArray().Add("input")
        ];
        foreach (var mutate in mutations)
        {
            var json = JsonNode.Parse(VideoJson)!;
            mutate(json);
            Reject(json.ToJsonString());
        }
        Reject("null");
        Reject(Tags.Replace("\"default\":\"A\"", "\"default\":\"\\uD800\""));
        Reject(Tags.Replace("\"--tag\"", "\"\\uD800\""));
        Reject(Tags.Replace("\"field\":\"tag\"", "\"field\":\"tag\",\"field\":\"tag\""));
        Reject(Tags.Replace("\"fields\":[", "\"fields\":null,\"other\":["));
        Reject(Tags.Replace("\"tokens\":[\"--mode\",\"fast\"]", "\"tokens\":null"));
        Reject(Tags.Replace("\"tag\",\"fast\"", "\"tag\",null"));
        Reject("{");
        Reject(Tags.Replace("\"version\":1", "\"version\":2,\"version\":1"));
        Reject(Tags.Replace("\"--mode\",\"fast\"", ""));
        Reject(Tags.Replace("\"--mode\"", "null"));

        static void Reject(string json)
        {
            var error = Assert.ThrowsExactly<ProjectValidationException>(() => ProjectJson.Read(json), json);
            Assert.IsFalse(string.IsNullOrWhiteSpace(error.Location));
        }
    }

    [TestMethod]
    public void FieldIdsStayCaseSensitiveRegardlessOfCallerComparer()
    {
        var video = ProjectJson.Read(VideoJson.Replace("\"output\"", "\"Input\""));
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["input"] = "input.mp4"
        };
        var error = Assert.ThrowsExactly<ProjectValidationException>(() => ArgumentBuilder.Build(video, values));
        Assert.AreEqual("Input", error.Location);

        var distinct = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["input"] = "input.mp4",
            ["Input"] = "result.mp4"
        };
        var args = ArgumentBuilder.Build(video, distinct).Arguments;
        Assert.AreEqual("input.mp4", args[1]);
        Assert.AreEqual("result.mp4", args[^1]);
    }

    [TestMethod]
    public void ValidatesEveryRunValue()
    {
        var video = ProjectJson.Read(VideoJson);
        foreach (string quality in new[] { "0", "51" })
        {
            var values = VideoValues;
            values["quality"] = quality;
            Assert.AreEqual(quality, ArgumentBuilder.Build(video, values).Arguments[5]);
        }
        foreach (var (id, value) in new[] { ("quality", "-1"), ("quality", "52"), ("quality", "1.5"),
            ("quality", " 3"), ("quality", "2147483648"), ("codec", "other"), ("input", ""),
            ("output", "  "), ("input", "bad\npath"), ("unknown", "value") })
        {
            var values = VideoValues;
            values[id] = value;
            var error = Assert.ThrowsExactly<ProjectValidationException>(() => ArgumentBuilder.Build(video, values));
            Assert.AreEqual(id, error.Location);
        }
        Assert.ThrowsExactly<ProjectValidationException>(() => ArgumentBuilder.Build(video, new Dictionary<string, string>()));
    }
}
