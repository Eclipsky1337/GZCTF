using System.Text.Json;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services.Cache;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Repositories;

public class KoHRepository(
    CacheHelper cacheHelper,
    ILogger<KoHRepository> logger,
    AppDbContext context) : RepositoryBase(context), IKoHRepository
{
    // Results only change once per tick, so a short TTL replaces explicit cache invalidation
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);

    private const int MaxTimelinePoints = 200;

    public Task<bool> HasHills(int gameId, CancellationToken token = default) =>
        Context.GameChallenges.AnyAsync(c => c.GameId == gameId && c.IsEnabled &&
                                             c.Type == ChallengeType.KingOfTheHill, token);

    public async Task<KoHTokenModel> GetToken(Game game, int participationId, CancellationToken token = default)
    {
        var latestRound = await Context.KoHRounds
            .Where(r => r.GameId == game.Id)
            .MaxAsync(r => (int?)r.Number, token) ?? 0;

        if (latestRound == 0)
            return new() { Round = 0, Status = "warmup" };

        var anchor = KoHScoring.AnchorRound(latestRound, game.KoHRefreshTicks);
        var value = await Context.KoHTokens
            .Where(t => t.ParticipationId == participationId && t.RoundNumber == anchor)
            .Select(t => t.Token)
            .FirstOrDefaultAsync(token);

        return new() { Round = anchor, Token = value, Status = value is null ? "no-token" : "ready" };
    }

    public async Task<List<KoHHillStateModel>> GetHills(int gameId, int participationId,
        CancellationToken token = default)
    {
        var hills = await Context.GameChallenges
            .IgnoreAutoIncludes()
            .Where(c => c.GameId == gameId && c.IsEnabled && c.Type == ChallengeType.KingOfTheHill &&
                        c.KoHMode == KoHMode.Classic)
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Title })
            .ToListAsync(token);

        if (hills.Count == 0)
            return [];

        var latest = await LatestResults(gameId, token);
        var holderIds = latest.Values.Select(r => r.Holder).OfType<int>().Distinct().ToList();
        var teamNames = await Context.Participations
            .Where(p => holderIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Team.Name, token);

        var targets = await Context.KoHTargets
            .AsNoTracking()
            .Include(t => t.Container)
            .Where(t => t.GameId == gameId)
            .ToDictionaryAsync(t => t.ChallengeId, token);

        return hills.Select(hill =>
        {
            var result = latest.GetValueOrDefault(hill.Id);
            var target = targets.GetValueOrDefault(hill.Id);
            return new KoHHillStateModel
            {
                ChallengeId = hill.Id,
                Title = hill.Title,
                Round = result?.Round ?? 0,
                HolderTeamName = result?.Holder is { } holder ? teamNames.GetValueOrDefault(holder) : null,
                IsYou = result?.Holder == participationId,
                Status = result?.Status.ToString(),
                CheckedAt = result?.CheckedAt,
                Entry = target?.Container?.Entry,
                LastRefreshRound = target?.LastRefreshRound ?? 0
            };
        }).ToList();
    }

    public Task<KoHScoreboardModel> GetScoreboard(Game game, CancellationToken token = default) =>
        cacheHelper.GetOrCreateAsync(logger, CacheKey.KoHScoreboard(game.Id), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheLifetime;
            return GenScoreboard(game, token);
        }, token: token);

    public Task<KoHTimelineModel> GetTimeline(Game game, CancellationToken token = default) =>
        cacheHelper.GetOrCreateAsync(logger, CacheKey.KoHTimeline(game.Id), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheLifetime;
            return GenTimeline(game, token);
        }, token: token);

    public async Task<KoHAdminStateModel> GetAdminState(Game game, CancellationToken token = default)
    {
        var hills = await Context.GameChallenges
            .IgnoreAutoIncludes()
            .Where(c => c.GameId == game.Id && c.Type == ChallengeType.KingOfTheHill)
            .OrderBy(c => c.Category).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Title, c.IsEnabled, c.KoHMode })
            .ToListAsync(token);

        var latest = await LatestResults(game.Id, token);
        var holderIds = latest.Values.Select(r => r.Holder).OfType<int>().Distinct().ToList();
        var teamNames = await Context.Participations
            .Where(p => holderIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Team.Name, token);

        var targets = await Context.KoHTargets
            .AsNoTracking()
            .Include(t => t.Container)
            .Where(t => t.GameId == game.Id)
            .ToDictionaryAsync(t => t.ChallengeId, token);
        var gameRuns = await Context.KoHGameRuns.AsNoTracking().IgnoreAutoIncludes()
            .Include(r => r.Container)
            .Where(r => r.Challenge.GameId == game.Id && r.Challenge.CurrentKoHGameRunId == r.Id)
            .ToDictionaryAsync(r => r.ChallengeId, token);

        var board = await GetScoreboard(game, token);

        return new()
        {
            LatestRound = board.LatestRound,
            RefreshTicks = board.RefreshTicks,
            TickSeconds = board.TickSeconds,
            HoldPointsPerTick = game.KoHHoldPointsPerTick,
            Teams = board.Teams,
            Hills = hills.Select(hill =>
            {
                var result = latest.GetValueOrDefault(hill.Id);
                var target = targets.GetValueOrDefault(hill.Id);
                var gameContainer = gameRuns.GetValueOrDefault(hill.Id)?.Container;
                return new KoHAdminHillModel
                {
                    ChallengeId = hill.Id,
                    Title = hill.Title,
                    IsEnabled = hill.IsEnabled,
                    KoHMode = hill.KoHMode,
                    ContainerIp = target?.Container?.IP ?? gameContainer?.IP,
                    ContainerPort = target?.Container?.Port ?? gameContainer?.Port,
                    LastCheckStatus = result?.Status.ToString(),
                    CurrentHolderTeamName = result?.Holder is { } holder ? teamNames.GetValueOrDefault(holder) : null,
                    LastRefreshRound = target?.LastRefreshRound ?? 0
                };
            }).ToList()
        };
    }

    public async Task<KoHGameAdminModel?> GetGameAdmin(int challengeId, CancellationToken token = default)
    {
        var challenge = await Context.GameChallenges.AsNoTracking().IgnoreAutoIncludes()
            .Where(c => c.Id == challengeId && c.Type == ChallengeType.KingOfTheHill && c.KoHMode == KoHMode.Game)
            .Select(c => new { c.Id, c.CurrentKoHGameRunId })
            .FirstOrDefaultAsync(token);

        if (challenge is null)
            return null;

        var runs = await Context.KoHGameRuns.AsNoTracking().IgnoreAutoIncludes()
            .Include(r => r.Container)
            .Where(r => r.ChallengeId == challengeId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(token);
        var runIds = runs.Select(r => r.Id).ToArray();
        var stats = await Context.KoHGameReports.AsNoTracking()
            .Where(r => runIds.Contains(r.RunId))
            .GroupBy(r => r.RunId)
            .Select(g => new { RunId = g.Key, Count = g.Count(), Last = g.Max(r => (DateTimeOffset?)r.AcceptedAt) })
            .ToDictionaryAsync(r => r.RunId, token);

        var runModels = runs.Select(run => new KoHGameRunModel
        {
            RunId = run.Id,
            IsCurrent = challenge.CurrentKoHGameRunId == run.Id && run.ReplacedAt is null,
            ReporterRevoked = run.ReporterRevokedAt is not null,
            CreatedAt = run.CreatedAt,
            LastReportAt = stats.GetValueOrDefault(run.Id)?.Last,
            ReportCount = stats.GetValueOrDefault(run.Id)?.Count ?? 0,
            ContainerEntry = run.Container?.Entry,
            ResultType = run.ResultType,
            Settlement = run.Settlement,
            HighPoints = run.HighPoints,
            LowPoints = run.LowPoints,
            Decay = run.Decay,
            RankLimit = run.RankLimit
        }).ToList();

        var result = new KoHGameAdminModel
        {
            ChallengeId = challengeId,
            CurrentRun = runModels.FirstOrDefault(r => r.IsCurrent),
            Runs = runModels
        };

        if (challenge.CurrentKoHGameRunId is not Guid currentRunId)
            return result;

        var effectiveRevisions = await Context.KoHGameReports.AsNoTracking()
            .Where(r => r.RunId == currentRunId)
            .GroupBy(r => r.RoundId)
            .Select(g => new { RoundId = g.Key, Revision = g.Max(r => r.Revision) })
            .ToDictionaryAsync(r => r.RoundId, r => r.Revision, token);
        var reports = await Context.KoHGameReports.AsNoTracking()
            .Where(r => r.RunId == currentRunId)
            .OrderByDescending(r => r.AcceptedAt)
            .ThenByDescending(r => r.Id)
            .Take(500)
            .ToListAsync(token);

        result.Reports = reports.Select(r => new KoHGameReportVersionModel
        {
            RoundId = r.RoundId,
            Revision = r.Revision,
            Effective = effectiveRevisions.GetValueOrDefault(r.RoundId) == r.Revision,
            AcceptedAt = r.AcceptedAt,
            Results = DeserializeResults(r.ResultsJson)
        }).ToList();

        return result;
    }

    public async Task<KoHGameChallengeModel?> GetGameChallenge(int challengeId, int participationId,
        CancellationToken token = default)
    {
        var challenge = await Context.GameChallenges.AsNoTracking().IgnoreAutoIncludes()
            .Where(c => c.Id == challengeId && c.IsEnabled && c.Type == ChallengeType.KingOfTheHill &&
                        c.KoHMode == KoHMode.Game)
            .Select(c => new
            {
                c.Id,
                c.GameId,
                c.CurrentKoHGameRunId,
                c.KoHGameResultType,
                c.KoHGameSettlement
            })
            .FirstOrDefaultAsync(token);

        if (challenge is null)
            return null;

        var participation = await Context.Participations.AsNoTracking()
            .Where(p => p.Id == participationId && p.GameId == challenge.GameId &&
                        p.Status == ParticipationStatus.Accepted)
            .Select(p => p.Token)
            .FirstOrDefaultAsync(token);

        if (participation is null)
            return null;

        var result = new KoHGameChallengeModel
        {
            ChallengeId = challengeId,
            TeamToken = participation,
            ResultType = challenge.KoHGameResultType,
            Settlement = challenge.KoHGameSettlement
        };

        if (challenge.CurrentKoHGameRunId is not Guid runId)
            return result;

        var run = await Context.KoHGameRuns.AsNoTracking().IgnoreAutoIncludes()
            .Include(r => r.Container)
            .FirstOrDefaultAsync(r => r.Id == runId, token);
        if (run is null || run.ReplacedAt is not null)
            return result;

        result.Entry = run.Container?.Entry;
        result.ResultType = run.ResultType;
        result.Settlement = run.Settlement;

        var reports = await Context.KoHGameReports.AsNoTracking()
            .Where(r => r.RunId == runId)
            .Select(r => new { r.RoundId, r.Revision, r.AcceptedAt, r.ResultsJson })
            .ToListAsync(token);
        result.LastReportAt = reports.Count == 0 ? null : reports.Max(r => r.AcceptedAt);

        decimal score = 0;
        foreach (var report in reports.GroupBy(r => r.RoundId)
                     .Select(g => g.OrderByDescending(r => r.Revision).First())
                     .OrderBy(r => r.AcceptedAt))
        {
            var points = DeserializeResults(report.ResultsJson)
                .FirstOrDefault(r => r.ParticipationId == participationId)?.Points ?? 0;
            score = checked(score + points);
            result.Rounds.Add(new()
            {
                RoundId = report.RoundId,
                Revision = report.Revision,
                Points = points,
                AcceptedAt = report.AcceptedAt
            });
        }

        result.Score = score;
        return result;
    }

    private static List<KoHGameScoredResult> DeserializeResults(string json) =>
        JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.ListKoHGameScoredResult) ?? [];

    private async Task<KoHScoreboardModel> GenScoreboard(Game game, CancellationToken token)
    {
        var latestRound = await Context.KoHRounds
            .Where(r => r.GameId == game.Id)
            .OrderByDescending(r => r.Number)
            .Select(r => new { r.Number, r.EndsAt })
            .FirstOrDefaultAsync(token);

        var hills = await BoardHills(game.Id, token);
        var classicHillIds = hills.Where(h => h.KoHMode == KoHMode.Classic).Select(h => h.Id).ToList();
        var teams = await AcceptedTeams(game.Id, token);

        var cells = (await Context.KoHControlResults
                .Where(r => r.GameId == game.Id && r.ControllingParticipationId != null
                                                && classicHillIds.Contains(r.ChallengeId)
                                                && r.CheckedAt <= game.EndTimeUtc)
                .GroupBy(r => new { Pid = r.ControllingParticipationId!.Value, r.ChallengeId })
                .Select(g => new
                {
                    g.Key.Pid,
                    g.Key.ChallengeId,
                    Earned = g.Sum(r => r.HoldCredit),
                    Penalty = g.Sum(r => r.Penalty),
                    Ticks = g.Count(),
                    Broken = g.Count(r => r.Penalty > 0)
                })
                .ToListAsync(token))
            .ToDictionary(c => (c.Pid, c.ChallengeId));

        var gameCells = new Dictionary<(int Pid, int ChallengeId), decimal>();
        var gameLastReports = new Dictionary<int, DateTimeOffset?>();
        var runHills = hills.Where(h => h.RunId is not null).ToDictionary(h => h.RunId!.Value, h => h.Id);
        if (runHills.Count > 0)
        {
            var runIds = runHills.Keys.ToArray();
            var reports = await Context.KoHGameReports.AsNoTracking()
                .Where(r => runIds.Contains(r.RunId))
                .Select(r => new { r.RunId, r.RoundId, r.Revision, r.AcceptedAt, r.ResultsJson })
                .ToListAsync(token);

            foreach (var group in reports.GroupBy(r => r.RunId))
                gameLastReports[runHills[group.Key]] = group.Max(r => r.AcceptedAt);

            foreach (var report in reports.GroupBy(r => (r.RunId, r.RoundId))
                         .Select(g => g.OrderByDescending(r => r.Revision).First()))
            {
                var challengeId = runHills[report.RunId];
                foreach (var result in DeserializeResults(report.ResultsJson))
                {
                    var key = (result.ParticipationId, challengeId);
                    gameCells[key] = checked(gameCells.GetValueOrDefault(key) + result.Points);
                }
            }
        }

        var latest = await LatestResults(game.Id, token);
        var lastRefresh = await Context.KoHTargets
            .Where(t => t.GameId == game.Id)
            .ToDictionaryAsync(t => t.ChallengeId, t => t.LastRefreshRound, token);
        var teamNames = teams.ToDictionary(t => t.Id, t => t.Team.Name);

        var rows = teams.Select(team =>
            {
                var scores = hills.Select(hill =>
                {
                    var cell = cells.GetValueOrDefault((team.Id, hill.Id));
                    if (hill.KoHMode == KoHMode.Game)
                    {
                        var points = gameCells.GetValueOrDefault((team.Id, hill.Id));
                        return new KoHHillScore
                        {
                            ChallengeId = hill.Id,
                            Points = points,
                            Earned = points
                        };
                    }

                    var earned = (decimal)(cell?.Earned ?? 0);
                    var penalty = (decimal)(cell?.Penalty ?? 0);
                    return new KoHHillScore
                    {
                        ChallengeId = hill.Id,
                        Points = earned - penalty,
                        Earned = earned,
                        Penalty = penalty,
                        TicksHeld = cell?.Ticks ?? 0,
                        IsCurrentHolder = latest.GetValueOrDefault(hill.Id)?.Holder == team.Id,
                        BrokenTicks = cell?.Broken ?? 0
                    };
                }).ToList();

                return (team.Id, Row: new KoHTeamScoreRow
                {
                    TeamId = team.TeamId,
                    TeamName = team.Team.Name,
                    Division = team.Division?.Name,
                    Total = scores.Sum(s => s.Points),
                    Hills = scores,
                    Avatar = team.Team.AvatarUrl
                });
            })
            .OrderByDescending(r => r.Row.Total)
            .ThenBy(r => r.Id)
            .Select(r => r.Row)
            .ToList();

        for (var i = 0; i < rows.Count; i++)
            rows[i].Rank = i + 1;

        return new()
        {
            LatestRound = latestRound?.Number ?? 0,
            CurrentRoundEndsAt = latestRound?.EndsAt,
            RefreshTicks = Math.Max(1, game.KoHRefreshTicks),
            TickSeconds = game.KoHTickSeconds,
            Hills = hills.Select(hill =>
            {
                var result = latest.GetValueOrDefault(hill.Id);
                return new KoHScoreboardHill
                {
                    ChallengeId = hill.Id,
                    Title = hill.Title,
                    CurrentHolderTeamName = result?.Holder is { } holder
                        ? teamNames.GetValueOrDefault(holder)
                        : null,
                    LastCheckStatus = result?.Status.ToString(),
                    LastRefreshRound = lastRefresh.GetValueOrDefault(hill.Id),
                    Category = hill.Category,
                    KoHMode = hill.KoHMode,
                    LastReportAt = hill.KoHMode == KoHMode.Game
                        ? gameLastReports.GetValueOrDefault(hill.Id)
                        : null
                };
            }).ToList(),
            Teams = rows
        };
    }

    private async Task<KoHTimelineModel> GenTimeline(Game game, CancellationToken token)
    {
        var result = new KoHTimelineModel { Scope = "KoH" };
        var hills = await BoardHills(game.Id, token);
        var classicHillIds = hills.Where(h => h.KoHMode == KoHMode.Classic).Select(h => h.Id).ToList();

        // Each timeline point is a scoring event. While Classic hills are on the board, every round is an
        // event and a Game report accepted during a round is added to that round. A report accepted after
        // the last round becomes its own event instead of being folded back into that round, and rounds
        // left behind by disabled Classic hills are ignored, so Game scores always appear when they happened.
        var events = new List<TimelineEvent>();

        if (classicHillIds.Count > 0)
        {
            var rounds = await Context.KoHRounds
                .Where(r => r.GameId == game.Id && r.StartedAt <= game.EndTimeUtc)
                .OrderBy(r => r.Number)
                .Select(r => new { r.Id, r.Number, r.EndsAt })
                .ToListAsync(token);

            var deltas = (await Context.KoHControlResults
                    .Where(r => r.GameId == game.Id && r.ControllingParticipationId != null
                                                    && classicHillIds.Contains(r.ChallengeId)
                                                    && r.CheckedAt <= game.EndTimeUtc)
                    .GroupBy(r => new { Pid = r.ControllingParticipationId!.Value, r.RoundId })
                    .Select(g => new { g.Key.Pid, g.Key.RoundId, Delta = g.Sum(r => r.HoldCredit - r.Penalty) })
                    .ToListAsync(token))
                .ToLookup(d => d.RoundId);

            events.AddRange(rounds.Select(r => new TimelineEvent(r.EndsAt, r.Number,
                deltas[r.Id].ToDictionary(d => d.Pid, d => (decimal)d.Delta))));
        }

        var runIds = hills.Where(h => h.RunId is not null).Select(h => h.RunId!.Value).ToArray();
        if (runIds.Length > 0)
        {
            var reports = await Context.KoHGameReports.AsNoTracking()
                .Where(r => runIds.Contains(r.RunId))
                .Select(r => new { r.RunId, r.RoundId, r.Revision, r.AcceptedAt, r.ResultsJson })
                .ToListAsync(token);

            // A newer revision replaces the previous one of the same round, so each revision contributes
            // its difference from the previous one. This keeps Snapshot boards (which republish `main`)
            // and corrected rounds on the curve at the time they changed, ending at the effective scores.
            var classicRounds = events.Count;
            foreach (var round in reports.GroupBy(r => (r.RunId, r.RoundId)))
            {
                var previous = new Dictionary<int, decimal>();
                foreach (var report in round.OrderBy(r => r.Revision))
                {
                    var current = DeserializeResults(report.ResultsJson)
                        .ToDictionary(r => r.ParticipationId, r => r.Points);

                    var index = events.FindIndex(0, classicRounds, e => e.Time >= report.AcceptedAt);
                    var target = index >= 0 ? events[index] : new TimelineEvent(report.AcceptedAt, null, []);
                    if (index < 0)
                        events.Add(target);

                    foreach (var pid in current.Keys.Union(previous.Keys))
                    {
                        var delta = checked(current.GetValueOrDefault(pid) - previous.GetValueOrDefault(pid));
                        target.Points[pid] = checked(target.Points.GetValueOrDefault(pid) + delta);
                    }

                    previous = current;
                }
            }
        }

        if (events.Count == 0)
            return result;

        // Stable sort keeps a Classic round ahead of a Game report accepted at the same instant
        events = events.OrderBy(e => e.Time).ToList();

        var emitEvery = Math.Max(1, (int)Math.Ceiling(events.Count / (double)MaxTimelinePoints));
        var roundLabels = new int[events.Count];
        var lastRound = 0;
        for (var i = 0; i < events.Count; i++)
        {
            // Classic boards keep their round numbers; Game-only boards number the reports instead
            lastRound = events[i].Round ?? (classicHillIds.Count > 0 ? lastRound : i + 1);
            roundLabels[i] = lastRound;
        }

        foreach (var team in await AcceptedTeams(game.Id, token))
        {
            var timeline = new KoHTeamTimeline
            {
                TeamId = team.TeamId,
                TeamName = team.Team.Name,
                Division = team.Division?.Name
            };

            decimal score = 0;
            for (var i = 0; i < events.Count; i++)
            {
                score = checked(score + events[i].Points.GetValueOrDefault(team.Id));
                if (i % emitEvery == 0 || i == events.Count - 1)
                    timeline.Items.Add(new() { Round = roundLabels[i], Time = events[i].Time, Score = score });
            }

            result.Teams.Add(timeline);
        }

        return result;
    }

    private Task<List<HillBrief>> BoardHills(int gameId, CancellationToken token) =>
        Context.GameChallenges
            .IgnoreAutoIncludes()
            .Where(c => c.GameId == gameId && c.IsEnabled && c.Type == ChallengeType.KingOfTheHill)
            .OrderBy(c => c.Category).ThenBy(c => c.Id)
            .Select(c => new HillBrief(c.Id, c.Title, c.Category, c.KoHMode, c.CurrentKoHGameRunId))
            .ToListAsync(token);

    private Task<List<Participation>> AcceptedTeams(int gameId, CancellationToken token) =>
        Context.Participations
            .AsNoTracking()
            .IgnoreAutoIncludes()
            .Include(p => p.Team)
            .Include(p => p.Division)
            .Where(p => p.GameId == gameId && p.Status == ParticipationStatus.Accepted)
            .ToListAsync(token);

    private async Task<Dictionary<int, LatestResult>> LatestResults(int gameId, CancellationToken token)
    {
        var rows = await Context.KoHControlResults
            .Where(r => r.GameId == gameId && !Context.KoHControlResults.Any(newer =>
                newer.ChallengeId == r.ChallengeId && newer.RoundId > r.RoundId))
            .Select(r => new LatestResult(r.ChallengeId, r.Round.Number, r.ControllingParticipationId, r.Status,
                r.CheckedAt))
            .ToListAsync(token);

        return rows.ToDictionary(r => r.ChallengeId);
    }

    private sealed record HillBrief(int Id, string Title, ChallengeCategory Category, KoHMode KoHMode, Guid? RunId);

    private sealed record TimelineEvent(DateTimeOffset Time, int? Round, Dictionary<int, decimal> Points);

    private sealed record LatestResult(
        int ChallengeId,
        int Round,
        int? Holder,
        KoHCheckStatus Status,
        DateTimeOffset CheckedAt);
}
