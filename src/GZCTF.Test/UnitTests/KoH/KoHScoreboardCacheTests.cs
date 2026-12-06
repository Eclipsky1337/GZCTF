using GZCTF.Models.Request.Game;
using MemoryPack;
using Xunit;

namespace GZCTF.Test.UnitTests.KoH;

public class KoHScoreboardCacheTests
{
    [Fact]
    public void Version_RoundTripsThroughMemoryPack()
    {
        var model = new KoHScoreboardModel { Version = "abc123" };
        var bytes = MemoryPackSerializer.Serialize(model);
        var back = MemoryPackSerializer.Deserialize<KoHScoreboardModel>(bytes);
        Assert.Equal("abc123", back!.Version);

        var timeline = new KoHTimelineModel { Version = "def456" };
        var timelineBytes = MemoryPackSerializer.Serialize(timeline);
        var timelineBack = MemoryPackSerializer.Deserialize<KoHTimelineModel>(timelineBytes);
        Assert.Equal("def456", timelineBack!.Version);

        var total = new TotalScoreboardModel { Version = "ghi789" };
        var totalBytes = MemoryPackSerializer.Serialize(total);
        var totalBack = MemoryPackSerializer.Deserialize<TotalScoreboardModel>(totalBytes);
        Assert.Equal("ghi789", totalBack!.Version);
    }
}
