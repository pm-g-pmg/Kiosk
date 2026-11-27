using System.Text;
using Kiosk.Backend.Services;

namespace Kiosk.Backend.Tests;

public class TotpTests
{
    // RFC 6238 Appendix B (SHA-1), truncated to 6 digits.
    private static readonly byte[] Secret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    public void Matches_rfc6238_vectors(long unix, string expected) =>
        Assert.Equal(expected, Totp.Code(Secret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unix))));

    [Fact]
    public void Base32_matches_known_encoding() =>
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.ToBase32(Secret));

    [Fact]
    public void Accepts_adjacent_step_and_rejects_replay_and_junk()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.StepAt(now);
        var prev = Totp.Code(Secret, step - 1);
        Assert.True(Totp.Verify(Secret, prev, now, 0, out var used));
        Assert.Equal(step - 1, used);
        Assert.False(Totp.Verify(Secret, prev, now, used, out _));           // replay
        Assert.False(Totp.Verify(Secret, Totp.Code(Secret, step - 3), now, 0, out _)); // too old
        Assert.False(Totp.Verify(Secret, "12345", now, 0, out _));
        Assert.False(Totp.Verify(Secret, null, now, 0, out _));
        Assert.True(Totp.Verify(Secret, Totp.Code(Secret, step).Insert(3, " "), now, 0, out _)); // "123 456"
    }
}
