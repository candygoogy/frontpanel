using System.Text.Json;
using Frontpanel.Core;
using Frontpanel.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class CommandIntegrationTests
{
    [TestMethod]
    public async Task ReorderedVideoDesignDeliversNineArguments()
    {
        var video = ProjectJson.Read(ProjectTests.VideoJson);
        var reordered = video with { Rows = video.Rows.Reverse().ToArray() };
        var reopened = ProjectJson.Read(ProjectJson.Write(reordered));
        var command = ArgumentBuilder.Build(reopened, ProjectTests.VideoValues);
        await VerifyReceived(command, ProjectTests.Expected);
    }

    [TestMethod]
    public async Task RepeatedFieldsAndConditionalGroupSurviveLaunch()
    {
        var tags = ProjectJson.Read(ProjectTests.Tags);
        var values = new Dictionary<string, string> { ["tag"] = @"a b\", ["fast"] = "true" };
        await VerifyReceived(ArgumentBuilder.Build(tags, values),
            ["--tag", @"a b\", "--tag", @"a b\", "--mode", "fast"]);
        values["fast"] = "false";
        values["tag"] = "";
        await VerifyReceived(ArgumentBuilder.Build(tags, values), ["--tag", "", "--tag", ""]);
    }

    [TestMethod]
    public async Task PastedWindowsArgumentsSurviveLaunch()
    {
        var command = CommandLine.Parse("""probe "a b\\" -n -2 -n 0 "" "caffè & thé" a\"b""");
        await VerifyReceived(command, ["a b\\", "-n", "-2", "-n", "0", "", "caffè & thé", "a\"b"]);
    }

    private static async Task VerifyReceived(Command command, string[] expected)
    {
        // Send the argument vector directly. Formatting the preview must not influence execution.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProcessRunner.RunAsync(ProcessRunnerTests.ProbePath, command.Arguments, null, timeout.Token);
        Assert.AreEqual(RunStatus.Succeeded, result.Status, result.Error);
        var json = string.Concat(result.Output.Select(chunk => chunk.Text));
        CollectionAssert.AreEqual(expected, JsonSerializer.Deserialize<string[]>(json));
        CollectionAssert.AreEqual(expected, CommandLine.Parse(CommandLine.Format(command)).Arguments);
    }
}
