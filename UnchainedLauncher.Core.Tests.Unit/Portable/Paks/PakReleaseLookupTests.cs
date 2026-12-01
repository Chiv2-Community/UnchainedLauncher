using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public sealed class PakReleaseLookupTests {
    private static Release Release(string tag, string hash, DateTime? date = null) =>
        new(tag, hash, "mod.pak", date ?? DateTime.UnixEpoch,
            new("https://github.com/org/mod", "mod", "", null, null, [], [], []), new([], [], [], [], []), null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecognitionUsesCaseInsensitiveHashesAndLatestVersionThenDateWithoutChangingMetadata(bool reverse) {
        var older = Release("v1.0.0", "ABCD", DateTime.UnixEpoch.AddDays(3));
        var first = Release("v2.0.0", "abcd");
        var latest = Release("v2.0.0", "AbCd", DateTime.UnixEpoch.AddDays(1));
        var candidates = new[] { older, first, latest };
        if (reverse) Array.Reverse(candidates);
        var lookup = new PakReleaseLookup(candidates);
        Assert.Single(lookup.Hashes);
        var matches = lookup.MatchFiles(new Dictionary<string, string?> {
            ["known.pak"] = "aBcD",
            ["unknown.pak"] = "different",
            ["unreadable.pak"] = null
        });
        Assert.Same(latest, Assert.Single(matches).Value);
        Assert.Same(latest, matches["KNOWN.PAK"]);
        Assert.Equal("AbCd", latest.ReleaseHash);
        Assert.Empty(lookup.MatchFiles(null));
    }

    [Theory]
    [InlineData(null, "ABCD", false)]
    [InlineData("", "ABCD", false)]
    [InlineData(" ", "ABCD", false)]
    [InlineData("ABCD", null, false)]
    [InlineData("ABCD", "abcd", false)]
    [InlineData("ABCD", "changed", true)]
    public void ReplacementRequiresBothRecordedAndObservedHashes(string? registeredHash, string? observedHash, bool replaced) {
        var release = registeredHash == null ? null : Release("v1.0.0", registeredHash);
        Assert.Equal(replaced, PakReleaseLookup.IsReplaced(release, observedHash));
    }
}