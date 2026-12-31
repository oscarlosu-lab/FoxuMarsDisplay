using FoxuMarsDisplay.Core.Host;
using Xunit;

namespace FoxuMarsDisplay.Core.Tests;

public sealed class UpdateCheckerPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ShouldPromptForUpdate_RespectsSnoozeSkipAndManualOverride()
    {
        var snooze = Now + UpdateChecker.DefaultPostponeDuration;
        Assert.False(UpdateChecker.ShouldPromptForUpdate("2.3.0", "v2.4.0", true, "", snooze, Now.AddHours(23), false));
        Assert.True(UpdateChecker.ShouldPromptForUpdate("2.3.0", "v2.4.0", true, "", snooze, Now.AddHours(24), false));
        Assert.False(UpdateChecker.ShouldPromptForUpdate("2.3.0", "v2.4.0", true, "2.4.0", null, Now, false));
        Assert.True(UpdateChecker.ShouldPromptForUpdate("2.3.0", "v2.5.0", true, "2.4.0", null, Now, false));
        Assert.True(UpdateChecker.ShouldPromptForUpdate("2.3.0", "v2.4.0", false, "2.4.0", snooze, Now, true));
        Assert.False(UpdateChecker.ShouldRunAutomaticCheck(false, null, Now));
        Assert.True(UpdateChecker.ShouldRunAutomaticCheck(true, null, Now));
        Assert.False(UpdateChecker.ShouldRunAutomaticCheck(true, Now.AddHours(-11), Now));
        Assert.True(UpdateChecker.ShouldRunAutomaticCheck(true, Now.AddHours(-12), Now));
    }

    [Fact]
    public void ParseExpectedSha256_MatchesExactAsset()
    {
        const string sums = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  ./FoxuMarsDisplay_Setup.exe\n";
        Assert.Equal(
            "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF",
            UpdateChecker.ParseExpectedSha256(sums, "FoxuMarsDisplay_Setup.exe"));
        Assert.Null(UpdateChecker.ParseExpectedSha256(sums, "Other.exe"));
        Assert.Null(UpdateChecker.ParseExpectedSha256("zzzz" + sums[4..], "FoxuMarsDisplay_Setup.exe"));
        Assert.True(UpdateChecker.ShouldRunAutomaticCheck(true, Now.AddHours(2), Now));
        Assert.True(UpdateChecker.IsTrustedReleaseUrl("https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases/download/v2.4.0/SHA256SUMS.txt"));
        Assert.False(UpdateChecker.IsTrustedReleaseUrl("https://evil.example.com/SHA256SUMS.txt"));
    }
}
