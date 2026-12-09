using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MemoryPack;

namespace GZCTF.Models.Request.Game;

[MemoryPackable]
public partial class KoHScoreboardModel
{
    public DateTimeOffset UpdateTimeUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Content fingerprint used as the ETag; not exposed to clients
    /// </summary>
    [JsonIgnore]
    public string Version { get; set; } = string.Empty;

    public List<KoHChallengeInfo> Challenges { get; set; } = [];

    public List<KoHTeamScoreRow> Teams { get; set; } = [];

    public List<KoHDivisionItem> Divisions { get; set; } = [];
}

[MemoryPackable]
public partial class KoHChallengeInfo
{
    [Required]
    public int ChallengeId { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    [Required]
    public ChallengeCategory Category { get; set; }

    [Required]
    public KoHResultType ResultType { get; set; }

    [Required]
    public KoHSettlement Settlement { get; set; }

    public bool Normalize { get; set; }

    public decimal NormalizeTarget { get; set; } = 100m;

    public DateTimeOffset? LastReportAt { get; set; }

    public string? LastUnit { get; set; }

    public int? LastUnitSequence { get; set; }
}

[MemoryPackable]
public partial class KoHTeamScoreRow
{
    [Required]
    public int Rank { get; set; }

    public int? DivisionRank { get; set; }

    [Required]
    public int TeamId { get; set; }

    [Required]
    public string TeamName { get; set; } = string.Empty;

    public int? DivisionId { get; set; }

    public string? Division { get; set; }

    public string? Avatar { get; set; }

    [Required]
    public decimal Total { get; set; }

    [Required]
    public decimal LastUnitDelta { get; set; }

    [Required]
    public List<KoHChallengeScore> Challenges { get; set; } = [];
}

[MemoryPackable]
public partial class KoHChallengeScore
{
    [Required]
    public int ChallengeId { get; set; }

    [Required]
    public decimal Points { get; set; }

    [Required]
    public decimal LastUnitDelta { get; set; }

    public DateTimeOffset? LastReportAt { get; set; }
}

[MemoryPackable]
public partial class KoHDivisionItem
{
    [Required]
    public int Id { get; set; }

    [Required]
    public string Name { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class KoHTimelineModel
{
    public DateTimeOffset UpdateTimeUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Content fingerprint used as the ETag; not exposed to clients
    /// </summary>
    [JsonIgnore]
    public string Version { get; set; } = string.Empty;

    [Required]
    public string Scope { get; set; } = "KoH";

    [Required]
    public List<KoHTimelineDivision> Divisions { get; set; } = [];
}

[MemoryPackable]
public partial class KoHTimelineDivision
{
    [Required]
    public int DivisionId { get; set; }

    [Required]
    public List<KoHTeamTimeline> Teams { get; set; } = [];
}

[MemoryPackable]
public partial class KoHTeamTimeline
{
    [Required]
    public int TeamId { get; set; }

    [Required]
    public string TeamName { get; set; } = string.Empty;

    public string? Division { get; set; }

    [Required]
    public List<KoHTimelinePoint> Items { get; set; } = [];
}

[MemoryPackable]
public partial class KoHTimelinePoint
{
    [Required]
    public DateTimeOffset Time { get; set; }

    [Required]
    public decimal Score { get; set; }
}

[MemoryPackable]
public partial class TotalScoreboardModel
{
    public DateTimeOffset UpdateTimeUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Content fingerprint used as the ETag; not exposed to clients
    /// </summary>
    [JsonIgnore]
    public string Version { get; set; } = string.Empty;

    public List<TotalTeamScoreRow> Teams { get; set; } = [];

    public List<KoHDivisionItem> Divisions { get; set; } = [];
}

[MemoryPackable]
public partial class TotalTeamScoreRow
{
    [Required]
    public int Rank { get; set; }

    public int? DivisionRank { get; set; }

    [Required]
    public int TeamId { get; set; }

    [Required]
    public string TeamName { get; set; } = string.Empty;

    public int? DivisionId { get; set; }

    public string? Division { get; set; }

    public string? Avatar { get; set; }

    [Required]
    public int JeopardyScore { get; set; }

    [Required]
    public decimal KoHScore { get; set; }

    [Required]
    public decimal Total { get; set; }
}

/// <summary>
/// KoH information attached to the normal challenge detail response.
/// </summary>
public class KoHChallengeDetailModel
{
    [Required]
    public string TeamToken { get; set; } = string.Empty;

    public string? Entry { get; set; }

    public decimal Score { get; set; }

    public decimal LastUnitDelta { get; set; }

    public DateTimeOffset? LastReportAt { get; set; }

    [Required]
    public KoHResultType ResultType { get; set; }

    [Required]
    public KoHSettlement Settlement { get; set; }
}
