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
        Assert.Equal(1m, standing.NormalizationFactor);
    }

    [Fact]
    public void Normalize_RoundSumMapsTopTotalToTargetAndScalesDeltas()
    {
        var config = new KoHChallengeConfig(KoHResultType.Score, KoHSettlement.RoundSum,
            100m, 0m, 0.8m, null, Normalize: true, NormalizeTarget: 100m);
        var history = new KoHChallengeHistory(1, config, [
            ScoreReport(1, 1, 1, 1, (1, 10m), (2, 5m)),
            ScoreReport(2, 2, 1, 2, (1, 5m), (2, 5m))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(100m, standing.Totals[1]);
        Assert.Equal(67m, standing.Totals[2]);
        Assert.Equal(33m, standing.LastDeltas[1]);
        Assert.Equal(33m, standing.LastDeltas[2]);
        Assert.Equal(100m / 15m, standing.NormalizationFactor);
    }

    [Fact]
    public void Normalize_SnapshotMapsTopToTargetAndScalesDelta()
    {
        var config = new KoHChallengeConfig(KoHResultType.Score, KoHSettlement.Snapshot,
            100m, 0m, 0.8m, null, Normalize: true, NormalizeTarget: 100m);
        var history = new KoHChallengeHistory(1, config, [
            ScoreReport(1, 1, 1, 1, (1, 10m), (2, 5m)),
            ScoreReport(2, 1, 2, 2, (1, 20m), (2, 5m))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(100m, standing.Totals[1]);
        Assert.Equal(25m, standing.Totals[2]);
        Assert.Equal(50m, standing.LastDeltas[1]);
        Assert.Equal(0m, standing.LastDeltas[2]);
    }

    [Fact]
    public void Normalize_TimelineUsesTheFinalFactor()
    {
        var config = new KoHChallengeConfig(KoHResultType.Score, KoHSettlement.RoundSum,
            100m, 0m, 0.8m, null, Normalize: true, NormalizeTarget: 100m);
        var history = new KoHChallengeHistory(1, config, [
            ScoreReport(1, 1, 1, 1, (1, 10m), (2, 5m)),
            ScoreReport(2, 2, 1, 2, (1, 5m), (2, 5m))
        ]);

        var timelines = KoHStandings.BuildTimeline([history]);

        AssertTimeline(timelines[1], (1, 67m), (2, 100m));
        AssertTimeline(timelines[2], (1, 33m), (2, 67m));
    }

    [Fact]
    public void Normalize_EachChallengeUsesItsOwnTarget()
    {
        var first = new KoHChallengeHistory(1,
            new KoHChallengeConfig(KoHResultType.Score, KoHSettlement.Snapshot,
                100m, 0m, 0.8m, null, Normalize: true, NormalizeTarget: 100m),
            [ScoreReport(1, 1, 1, 1, (1, 10m), (2, 5m))]);
        var second = new KoHChallengeHistory(2,
            new KoHChallengeConfig(KoHResultType.Score, KoHSettlement.Snapshot,
                100m, 0m, 0.8m, null, Normalize: true, NormalizeTarget: 50m),
            [ScoreReport(2, 1, 1, 2, (1, 4m), (2, 2m))]);

        var timelines = KoHStandings.BuildTimeline([first, second]);

        AssertTimeline(timelines[1], (1, 100m), (2, 150m));
        AssertTimeline(timelines[2], (1, 50m), (2, 75m));
    }

    [Fact]
    public void Normalize_NonPositiveMaximumProducesZero()
    {
        var config = new KoHChallengeConfig(KoHResultType.Score, KoHSettlement.RoundSum,
            100m, 0m, 0.8m, null, Normalize: true, NormalizeTarget: 100m);
        var history = new KoHChallengeHistory(1, config, [
            ScoreReport(1, 1, 1, 1, (1, -5m), (2, -10m))
        ]);

        var standing = KoHStandings.Calculate(history);

        Assert.Equal(0m, standing.Totals[1]);
        Assert.Equal(0m, standing.Totals[2]);
        Assert.Equal(0m, standing.NormalizationFactor);
    }

    [Fact]
    public void Normalize_DisabledKeepsRawPoints()
    {
        var standing = KoHStandings.Calculate(new KoHChallengeHistory(1, ScoreRoundSum, [
            ScoreReport(1, 1, 1, 1, (1, 10m), (2, 5m))
        ]));

        Assert.Equal(10m, standing.Totals[1]);
        Assert.Equal(5m, standing.Totals[2]);
        Assert.Equal(1m, standing.NormalizationFactor);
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

    [Fact]
    public void Timeline_MatchesFullRecomputation()
    {
        var random = new Random(20261206);

        for (var round = 0; round < 25; round++)
        {
            var histories = new List<KoHChallengeHistory>();
            var reportId = 1L;
            var minute = 1;

            for (var challengeId = 1; challengeId <= 3; challengeId++)
            {
                var config = ((challengeId + round) % 3) switch
                {
                    0 => RankSnapshot,
                    1 => RankRoundSum,
                    _ => ScoreRoundSum
                };

                var reports = new List<KoHReportSnapshot>();
                var unitCount = random.Next(1, 4);

                for (var unit = 1; unit <= unitCount; unit++)
                {
                    var revisionCount = random.Next(1, 5);

                    for (var revision = 1; revision <= revisionCount; revision++)
                    {
                        var rows = Enumerable.Range(1, 5)
                            .Where(_ => random.Next(0, 4) != 0)
                            .Select(id => config.ResultType == KoHResultType.Rank
                                ? (id, random.Next(1, 7))
                                : (id, random.Next(-20, 60)))
                            .ToArray();

                        var results = config.ResultType == KoHResultType.Rank
                            ? rows.Select(r => new KoHRawResult
                            {
                                ParticipationId = r.Item1, Rank = r.Item2
                            }).ToList()
                            : rows.Select(r => new KoHRawResult
                            {
                                ParticipationId = r.Item1, Score = r.Item2
                            }).ToList();

                        reports.Add(new KoHReportSnapshot(reportId++, unit, revision, At(minute++), results));
                    }
                }

                histories.Add(new(challengeId, config, reports));
            }

            var actual = KoHStandings.BuildTimeline(histories);
            var expected = ReferenceTimeline(histories);

            Assert.Equal(expected.Count, actual.Count);

            foreach (var (participationId, expectedPoints) in expected)
            {
                var actualPoints = actual[participationId];
                Assert.Equal(expectedPoints.Count, actualPoints.Count);

                for (var i = 0; i < expectedPoints.Count; i++)
                {
                    Assert.Equal(expectedPoints[i].Time, actualPoints[i].Time);
                    Assert.Equal(expectedPoints[i].Score, actualPoints[i].Score);
                }
            }
        }
    }

    /// <summary>
    /// Straightforward per-event full recomputation, kept as the reference for
    /// the incremental implementation in <see cref="KoHStandings.BuildTimeline"/>.
    /// </summary>
    private static Dictionary<int, List<KoHScorePoint>> ReferenceTimeline(
        IReadOnlyList<KoHChallengeHistory> histories)
    {
        var events = histories
            .SelectMany(h => h.Reports.Select(r => (History: h, Report: r)))
            .OrderBy(e => e.Report.AcceptedAt)
            .ThenBy(e => e.Report.ReportId)
            .ToList();

        var units = new Dictionary<int, Dictionary<int, Dictionary<int, decimal>>>();
        var snapshots = new Dictionary<int, Dictionary<int, decimal>>();
        var lastEmits = new Dictionary<int, decimal>();
        var timelines = new Dictionary<int, List<KoHScorePoint>>();

        foreach (var (history, report) in events)
        {
            var points = ReferenceScore(history.Config, report.Results);

            if (history.Config.Settlement == KoHSettlement.Snapshot)
            {
                snapshots[history.ChallengeId] = points;
            }
            else
            {
                if (!units.TryGetValue(history.ChallengeId, out var challengeUnits))
                {
                    challengeUnits = [];
                    units[history.ChallengeId] = challengeUnits;
                }

                challengeUnits[report.UnitSequence] = points;
            }

            var totals = new Dictionary<int, decimal>();
            foreach (var challengeUnits in units.Values)
            foreach (var unit in challengeUnits.Values)
            foreach (var (participationId, value) in unit)
                totals[participationId] = totals.GetValueOrDefault(participationId) + value;

            foreach (var snapshot in snapshots.Values)
            foreach (var (participationId, value) in snapshot)
                totals[participationId] = totals.GetValueOrDefault(participationId) + value;

            foreach (var (participationId, total) in totals)
            {
                if (lastEmits.TryGetValue(participationId, out var previous) && previous == total)
                    continue;

                lastEmits[participationId] = total;
                EmitExpected(timelines, participationId, report.AcceptedAt, total);
            }

            foreach (var (participationId, previous) in lastEmits.ToList())
            {
                if (totals.ContainsKey(participationId) || previous == 0)
                    continue;

                lastEmits[participationId] = 0;
                EmitExpected(timelines, participationId, report.AcceptedAt, 0);
            }
        }

        return timelines;
    }

    private static Dictionary<int, decimal> ReferenceScore(KoHChallengeConfig config,
        IReadOnlyList<KoHRawResult> results) =>
        results.ToDictionary(
            result => result.ParticipationId,
            result => config.ResultType == KoHResultType.Rank
                ? result.Rank is > 0
                    ? KoHScoring.CalculateRankPoints(result.Rank.Value, config.HighPoints, config.LowPoints,
                        config.Decay, config.RankLimit)
                    : 0.0000m
                : result.Score is decimal score
                    ? KoHScoring.Normalize(score)
                    : 0.0000m);

    private static void EmitExpected(Dictionary<int, List<KoHScorePoint>> timelines, int participationId,
        DateTimeOffset time, decimal score)
    {
        if (!timelines.TryGetValue(participationId, out var points))
        {
            points = [];
            timelines[participationId] = points;
        }

        points.Add(new(time, score));
    }
}
