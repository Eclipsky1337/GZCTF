using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Docker.DotNet;
using Docker.DotNet.Models;
using GZCTF.Integration.Test.Base;
using GZCTF.Models;
using GZCTF.Models.Data;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services.Container.Provider;
using GZCTF.Services.KoH;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Sdk;

namespace GZCTF.Integration.Test.Tests.Api;

[Collection(nameof(IntegrationTestCollection))]
public class KoHGameApiTests(GZCTFApplicationFactory factory)
{
    [Fact]
    public async Task RemovingChallenge_DeletesArchivedGameVolume()
    {
        var setup = await CreateSetup(KoHGameResultType.Score, KoHGameSettlement.RoundSum);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db.KoHGameRuns.SingleAsync(r => r.ChallengeId == setup.ChallengeId);
        var volumeName = $"koh-game-data-{run.Id:N}";
        var provider = scope.ServiceProvider
            .GetService<IContainerProvider<DockerClient, DockerMetadata>>();

        if (provider is null)
            throw SkipException.ForSkip("Docker volume cleanup is only applicable to the Docker provider.");

        var docker = provider.GetProvider();
        await docker.Volumes.CreateAsync(new VolumesCreateParameters { Name = volumeName });

        try
        {
            var challengeRepository = scope.ServiceProvider.GetRequiredService<IGameChallengeRepository>();
            var challenge = await challengeRepository.GetChallenge(setup.GameId, setup.ChallengeId);
            Assert.NotNull(challenge);

            await challengeRepository.RemoveChallenge(challenge, true);

            var error = await Assert.ThrowsAsync<DockerApiException>(() =>
                docker.Volumes.InspectAsync(volumeName));
            Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        }
        finally
        {
            try
            {
                await docker.Volumes.RemoveAsync(volumeName, true);
            }
            catch (DockerApiException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                // The production cleanup path already removed it.
            }
        }
    }

    [Fact]
    public async Task SnapshotReport_HandlesRetriesConflictsAndDeadline()
    {
        var setup = await CreateSetup(KoHGameResultType.Rank, KoHGameSettlement.Snapshot);
        using var client = CreateReporterClient(setup.ReporterToken);

        var verify = await client.PostAsJsonAsync("/api/koh/verify-team", new { teamToken = setup.TeamOneToken });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var identity = await verify.Content.ReadFromJsonAsync<KoHTeamVerificationModel>();
        Assert.Equal(setup.ParticipationOne, identity!.ParticipationId);

        var invalidTeam = await client.PostAsJsonAsync("/api/koh/verify-team", new { teamToken = "invalid" });
        Assert.Equal(HttpStatusCode.Forbidden, invalidTeam.StatusCode);
        Assert.Equal("team_not_eligible", await ErrorCode(invalidTeam));

        var wrongRound = await Report(client, "round-1", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, rank = 1 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongRound.StatusCode);
        Assert.Equal("invalid_report", await ErrorCode(wrongRound));

        var firstBody = new
        {
            revision = 1,
            results = new[]
            {
                new { participationId = setup.ParticipationTwo, rank = 2 },
                new { participationId = setup.ParticipationOne, rank = 1 }
            }
        };
        var first = await Report(client, "main", firstBody);
        Assert.Equal("accepted", (await first.Content.ReadFromJsonAsync<KoHGameReportResponse>())!.Status);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var service = scope.ServiceProvider.GetRequiredService<IKoHGameService>();
            var challenge = await db.GameChallenges.SingleAsync(c => c.Id == setup.ChallengeId);
            Assert.False(await service.PrepareModeChangeAsync(challenge, KoHMode.Classic));
        }

        var duplicate = await Report(client, "main", firstBody);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal("duplicate", (await duplicate.Content.ReadFromJsonAsync<KoHGameReportResponse>())!.Status);

        var conflict = await Report(client, "main", new { revision = 1, results = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictError = await ErrorData(conflict);
        Assert.Equal("revision_conflict", conflictError.Code);
        Assert.Equal(1, conflictError.CurrentRevision);

        var third = await Report(client, "main", new
        {
            revision = 3,
            results = new[]
            {
                new { participationId = setup.ParticipationOne, rank = 1 },
                new { participationId = setup.ParticipationTwo, rank = 1 }
            }
        });
        third.EnsureSuccessStatusCode();
        Assert.Equal(100m, await GameScore(setup.ChallengeId, setup.ParticipationOne));
        Assert.Equal(100m, await GameScore(setup.ChallengeId, setup.ParticipationTwo));

        var oldDuplicate = await Report(client, "main", firstBody);
        Assert.Equal("duplicate", (await oldDuplicate.Content.ReadFromJsonAsync<KoHGameReportResponse>())!.Status);

        var stale = await Report(client, "main", new
        {
            revision = 2,
            results = new[] { new { participationId = setup.ParticipationOne, rank = 1 } }
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var staleError = await ErrorData(stale);
        Assert.Equal("stale_revision", staleError.Code);
        Assert.Equal(3, staleError.CurrentRevision);

        var emptyBody = new { revision = 4, results = Array.Empty<object>() };
        (await Report(client, "main", emptyBody)).EnsureSuccessStatusCode();
        Assert.Equal(0, await TeamTotal(setup.GameId, setup.TeamOne));

        await SetGameEnd(setup.GameId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var afterDeadlineDuplicate = await Report(client, "main", emptyBody);
        Assert.Equal(HttpStatusCode.OK, afterDeadlineDuplicate.StatusCode);
        Assert.Equal("duplicate",
            (await afterDeadlineDuplicate.Content.ReadFromJsonAsync<KoHGameReportResponse>())!.Status);

        var afterDeadline = await Report(client, "main", new { revision = 5, results = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Forbidden, afterDeadline.StatusCode);
        Assert.Equal("outside_scoring_window", await ErrorCode(afterDeadline));

    }

    [Fact]
    public async Task RoundSumReport_ReplacesOnlyOneRoundAndValidatesScores()
    {
        var setup = await CreateSetup(KoHGameResultType.Score, KoHGameSettlement.RoundSum);
        using var client = CreateReporterClient(setup.ReporterToken);

        (await Report(client, "round-1", new
        {
            revision = 1,
            results = new[]
            {
                new { participationId = setup.ParticipationOne, score = 100 },
                new { participationId = setup.ParticipationTwo, score = 80 }
            }
        })).EnsureSuccessStatusCode();
        (await Report(client, "round-2", new
        {
            revision = 1,
            results = new[]
            {
                new { participationId = setup.ParticipationOne, score = 20 },
                new { participationId = setup.ParticipationTwo, score = 10 }
            }
        })).EnsureSuccessStatusCode();
        (await Report(client, "round-1", new
        {
            revision = 2,
            results = new[] { new { participationId = setup.ParticipationOne, score = 120 } }
        })).EnsureSuccessStatusCode();

        Assert.Equal(140, await GameScore(setup.ChallengeId, setup.ParticipationOne));
        Assert.Equal(10, await GameScore(setup.ChallengeId, setup.ParticipationTwo));

        (await Report(client, "round-2", new { revision = 2, results = Array.Empty<object>() }))
            .EnsureSuccessStatusCode();
        (await Report(client, "round-3", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = -2.5 } }
        })).EnsureSuccessStatusCode();
        Assert.Equal(117.5m, await GameScore(setup.ChallengeId, setup.ParticipationOne));
        Assert.Equal(0, await GameScore(setup.ChallengeId, setup.ParticipationTwo));

        var excessivePrecision = await Report(client, "invalid", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 1.23445 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, excessivePrecision.StatusCode);

        var excessivePoints = await Report(client, "invalid", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 1_000_000_001m } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, excessivePoints.StatusCode);

        var duplicateParticipation = await Report(client, "invalid", new
        {
            revision = 1,
            results = new[]
            {
                new { participationId = setup.ParticipationOne, score = 1 },
                new { participationId = setup.ParticipationOne, score = 2 }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, duplicateParticipation.StatusCode);

        var mixed = await Report(client, "invalid", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 1, rank = 1 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);

        var unknownField = await Report(client, "invalid", new
        {
            revision = 1,
            results = Array.Empty<object>(),
            final = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);
        Assert.Equal("invalid_report", await ErrorCode(unknownField));

        await SetParticipationStatus(setup.ParticipationTwo, ParticipationStatus.Suspended);
        var oldDuplicate = await Report(client, "round-1", new
        {
            revision = 1,
            results = new[]
            {
                new { participationId = setup.ParticipationOne, score = 100 },
                new { participationId = setup.ParticipationTwo, score = 80 }
            }
        });
        Assert.Equal(HttpStatusCode.OK, oldDuplicate.StatusCode);

        var suspended = await Report(client, "round-1", new
        {
            revision = 3,
            results = new[] { new { participationId = setup.ParticipationTwo, score = 90 } }
        });
        Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);
        Assert.Equal("team_not_eligible", await ErrorCode(suspended));

        await SetGameEnd(setup.GameId, DateTimeOffset.UtcNow.AddMinutes(-1));
        var lateLocalResult = await Report(client, "round-before-end", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 1 } }
        });
        Assert.Equal(HttpStatusCode.Forbidden, lateLocalResult.StatusCode);
        Assert.Equal("outside_scoring_window", await ErrorCode(lateLocalResult));
    }

    [Fact]
    public async Task ResetRun_RevokesOldReporterAndExcludesArchivedScores()
    {
        var setup = await CreateSetup(KoHGameResultType.Score, KoHGameSettlement.RoundSum);
        using var oldClient = CreateReporterClient(setup.ReporterToken);
        (await Report(oldClient, "main", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 50 } }
        })).EnsureSuccessStatusCode();

        string newReporter;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IKoHGameService>();
            var run = await service.ResetRunAsync(setup.ChallengeId);
            newReporter = service.GetReporterToken(run);
        }

        var oldReport = await Report(oldClient, "main", new
        {
            revision = 2,
            results = new[] { new { participationId = setup.ParticipationOne, score = 60 } }
        });
        Assert.Equal(HttpStatusCode.Unauthorized, oldReport.StatusCode);
        Assert.Equal(0, await GameScore(setup.ChallengeId, setup.ParticipationOne));

        using var newClient = CreateReporterClient(newReporter);
        (await Report(newClient, "main", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 10 } }
        })).EnsureSuccessStatusCode();
        Assert.Equal(10, await GameScore(setup.ChallengeId, setup.ParticipationOne));
    }

    [Fact]
    public async Task RankRules_AreFrozenUntilTheRunIsReset()
    {
        var setup = await CreateSetup(KoHGameResultType.Rank, KoHGameSettlement.Snapshot);
        using var oldClient = CreateReporterClient(setup.ReporterToken);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var challenge = await db.GameChallenges.SingleAsync(c => c.Id == setup.ChallengeId);
            challenge.KoHGameHighPoints = 50;
            await db.SaveChangesAsync();
        }

        (await Report(oldClient, "main", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, rank = 1 } }
        })).EnsureSuccessStatusCode();
        Assert.Equal(100m, await GameScore(setup.ChallengeId, setup.ParticipationOne));

        string newReporter;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IKoHGameService>();
            var run = await service.ResetRunAsync(setup.ChallengeId);
            newReporter = service.GetReporterToken(run);
        }

        using var newClient = CreateReporterClient(newReporter);
        (await Report(newClient, "main", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, rank = 1 } }
        })).EnsureSuccessStatusCode();
        Assert.Equal(50m, await GameScore(setup.ChallengeId, setup.ParticipationOne));
    }

    [Fact]
    public async Task ConcurrentReports_AreSerializedPerRun()
    {
        var setup = await CreateSetup(KoHGameResultType.Score, KoHGameSettlement.RoundSum);
        using var client = CreateReporterClient(setup.ReporterToken);
        var body = new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 10 } }
        };

        var duplicates = await Task.WhenAll(Report(client, "main", body), Report(client, "main", body));
        Assert.All(duplicates, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(2, duplicates.Count(r => r.IsSuccessStatusCode));

        var left = Report(client, "main", new
        {
            revision = 2,
            results = new[] { new { participationId = setup.ParticipationOne, score = 20 } }
        });
        var right = Report(client, "main", new
        {
            revision = 2,
            results = new[] { new { participationId = setup.ParticipationOne, score = 30 } }
        });
        var conflicts = await Task.WhenAll(left, right);
        Assert.Equal(1, conflicts.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, conflicts.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(2, await db.KoHGameReports.CountAsync(r => r.Run.ChallengeId == setup.ChallengeId));
    }

    [Fact]
    public async Task MixedClassicAndGameScores_ShareTheKoHTotalAndTimeline()
    {
        var setup = await CreateSetup(KoHGameResultType.Score, KoHGameSettlement.RoundSum);
        using var client = CreateReporterClient(setup.ReporterToken);
        (await Report(client, "main", new
        {
            revision = 1,
            results = new[] { new { participationId = setup.ParticipationOne, score = 100 } }
        })).EnsureSuccessStatusCode();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTimeOffset.UtcNow;
            var round = new KoHRound
            {
                GameId = setup.GameId,
                Number = 1,
                StartedAt = now.AddMinutes(-1),
                EndsAt = now.AddMinutes(1)
            };
            var challenge = new GameChallenge
            {
                GameId = setup.GameId,
                Title = TestDataSeeder.RandomName(),
                Type = ChallengeType.KingOfTheHill,
                KoHMode = KoHMode.Classic,
                IsEnabled = true,
                ContainerImage = "alpine:3.21"
            };
            db.KoHRounds.Add(round);
            db.GameChallenges.Add(challenge);
            await db.SaveChangesAsync();
            db.KoHControlResults.Add(new()
            {
                GameId = setup.GameId,
                ChallengeId = challenge.Id,
                RoundId = round.Id,
                ControllingParticipationId = setup.ParticipationOne,
                Status = KoHCheckStatus.Ok,
                HoldCredit = 5,
                Penalty = 1,
                CheckedAt = now
            });
            await db.SaveChangesAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var repository = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
            var game = await db.Games.SingleAsync(g => g.Id == setup.GameId);
            var board = await repository.GetScoreboard(game);
            var timeline = await repository.GetTimeline(game);
            Assert.Equal(104m, board.Teams.Single(t => t.TeamId == setup.TeamOne).Total);
            Assert.Equal(2, board.Hills.Count);
            Assert.Equal("KoH", timeline.Scope);
            var teamTimeline = timeline.Teams.Single(t => t.TeamId == setup.TeamOne);
            Assert.Equal(104m, teamTimeline.Items.Single().Score);
            Assert.Equal(1, teamTimeline.Items.Single().Round);
        }
    }

    [Fact]
    public async Task DisabledKoHChallenge_IsExcludedFromPublicBoardAndTimeline()
    {
        var setup = await CreateSetup(KoHGameResultType.Rank, KoHGameSettlement.RoundSum);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var challenge = await db.GameChallenges.SingleAsync(c => c.Id == setup.ChallengeId);
        challenge.IsEnabled = false;
        await db.SaveChangesAsync();

        var repository = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
        var game = await db.Games.SingleAsync(g => g.Id == setup.GameId);

        Assert.False(await repository.HasHills(game.Id));

        var board = await repository.GetScoreboard(game);
        Assert.Empty(board.Hills);
        Assert.All(board.Teams, team => Assert.Empty(team.Hills));

        var timeline = await repository.GetTimeline(game);
        Assert.All(timeline.Teams, team => Assert.Empty(team.Items));
    }

    private HttpClient CreateReporterClient(string reporter)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reporter);
        return client;
    }

    private async Task<Setup> CreateSetup(KoHGameResultType resultType, KoHGameSettlement settlement)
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
                KoHGameResultType = resultType,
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

        return new(game.Id, challengeId, teamOne.Id, one.Id, two.Id, teamOneToken, reporter);
    }

    private async Task<decimal> GameScore(int challengeId, int participationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
        return (await repository.GetGameChallenge(challengeId, participationId))!.Score;
    }

    private async Task<decimal> TeamTotal(int gameId, int teamId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IKoHRepository>();
        var game = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Games.SingleAsync(g => g.Id == gameId);
        return (await repository.GetScoreboard(game)).Teams.Single(t => t.TeamId == teamId).Total;
    }

    private async Task SetGameEnd(int gameId, DateTimeOffset end)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Games.SingleAsync(g => g.Id == gameId)).EndTimeUtc = end;
        await db.SaveChangesAsync();
    }

    private async Task SetParticipationStatus(int participationId, ParticipationStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Participations.SingleAsync(p => p.Id == participationId)).Status = status;
        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> Report(HttpClient client, string roundId, object body) =>
        client.PutAsJsonAsync($"/api/koh/results/{roundId}", body);

    private static async Task<string?> ErrorCode(HttpResponseMessage response)
    {
        return (await ErrorData(response)).Code;
    }

    private static async Task<(string? Code, int? CurrentRevision)> ErrorData(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var data = json.RootElement.GetProperty("data");
        return (data.GetProperty("code").GetString(),
            data.TryGetProperty("currentRevision", out var revision) && revision.ValueKind == JsonValueKind.Number
                ? revision.GetInt32()
                : null);
    }

    private sealed record Setup(int GameId, int ChallengeId, int TeamOne, int ParticipationOne, int ParticipationTwo,
        string TeamOneToken, string ReporterToken);
}
