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
    int? RankLimit,
    bool Normalize = false,
    decimal NormalizeTarget = 100m);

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
    DateTimeOffset? LastReportAt)
{
    /// <summary>
    /// Factor applied to the raw points (1 when normalization is disabled)
    /// </summary>
    public decimal NormalizationFactor { get; init; } = 1m;
}

/// <summary>
/// Pure aggregation of raw reports into totals, last-unit deltas and timelines.
/// </summary>
public static class KoHStandings
{
    public static KoHChallengeStanding Calculate(KoHChallengeHistory history)
    {
        var raw = CalculateRaw(history);
        var factor = GetNormalizationFactor(history.Config, raw.Totals);

        return factor == 1m
            ? raw
            : raw with
            {
                Totals = ScaleValues(raw.Totals, factor),
                LastDeltas = ScaleValues(raw.LastDeltas, factor),
                NormalizationFactor = factor
            };
    }

    /// <summary>
    /// Factor that maps the highest raw total to <see cref="KoHChallengeConfig.NormalizeTarget"/>.
    /// Returns 1 when normalization is disabled or there is no data; returns 0 when no
    /// positive score exists (normalization would invert negative values).
    /// </summary>
    public static decimal GetNormalizationFactor(KoHChallengeConfig config,
        IReadOnlyDictionary<int, decimal> totals)
    {
        if (!config.Normalize || totals.Count == 0)
            return 1m;

        var max = totals.Values.Max();
        return max > 0 ? config.NormalizeTarget / max : 0m;
    }

    /// <summary>
    /// Convenience overload used by the admin view to scale per-result points.
    /// </summary>
    public static decimal GetNormalizationFactor(KoHChallengeHistory history) =>
        GetNormalizationFactor(history.Config, CalculateRaw(history).Totals);

    private static KoHChallengeStanding CalculateRaw(KoHChallengeHistory history)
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

    private static IReadOnlyDictionary<int, decimal> ScaleValues(
        IReadOnlyDictionary<int, decimal> values, decimal factor) =>
        values.Count == 0
            ? values
            : values.ToDictionary(kv => kv.Key, kv => KoHScoring.RoundNormalized(kv.Value * factor));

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

        // Normalization uses the final raw totals, so every point in the timeline is
        // scaled by the same factor as the corresponding scoreboard value.
        var factors = histories.ToDictionary(
            h => h.ChallengeId,
            h => GetNormalizationFactor(h.Config, CalculateRaw(h).Totals));

        var roundSumUnits = new Dictionary<int, Dictionary<int, Dictionary<int, decimal>>>();
        var snapshots = new Dictionary<int, Dictionary<int, decimal>>();
        var challengeTotals = new Dictionary<int, Dictionary<int, decimal>>();
        var totals = new Dictionary<int, decimal>();
        var lastEmitted = new Dictionary<int, decimal>();
        var timelines = new Dictionary<int, List<KoHScorePoint>>();

        foreach (var (history, report) in events)
        {
            var config = history.Config;
            var points = Score(config, report.Results);

            var factor = factors[history.ChallengeId];
            if (factor != 1m)
                points = points.ToDictionary(kv => kv.Key, kv => kv.Value * factor);

            // Only the contribution of this challenge changes; apply the delta to the
            // running totals instead of recomputing every unit for every event.
            Dictionary<int, decimal> previous;
            if (config.Settlement == KoHSettlement.Snapshot)
            {
                previous = snapshots.GetValueOrDefault(history.ChallengeId) ?? EmptyPoints;
                snapshots[history.ChallengeId] = points;
            }
            else
            {
                if (!roundSumUnits.TryGetValue(history.ChallengeId, out var units))
                {
                    units = [];
                    roundSumUnits[history.ChallengeId] = units;
                }

                previous = units.GetValueOrDefault(report.UnitSequence) ?? EmptyPoints;
                units[report.UnitSequence] = points;
            }

            if (!challengeTotals.TryGetValue(history.ChallengeId, out var challengeTotal))
            {
                challengeTotal = [];
                challengeTotals[history.ChallengeId] = challengeTotal;
            }

            foreach (var participationId in previous.Keys.Union(points.Keys))
            {
                var before = challengeTotal.GetValueOrDefault(participationId);
                var after = before
                            + points.GetValueOrDefault(participationId)
                            - previous.GetValueOrDefault(participationId);
                challengeTotal[participationId] = after;

                // A normalized challenge contributes whole points to the total, matching
                // the per-challenge values returned by Calculate.
                var total = totals.GetValueOrDefault(participationId)
                            + Contribution(config, after)
                            - Contribution(config, before);
                totals[participationId] = total;

                var rounded = KoHScoring.Normalize(total);
                if (lastEmitted.TryGetValue(participationId, out var last) && last == rounded)
                    continue;

                lastEmitted[participationId] = rounded;
                Emit(timelines, participationId, report.AcceptedAt, rounded);
            }
        }

        return timelines.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<KoHScorePoint>)kv.Value);
    }

    private static decimal Contribution(KoHChallengeConfig config, decimal value) =>
        config.Normalize ? KoHScoring.RoundNormalized(value) : value;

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

    /// <summary>
    /// Shared immutable empty map; never written to.
    /// </summary>
    private static readonly Dictionary<int, decimal> EmptyPoints = [];
}
