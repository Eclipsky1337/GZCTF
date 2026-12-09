using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using GZCTF.Models.Request.Game;
using GZCTF.Services.Cache;
using GZCTF.Services.KoH;
using GZCTF.Utils;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GZCTF.Test.UnitTests.KoH;

public class KoHEligibilityTests
{
    private static List<KoHRawResult> Ranks(params (int Pid, int Rank)[] rows) =>
        rows.Select(r => new KoHRawResult { ParticipationId = r.Pid, Rank = r.Rank }).ToList();

    private static Dictionary<int, int?> RankMap(IEnumerable<KoHRawResult> results) =>
        results.ToDictionary(r => r.ParticipationId, r => r.Rank);

    [Fact]
    public void Filter_AllEligible_ReturnsInputUnchanged()
    {
        var results = Ranks((1, 1), (2, 2));
        var filtered = KoHEligibility.Filter(results, new HashSet<int> { 1, 2, 3 }, KoHResultType.Rank);

        Assert.Same(results, filtered);
    }

    [Fact]
    public void Filter_Rank_CompactsRanksAfterRemovingIneligibleTeam()
    {
        var filtered = KoHEligibility.Filter(Ranks((1, 1), (2, 2), (3, 3)), new HashSet<int> { 2, 3 },
            KoHResultType.Rank);

        Assert.Equal(new Dictionary<int, int?> { [2] = 1, [3] = 2 }, RankMap(filtered));
    }

    [Fact]
    public void Filter_Rank_KeepsTiesWithCompetitionRanking()
    {
        // 1 is banned; 2 and 3 were tied for second, 4 was fourth.
        var filtered = KoHEligibility.Filter(Ranks((1, 1), (2, 2), (3, 2), (4, 4)), new HashSet<int> { 2, 3, 4 },
            KoHResultType.Rank);

        Assert.Equal(new Dictionary<int, int?> { [2] = 1, [3] = 1, [4] = 3 }, RankMap(filtered));
    }

    [Fact]
    public void Filter_Rank_RemovingOneOfATieDoesNotMoveTheOther()
    {
        var filtered = KoHEligibility.Filter(Ranks((1, 1), (2, 1), (3, 3)), new HashSet<int> { 1, 3 },
            KoHResultType.Rank);

        Assert.Equal(new Dictionary<int, int?> { [1] = 1, [3] = 2 }, RankMap(filtered));
    }

    [Fact]
    public void Filter_Score_DropsIneligibleWithoutChangingScores()
    {
        var results = new List<KoHRawResult>
        {
            new() { ParticipationId = 1, Score = 50m },
            new() { ParticipationId = 2, Score = 30m },
            new() { ParticipationId = 3, Score = 10m }
        };

        var filtered = KoHEligibility.Filter(results, new HashSet<int> { 2, 3 }, KoHResultType.Score);

        Assert.Equal([2, 3], filtered.Select(r => r.ParticipationId));
        Assert.Equal([30m, 10m], filtered.Select(r => r.Score!.Value));
    }

    [Fact]
    public void Filter_DoesNotMutateStoredResults()
    {
        var results = Ranks((1, 1), (2, 2));
        KoHEligibility.Filter(results, new HashSet<int> { 2 }, KoHResultType.Rank);

        Assert.Equal(2, results[1].Rank);
    }

    [Fact]
    public void Standings_BannedTeamDisappearsAndOthersMoveUp()
    {
        var config = new KoHChallengeConfig(KoHResultType.Rank, KoHSettlement.RoundSum, 100m, 0m, 0.5m, null);
        var eligible = new HashSet<int> { 2, 3 };
        var reports = new[]
            {
                Ranks((1, 1), (2, 2), (3, 3)),
                Ranks((2, 1), (1, 2), (3, 3))
            }
            .Select((results, i) => new KoHReportSnapshot(i + 1, i + 1, 1, DateTimeOffset.UnixEpoch.AddMinutes(i),
                KoHEligibility.Filter(results, eligible, config.ResultType)))
            .ToList();

        var standing = KoHStandings.Calculate(new(1, config, reports));

        Assert.False(standing.Totals.ContainsKey(1));
        Assert.Equal(200m, standing.Totals[2]); // first in both rounds once 1 is removed
        Assert.Equal(100m, standing.Totals[3]); // second in both rounds
    }

    [Fact]
    public void ComputeVersion_IsOrderAndDuplicateInsensitive()
    {
        Assert.Equal(KoHEligibility.ComputeVersion([3, 1, 2]), KoHEligibility.ComputeVersion([1, 2, 3, 3]));
        Assert.NotEqual(KoHEligibility.ComputeVersion([1, 2, 3]), KoHEligibility.ComputeVersion([1, 2]));
        Assert.Equal(16, KoHEligibility.ComputeVersion([]).Length);
    }

    [Fact]
    public void ConnectionTracker_LimitsEachTeamSeparately()
    {
        var tracker = new KoHProxyConnectionTracker();
        var container = Guid.NewGuid();

        var leases = Enumerable.Range(0, KoHProxyConnectionTracker.PerTeamLimit)
            .Select(_ => tracker.TryAcquire(container, 1))
            .ToList();

        Assert.All(leases, Assert.NotNull);
        Assert.Null(tracker.TryAcquire(container, 1));
        Assert.NotNull(tracker.TryAcquire(container, 2)); // another team is unaffected

        leases[0]!.Dispose();
        leases[0]!.Dispose(); // double dispose releases once
        Assert.Equal(KoHProxyConnectionTracker.PerTeamLimit - 1, tracker.Count(container, 1));
        Assert.NotNull(tracker.TryAcquire(container, 1));
    }

    [Fact]
    public async Task Notifier_WakesWaitersAndCountsSubscribers()
    {
        var cache = new CacheHelper(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            new MemoryCache(new MemoryCacheOptions()),
            Channel.CreateUnbounded<CacheRequest>().Writer);
        var notifier = new KoHEligibilityNotifier(cache, NullLogger<KoHEligibilityNotifier>.Instance);
        var session = Guid.NewGuid();

        var change = notifier.NextChange(7);
        var other = notifier.NextChange(8);
        Assert.False(change.IsCompleted);

        await notifier.NotifyChangedAsync(7);

        Assert.True(change.IsCompleted);
        Assert.False(other.IsCompleted); // other games are not woken
        Assert.False(notifier.NextChange(7).IsCompleted); // a fresh signal for the next change

        using (notifier.Subscribe(session))
        using (notifier.Subscribe(session))
            Assert.Equal(2, notifier.GetSubscriberCount(session));

        Assert.Equal(0, notifier.GetSubscriberCount(session));

        notifier.RecordReporterVersion(session, "abc");
        Assert.Equal("abc", notifier.GetReporterSync(session)?.Version);

        // WaitAsync returns on timeout without throwing
        await KoHEligibilityNotifier.WaitAsync(notifier.NextChange(9), TimeSpan.FromMilliseconds(10),
            CancellationToken.None);
    }
}
