using System;
using GZCTF.Services.KoH;
using Xunit;

namespace GZCTF.Test.UnitTests.KoH;

public class KoHScoringTests
{
    [Fact]
    public void RankPoints_FollowTheConfiguredCurve()
    {
        Assert.Equal(100m, KoHScoring.CalculateRankPoints(1, 100m, 0m, 0.8m, null));
        Assert.Equal(80m, KoHScoring.CalculateRankPoints(2, 100m, 0m, 0.8m, null));
        Assert.Equal(64m, KoHScoring.CalculateRankPoints(3, 100m, 0m, 0.8m, null));

        Assert.Equal(100m, KoHScoring.CalculateRankPoints(1, 100m, 10m, 0.5m, null));
        Assert.Equal(55m, KoHScoring.CalculateRankPoints(2, 100m, 10m, 0.5m, null));
        Assert.Equal(33m, KoHScoring.CalculateRankPoints(3, 100m, 10m, 0.5m, null));
    }

    [Fact]
    public void RankPoints_RespectRankLimit()
    {
        Assert.Equal(0m, KoHScoring.CalculateRankPoints(4, 100m, 0m, 0.8m, 3));
        Assert.Equal(0m, KoHScoring.CalculateRankPoints(2, 100m, 0m, 0.8m, 1));
        Assert.Equal(80m, KoHScoring.CalculateRankPoints(2, 100m, 0m, 0.8m, 2));
    }

    [Fact]
    public void RankPoints_AreRoundedToWholePoints()
    {
        Assert.Equal(90m, KoHScoring.CalculateRankPoints(2, 100m, 0m, 0.9m, null));
        Assert.Equal(81m, KoHScoring.CalculateRankPoints(3, 100m, 0m, 0.9m, null));
        Assert.Equal(33m, KoHScoring.CalculateRankPoints(3, 100m, 10m, 0.5m, null));
        Assert.Equal(13m, KoHScoring.CalculateRankPoints(5, 200m, 0m, 0.5m, null));
        Assert.Equal(1m, KoHScoring.CalculateRankPoints(9, 200m, 0m, 0.5m, null));
        Assert.Equal(0m, KoHScoring.CalculateRankPoints(10, 200m, 0m, 0.5m, null));
    }

    [Fact]
    public void RankPoints_RejectNonPositiveRank()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            KoHScoring.CalculateRankPoints(0, 100m, 0m, 0.8m, null));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            KoHScoring.CalculateRankPoints(-1, 100m, 0m, 0.8m, null));
    }

    [Fact]
    public void Normalize_RoundsAwayFromZeroAtFourDecimals()
    {
        Assert.Equal(1.2345m, KoHScoring.Normalize(1.23445m));
        Assert.Equal(-1.2345m, KoHScoring.Normalize(-1.23445m));
        Assert.Equal(0.0000m, KoHScoring.Normalize(0m));
    }

    [Fact]
    public void Configuration_RejectsInvalidValues()
    {
        Assert.True(KoHScoring.IsValidConfiguration(100m, 0m, 0.8m, null));
        Assert.True(KoHScoring.IsValidConfiguration(100m, 10m, 0m, 5));

        Assert.False(KoHScoring.IsValidConfiguration(10m, 20m, 0.8m, null));
        Assert.False(KoHScoring.IsValidConfiguration(100m, -1m, 0.8m, null));
        Assert.False(KoHScoring.IsValidConfiguration(100m, 0m, 1.1m, null));
        Assert.False(KoHScoring.IsValidConfiguration(100m, 0m, -0.1m, null));
        Assert.False(KoHScoring.IsValidConfiguration(100.12345m, 0m, 0.8m, null));
        Assert.False(KoHScoring.IsValidConfiguration(100m, 0m, 0.8m, 0));
        Assert.False(KoHScoring.IsValidConfiguration(-1m, 0m, 0.8m, null));
    }

    [Fact]
    public void Normalization_ValidatesTarget()
    {
        Assert.True(KoHScoring.IsValidNormalizationTarget(100m));
        Assert.True(KoHScoring.IsValidNormalizationTarget(0.0001m));

        Assert.False(KoHScoring.IsValidNormalizationTarget(0m));
        Assert.False(KoHScoring.IsValidNormalizationTarget(-1m));
        Assert.False(KoHScoring.IsValidNormalizationTarget(1.00001m));
        Assert.False(KoHScoring.IsValidNormalizationTarget(KoHScoring.MaxAbsolutePoints + 1));
    }

    [Fact]
    public void Score_ValidatesRangeAndPrecision()
    {
        Assert.True(KoHScoring.IsValidScore(12.5m));
        Assert.True(KoHScoring.IsValidScore(-12.5m));
        Assert.True(KoHScoring.IsValidScore(0m));

        Assert.False(KoHScoring.IsValidScore(1.23445m));
        Assert.False(KoHScoring.IsValidScore(KoHScoring.MaxAbsolutePoints + 1));
    }

    [Theory]
    [InlineData("main", true)]
    [InlineData("cycle-1", true)]
    [InlineData("A_1.2", true)]
    [InlineData("", false)]
    [InlineData("-cycle", false)]
    [InlineData("has space", false)]
    [InlineData("a/b", false)]
    public void RoundId_IsValidated(string roundId, bool expected)
    {
        Assert.Equal(expected, KoHScoring.IsValidRoundId(roundId));
    }
}
