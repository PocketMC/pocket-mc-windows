using PocketMC.Domain.Storage;
using System.Text;

namespace PocketMC.Domain.Tests.Storage;

public sealed class LogTailReaderTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void ReadTailLines_ReturnsTheLastLinesInOrder()
    {
        Directory.CreateDirectory(_tempDirectory);
        string path = Path.Combine(_tempDirectory, "tail.log");
        var lines = new List<string>();
        for (int i = 0; i < 5000; i++) lines.Add($"line-{i}");
        File.WriteAllLines(path, lines, new UTF8Encoding(false));

        IReadOnlyList<string> tail = LogTailReader.ReadTailLines(path, 100);

        Assert.Equal(100, tail.Count);
        Assert.Equal("line-4900", tail[0]);
        Assert.Equal("line-4999", tail[^1]);
    }

    [Fact]
    public void ReadTailLines_HandlesEmptyFileAndMissingFile()
    {
        Directory.CreateDirectory(_tempDirectory);
        string path = Path.Combine(_tempDirectory, "empty.log");
        File.WriteAllText(path, string.Empty);
        Assert.Empty(LogTailReader.ReadTailLines(path, 10));

        Assert.Empty(LogTailReader.ReadTailLines(Path.Combine(_tempDirectory, "missing.log"), 10));
    }

    [Fact]
    public void ReadTailLines_HandlesFileWithoutTrailingNewline()
    {
        Directory.CreateDirectory(_tempDirectory);
        string path = Path.Combine(_tempDirectory, "no-newline.log");
        File.WriteAllText(path, "one\ntwo\nthree", new UTF8Encoding(false));

        IReadOnlyList<string> tail = LogTailReader.ReadTailLines(path, 10);

        Assert.Equal(new[] { "one", "two", "three" }, tail);
    }

    [Fact]
    public void ReadTailLines_ReturnsFewerLinesWhenFileHasFewerLines()
    {
        Directory.CreateDirectory(_tempDirectory);
        string path = Path.Combine(_tempDirectory, "short.log");
        File.WriteAllLines(path, new[] { "a", "b" }, new UTF8Encoding(false));

        Assert.Equal(2, LogTailReader.ReadTailLines(path, 500).Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
