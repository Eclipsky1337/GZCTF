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

    [Fact]
    public async Task Repro_Game_SnapshotTimelineShowsEachRevision()
    {
        var setup = await CreateGameSetup(KoHGameSettlement.Snapshot);
        using var reporterClient = CreateReporterClient(setup.ReporterToken);

        // A Snapshot backend republishes the full standings as new revisions of `main`
        var revisions = new[]
        {
            new[] { new { participationId = setup.ParticipationOne, score = 40 } },
            new[]
            {
                new { participationId = setup.ParticipationOne, score = 100 },
                new { participationId = setup.ParticipationTwo, score = 30 }
            },
            new[] { new { participationId = setup.ParticipationOne, score = 70 } }
        };
        for (var i = 0; i < revisions.Length; i++)
        {
            var resp = await reporterClient.PutAsJsonAsync("/api/koh/results/main",
                new { revision = i + 1, results = revisions[i] });
            resp.EnsureSuccessStatusCode();
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
        var gameEntity = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Games
            .SingleAsync(g => g.Id == setup.GameId);

        var timeline = await repo.GetTimeline(gameEntity);
        var one = timeline.Teams.Single(t => t.TeamId == setup.TeamOneId).Items;
        var two = timeline.Teams.Single(t => t.TeamId == setup.TeamTwoId).Items;
        foreach (var item in one)
            output.WriteLine($"one: Round={item.Round}, Time={item.Time:O}, Score={item.Score}");

        // The curve follows the published standings instead of jumping to the latest one
        Assert.Equal([40m, 100m, 70m], one.Select(i => i.Score));
        Assert.Equal([0m, 30m, 0m], two.Select(i => i.Score));

        var scoreboard = await repo.GetScoreboard(gameEntity);
        Assert.Equal(70m, scoreboard.Teams.Single(t => t.TeamId == setup.TeamOneId).Total);
        Assert.Equal(0m, scoreboard.Teams.Single(t => t.TeamId == setup.TeamTwoId).Total);
    }

    [Fact]
    public async Task Repro_Game_EndingTheGameDeletesBackendData()
    {
        var setup = await CreateGameSetup();
        Guid runId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            runId = (await db.GameChallenges.SingleAsync(c => c.Id == setup.ChallengeId)).CurrentKoHGameRunId!.Value;
        }

        // The game just ended: the backend is stopped, but organizers often extend a game that ended
        // too early, so its data must survive to let the backend resume where it stopped
        await SetGameEnd(setup.GameId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var runner = new RecordingKoHRunner();
        await RunGameTearDown(runner);
        Assert.DoesNotContain(runId, runner.DeletedVolumes);
        Assert.Null(await ResourcesDeletedAt(runId));

        // Long after the end the data is cleaned up
        await SetGameEnd(setup.GameId, DateTimeOffset.UtcNow.AddDays(-8));
        await RunGameTearDown(runner);
        Assert.Contains(runId, runner.DeletedVolumes);
        Assert.NotNull(await ResourcesDeletedAt(runId));
    }

    private async Task SetGameEnd(int gameId, DateTimeOffset end)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var game = await db.Games.SingleAsync(g => g.Id == gameId);
        game.EndTimeUtc = end;
        await db.SaveChangesAsync();
    }

    private async Task<DateTimeOffset?> ResourcesDeletedAt(Guid runId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.KoHGameRuns.AsNoTracking().SingleAsync(r => r.Id == runId)).ResourcesDeletedAt;
    }

    private async Task RunGameTearDown(IKoHRunner runner)
    {
        var scopeFactory =
            new RunnerOverrideScopeFactory(factory.Services.GetRequiredService<IServiceScopeFactory>(), runner);
        var engine = new KoHEngine(scopeFactory,
            factory.Services.GetRequiredService<IDistributedCache>(),
            factory.Services.GetRequiredService<ILogger<KoHEngine>>(),
            factory.Services.GetRequiredService<IOptions<KoHGameConfig>>());

        var method = typeof(KoHEngine).GetMethod("TearDownGameRunsAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        await using var scope = new AsyncServiceScope(scopeFactory.CreateScope());
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await (Task)method!.Invoke(engine, [scope, db, DateTimeOffset.UtcNow, CancellationToken.None])!;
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

    private async Task<GameSetup> CreateGameSetup(KoHGameSettlement settlement = KoHGameSettlement.RoundSum)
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
                KoHGameSettlement = settlement,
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

    private sealed class RecordingKoHRunner : IKoHRunner
    {
        public List<Guid> DeletedVolumes { get; } = [];

        public Task<bool> IsRunningAsync(string containerId, CancellationToken token) => Task.FromResult(true);

        public Task<string?> ReadMarkerAsync(string containerId, CancellationToken token) =>
            Task.FromResult<string?>(null);

        public Task<KoHCheckOutcome> CheckAsync(KoHCheckRequest request, CancellationToken token) =>
            Task.FromResult(new KoHCheckOutcome(KoHCheckStatus.Ok));

        public Task<KoHGameResources> PrepareGameAsync(Guid runId, string reporterToken, int storageLimit,
            CancellationToken token) => throw new NotSupportedException();

        public Task DeleteGameCredentialAsync(Guid runId, CancellationToken token) => Task.CompletedTask;

        public Task DeleteGameVolumeAsync(Guid runId, CancellationToken token)
        {
            DeletedVolumes.Add(runId);
            return Task.CompletedTask;
        }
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
