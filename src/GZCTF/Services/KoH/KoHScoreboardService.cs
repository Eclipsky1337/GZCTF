using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GZCTF.Models.Data;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services.Cache;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Services.KoH;

public sealed class KoHScoreboardService(
    AppDbContext db,
    IGameRepository gameRepository,
    KoHEligibilityService eligibility,
    CacheHelper cacheHelper,
    ILogger<KoHScoreboardService> logger)
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);
    private const int MaxTimelinePoints = 200;
    private const int TopTeams = 10;

    // Bump whenever the derived output changes without a data change (e.g. rounding
    // rules), so client ETags invalidate and cached models are not reused.
    private const string OutputVersion = "koh-output-v2";

    public Task<KoHScoreboardModel> GetScoreboardAsync(Game game, CancellationToken token = default) =>
        cacheHelper.GetOrCreateAsync(logger, CacheKey.KoHScoreboard(game.Id), async options =>
        {
            options.AbsoluteExpirationRelativeToNow = CacheLifetime;
            return await GenerateScoreboardAsync(game, token);
        }, token: token);

    public Task<KoHTimelineModel> GetTimelineAsync(Game game, CancellationToken token = default) =>
        cacheHelper.GetOrCreateAsync(logger, CacheKey.KoHTimeline(game.Id), async options =>
        {
            options.AbsoluteExpirationRelativeToNow = CacheLifetime;
            return await GenerateTimelineAsync(game, token);
        }, token: token);

    public Task<TotalScoreboardModel> GetTotalScoreboardAsync(Game game, CancellationToken token = default) =>
        cacheHelper.GetOrCreateAsync(logger, CacheKey.TotalScoreboard(game.Id), async options =>
        {
            options.AbsoluteExpirationRelativeToNow = CacheLifetime;
            return await GenerateTotalScoreboardAsync(game, token);
        }, token: token);

    public async Task<KoHChallengeDetailModel?> GetChallengeAsync(Game game, int challengeId,
        Participation participation, CancellationToken token = default)
    {
        var board = await GetScoreboardAsync(game, token);
        var challenge = board.Challenges.FirstOrDefault(c => c.ChallengeId == challengeId);
        if (challenge is null)
            return null;

        var row = board.Teams.FirstOrDefault(t => t.TeamId == participation.TeamId);
        var cell = row?.Challenges.FirstOrDefault(c => c.ChallengeId == challengeId);

        var container = await db.KoHGameStates.AsNoTracking()
            .Where(s => s.ChallengeId == challengeId)
            .Select(s => s.Container)
            .FirstOrDefaultAsync(token);

        return new()
        {
            TeamToken = participation.Token,
            Entry = container?.Entry,
            Score = cell?.Points ?? 0m,
            LastUnitDelta = cell?.LastUnitDelta ?? 0m,
            LastReportAt = cell?.LastReportAt,
            ResultType = challenge.ResultType,
            Settlement = challenge.Settlement
        };
    }

    private async Task<KoHScoreboardModel> GenerateScoreboardAsync(Game game, CancellationToken token)
    {
        var data = await LoadAsync(game, includeSnapshotHistory: false, token);
        var teams = BuildTeamRows(data);

        var challenges = data.Challenges.Select(challenge =>
        {
            var standing = data.Standings[challenge.Id];
            var config = data.Histories.Single(h => h.ChallengeId == challenge.Id).Config;
            var latest = data.Reports
                .Where(r => r.ChallengeId == challenge.Id)
                .OrderByDescending(r => r.UnitSequence)
                .ThenByDescending(r => r.Revision)
                .ThenByDescending(r => r.Id)
                .FirstOrDefault();

            return new KoHChallengeInfo
            {
                ChallengeId = challenge.Id,
                Title = challenge.Title,
                Category = challenge.Category,
                ResultType = config.ResultType,
                Settlement = config.Settlement,
                Normalize = config.Normalize,
                NormalizeTarget = config.NormalizeTarget,
                LastReportAt = standing.LastReportAt,
                LastUnit = latest?.RoundId,
                LastUnitSequence = latest?.UnitSequence
            };
        }).ToList();

        return new()
        {
            UpdateTimeUtc = data.LastModifiedUtc,
            Version = data.Version,
            Challenges = challenges,
            Teams = teams,
            Divisions = data.Divisions
        };
    }

    private async Task<KoHTimelineModel> GenerateTimelineAsync(Game game, CancellationToken token)
    {
        var data = await LoadAsync(game, includeSnapshotHistory: true, token);
        var timelines = KoHStandings.BuildTimeline(data.Histories);
        var rows = BuildTeamRows(data);

        var participationByTeam = data.Teams.ToDictionary(t => t.TeamId, t => t.Id);

        KoHTeamTimeline BuildTeam(KoHTeamScoreRow row)
        {
            var participationId = participationByTeam.GetValueOrDefault(row.TeamId);
            var items = timelines.GetValueOrDefault(participationId) ?? [];
            return new()
            {
                TeamId = row.TeamId,
                TeamName = row.TeamName,
                Division = row.Division,
                Items = Downsample(items)
            };
        }

        var result = new KoHTimelineModel
        {
            UpdateTimeUtc = data.LastModifiedUtc,
            Version = data.Version,
            Scope = "KoH"
        };

        var overall = rows.Take(TopTeams).Select(BuildTeam).ToList();
        if (overall.Count > 0)
            result.Divisions.Add(new() { DivisionId = 0, Teams = overall });

        foreach (var division in data.Divisions)
        {
            var divisionRows = rows
                .Where(r => r.DivisionId == division.Id)
                .Take(TopTeams)
                .Select(BuildTeam)
                .ToList();

            if (divisionRows.Count > 0)
                result.Divisions.Add(new() { DivisionId = division.Id, Teams = divisionRows });
        }

        return result;
    }

    private async Task<TotalScoreboardModel> GenerateTotalScoreboardAsync(Game game, CancellationToken token)
    {
        var jeopardy = await gameRepository.GetScoreboard(game, token);
        var koh = await GetScoreboardAsync(game, token);

        var jeopardyByTeam = jeopardy.ItemList.ToDictionary(item => item.Id);
        var kohByTeam = koh.Teams.ToDictionary(team => team.TeamId);
        var divisionNames = koh.Divisions.ToDictionary(d => d.Id, d => d.Name);

        var rows = jeopardyByTeam.Keys.Union(kohByTeam.Keys)
            .Select(teamId =>
            {
                var j = jeopardyByTeam.GetValueOrDefault(teamId);
                var k = kohByTeam.GetValueOrDefault(teamId);
                var divisionId = k?.DivisionId ?? j?.DivisionId;

                return new TotalRow(
                    teamId,
                    j?.LastSubmissionTime ?? DateTimeOffset.MaxValue,
                    new TotalTeamScoreRow
                    {
                        TeamId = teamId,
                        TeamName = k?.TeamName ?? j?.Name ?? string.Empty,
                        DivisionId = divisionId,
                        Division = divisionId is int id ? divisionNames.GetValueOrDefault(id) : null,
                        Avatar = k?.Avatar ?? j?.Avatar,
                        JeopardyScore = j?.Score ?? 0,
                        KoHScore = k?.Total ?? 0m,
                        Total = (j?.Score ?? 0) + (k?.Total ?? 0m)
                    });
            })
            .OrderByDescending(r => r.Row.Total)
            .ThenBy(r => r.LastJeopardySubmission)
            .ThenBy(r => r.Row.TeamId)
            .ToList();

        AssignRanks(rows.Select(r => r.Row).ToList());

        var lastModified = jeopardy.UpdateTimeUtc > koh.UpdateTimeUtc ? jeopardy.UpdateTimeUtc : koh.UpdateTimeUtc;

        return new()
        {
            UpdateTimeUtc = lastModified,
            Version = ComputeTotalVersion(koh, jeopardy, lastModified),
            Teams = rows.Select(r => r.Row).ToList(),
            Divisions = koh.Divisions
        };
    }

    /// <summary>
    /// Loads only what the requested view needs:
    /// <list type="bullet">
    /// <item>scoreboards read the effective (highest) revision of every unit;</item>
    /// <item>scoreboards additionally need the previous revision of the latest unit
    /// for the Snapshot delta;</item>
    /// <item>timelines replay every revision of Snapshot challenges, but only the
    /// effective revision of each RoundSum unit.</item>
    /// </list>
    /// </summary>
    private async Task<LoadedData> LoadAsync(Game game, bool includeSnapshotHistory, CancellationToken token)
    {
        var divisions = await db.Divisions.AsNoTracking()
            .Where(d => d.GameId == game.Id)
            .OrderBy(d => d.Id)
            .Select(d => new KoHDivisionItem { Id = d.Id, Name = d.Name })
            .ToListAsync(token);

        var challenges = await db.GameChallenges.AsNoTracking().IgnoreAutoIncludes()
            .Include(c => c.KoHState)
            .Where(c => c.GameId == game.Id && c.IsEnabled && c.Type == ChallengeType.KingOfTheHill)
            .OrderBy(c => c.Category)
            .ThenBy(c => c.Id)
            .ToListAsync(token);

        if (challenges.Count == 0)
            return new(challenges, [], new Dictionary<int, KoHChallengeStanding>(), [], [], new(), divisions,
                game.StartTimeUtc, string.Empty);

        var challengeIds = challenges.Select(c => c.Id).ToArray();

        // Reports are kept as sent; ineligible teams are dropped here, at read time.
        var eligible = await eligibility.GetEligibleAsync(game.Id, challengeIds, token);

        var teams = await db.Participations.AsNoTracking().IgnoreAutoIncludes()
            .Where(p => p.GameId == game.Id && p.Status == ParticipationStatus.Accepted)
            .Include(p => p.Team)
            .Include(p => p.Division)
            .ToListAsync(token);

        // Highest revision per unit: the only revision that contributes to scores.
        var effective = await QueryReportsAsync(
            db.KoHReports.AsNoTracking()
                .Where(r => challengeIds.Contains(r.ChallengeId) && !r.IsTest)
                .Where(r => r.Revision == db.KoHReports
                    .Where(x => x.UnitId == r.UnitId)
                    .Max(x => x.Revision)),
            token);

        var effectiveByChallenge = effective.ToLookup(r => r.ChallengeId);
        var configs = challenges.ToDictionary(
            c => c.Id,
            c => BuildConfig(c, effectiveByChallenge[c.Id]));

        var snapshotRows = new Dictionary<int, List<ReportRow>>();
        var previousRevisions = new Dictionary<int, ReportRow>();

        if (includeSnapshotHistory)
        {
            var snapshotIds = challenges
                .Where(c => configs[c.Id].Settlement == KoHSettlement.Snapshot)
                .Select(c => c.Id)
                .ToArray();

            if (snapshotIds.Length > 0)
            {
                var rows = await QueryReportsAsync(
                    db.KoHReports.AsNoTracking()
                        .Where(r => snapshotIds.Contains(r.ChallengeId) && !r.IsTest),
                    token);

                foreach (var group in rows.GroupBy(r => r.ChallengeId))
                    snapshotRows[group.Key] = group.ToList();
            }
        }
        else
        {
            foreach (var challenge in challenges)
            {
                if (configs[challenge.Id].Settlement != KoHSettlement.Snapshot)
                    continue;

                var latest = effectiveByChallenge[challenge.Id]
                    .OrderByDescending(r => r.UnitSequence)
                    .ThenByDescending(r => r.Revision)
                    .FirstOrDefault();

                if (latest is null)
                    continue;

                var previous = await QueryReportsAsync(
                    db.KoHReports.AsNoTracking()
                        .Where(r => r.UnitId == latest.UnitId && !r.IsTest && r.Revision < latest.Revision)
                        .OrderByDescending(r => r.Revision)
                        .Take(1),
                    token);

                if (previous.Count > 0)
                    previousRevisions[challenge.Id] = previous[0];
            }
        }

        var histories = new List<KoHChallengeHistory>(challenges.Count);
        var reports = new List<ReportRow>();

        foreach (var challenge in challenges)
        {
            var config = configs[challenge.Id];
            List<ReportRow> rows;
            if (includeSnapshotHistory && config.Settlement == KoHSettlement.Snapshot)
                rows = snapshotRows.GetValueOrDefault(challenge.Id) ?? new List<ReportRow>();
            else
                rows = new List<ReportRow>(effectiveByChallenge[challenge.Id]);

            if (!includeSnapshotHistory && previousRevisions.TryGetValue(challenge.Id, out var previous))
                rows.Add(previous);

            reports.AddRange(rows);

            var snapshots = rows
                .OrderBy(r => r.UnitSequence)
                .ThenBy(r => r.Revision)
                .ThenBy(r => r.Id)
                .Select(r => new KoHReportSnapshot(r.Id, r.UnitSequence, r.Revision, r.AcceptedAt,
                    KoHEligibility.Filter(KoHReportReader.Deserialize(r.ResultsJson), eligible[challenge.Id],
                        config.ResultType)))
                .ToList();

            histories.Add(new(challenge.Id, config, snapshots));
        }

        var standings = histories.ToDictionary(h => h.ChallengeId, KoHStandings.Calculate);

        var lastByParticipation = new Dictionary<int, DateTimeOffset>();
        foreach (var history in histories)
        foreach (var report in history.Reports)
        foreach (var result in report.Results)
            if (!lastByParticipation.TryGetValue(result.ParticipationId, out var time) ||
                time < report.AcceptedAt)
                lastByParticipation[result.ParticipationId] = report.AcceptedAt;

        var lastModified = game.StartTimeUtc;
        foreach (var report in reports)
            if (report.AcceptedAt > lastModified)
                lastModified = report.AcceptedAt;

        foreach (var challenge in challenges)
            if (challenge.KoHState?.UpdatedAt is { } updatedAt && updatedAt > lastModified)
                lastModified = updatedAt;

        var version = ComputeVersion(challenges, histories, teams, divisions, eligible);

        return new(challenges, histories, standings, teams, reports, lastByParticipation, divisions,
            lastModified, version);
    }

    private static KoHChallengeConfig BuildConfig(GameChallenge challenge, IEnumerable<ReportRow> reports)
    {
        if (challenge.KoHState is { } state)
            return new(state.ResultType, state.Settlement, state.HighPoints, state.LowPoints,
                state.Decay, state.RankLimit, state.Normalize, state.NormalizeTarget);

        var first = reports.FirstOrDefault();
        return first is not null
            ? new(first.ResultType, first.Settlement, 100m, 0m, 0.8m, null)
            : new(KoHResultType.Rank, KoHSettlement.RoundSum, 100m, 0m, 0.8m, null);
    }

    private static async Task<List<ReportRow>> QueryReportsAsync(IQueryable<KoHReport> query,
        CancellationToken token) =>
        await query
            .Select(r => new ReportRow(r.Id, r.ChallengeId, r.UnitId, r.Unit.Sequence, r.Unit.RoundId,
                r.Revision, r.ResultType, r.Settlement, r.AcceptedAt, r.RawResultsJson))
            .ToListAsync(token);

    private static List<KoHTeamScoreRow> BuildTeamRows(LoadedData data)
    {
        var rows = data.Teams.Select(team =>
        {
            var cells = data.Histories.Select(history =>
            {
                var standing = data.Standings[history.ChallengeId];
                return new KoHChallengeScore
                {
                    ChallengeId = history.ChallengeId,
                    Points = standing.Totals.GetValueOrDefault(team.Id),
                    LastUnitDelta = standing.LastDeltas.GetValueOrDefault(team.Id),
                    LastReportAt = standing.LastReportAt
                };
            }).ToList();

            return new TeamRow(team, new KoHTeamScoreRow
            {
                TeamId = team.TeamId,
                TeamName = team.Team.Name,
                DivisionId = team.DivisionId,
                Division = team.Division?.Name,
                Avatar = team.Team.AvatarUrl,
                Total = cells.Sum(c => c.Points),
                LastUnitDelta = cells.Sum(c => c.LastUnitDelta),
                Challenges = cells
            });
        })
        .OrderByDescending(r => r.Row.Total)
        .ThenBy(r => data.LastByParticipation.GetValueOrDefault(r.Team.Id, DateTimeOffset.MaxValue))
        .ThenBy(r => r.Team.TeamId)
        .ToList();

        AssignRanks(rows.Select(r => r.Row).ToList());
        return rows.Select(r => r.Row).ToList();
    }

    private static void AssignRanks(IReadOnlyList<KoHTeamScoreRow> rows)
    {
        var divisionRanks = new Dictionary<int, int>();

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            row.Rank = i + 1;

            if (row.DivisionId is not int divisionId)
                continue;

            var rank = divisionRanks.GetValueOrDefault(divisionId) + 1;
            divisionRanks[divisionId] = rank;
            row.DivisionRank = rank;
        }
    }

    private static void AssignRanks(IReadOnlyList<TotalTeamScoreRow> rows)
    {
        var divisionRanks = new Dictionary<int, int>();

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            row.Rank = i + 1;

            if (row.DivisionId is not int divisionId)
                continue;

            var rank = divisionRanks.GetValueOrDefault(divisionId) + 1;
            divisionRanks[divisionId] = rank;
            row.DivisionRank = rank;
        }
    }

    private static List<KoHTimelinePoint> Downsample(IReadOnlyList<KoHScorePoint> points)
    {
        if (points.Count <= MaxTimelinePoints)
            return points.Select(p => new KoHTimelinePoint { Time = p.Time, Score = p.Score }).ToList();

        var step = (int)Math.Ceiling(points.Count / (double)MaxTimelinePoints);
        return points
            .Where((_, index) => index % step == 0 || index == points.Count - 1)
            .Select(p => new KoHTimelinePoint { Time = p.Time, Score = p.Score })
            .ToList();
    }

    /// <summary>
    /// Stable fingerprint of everything that affects the response body. Used as
    /// the ETag so cache regeneration alone does not invalidate client caches.
    /// </summary>
    private static string ComputeVersion(IReadOnlyList<GameChallenge> challenges,
        IReadOnlyList<KoHChallengeHistory> histories, IReadOnlyList<Participation> teams,
        IReadOnlyList<KoHDivisionItem> divisions, IReadOnlyDictionary<int, HashSet<int>> eligible)
    {
        var builder = new StringBuilder(OutputVersion);

        foreach (var challenge in challenges.OrderBy(c => c.Id))
        {
            builder.Append(challenge.Id).Append('|')
                .Append(challenge.IsEnabled).Append('|')
                .Append(challenge.Title).Append('|')
                .Append((byte)challenge.Category).Append('|')
                .Append(challenge.DeadlineUtc?.UtcTicks).Append(';');
        }

        foreach (var history in histories.OrderBy(h => h.ChallengeId))
        {
            var config = history.Config;
            builder.Append(history.ChallengeId).Append('|')
                .Append(KoHEligibility.ComputeVersion(eligible.GetValueOrDefault(history.ChallengeId) ?? []))
                .Append('|')
                .Append(config.ResultType).Append('|')
                .Append(config.Settlement).Append('|')
                .Append(config.HighPoints.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(config.LowPoints.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(config.Decay.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(config.RankLimit).Append('|')
                .Append(config.Normalize).Append('|')
                .Append(config.NormalizeTarget.ToString(CultureInfo.InvariantCulture)).Append(';');

            foreach (var report in history.Reports.OrderBy(r => r.ReportId))
                builder.Append(report.ReportId).Append(':')
                    .Append(report.UnitSequence).Append(':')
                    .Append(report.Revision).Append(':')
                    .Append(report.AcceptedAt.UtcTicks).Append(',');

            builder.Append(';');
        }

        foreach (var team in teams.OrderBy(t => t.Id))
        {
            builder.Append(team.Id).Append(':')
                .Append(team.TeamId).Append(':')
                .Append(team.Team.Name).Append(':')
                .Append(team.DivisionId).Append(':')
                .Append(team.Division?.Name).Append(':')
                .Append(team.Team.AvatarUrl).Append(';');
        }

        foreach (var division in divisions.OrderBy(d => d.Id))
            builder.Append(division.Id).Append(':').Append(division.Name).Append(';');

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..16];
    }

    private static string ComputeTotalVersion(KoHScoreboardModel koh, ScoreboardModel jeopardy,
        DateTimeOffset lastModified)
    {
        var raw = string.Join('|',
            koh.Version,
            lastModified.UtcTicks,
            jeopardy.UpdateTimeUtc.UtcTicks,
            jeopardy.Items.Count,
            jeopardy.ChallengeCount);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
    }

    private sealed record LoadedData(
        List<GameChallenge> Challenges,
        List<KoHChallengeHistory> Histories,
        Dictionary<int, KoHChallengeStanding> Standings,
        List<Participation> Teams,
        List<ReportRow> Reports,
        Dictionary<int, DateTimeOffset> LastByParticipation,
        List<KoHDivisionItem> Divisions,
        DateTimeOffset LastModifiedUtc,
        string Version);

    private sealed record ReportRow(
        long Id,
        int ChallengeId,
        long UnitId,
        int UnitSequence,
        string RoundId,
        int Revision,
        KoHResultType ResultType,
        KoHSettlement Settlement,
        DateTimeOffset AcceptedAt,
        string ResultsJson);

    private sealed record TeamRow(Participation Team, KoHTeamScoreRow Row);

    private sealed record TotalRow(int TeamId, DateTimeOffset LastJeopardySubmission, TotalTeamScoreRow Row);
}
