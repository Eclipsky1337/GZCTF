using System;
using System.Collections.Generic;
using System.Linq;
using GZCTF.Models.Request.Game;
using GZCTF.Services.KoH;
using GZCTF.Utils;
using Xunit;

namespace GZCTF.Test.UnitTests.KoH;

public class KoHStandingsTests
{
    private static readonly KoHChallengeConfig RankRoundSum =
        new(KoHResultType.Rank, KoHSettlement.RoundSum, 100m, 0m, 0.8m, null);

    private static readonly KoHChallengeConfig RankSnapshot =
        new(KoHResultType.Rank, KoHSettlement.Snapshot, 100m, 0m, 0.8m, null);

    private static readonly KoHChallengeConfig ScoreRoundSum =
        new(KoHResultType.Score, KoHSettlement.RoundSum, 100m, 0m, 0.8m, null);

    private static DateTimeOffset At(int minute) => DateTimeOffset.UnixEpoch.AddMinutes(minute);

    private static void AssertTimeline(IReadOnlyList<KoHScorePoint> actual,
        params (int Minute, decimal Score)[] expected)
    {
        Assert.Equal(expected.Length, actual.Count);

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(At(expected[i].Minute), actual[i].Time);
            Assert.Equal(expected[i].Score, actual[i].Score);
        }
    }

    private static KoHReportSnapshot RankReport(long id, int unit, int revision, int minute,
        params (int ParticipationId, int Rank)[] rows) =>
        new(id, unit, revision, At(minute),
            rows.Select(r => new KoHRawResult { ParticipationId = r.ParticipationId, Rank = r.Rank }).ToList());

    private static KoHReportSnapshot ScoreReport(long id, int unit, int revision, int minute,
        params (int ParticipationId, decimal Score)[] rows) =>
        new(id, unit, revision, At(minute),
            rows.Select(r => new KoHRawResult { ParticipationId = r.ParticipationId, Score = r.Score }).ToList());

    [Fact]
    public void RoundSum_SumsEffectiveRevisionsAndUsesLatestUnitDelta()
    {
        var history = new KoHChallengeHistory(1, RankRoundSum, [
            RankReport(1, 1, 1, 1, (1, 2), (2, 1)),
            RankReport(2, 1, 2, 2, (1, 1), (2, 2)),
            RankReport(3, 2, 1, 3, (1, 1), (2, 2))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(200m, standing.Totals[1]);
        Assert.Equal(160m, standing.Totals[2]);
        Assert.Equal(100m, standing.LastDeltas[1]);
        Assert.Equal(80m, standing.LastDeltas[2]);
        Assert.Equal(At(3), standing.LastReportAt);
    }

    [Fact]
    public void ScoreRoundSum_UsesRawScore()
    {
        var history = new KoHChallengeHistory(1, ScoreRoundSum, [
            ScoreReport(1, 1, 1, 1, (1, 10m)),
            ScoreReport(2, 1, 2, 2, (1, 12m)),
            ScoreReport(3, 2, 1, 3, (1, 3m))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(15m, standing.Totals[1]);
        Assert.Equal(3m, standing.LastDeltas[1]);
    }

    [Fact]
    public void Snapshot_UsesLatestRevisionAsTotalAndRevisionDifferenceAsDelta()
    {
        var history = new KoHChallengeHistory(1, RankSnapshot, [
            RankReport(1, 1, 1, 1, (1, 1), (2, 2)),
            RankReport(2, 1, 2, 2, (1, 2), (2, 1), (3, 3))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(80m, standing.Totals[1]);
        Assert.Equal(100m, standing.Totals[2]);
        Assert.Equal(64m, standing.Totals[3]);

        Assert.Equal(-20m, standing.LastDeltas[1]);
        Assert.Equal(20m, standing.LastDeltas[2]);
        Assert.Equal(64m, standing.LastDeltas[3]);
    }

    [Fact]
    public void Snapshot_FirstRevisionDeltaEqualsItsPoints()
    {
        var history = new KoHChallengeHistory(1, RankSnapshot, [
            RankReport(1, 1, 1, 1, (1, 1), (2, 2))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(100m, standing.LastDeltas[1]);
        Assert.Equal(80m, standing.LastDeltas[2]);
    }

    [Fact]
    public void Snapshot_RemovedTeamGetsNegativeDelta()
    {
        var history = new KoHChallengeHistory(1, RankSnapshot, [
            RankReport(1, 1, 1, 1, (1, 1), (2, 2)),
            RankReport(2, 1, 2, 2, (1, 2))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(80m, standing.Totals[1]);
        Assert.False(standing.Totals.ContainsKey(2));
        Assert.Equal(-20m, standing.LastDeltas[1]);
        Assert.Equal(-80m, standing.LastDeltas[2]);
    }

    [Fact]
    public void EmptyHistory_ReturnsEmptyStanding()
    {
        var standing = KoHStandings.Calculate(new KoHChallengeHistory(1, RankRoundSum, []));

        Assert.Empty(standing.Totals);
        Assert.Empty(standing.LastDeltas);
        Assert.Null(standing.LastReportAt);
    }

    [Fact]
    public void Timeline_RoundSumReplacesUnitsAndCarriesTotals()
    {
        var history = new KoHChallengeHistory(1, RankRoundSum, [
            RankReport(1, 1, 1, 1, (1, 1), (2, 2)),
            RankReport(2, 1, 2, 2, (1, 2), (2, 1)),
            RankReport(3, 2, 1, 3, (1, 1))
        ]);

        var timelines = KoHStandings.BuildTimeline([history]);

        AssertTimeline(timelines[1], (1, 100m), (2, 80m), (3, 180m));
        AssertTimeline(timelines[2], (1, 80m), (2, 100m));
    }

    [Fact]
    public void Timeline_SnapshotReplacesTheWholeSnapshot()
    {
        var history = new KoHChallengeHistory(1, RankSnapshot, [
            RankReport(1, 1, 1, 1, (1, 1), (2, 2)),
            RankReport(2, 1, 2, 2, (1, 2), (2, 1), (3, 3))
        ]);

        var timelines = KoHStandings.BuildTimeline([history]);

        AssertTimeline(timelines[1], (1, 100m), (2, 80m));
        AssertTimeline(timelines[2], (1, 80m), (2, 100m));
        AssertTimeline(timelines[3], (2, 64m));
    }

    [Fact]
    public void Timeline_SnapshotRemovedTeamDropsToZero()
    {
        var history = new KoHChallengeHistory(1, RankSnapshot, [
            RankReport(1, 1, 1, 1, (1, 1), (2, 2)),
            RankReport(2, 1, 2, 2, (1, 2))
        ]);

        var timelines = KoHStandings.BuildTimeline([history]);

        AssertTimeline(timelines[2], (1, 80m), (2, 0m));
    }

    [Fact]
    public void Timeline_CombinesChallenges()
    {
        var roundSum = new KoHChallengeHistory(1, RankRoundSum, [
            RankReport(1, 1, 1, 1, (1, 1))
        ]);
        var snapshot = new KoHChallengeHistory(2, RankSnapshot, [
            RankReport(2, 1, 1, 2, (1, 2), (2, 1))
        ]);

        var timelines = KoHStandings.BuildTimeline([roundSum, snapshot]);

        AssertTimeline(timelines[1], (1, 100m), (2, 180m));
        AssertTimeline(timelines[2], (2, 100m));
    }
}
