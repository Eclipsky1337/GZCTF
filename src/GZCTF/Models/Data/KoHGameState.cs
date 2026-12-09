using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Models.Data;

/// <summary>
/// Runtime and scoring state of one King of the Hill Game challenge.
/// There is exactly one state per challenge; scoring rules are edited in place.
/// </summary>
[Index(nameof(ChallengeId), IsUnique = true)]
[Index(nameof(ReporterTokenHash), IsUnique = true)]
public class KoHGameState
{
    /// <summary>
    /// State ID, also used as the live report session ID
    /// </summary>
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Challenge ID
    /// </summary>
    [Required]
    public int ChallengeId { get; set; }

    public GameChallenge Challenge { get; set; } = null!;

    /// <summary>
    /// How the backend reports results: rank or score
    /// </summary>
    [Required]
    public KoHResultType ResultType { get; set; } = KoHResultType.Rank;

    /// <summary>
    /// How reported units are settled: latest snapshot or sum of rounds
    /// </summary>
    [Required]
    public KoHSettlement Settlement { get; set; } = KoHSettlement.RoundSum;

    /// <summary>
    /// Points of rank 1
    /// </summary>
    [Required]
    public decimal HighPoints { get; set; } = 100m;

    /// <summary>
    /// Lower bound of the rank decay curve
    /// </summary>
    [Required]
    public decimal LowPoints { get; set; }

    /// <summary>
    /// Rank decay factor, 0..1
    /// </summary>
    [Required]
    public decimal Decay { get; set; } = 0.8m;

    /// <summary>
    /// Ranks above this value score zero; null means no limit
    /// </summary>
    public int? RankLimit { get; set; }

    /// <summary>
    /// Whether to normalize the final challenge points so the top team scores NormalizeTarget
    /// </summary>
    [Required]
    public bool Normalize { get; set; }

    /// <summary>
    /// Target points of the top team when normalization is enabled
    /// </summary>
    [Required]
    public decimal NormalizeTarget { get; set; } = 100m;

    /// <summary>
    /// Incremented whenever the scoring configuration changes
    /// </summary>
    [Required]
    public int ConfigVersion { get; set; } = 1;

    /// <summary>
    /// SHA-256 hash of the reporter token
    /// </summary>
    [Required]
    [MaxLength(Limits.FileHashLength)]
    public string ReporterTokenHash { get; set; } = string.Empty;

    /// <summary>
    /// Data-protected reporter token, used for reinjection and admin display
    /// </summary>
    [Required]
    public string ProtectedReporterToken { get; set; } = string.Empty;

    public DateTimeOffset ReporterUpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ReporterRevokedAt { get; set; }

    /// <summary>
    /// The live game container, null while it is not running
    /// </summary>
    public Guid? ContainerId { get; set; }

    public Container? Container { get; set; }

    /// <summary>
    /// Hash of the runtime specification; a change triggers container recreation
    /// </summary>
    [MaxLength(Limits.FileHashLength)]
    public string? SpecHash { get; set; }

    /// <summary>
    /// Legacy retention marker; the engine no longer schedules automatic cleanup.
    /// </summary>
    public DateTimeOffset? ResourcesCleanupAfter { get; set; }

    /// <summary>
    /// When an administrator cleaned up the volume/Secret. While set, the game
    /// cannot be reopened until the live reports are reset.
    /// </summary>
    public DateTimeOffset? ResourcesDeletedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    [NotMapped]
    public bool IsReporterActive => ReporterRevokedAt is null;
}
