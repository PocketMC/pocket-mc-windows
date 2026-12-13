using PocketMC.Application.Services.Instances;
using System.Text;
using PocketMC.Domain.Models;

namespace PocketMC.Application.Tests.Services.Instances;

public sealed class ServerPropertiesParserTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Read_WhenUnicodeEscapeIsMalformed_KeepsRawTextInsteadOfThrowing()
    {
        Directory.CreateDirectory(_tempDirectory);
        string filePath = Path.Combine(_tempDirectory, "server.properties");
        File.WriteAllText(filePath,
            "motd=Hello\n" +
            "level-seed=\\uxyz\n" +
            "pvp=true\n",
            new UTF8Encoding(false));

        var properties = ServerPropertiesParser.Read(filePath);

        // A malformed \u escape in one value must not take down the whole file.
        Assert.Equal("Hello", properties["motd"]);
        Assert.Equal("true", properties["pvp"]);
        Assert.Equal("\\uxyz", properties["level-seed"]);
    }

    [Fact]
    public void Read_PreservesLiteralHashInsidePropertyValues()
    {
        Directory.CreateDirectory(_tempDirectory);
        string filePath = Path.Combine(_tempDirectory, "server.properties");
        File.WriteAllText(filePath, "motd=Hello world # keep this comment" + Environment.NewLine, new UTF8Encoding(false));

        var properties = ServerPropertiesParser.Read(filePath);

        Assert.Equal("Hello world # keep this comment", properties["motd"]);
    }

    [Fact]
    public void Write_PreservesCommentLinesAndReplacesWholeValues()
    {
        Directory.CreateDirectory(_tempDirectory);
        string filePath = Path.Combine(_tempDirectory, "server.properties");
        File.WriteAllLines(
            filePath,
            new[]
            {
                "# Minecraft server properties",
                "motd=Old name # visible comment",
                "difficulty=normal"
            },
            new UTF8Encoding(false));

        ServerPropertiesParser.Write(
            filePath,
            new Dictionary<string, string>
            {
                ["motd"] = "New name",
                ["difficulty"] = "hard"
            });

        string[] lines = File.ReadAllLines(filePath);
        Assert.Equal("# Minecraft server properties", lines[0]);
        Assert.Equal("motd=New name", lines[1]);
        Assert.Equal("difficulty=hard", lines[2]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}


