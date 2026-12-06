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
    CacheHelper cacheHelper,
    ILogger<KoHScoreboardService> logger)
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);
    private const int MaxTimelinePoints = 200;
    private const int TopTeams = 10;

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
        var data = await LoadAsync(game, token);
        var teams = BuildTeamRows(data);

        var challenges = data.Challenges.Select(challenge =>
        {
            var standing = data.Standings[challenge.Id];
            var config = data.Histories.Single(h => h.ChallengeId == challenge.Id).Config;
            var latest = data.Reports
                .Where(r => r.ChallengeId == challenge.Id)
                .OrderByDescending(r => r.UnitSequence)
                .FirstOrDefault();

            return new KoHChallengeInfo
            {
                ChallengeId = challenge.Id,
                Title = challenge.Title,
                Category = challenge.Category,
                ResultType = config.ResultType,
                Settlement = config.Settlement,
                LastReportAt = standing.LastReportAt,
                LastUnit = latest?.RoundId,
                LastUnitSequence = latest?.UnitSequence
            };
        }).ToList();

        return new()
        {
            UpdateTimeUtc = DateTimeOffset.UtcNow,
            Challenges = challenges,
            Teams = teams,
            Divisions = data.Divisions
        };
    }

    private async Task<KoHTimelineModel> GenerateTimelineAsync(Game game, CancellationToken token)
    {
        var data = await LoadAsync(game, token);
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

        var result = new KoHTimelineModel { Scope = "KoH" };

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

        return new()
        {
            UpdateTimeUtc = DateTimeOffset.UtcNow,
            Teams = rows.Select(r => r.Row).ToList(),
            Divisions = koh.Divisions
        };
    }

    private async Task<LoadedData> LoadAsync(Game game, CancellationToken token)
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
            return new(challenges, [], new Dictionary<int, KoHChallengeStanding>(), [], [], new(), divisions);

        var challengeIds = challenges.Select(c => c.Id).ToArray();

        var reports = await db.KoHReports.AsNoTracking()
            .Where(r => challengeIds.Contains(r.ChallengeId) && !r.IsTest)
            .Select(r => new ReportRow(r.Id, r.ChallengeId, r.Unit.Sequence, r.Unit.RoundId, r.Revision,
                r.ResultType, r.Settlement, r.AcceptedAt, r.RawResultsJson))
            .ToListAsync(token);

        var histories = new List<KoHChallengeHistory>(challenges.Count);
        foreach (var challenge in challenges)
        {
            var challengeReports = reports
                .Where(r => r.ChallengeId == challenge.Id)
                .OrderBy(r => r.UnitSequence)
                .ThenBy(r => r.Revision)
                .ThenBy(r => r.Id)
                .ToList();

            var state = challenge.KoHState;
            var config = state is not null
                ? new KoHChallengeConfig(state.ResultType, state.Settlement, state.HighPoints,
                    state.LowPoints, state.Decay, state.RankLimit)
                : challengeReports.Count > 0
                    ? new KoHChallengeConfig(challengeReports[0].ResultType,
                        challengeReports[0].Settlement, 100m, 0m, 0.8m, null)
                    : new KoHChallengeConfig(KoHResultType.Rank, KoHSettlement.RoundSum,
                        100m, 0m, 0.8m, null);

            histories.Add(new(challenge.Id, config,
                challengeReports.Select(r => new KoHReportSnapshot(r.Id, r.UnitSequence, r.Revision,
                    r.AcceptedAt, KoHReportReader.Deserialize(r.ResultsJson))).ToList()));
        }

        var standings = histories.ToDictionary(h => h.ChallengeId, KoHStandings.Calculate);

        var teams = await db.Participations.AsNoTracking().IgnoreAutoIncludes()
            .Where(p => p.GameId == game.Id && p.Status == ParticipationStatus.Accepted)
            .Include(p => p.Team)
            .Include(p => p.Division)
            .ToListAsync(token);

        var lastByParticipation = new Dictionary<int, DateTimeOffset>();
        foreach (var report in reports)
        foreach (var result in KoHReportReader.Deserialize(report.ResultsJson))
            if (!lastByParticipation.TryGetValue(result.ParticipationId, out var time) ||
                time < report.AcceptedAt)
                lastByParticipation[result.ParticipationId] = report.AcceptedAt;

        return new(challenges, histories, standings, teams, reports, lastByParticipation, divisions);
    }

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

    private sealed record LoadedData(
        List<GameChallenge> Challenges,
        List<KoHChallengeHistory> Histories,
        Dictionary<int, KoHChallengeStanding> Standings,
        List<Participation> Teams,
        List<ReportRow> Reports,
        Dictionary<int, DateTimeOffset> LastByParticipation,
        List<KoHDivisionItem> Divisions);

    private sealed record ReportRow(
        long Id,
        int ChallengeId,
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
