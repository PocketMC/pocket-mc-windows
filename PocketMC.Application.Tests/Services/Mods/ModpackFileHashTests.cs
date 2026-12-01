using System.Text.Json.Nodes;
using PocketMC.Application.Services.Mods;

namespace PocketMC.Application.Tests.Services.Mods;

public sealed class ModpackFileHashTests
{
    private const string Sha512Value = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    private const string Sha256Value = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Sha1Value = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void SelectPreferred_PicksStrongestSupportedHash()
    {
        JsonNode data = JsonNode.Parse(
            "{\"hashes\":[{\"algo\":1,\"value\":\"" + Sha1Value + "\"}," +
            "{\"algo\":2,\"value\":\"" + Sha256Value + "\"}," +
            "{\"algo\":3,\"value\":\"" + Sha512Value + "\"}]}")!;

        bool found = ModpackFileHash.SelectPreferred(data, out string? hash, out string? hashType);

        Assert.True(found);
        Assert.Equal(Sha512Value, hash);
        Assert.Equal("sha512", hashType);
    }

    [Fact]
    public void SelectPreferred_FallsBackToSha256WhenSha512IsMissing()
    {
        JsonNode data = JsonNode.Parse(
            "{\"hashes\":[{\"algo\":1,\"value\":\"" + Sha1Value + "\"}," +
            "{\"algo\":2,\"value\":\"" + Sha256Value + "\"}]}")!;

        bool found = ModpackFileHash.SelectPreferred(data, out string? hash, out string? hashType);

        Assert.True(found);
        Assert.Equal(Sha256Value, hash);
        Assert.Equal("sha256", hashType);
    }

    [Fact]
    public void SelectPreferred_ReturnsSha1WhenItIsTheOnlySupportedHash()
    {
        JsonNode data = JsonNode.Parse("{\"hashes\":[{\"algo\":1,\"value\":\"" + Sha1Value + "\"}]}")!;

        Assert.True(ModpackFileHash.SelectPreferred(data, out string? hash, out string? hashType));
        Assert.Equal(Sha1Value, hash);
        Assert.Equal("sha1", hashType);
    }

    [Fact]
    public void SelectPreferred_IgnoresUnsupportedDigestLengths()
    {
        // 32-hex-char digests (MD5, algo 0) are not verifiable by the downloader; an MD5-only
        // file must report "no usable hash" rather than a digest the pipeline rejects.
        JsonNode data = JsonNode.Parse("{\"hashes\":[{\"algo\":0,\"value\":\"0123456789abcdef0123456789abcdef\"}]}")!;

        Assert.False(ModpackFileHash.SelectPreferred(data, out string? hash, out _));
        Assert.Null(hash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{ \"hashes\": [] }")]
    [InlineData("{ \"hashes\": [ { \"value\": null } ] }")]
    public void SelectPreferred_HandlesMissingOrEmptyHashSections(string? json)
    {
        JsonNode? data = json is null ? null : JsonNode.Parse(json)!;
        Assert.False(ModpackFileHash.SelectPreferred(data, out _, out _));
    }
}
