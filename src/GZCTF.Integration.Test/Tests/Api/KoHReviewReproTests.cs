using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using GZCTF.Integration.Test.Base;
using GZCTF.Models;
using GZCTF.Models.Data;
using GZCTF.Models.Internal;
using GZCTF.Models.Request.Account;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services.KoH;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace GZCTF.Integration.Test.Tests.Api;

[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "KoHRepro")]
public class KoHReviewReproTests(GZCTFApplicationFactory factory, ITestOutputHelper output)
{
    [Fact]
    public async Task Repro_Classic_FramedTeamPenalizedWithoutEverHoldingWorkingHill()
    {
        var victimUser =
            await TestDataSeeder.CreateUserAsync(factory.Services, TestDataSeeder.RandomName(), "User@Pass123");
        var victimTeam =
            await TestDataSeeder.CreateTeamAsync(factory.Services, victimUser.Id, TestDataSeeder.RandomName());
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, TestDataSeeder.RandomName());
        var victim = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, victimTeam.Id, victimUser.Id);

        var (challengeId, roundId) = await SeedClassicHill(game.Id, roundNumber: 1, refreshTicks: 1000);
        const string victimToken = "koh_framed_victim_token";
        await AddToken(victim.Id, roundId, roundNumber: 1, victimToken);

        var runner = new FakeKoHRunner { Status = KoHCheckStatus.Mumble, Marker = victimToken };
        await RunEnginePass(game.Id, runner);
        await ExpireLatestRound(game.Id);
        await RunEnginePass(game.Id, runner);

        var results = await LoadResults(challengeId);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(victim.Id, r.ControllingParticipationId));

        var totalPenalty = results.Sum(r => r.Penalty);
        output.WriteLine($"Total penalty for framed victim: {totalPenalty}");
        Assert.Equal(0, totalPenalty);
    }

    [Fact]
    public async Task Classic_KingThatBreaksItsHealthyHill_IsPenalized()
    {
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, TestDataSeeder.RandomName(), "User@Pass123");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, TestDataSeeder.RandomName());
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, TestDataSeeder.RandomName());
        var king = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        var (challengeId, roundId) = await SeedClassicHill(game.Id, roundNumber: 1, refreshTicks: 1000);
        const string token = "koh_healthy_then_broken_token";
        await AddToken(king.Id, roundId, roundNumber: 1, token);

        var runner = new FakeKoHRunner { Status = KoHCheckStatus.Ok, Marker = token };
        await RunEnginePass(game.Id, runner);

        await ExpireLatestRound(game.Id);
        runner.Status = KoHCheckStatus.Mumble;
        await RunEnginePass(game.Id, runner);

        await ExpireLatestRound(game.Id);
        await RunEnginePass(game.Id, runner);

        var results = await LoadResults(challengeId);
        Assert.Equal(3, results.Count);
        Assert.Equal(KoHCheckStatus.Ok, results[0].Status);
        Assert.Equal(1, results[0].HoldCredit);
        Assert.Equal(0, results[0].Penalty);
        Assert.Equal(1, results[1].Penalty);
        Assert.Equal(1, results[2].Penalty);
    }

    [Fact]
    public async Task Repro_Classic_SuspendedTeamStillControlsHill()
    {
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, TestDataSeeder.RandomName(), "User@Pass123");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, TestDataSeeder.RandomName());
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, TestDataSeeder.RandomName());
        var participation = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var partEntity = await db.Participations.SingleAsync(p => p.Id == participation.Id);
            partEntity.Status = ParticipationStatus.Suspended;
            await db.SaveChangesAsync();
        }

        var (challengeId, roundId) = await SeedClassicHill(game.Id, roundNumber: 1, refreshTicks: 1000);
        const string suspendedToken = "koh_suspended_team_token";
        await AddToken(participation.Id, roundId, roundNumber: 1, suspendedToken);

        var runner = new FakeKoHRunner { Status = KoHCheckStatus.Ok, Marker = suspendedToken };
        await RunEnginePass(game.Id, runner);

        var results = await LoadResults(challengeId);
        var result = Assert.Single(results);
        output.WriteLine(
            $"Suspended participationId={participation.Id}, recorded controller={result.ControllingParticipationId}, holdCredit={result.HoldCredit}");
        Assert.Null(result.ControllingParticipationId);
    }

    [Fact]
    public void Repro_Classic_CheckTimeComputableFromPublicData()
    {
        const int challengeId = 6;
        var startedAt = new DateTimeOffset(2026, 12, 3, 5, 5, 32, TimeSpan.Zero);
        var endsAt = startedAt.AddSeconds(30);
        var round = new KoHRound { Id = 709, Number = 709, StartedAt = startedAt, EndsAt = endsAt };

        var checkDueAtMethod = typeof(KoHEngine).GetMethod("CheckDueAt",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(checkDueAtMethod);

        var key = RandomNumberGenerator.GetBytes(32);
        var actual = (DateTimeOffset)checkDueAtMethod!.Invoke(null, [key, challengeId, round])!;
        var second = (DateTimeOffset)checkDueAtMethod.Invoke(null, [key, challengeId, round])!;
        var predicted = PredictCheckDueAt(challengeId, round.Id, startedAt, endsAt);

        output.WriteLine($"actual={actual:O}");
        output.WriteLine($"predicted={predicted:O}");
        Assert.Equal(actual, second);
        Assert.NotEqual(predicted, actual);
    }

    [Fact]
    public async Task Repro_Classic_ChangingRefreshTicksMidGameInvalidatesTokens()
    {
        const string adminPassword = "Admin@Pass123";
        var adminUser = await TestDataSeeder.CreateUserAsync(factory.Services,
            TestDataSeeder.RandomName(), adminPassword, role: Role.Admin);
        var playerUser =
            await TestDataSeeder.CreateUserAsync(factory.Services, TestDataSeeder.RandomName(), "User@Pass123");
        var playerTeam =
            await TestDataSeeder.CreateTeamAsync(factory.Services, playerUser.Id, TestDataSeeder.RandomName());
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, TestDataSeeder.RandomName());
        var participation =
            await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, playerTeam.Id, playerUser.Id);

        var (_, roundId) = await SeedClassicHill(game.Id, roundNumber: 7, refreshTicks: 5);
        await AddToken(participation.Id, roundId, roundNumber: 6, "koh_midgame_refresh_token");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var repo = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
            var gameEntity = await db.Games.SingleAsync(g => g.Id == game.Id);
            var before = await repo.GetToken(gameEntity, participation.Id);
            output.WriteLine($"Before edit: round={before.Round}, status={before.Status}");
            Assert.Equal("ready", before.Status);
        }

        using var adminClient = factory.CreateClient();
        var login = await adminClient.PostAsJsonAsync("/api/Account/LogIn",
            new LoginModel { UserName = adminUser.UserName, Password = adminPassword });
        login.EnsureSuccessStatusCode();

        var gameUrl = $"/api/Edit/Games/{game.Id}";
        var gameJson = await adminClient.GetFromJsonAsync<JsonObject>(gameUrl);
        Assert.NotNull(gameJson);
        var refreshKey = gameJson!.ContainsKey("koHRefreshTicks")
            ? "koHRefreshTicks"
            : gameJson.Select(kv => kv.Key).First(k => k.Equals("kohRefreshTicks", StringComparison.OrdinalIgnoreCase));
        gameJson[refreshKey] = 4;

        var putResp = await adminClient.PutAsJsonAsync(gameUrl, gameJson);
        var putBody = await putResp.Content.ReadAsStringAsync();
        output.WriteLine($"PUT {gameUrl} ({refreshKey}=4): {(int)putResp.StatusCode} {putBody}");
        Assert.Equal(HttpStatusCode.BadRequest, putResp.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var repo = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
            var gameEntity = await db.Games.SingleAsync(g => g.Id == game.Id);
            var after = await repo.GetToken(gameEntity, participation.Id);
            output.WriteLine($"After edit: round={after.Round}, status={after.Status}, token={after.Token ?? "<null>"}");
            Assert.Equal("ready", after.Status);
        }
    }

    [Fact]
    public async Task Repro_Game_DisabledChallengeStillServedToPlayers()
    {
        var setup = await CreateGameSetup();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var challenge = await db.GameChallenges.SingleAsync(c => c.Id == setup.ChallengeId);
            challenge.IsEnabled = false;
            await db.SaveChangesAsync();
        }

        using var playerClient = factory.CreateClient();
        var login = await playerClient.PostAsJsonAsync("/api/Account/LogIn",
            new LoginModel { UserName = setup.UserOneName, Password = "User@Pass123" });
        login.EnsureSuccessStatusCode();

        var response = await playerClient.GetAsync($"/api/Game/{setup.GameId}/KoH/Games/{setup.ChallengeId}");
        var body = await response.Content.ReadAsStringAsync();
        output.WriteLine($"GET disabled KoH Game challenge: {(int)response.StatusCode} {body}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Repro_Game_TimelineEmptyForGameOnlyBoard()
    {
        var setup = await CreateGameSetup();
        using var reporterClient = CreateReporterClient(setup.ReporterToken);

        var reportResp = await reporterClient.PutAsJsonAsync("/api/koh/results/main", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 100 } }
        });
        reportResp.EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repo = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
        var gameEntity = await db.Games.SingleAsync(g => g.Id == setup.GameId);

        var scoreboard = await repo.GetScoreboard(gameEntity);
        Assert.Equal(100m, scoreboard.Teams.Single(t => t.TeamId == setup.TeamOneId).Total);

        var timeline = await repo.GetTimeline(gameEntity);
        output.WriteLine($"Game-only timeline teams count: {timeline.Teams.Count}");
        var teamTimeline = timeline.Teams.FirstOrDefault(t => t.TeamId == setup.TeamOneId);
        Assert.NotNull(teamTimeline);
        Assert.NotEmpty(teamTimeline!.Items);
        Assert.Equal(100m, teamTimeline.Items[^1].Score);
    }

    [Fact]
    public async Task Repro_Game_TimelinePlotsReportsAfterStaleClassicRounds()
    {
        var setup = await CreateGameSetup();

        // A Classic hill ran for a while and was then disabled, leaving its rounds behind
        var (classicId, _) = await SeedClassicHill(setup.GameId, 1, 5);
        DateTimeOffset staleRoundEnd;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var classic = await db.GameChallenges.SingleAsync(c => c.Id == classicId);
            classic.IsEnabled = false;
            staleRoundEnd = (await db.KoHRounds.SingleAsync(r => r.GameId == setup.GameId)).EndsAt;
            await db.SaveChangesAsync();
        }

        using var reporterClient = CreateReporterClient(setup.ReporterToken);
        foreach (var (roundId, score) in new[] { ("r1", 40), ("r2", 60) })
        {
            var resp = await reporterClient.PutAsJsonAsync($"/api/koh/results/{roundId}", new
            {
                revision = 1,
                results = new[] { new { participationId = setup.ParticipationOne, score } }
            });
            resp.EnsureSuccessStatusCode();
        }

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var repo = verifyScope.ServiceProvider.GetRequiredService<IKoHRepository>();
        var gameEntity = await verifyScope.ServiceProvider.GetRequiredService<AppDbContext>().Games
            .SingleAsync(g => g.Id == setup.GameId);

        var timeline = await repo.GetTimeline(gameEntity);
        var items = timeline.Teams.Single(t => t.TeamId == setup.TeamOneId).Items;
        foreach (var item in items)
            output.WriteLine($"Round={item.Round}, Time={item.Time:O}, Score={item.Score}");

        // Each report is its own point, after the stale Classic round, and the curve climbs step by step
        Assert.Equal([40m, 100m], items.Select(i => i.Score));
        Assert.All(items, i => Assert.True(i.Time > staleRoundEnd));
        Assert.Equal(100m, (await repo.GetScoreboard(gameEntity)).Teams.Single(t => t.TeamId == setup.TeamOneId).Total);
    }

    private static DateTimeOffset PredictCheckDueAt(int challengeId, int roundId, DateTimeOffset startedAt,
        DateTimeOffset endsAt)
    {
        var tick = Math.Max(1.0, (endsAt - startedAt).TotalSeconds);
        var grace = Math.Min(3, tick * 0.5);
        var maxJitter = Math.Max(0.0, tick - grace - 5.0);
        var jitter = Math.Min(0.5 * tick, maxJitter);

        uint hash;
        unchecked
        {
            hash = (uint)(challengeId * 49979687) ^ (uint)(roundId * 67867967);
        }

        return startedAt.AddSeconds(grace + hash % 100000u / 100000.0 * jitter);
    }

    private async Task RunEnginePass(int gameId, IKoHRunner runner)
    {
        var engine = new KoHEngine(
            new RunnerOverrideScopeFactory(factory.Services.GetRequiredService<IServiceScopeFactory>(), runner),
            factory.Services.GetRequiredService<IDistributedCache>(),
            factory.Services.GetRequiredService<ILogger<KoHEngine>>(),
            factory.Services.GetRequiredService<IOptions<KoHGameConfig>>());

        var method = typeof(KoHEngine).GetMethod("ProcessGameAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        await (Task)method!.Invoke(engine, [gameId, CancellationToken.None])!;
    }

    private async Task<(int ChallengeId, int RoundId)> SeedClassicHill(int gameId, int roundNumber, int refreshTicks)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;

        var game = await db.Games.SingleAsync(g => g.Id == gameId);
        game.KoHTickSeconds = 60;
        game.KoHRefreshTicks = refreshTicks;
        game.KoHHoldPointsPerTick = 1;

        var challenge = new GameChallenge
        {
            GameId = gameId,
            Title = TestDataSeeder.RandomName(),
            Type = ChallengeType.KingOfTheHill,
            KoHMode = KoHMode.Classic,
            IsEnabled = true,
            ContainerImage = "ghcr.io/gzctf/challenge-base/echo:latest",
            ExposePort = 70
        };
        var container = new GZCTF.Models.Data.Container
        {
            Image = "fake",
            ContainerId = $"fake-hill-{Guid.NewGuid():N}",
            IP = "10.0.0.1",
            Port = 70,
            Status = ContainerStatus.Running,
            ExpectStopAt = now.AddHours(2)
        };
        var round = new KoHRound
        {
            GameId = gameId,
            Number = roundNumber,
            StartedAt = now.AddMinutes(-2),
            EndsAt = now.AddSeconds(-5)
        };

        db.GameChallenges.Add(challenge);
        db.Containers.Add(container);
        db.KoHRounds.Add(round);
        await db.SaveChangesAsync();

        db.KoHTargets.Add(new KoHTarget
        {
            GameId = gameId,
            ChallengeId = challenge.Id,
            ContainerId = container.Id,
            LastRefreshRound = roundNumber
        });
        await db.SaveChangesAsync();

        return (challenge.Id, round.Id);
    }

    private async Task AddToken(int participationId, int roundId, int roundNumber, string token)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.KoHTokens.Add(new KoHToken
        {
            ParticipationId = participationId,
            RoundId = roundId,
            RoundNumber = roundNumber,
            Token = token,
            IssuedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task ExpireLatestRound(int gameId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var latest = await db.KoHRounds
            .Where(r => r.GameId == gameId)
            .OrderByDescending(r => r.Number)
            .FirstAsync();
        latest.StartedAt = now.AddMinutes(-2);
        latest.EndsAt = now.AddSeconds(-5);
        await db.SaveChangesAsync();
    }

    private async Task<List<ControlResultRow>> LoadResults(int challengeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.KoHControlResults
            .AsNoTracking()
            .Where(r => r.ChallengeId == challengeId)
            .OrderBy(r => r.Round.Number)
            .Select(r => new ControlResultRow(r.Round.Number, r.ControllingParticipationId, r.Status, r.HoldCredit,
                r.Penalty))
            .ToListAsync();

        foreach (var row in rows)
            output.WriteLine(
                $"Round={row.RoundNumber}, Controller={row.ControllingParticipationId?.ToString() ?? "null"}, Status={row.Status}, Hold={row.HoldCredit}, Penalty={row.Penalty}");

        return rows;
    }

    private async Task<GameSetup> CreateGameSetup()
    {
        var userOne =
            await TestDataSeeder.CreateUserAsync(factory.Services, TestDataSeeder.RandomName(), "User@Pass123");
        var userTwo =
            await TestDataSeeder.CreateUserAsync(factory.Services, TestDataSeeder.RandomName(), "User@Pass123");
        var teamOne = await TestDataSeeder.CreateTeamAsync(factory.Services, userOne.Id, TestDataSeeder.RandomName());
        var teamTwo = await TestDataSeeder.CreateTeamAsync(factory.Services, userTwo.Id, TestDataSeeder.RandomName());
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, TestDataSeeder.RandomName());
        var one = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, teamOne.Id, userOne.Id);
        var two = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, teamTwo.Id, userTwo.Id);

        int challengeId;
        string teamOneToken;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var challenge = new GameChallenge
            {
                GameId = game.Id,
                Title = TestDataSeeder.RandomName(),
                Type = ChallengeType.KingOfTheHill,
                KoHMode = KoHMode.Game,
                KoHGameResultType = KoHGameResultType.Score,
                KoHGameSettlement = KoHGameSettlement.RoundSum,
                IsEnabled = true,
                ContainerImage = "alpine:3.21"
            };
            db.GameChallenges.Add(challenge);
            await db.SaveChangesAsync();
            challengeId = challenge.Id;

            var participationOne = await db.Participations.SingleAsync(p => p.Id == one.Id);
            var participationTwo = await db.Participations.SingleAsync(p => p.Id == two.Id);
            participationOne.Token = Guid.NewGuid().ToString("N");
            participationTwo.Token = Guid.NewGuid().ToString("N");
            teamOneToken = participationOne.Token;
            await db.SaveChangesAsync();
        }

        string reporter;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IKoHGameService>();
            var run = await service.EnsureRunAsync(challengeId);
            reporter = service.GetReporterToken(run);
        }

        return new(game.Id, challengeId, userOne.UserName, userTwo.UserName, teamOne.Id, teamTwo.Id, one.Id, two.Id,
            teamOneToken, reporter);
    }

    private HttpClient CreateReporterClient(string reporter)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reporter);
        return client;
    }

    private sealed record ControlResultRow(
        int RoundNumber,
        int? ControllingParticipationId,
        KoHCheckStatus Status,
        double HoldCredit,
        double Penalty);

    private sealed record GameSetup(
        int GameId,
        int ChallengeId,
        string UserOneName,
        string UserTwoName,
        int TeamOneId,
        int TeamTwoId,
        int ParticipationOne,
        int ParticipationTwo,
        string TeamOneToken,
        string ReporterToken);

    private sealed class FakeKoHRunner : IKoHRunner
    {
        public KoHCheckStatus Status { get; set; } = KoHCheckStatus.Ok;
        public string? Marker { get; set; }

        public Task<bool> IsRunningAsync(string containerId, CancellationToken token) => Task.FromResult(true);

        public Task<string?> ReadMarkerAsync(string containerId, CancellationToken token) => Task.FromResult(Marker);

        public Task<KoHCheckOutcome> CheckAsync(KoHCheckRequest request, CancellationToken token) =>
            Task.FromResult(new KoHCheckOutcome(Status));

        public Task<KoHGameResources> PrepareGameAsync(Guid runId, string reporterToken, int storageLimit,
            CancellationToken token) => throw new NotSupportedException();

        public Task DeleteGameCredentialAsync(Guid runId, CancellationToken token) => Task.CompletedTask;

        public Task DeleteGameVolumeAsync(Guid runId, CancellationToken token) => Task.CompletedTask;
    }

    private sealed class RunnerOverrideScopeFactory(IServiceScopeFactory inner, IKoHRunner runner) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new Scope(inner.CreateScope(), runner);

        private sealed class Scope(IServiceScope innerScope, IKoHRunner runner)
            : IServiceScope, IServiceProvider, IAsyncDisposable
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) =>
                serviceType == typeof(IKoHRunner) ? runner : innerScope.ServiceProvider.GetService(serviceType);

            public void Dispose() => innerScope.Dispose();

            public ValueTask DisposeAsync() => innerScope is IAsyncDisposable asyncDisposable
                ? asyncDisposable.DisposeAsync()
                : ValueTask.CompletedTask;
        }
    }
}
