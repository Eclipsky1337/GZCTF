using System.Linq;
using GZCTF.Models;
using GZCTF.Models.Request.Game;
using GZCTF.Services.KoH;
using GZCTF.Utils;
using Xunit;

namespace GZCTF.Test.UnitTests.KoH;

public class KoHReportReaderTests
{
    private static KoHGameReportItem Rank(int participationId, int rank) =>
        new() { ParticipationId = participationId, Rank = rank };

    private static KoHGameReportItem Score(int participationId, decimal score) =>
        new() { ParticipationId = participationId, Score = score };

    [Fact]
    public void RankReport_IsCanonicalAndSorted()
    {
        var items = new[] { Rank(2, 2), Rank(1, 1) };

        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "cycle-1", items, false, out var report));

        Assert.NotNull(report);
        Assert.Equal(new[] { 1, 2 }, report!.Results.Select(r => r.ParticipationId));
        Assert.Equal(64, report.ContentHash.Length);
    }

    [Fact]
    public void Hash_IsStableRegardlessOfInputOrder()
    {
        var first = new[] { Rank(2, 2), Rank(1, 1) };
        var second = new[] { Rank(1, 1), Rank(2, 2) };

        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", first, false, out var a));
        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.Snapshot,
            "main", second, false, out var b));

        Assert.Equal(a!.ResultsJson, b!.ResultsJson);
        Assert.Equal(a.ContentHash, b.ContentHash);
    }

    [Fact]
    public void ScoreReport_NormalizesAndAllowsNegativeScores()
    {
        var items = new[] { Score(1, 12.5m), Score(2, -3.25m) };

        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Score, KoHSettlement.RoundSum,
            "cycle-1", items, false, out var report));

        Assert.Equal(12.5m, report!.Results[0].Score);
        Assert.Equal(-3.25m, report.Results[1].Score);
        Assert.All(report.Results, r => Assert.Null(r.Rank));
    }

    [Fact]
    public void Snapshot_OnlyAcceptsMain()
    {
        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Score, KoHSettlement.Snapshot,
            "main", [Score(1, 1m)], false, out _));
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Score, KoHSettlement.Snapshot,
            "cycle-1", [Score(1, 1m)], false, out _));
    }

    [Theory]
    [InlineData("main")]
    [InlineData("")]
    [InlineData("bad round")]
    public void InvalidRoundId_IsRejected(string roundId)
    {
        var expected = roundId == "main";
        Assert.Equal(expected, KoHReportReader.TryNormalize(KoHResultType.Score,
            KoHSettlement.RoundSum, roundId, [Score(1, 1m)], false, out _));
    }

    [Fact]
    public void RankReport_RejectsScoreAndMissingRank()
    {
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [new KoHGameReportItem { ParticipationId = 1 }], false, out _));
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [new KoHGameReportItem { ParticipationId = 1, Rank = 1, Score = 1m }], false, out _));
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [new KoHGameReportItem { ParticipationId = 1, Rank = 0 }], false, out _));
    }

    [Fact]
    public void ScoreReport_RejectsRankAndMissingScore()
    {
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Score, KoHSettlement.RoundSum,
            "main", [new KoHGameReportItem { ParticipationId = 1 }], false, out _));
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Score, KoHSettlement.RoundSum,
            "main", [new KoHGameReportItem { ParticipationId = 1, Rank = 1, Score = 1m }], false, out _));
    }

    [Fact]
    public void DuplicateParticipationIds_AreRejected()
    {
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [Rank(1, 1), Rank(1, 2)], false, out _));
    }

    [Fact]
    public void ParticipationIds_DependOnScope()
    {
        // Live reports only accept real, positive participation IDs.
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [Rank(-1, 1)], false, out _));
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [Rank(0, 1)], false, out _));

        // Test reports accept the positive synthetic IDs used by test sessions; session
        // membership is verified separately. Zero is never a valid ID.
        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [Rank(1_000_000_001, 1)], true, out _));
        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [Rank(-1, 1)], true, out _));
        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", [Rank(0, 1)], true, out _));
    }

    [Fact]
    public void TooManyResults_AreRejected()
    {
        var items = Enumerable.Range(1, Limits.MaxKoHReportResults + 1)
            .Select(id => Rank(id, 1))
            .ToArray();

        Assert.False(KoHReportReader.TryNormalize(KoHResultType.Rank, KoHSettlement.RoundSum,
            "main", items, false, out _));
    }

    [Fact]
    public void Deserialize_RoundTripsCanonicalJson()
    {
        Assert.True(KoHReportReader.TryNormalize(KoHResultType.Score, KoHSettlement.RoundSum,
            "main", [Score(1, 1.5m), Score(2, -2.5m)], false, out var report));

        var results = KoHReportReader.Deserialize(report!.ResultsJson);
        Assert.Equal(2, results.Count);
        Assert.Equal(1, results[0].ParticipationId);
        Assert.Equal(1.5m, results[0].Score);
        Assert.Equal(-2.5m, results[1].Score);
    }
}
