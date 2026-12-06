using GZCTF.Models.Request.Game;

namespace GZCTF.Services.KoH;

/// <summary>
/// Scoring configuration snapshot passed to the pure standings calculator.
/// </summary>
public sealed record KoHChallengeConfig(
    KoHResultType ResultType,
    KoHSettlement Settlement,
    decimal HighPoints,
    decimal LowPoints,
    decimal Decay,
    int? RankLimit);

/// <summary>
/// One accepted report in a challenge's history.
/// </summary>
public sealed record KoHReportSnapshot(
    long ReportId,
    int UnitSequence,
    int Revision,
    DateTimeOffset AcceptedAt,
    IReadOnlyList<KoHRawResult> Results);

/// <summary>
/// All reports of one challenge, scored under its current configuration.
/// </summary>
public sealed record KoHChallengeHistory(
    int ChallengeId,
    KoHChallengeConfig Config,
    IReadOnlyList<KoHReportSnapshot> Reports);

public sealed record KoHScorePoint(DateTimeOffset Time, decimal Score);

public sealed record KoHChallengeStanding(
    int ChallengeId,
    IReadOnlyDictionary<int, decimal> Totals,
    IReadOnlyDictionary<int, decimal> LastDeltas,
    DateTimeOffset? LastReportAt);

/// <summary>
/// Pure aggregation of raw reports into totals, last-unit deltas and timelines.
/// </summary>
public static class KoHStandings
{
    public static KoHChallengeStanding Calculate(KoHChallengeHistory history)
    {
        if (history.Reports.Count == 0)
            return new(history.ChallengeId, Empty, Empty, null);

        var config = history.Config;
        var reports = history.Reports;
        var lastReportAt = reports.Max(r => r.AcceptedAt);

        if (config.Settlement == KoHSettlement.Snapshot)
        {
            var latestUnit = reports.Max(r => r.UnitSequence);
            var snapshots = reports
                .Where(r => r.UnitSequence == latestUnit)
                .OrderBy(r => r.Revision)
                .ThenBy(r => r.ReportId)
                .ToList();

            var latest = Score(config, snapshots[^1].Results);
            var previous = snapshots.Count > 1 ? Score(config, snapshots[^2].Results) : null;

            var participationIds = new HashSet<int>(latest.Keys);
            if (previous is not null)
                participationIds.UnionWith(previous.Keys);

            var deltas = new Dictionary<int, decimal>();
            foreach (var participationId in participationIds)
                deltas[participationId] = latest.GetValueOrDefault(participationId) -
                                          (previous?.GetValueOrDefault(participationId) ?? 0m);

            return new(history.ChallengeId, ToReadOnly(latest), ToReadOnly(deltas), lastReportAt);
        }

        var totals = new Dictionary<int, decimal>();
        KoHReportSnapshot? latestEffective = null;

        foreach (var group in reports.GroupBy(r => r.UnitSequence).OrderBy(g => g.Key))
        {
            var effective = group
                .OrderByDescending(r => r.Revision)
                .ThenByDescending(r => r.ReportId)
                .First();

            foreach (var (participationId, points) in Score(config, effective.Results))
                totals[participationId] = totals.GetValueOrDefault(participationId) + points;

            latestEffective = effective;
        }

        var lastDeltas = latestEffective is null
            ? Empty
            : ToReadOnly(Score(config, latestEffective.Results));

        return new(history.ChallengeId, ToReadOnly(totals), lastDeltas, lastReportAt);
    }

    /// <summary>
    /// Builds cumulative per-team timelines across challenges.
    /// A RoundSum revision replaces its unit; a Snapshot revision replaces the whole snapshot.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<KoHScorePoint>> BuildTimeline(
        IReadOnlyList<KoHChallengeHistory> histories)
    {
        var events = histories
            .SelectMany(h => h.Reports.Select(r => (History: h, Report: r)))
            .OrderBy(e => e.Report.AcceptedAt)
            .ThenBy(e => e.Report.ReportId)
            .ToList();

        if (events.Count == 0)
            return new Dictionary<int, IReadOnlyList<KoHScorePoint>>();

        var roundSumUnits = new Dictionary<int, Dictionary<int, Dictionary<int, decimal>>>();
        var snapshots = new Dictionary<int, Dictionary<int, decimal>>();
        var lastEmitted = new Dictionary<int, decimal>();
        var timelines = new Dictionary<int, List<KoHScorePoint>>();

        foreach (var (history, report) in events)
        {
            var config = history.Config;
            var points = Score(config, report.Results);

            if (config.Settlement == KoHSettlement.Snapshot)
            {
                snapshots[history.ChallengeId] = points;
            }
            else
            {
                if (!roundSumUnits.TryGetValue(history.ChallengeId, out var units))
                {
                    units = [];
                    roundSumUnits[history.ChallengeId] = units;
                }

                units[report.UnitSequence] = points;
            }

            var totals = new Dictionary<int, decimal>();
            foreach (var unitMap in roundSumUnits.Values)
                foreach (var unit in unitMap.Values)
                    foreach (var (participationId, value) in unit)
                        totals[participationId] = totals.GetValueOrDefault(participationId) + value;

            foreach (var snapshot in snapshots.Values)
                foreach (var (participationId, value) in snapshot)
                    totals[participationId] = totals.GetValueOrDefault(participationId) + value;

            foreach (var (participationId, total) in totals)
            {
                if (lastEmitted.TryGetValue(participationId, out var previous) && previous == total)
                    continue;

                lastEmitted[participationId] = total;
                Emit(timelines, participationId, report.AcceptedAt, total);
            }

            // A full replacement may drop teams that were present in the previous revision.
            foreach (var (participationId, previous) in lastEmitted.ToList())
            {
                if (totals.ContainsKey(participationId) || previous == 0)
                    continue;

                lastEmitted[participationId] = 0;
                Emit(timelines, participationId, report.AcceptedAt, 0);
            }
        }

        return timelines.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<KoHScorePoint>)kv.Value);
    }

    private static void Emit(Dictionary<int, List<KoHScorePoint>> timelines, int participationId,
        DateTimeOffset time, decimal score)
    {
        if (!timelines.TryGetValue(participationId, out var points))
        {
            points = [];
            timelines[participationId] = points;
        }

        points.Add(new(time, score));
    }

    private static Dictionary<int, decimal> Score(KoHChallengeConfig config, IReadOnlyList<KoHRawResult> results)
    {
        var points = new Dictionary<int, decimal>(results.Count);

        foreach (var result in results)
        {
            points[result.ParticipationId] = config.ResultType == KoHResultType.Rank
                ? result.Rank is > 0
                    ? KoHScoring.CalculateRankPoints(result.Rank.Value, config.HighPoints, config.LowPoints,
                        config.Decay, config.RankLimit)
                    : 0.0000m
                : result.Score is decimal score
                    ? KoHScoring.Normalize(score)
                    : 0.0000m;
        }

        return points;
    }

    private static IReadOnlyDictionary<int, decimal> ToReadOnly(Dictionary<int, decimal> values) => values;

    private static readonly IReadOnlyDictionary<int, decimal> Empty = new Dictionary<int, decimal>();
}
