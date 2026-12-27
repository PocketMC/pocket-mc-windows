using System.IO.Compression;
using System.Security.Cryptography;
using PocketMC.Infrastructure.Instances.Diagnostics;

namespace PocketMC.Infrastructure.Tests.Diagnostics;

public sealed class PaperclipCacheRecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pocketmc-paperclip-test-" + Guid.NewGuid().ToString("N"));
    private const string ArtifactName = "mojang_26.2.jar";
    private readonly byte[] _good = new byte[] { 1, 2, 3, 4, 5 };
    private string Cache => Path.Combine(_root, "cache");
    private string Artifact => Path.Combine(Cache, ArtifactName);

    public PaperclipCacheRecoveryTests()
    {
        Directory.CreateDirectory(Cache);
        Directory.CreateDirectory(Path.Combine(_root, "world"));
        Directory.CreateDirectory(Path.Combine(_root, "plugins"));
        File.WriteAllText(Path.Combine(_root, "server.properties"), "test");
        File.WriteAllText(Path.Combine(_root, "world", "keep"), "world");
        File.WriteAllText(Path.Combine(_root, "plugins", "keep"), "plugin");
        File.WriteAllText(Path.Combine(Cache, "mojang_older.jar"), "keep");
        File.WriteAllBytes(Artifact, new byte[] { 1, 2 });
        WriteWrapper(ArtifactName);
    }

    private void WriteWrapper(string expectedFile)
    {
        using var zip = ZipFile.Open(Path.Combine(_root, "server.jar"), ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("META-INF/download-context").Open());
        writer.Write($"{Convert.ToHexString(SHA256.HashData(_good))}\thttps://piston-data.mojang.com/example/server.jar\t{expectedFile}");
    }

    [Fact]
    public void Repair_OnlyRemovesMismatchedReportedCacheFile()
    {
        string result = PaperclipCacheRecovery.RepairWhileStopped(_root, "server.jar", ArtifactName, () => true);
        Assert.Contains("Removed only", result);
        Assert.False(File.Exists(Artifact));
        Assert.True(File.Exists(Path.Combine(Cache, "mojang_older.jar")));
        Assert.Equal("test", File.ReadAllText(Path.Combine(_root, "server.properties")));
        Assert.Equal("world", File.ReadAllText(Path.Combine(_root, "world", "keep")));
        Assert.Equal("plugin", File.ReadAllText(Path.Combine(_root, "plugins", "keep")));
    }

    [Fact]
    public void Repair_HashValidFileIsNeverRemoved()
    {
        File.WriteAllBytes(Artifact, _good);
        Assert.Contains("valid", PaperclipCacheRecovery.RepairWhileStopped(_root, "server.jar", ArtifactName, () => true));
        Assert.Equal(_good, File.ReadAllBytes(Artifact));
    }

    [Fact]
    public void Repair_RunningServerIsNeverModified()
    {
        Assert.Contains("skipped", PaperclipCacheRecovery.RepairWhileStopped(_root, "server.jar", ArtifactName, () => false));
        Assert.True(File.Exists(Artifact));
    }

    [Theory]
    [InlineData("../mojang_26.2.jar")]
    [InlineData("cache/mojang_26.2.jar")]
    [InlineData("mojang_26.2.jar:stream")]
    [InlineData("server.jar")]
    public void Repair_UnsafeReportedPathIsRejected(string fileName)
    {
        Assert.Contains("skipped", PaperclipCacheRecovery.RepairWhileStopped(_root, "server.jar", fileName, () => true));
        Assert.True(File.Exists(Artifact));
        Assert.True(File.Exists(Path.Combine(_root, "server.jar")));
    }

    [Fact]
    public void Repair_MetadataMustMatchReportedFile()
    {
        File.Delete(Path.Combine(_root, "server.jar"));
        WriteWrapper("mojang_older.jar");
        Assert.Contains("does not match", PaperclipCacheRecovery.RepairWhileStopped(_root, "server.jar", ArtifactName, () => true));
        Assert.True(File.Exists(Artifact));
    }

    [Fact]
    public void Repair_RejectsCacheDirectoryJunction()
    {
        string ordinary = Path.Combine(_root, "actual-cache");
        Directory.Move(Cache, ordinary);
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            Arguments = $"/d /c mklink /J \"{Cache}\" \"{ordinary}\""
        };
        using (var process = System.Diagnostics.Process.Start(psi)!)
        {
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(0, process.ExitCode);
        }
        try
        {
            Assert.Contains("linked", PaperclipCacheRecovery.RepairWhileStopped(_root, "server.jar", ArtifactName, () => true));
            Assert.True(File.Exists(Path.Combine(ordinary, ArtifactName)));
        }
        finally
        {
            Directory.Delete(Cache);
        }
    }

    [Fact]
    public void Retry_OnlyOncePerConsecutivePaperclipFailure()
    {
        var failure = new CrashAnalysisResult { Category = CrashCategory.PaperclipCacheIntegrity, PaperclipCacheFile = ArtifactName };
        Assert.True(PaperclipCacheRecovery.ShouldAttempt(failure, false));
        Assert.False(PaperclipCacheRecovery.ShouldAttempt(failure, true));
        Assert.False(PaperclipCacheRecovery.ShouldAttempt(new CrashAnalysisResult(), false));
        Assert.False(PaperclipCacheRecovery.ShouldAttempt(null, false));
    }

    [Theory]
    [InlineData("mojang_26.2.jar", "Paper", ServerState.Online)]
    [InlineData("mojang_26.2.jar", "Fabric", ServerState.Starting)]
    [InlineData("../mojang_26.2.jar", "Paper", ServerState.Starting)]
    public void Detect_DoesNotAuthorizeOtherPathsEnginesOrStates(string file, string type, ServerState state)
    {
        var context = new ServerCrashContext(_root, type, state, false, 1, null,
            new[] { $"java.lang.IllegalStateException: Hash check failed for downloaded file {file}" });
        Assert.Null(PaperclipCacheRecovery.FindFailedFile(context));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
