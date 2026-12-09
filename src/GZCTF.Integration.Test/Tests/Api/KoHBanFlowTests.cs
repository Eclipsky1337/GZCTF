using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using GZCTF.Integration.Test.Base;
using GZCTF.Models;
using GZCTF.Models.Data;
using GZCTF.Repositories.Interface;
using GZCTF.Services.KoH;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace GZCTF.Integration.Test.Tests.Api;

/// <summary>
/// End-to-end ban flow of a KoH Game challenge: reports are kept as sent and
/// filtered on read, the backend is told through the event stream, and the
/// proxy stops admitting the banned team. Unbanning restores everything.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public class KoHBanFlowTests(GZCTFApplicationFactory factory, ITestOutputHelper output)
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    private sealed record Team(int ParticipationId, int TeamId, string Token);

    [Fact]
    public async Task Ban_FiltersScores_NotifiesBackend_AndBlocksProxy()
    {
        var game = await TestDataSeeder.CreateGameAsync(factory.Services,
            $"KoH Ban {TestDataSeeder.RandomName(6)}");
        var challengeId = await CreateKoHChallengeAsync(game.Id);

        var a = await CreateTeamAsync(game.Id);
        var b = await CreateTeamAsync(game.Id);
        var c = await CreateTeamAsync(game.Id);

        var reporterToken = await CreateReporterTokenAsync(challengeId);

        using var reporter = factory.CreateClient();
        reporter.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reporterToken);
        using var visitor = factory.CreateClient();

        // 1. The backend subscribes and receives the full list first.
        using var stream = await reporter.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/koh/events"),
            HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        Assert.Equal("text/event-stream", stream.Content.Headers.ContentType?.MediaType);

        using var events = new StreamReader(await stream.Content.ReadAsStreamAsync());
        var all = await ReadEligibilityAsync(events);
        Assert.Equal(Sorted(a, b, c), all.Ids);

        // 2. A normal round: 100 / 80 / 64 with the default rank curve.
        await ReportAsync(reporter, "r1", all.Version, HttpStatusCode.OK, (a, 1), (b, 2), (c, 3));
        await AssertBoardAsync(visitor, game.Id, (a, 100m), (b, 80m), (c, 64m));

        // 3. Ban A: the stream pushes the new list, the board drops A and re-ranks the rest.
        await SetStatusAsync(a, ParticipationStatus.Suspended);

        var banned = await ReadEligibilityAsync(events);
        Assert.Equal(Sorted(b, c), banned.Ids);
        Assert.NotEqual(all.Version, banned.Version);

        await AssertBoardAsync(visitor, game.Id, (b, 100m), (c, 80m));
        await AssertNotOnBoardAsync(visitor, game.Id, a);

        // verify-team refuses A but still admits B.
        Assert.Equal(HttpStatusCode.Forbidden, await VerifyAsync(reporter, a));
        Assert.Equal(HttpStatusCode.OK, await VerifyAsync(reporter, b));

        // 4. A report that still contains A is accepted, not rejected as a whole.
        await ReportAsync(reporter, "r2", banned.Version, HttpStatusCode.OK, (a, 1), (b, 2), (c, 3));
        await AssertBoardAsync(visitor, game.Id, (b, 200m), (c, 160m));

        // IDs that never belonged to the game are still a backend error.
        await ReportAsync(reporter, "r3", banned.Version, HttpStatusCode.Forbidden, (b, 1), (Unknown, 2));

        // 5. Admins see the backend listening and working from the current list,
        //    and which results were ignored.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = scope.ServiceProvider.GetRequiredService<KoHAdminService>();
            var entity = await db.Games.SingleAsync(g => g.Id == game.Id);
            var state = (await admin.GetGameStateAsync(entity)).Challenges.Single(s => s.ChallengeId == challengeId);

            Assert.Equal(2, state.EligibleCount);
            Assert.Equal(banned.Version, state.EligibilityVersion);
            Assert.Equal(banned.Version, state.ReporterEligibilityVersion);
            Assert.Equal(1, state.EventSubscribers);

            var r2 = state.Units.Single(u => u.RoundId == "r2");
            Assert.True(r2.Results.Single(r => r.ParticipationId == a.ParticipationId).Ignored);
            Assert.Equal(100m, r2.Results.Single(r => r.ParticipationId == b.ParticipationId).Points);
        }

        // 6. The shared container only admits eligible teams with their own token.
        var containerId = await AttachFakeContainerAsync(challengeId);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IKoHGameService>();

            Assert.Equal(KoHProxyDecision.Denied, (await service.AuthorizeProxyAsync(containerId, a.Token)).Decision);
            Assert.Equal(KoHProxyDecision.Denied, (await service.AuthorizeProxyAsync(containerId, null)).Decision);
            Assert.Equal(KoHProxyDecision.NotKoH,
                (await service.AuthorizeProxyAsync(Guid.NewGuid(), b.Token)).Decision);

            var allowed = await service.AuthorizeProxyAsync(containerId, b.Token);
            Assert.Equal(KoHProxyDecision.Allowed, allowed.Decision);
            Assert.Equal(b.ParticipationId, allowed.ParticipationId);
            Assert.True(await service.IsProxyAccessValidAsync(allowed));
        }

        // Over HTTP: a banned or missing token is refused before any connection is made;
        // an eligible team gets through authorization (the fake container then refuses TCP).
        Assert.Equal(HttpStatusCode.Forbidden, await ProxyStatusAsync($"/api/proxy/{containerId}?token={a.Token}"));
        Assert.Equal(HttpStatusCode.Forbidden, await ProxyStatusAsync($"/api/proxy/{containerId}"));
        Assert.NotEqual(HttpStatusCode.Forbidden,
            await ProxyStatusAsync($"/api/proxy/{containerId}?token={b.Token}"));
        // The admin preview route cannot be used to bypass the token on a live container.
        Assert.Equal(HttpStatusCode.NotFound, await ProxyStatusAsync($"/api/proxy/noinst/{containerId}"));

        // 7. Unban: the list (and its version) is back, and so are A's points from every round.
        await SetStatusAsync(a, ParticipationStatus.Accepted);

        var restored = await ReadEligibilityAsync(events);
        Assert.Equal(Sorted(a, b, c), restored.Ids);
        Assert.Equal(all.Version, restored.Version);

        await AssertBoardAsync(visitor, game.Id, (a, 200m), (b, 160m), (c, 128m));
    }

    [Fact]
    public async Task Ban_ClosesOpenProxyConnectionOfThatTeamOnly()
    {
        var game = await TestDataSeeder.CreateGameAsync(factory.Services,
            $"KoH Kick {TestDataSeeder.RandomName(6)}");
        var challengeId = await CreateKoHChallengeAsync(game.Id);
        var a = await CreateTeamAsync(game.Id);
        var b = await CreateTeamAsync(game.Id);
        await CreateReporterTokenAsync(challengeId);

        // A real TCP service stands in for the game container.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var containerId = await AttachFakeContainerAsync(challengeId, port);

        var (wsA, tcpA) = await OpenProxyAsync(containerId, a, listener);
        var (wsB, tcpB) = await OpenProxyAsync(containerId, b, listener);

        await AssertPipeAsync(wsA, tcpA, "hello from a");
        await AssertPipeAsync(wsB, tcpB, "hello from b");

        await SetStatusAsync(a, ParticipationStatus.Suspended);

        // The proxy drops A's upstream connection right away...
        using (var cts = new CancellationTokenSource(EventTimeout))
        {
            var buffer = new byte[16];
            var read = await tcpA.GetStream().ReadAsync(buffer, cts.Token);
            Assert.Equal(0, read);
        }

        // ...while B keeps playing.
        await AssertPipeAsync(wsB, tcpB, "still here");

        // A cannot reconnect either.
        Assert.Equal(HttpStatusCode.Forbidden, await ProxyStatusAsync($"/api/proxy/{containerId}?token={a.Token}"));

        wsA.Dispose();
        wsB.Dispose();
        tcpA.Dispose();
        tcpB.Dispose();
    }

    private async Task<(WebSocket Ws, TcpClient Tcp)> OpenProxyAsync(Guid containerId, Team team,
        TcpListener listener)
    {
        var client = factory.Server.CreateWebSocketClient();
        var ws = await client.ConnectAsync(
            new Uri(factory.Server.BaseAddress, $"/api/proxy/{containerId}?token={team.Token}"),
            CancellationToken.None);
        using var cts = new CancellationTokenSource(EventTimeout);
        var tcp = await listener.AcceptTcpClientAsync(cts.Token);
        return (ws, tcp);
    }

    private static async Task AssertPipeAsync(WebSocket ws, TcpClient tcp, string message)
    {
        using var cts = new CancellationTokenSource(EventTimeout);
        var payload = System.Text.Encoding.UTF8.GetBytes(message);
        await ws.SendAsync(payload, WebSocketMessageType.Binary, true, cts.Token);

        var buffer = new byte[payload.Length];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await tcp.GetStream().ReadAsync(buffer.AsMemory(total), cts.Token);
            Assert.NotEqual(0, read);
            total += read;
        }

        Assert.Equal(message, System.Text.Encoding.UTF8.GetString(buffer));
    }

    private static readonly Team Unknown = new(int.MaxValue, 0, string.Empty);

    private static int[] Sorted(params Team[] teams) => teams.Select(t => t.ParticipationId).Order().ToArray();

    private async Task<int> CreateKoHChallengeAsync(int gameId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var gameRepository = scope.ServiceProvider.GetRequiredService<IGameRepository>();
        var challengeRepository = scope.ServiceProvider.GetRequiredService<IGameChallengeRepository>();
        var game = await gameRepository.GetGameById(gameId) ?? throw new InvalidOperationException();

        // No image: the engine never launches (and never rotates the reporter token) in tests.
        var challenge = new GameChallenge
        {
            Title = "Hill",
            Content = "KoH",
            Category = ChallengeCategory.Misc,
            Type = ChallengeType.KingOfTheHill,
            Hints = [],
            IsEnabled = true,
            Game = game,
            GameId = game.Id
        };

        await challengeRepository.CreateChallenge(game, challenge);
        return challenge.Id;
    }

    private async Task<Team> CreateTeamAsync(int gameId)
    {
        var name = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"koh{name}", "KoH#Passw0rd");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"KoH {name}");
        var part = await TestDataSeeder.JoinGameAsync(factory.Services, gameId, team.Id, user.Id);
        Assert.Equal(ParticipationStatus.Accepted, part.Status);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var token = $"koh-team-{part.Id}-{Guid.NewGuid():N}";
        await db.Participations.Where(p => p.Id == part.Id)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.Token, token));

        return new(part.Id, team.Id, token);
    }

    private async Task<string> CreateReporterTokenAsync(int challengeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IKoHGameService>();
        var state = await service.EnsureStateAsync(challengeId);
        return await service.RotateReporterTokenAsync(state);
    }

    private async Task<Guid> AttachFakeContainerAsync(int challengeId, int port = 1)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var container = new Container
        {
            Id = Guid.NewGuid(),
            Image = "koh-ban-flow",
            ContainerId = $"koh-ban-flow-{challengeId}",
            Status = ContainerStatus.Running,
            IsProxy = true,
            IP = "127.0.0.1",
            Port = port
        };

        db.Containers.Add(container);
        var state = await db.KoHGameStates.SingleAsync(s => s.ChallengeId == challengeId);
        state.ContainerId = container.Id;
        await db.SaveChangesAsync();
        return container.Id;
    }

    private async Task SetStatusAsync(Team team, ParticipationStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = scope.ServiceProvider.GetRequiredService<IParticipationRepository>();

        var participation = await db.Participations
            .Include(p => p.Team)
            .Include(p => p.Game)
            .SingleAsync(p => p.Id == team.ParticipationId);

        await repository.UpdateParticipationStatus(participation, status);
    }

    private static async Task ReportAsync(HttpClient client, string roundId, string eligibilityVersion,
        HttpStatusCode expected, params (Team Team, int Rank)[] ranks)
    {
        var revision = 1;
        var response = await client.PutAsJsonAsync($"/api/koh/results/{roundId}", new
        {
            revision,
            eligibilityVersion,
            results = ranks.Select(r => new { participationId = r.Team.ParticipationId, rank = r.Rank })
        });

        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<HttpStatusCode> VerifyAsync(HttpClient client, Team team) =>
        (await client.PostAsJsonAsync("/api/koh/verify-team", new { teamToken = team.Token })).StatusCode;

    private async Task<HttpStatusCode> ProxyStatusAsync(string path)
    {
        var ws = factory.Server.CreateWebSocketClient();
        try
        {
            using var socket = await ws.ConnectAsync(new Uri(factory.Server.BaseAddress, path),
                CancellationToken.None);
            return HttpStatusCode.SwitchingProtocols;
        }
        catch (InvalidOperationException e)
        {
            // TestServer reports a refused handshake as "Incomplete handshake, status code: NNN"
            output.WriteLine($"{path}: {e.Message}");
            var code = int.Parse(new string(e.Message.Where(char.IsDigit).ToArray()));
            return (HttpStatusCode)code;
        }
    }

    private async Task<Dictionary<int, decimal>> GetBoardAsync(HttpClient client, int gameId)
    {
        var json = await client.GetStringAsync($"/api/game/{gameId}/koh/scoreboard");
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("teams").EnumerateArray()
            .ToDictionary(t => t.GetProperty("teamId").GetInt32(), t => t.GetProperty("total").GetDecimal());
    }

    private async Task AssertBoardAsync(HttpClient client, int gameId, params (Team Team, decimal Total)[] expected)
    {
        var board = await GetBoardAsync(client, gameId);
        output.WriteLine(string.Join(", ", board.Select(kv => $"{kv.Key}={kv.Value}")));

        foreach (var (team, total) in expected)
            Assert.Equal(total, board[team.TeamId]);
    }

    private async Task AssertNotOnBoardAsync(HttpClient client, int gameId, Team team) =>
        Assert.DoesNotContain(team.TeamId, (await GetBoardAsync(client, gameId)).Keys);

    private static async Task<(string Version, int[] Ids)> ReadEligibilityAsync(StreamReader reader)
    {
        using var cts = new CancellationTokenSource(EventTimeout);
        string? eventName = null;

        while (true)
        {
            var line = await reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException();

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                eventName = line["event: ".Length..];
                continue;
            }

            if (eventName != "eligibility" || !line.StartsWith("data: ", StringComparison.Ordinal))
                continue;

            using var doc = JsonDocument.Parse(line["data: ".Length..]);
            var version = doc.RootElement.GetProperty("version").GetString()!;
            var ids = doc.RootElement.GetProperty("participationIds").EnumerateArray()
                .Select(e => e.GetInt32()).Order().ToArray();
            return (version, ids);
        }
    }
}
