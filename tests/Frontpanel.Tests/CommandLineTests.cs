using System.Text.Json;
using Frontpanel.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class CommandLineTests
{
    [TestMethod]
    public void QuotedEmptyAndRepeatedValues()
    {
        var command = CommandLine.Parse("probe \"a b\" \"\" -n -2 -n 0");
        Assert.AreEqual("probe", command.Tool);
        CollectionAssert.AreEqual(new[] { "a b", "", "-n", "-2", "-n", "0" }, command.Arguments);
    }

    [TestMethod]
    public void OriginalRangesIdentifyRepeatedArguments()
    {
        const string text = "  \"C:\\My tools\\probe.exe\"\t--tag A --tag \"A\" ";
        var command = CommandLine.Parse(text);
        Assert.AreEqual(@"C:\My tools\probe.exe", command.Tool);
        Assert.AreEqual("probe.exe", command.PortableTool);
        Assert.AreEqual("\"C:\\My tools\\probe.exe\"", text[command.ToolRange]);
        CollectionAssert.AreEqual(new[] { "--tag", "A", "--tag", "\"A\"" },
            command.ArgumentRanges.Select(r => text[r]).ToArray());
        Assert.AreEqual(command.Tool, CommandLine.Parse(CommandLine.Format(command)).Tool);
    }

    [TestMethod]
    public void WindowsQuotesAndLiteralOperators()
    {
        var command = CommandLine.Parse("""probe "a""b" a\\\"b "a b\\" -x mid"dle end" "|&&<>^" @response %HOME%""");
        CollectionAssert.AreEqual(new[] { "a\"b", "a\\\"b", "a b\\", "-x", "middle end", "|&&<>^", "@response", "%HOME%" },
            command.Arguments);
    }

    [TestMethod]
    [DataRow("probe \"missing", 6)]
    [DataRow("probe a\nb", 7)]
    [DataRow("probe \"a\rb\"", 8)]
    [DataRow("probe a\0b", 7)]
    [DataRow("probe x|y", 7)]
    [DataRow("probe && y", 6)]
    [DataRow("probe x>y", 7)]
    [DataRow("probe <file", 6)]
    [DataRow("probe a;b", 7)]
    [DataRow("probe a^b", 7)]
    [DataRow("\"\" arg", 0)]
    [DataRow("  ", 2)]
    public void ReportsOffendingOffset(string text, int expected)
    {
        var error = Assert.ThrowsExactly<CommandSyntaxException>(() => CommandLine.Parse(text));
        Assert.AreEqual(expected, error.Offset);
    }

    [TestMethod]
    public void FormatRoundTripsArguments()
    {
        string[] values = ["", " ", "a b", "é", "-1", "\"", "\\", "a b\\", "a&b"];
        int count = 0;
        Check([]);
        Assert.AreEqual(820, count);

        void Check(string[] args)
        {
            string formatted = CommandLine.Format(new Command("probe", args));
            var parsed = CommandLine.Parse(formatted);
            Assert.AreEqual("probe", parsed.Tool);
            CollectionAssert.AreEqual(args, parsed.Arguments, JsonSerializer.Serialize(args));
            Assert.AreEqual(formatted, CommandLine.Format(parsed));
            count++;
            if (args.Length < 3)
                foreach (string value in values)
                    Check([.. args, value]);
        }
    }
}
