using Bimwright.Ipt.Shared.Handlers.Export;

namespace Bimwright.Ipt.Tests;

public class DeriveEnvelopePolicyTests
{
    [Theory]
    [InlineData(2022)]
    [InlineData(2023)]
    public void The_oriented_box_is_refused_before_Inventor_2024(int year)
    {
        var reason = DeriveEnvelopePolicy.UnsupportedReason(orientedMinBoundingBox: true, year);
        Assert.Contains("Inventor 2024 or newer", reason);
        Assert.Contains(year.ToString(), reason);
    }

    [Theory]
    [InlineData(true, 2024)]
    [InlineData(true, 2027)]
    [InlineData(false, 2022)]
    public void Other_requests_are_allowed(bool oriented, int year)
        => Assert.Null(DeriveEnvelopePolicy.UnsupportedReason(oriented, year));
}
