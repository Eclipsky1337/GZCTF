using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Models.Data;

/// <summary>
/// One immutable revision of a settlement unit. Only raw rank/score values are
/// stored; points are derived from the current KoHGameState configuration.
/// </summary>
[Index(nameof(SessionId), nameof(UnitId), nameof(Revision), IsUnique = true)]
[Index(nameof(ChallengeId), nameof(IsTest), nameof(AcceptedAt))]
public class KoHReport
{
    [Key]
    public long Id { get; set; }

    /// <summary>
    /// Live state ID or test session ID
    /// </summary>
    [Required]
    public Guid SessionId { get; set; }

    /// <summary>
    /// Whether this report belongs to a test session
    /// </summary>
    [Required]
    public bool IsTest { get; set; }

    /// <summary>
    /// Challenge ID
    /// </summary>
    [Required]
    public int ChallengeId { get; set; }

    public GameChallenge Challenge { get; set; } = null!;

    /// <summary>
    /// Settlement unit this revision belongs to
    /// </summary>
    [Required]
    public long UnitId { get; set; }

    public KoHUnit Unit { get; set; } = null!;

    /// <summary>
    /// Revision number supplied by the backend
    /// </summary>
    [Required]
    public int Revision { get; set; }

    /// <summary>
    /// Result type captured when the report was accepted
    /// </summary>
    [Required]
    public KoHResultType ResultType { get; set; }

    /// <summary>
    /// Settlement mode captured when the report was accepted
    /// </summary>
    [Required]
    public KoHSettlement Settlement { get; set; }

    /// <summary>
    /// Canonical, participation-ordered raw results
    /// </summary>
    [Required]
    public string RawResultsJson { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 hash of the canonical raw results
    /// </summary>
    [Required]
    [MaxLength(Limits.FileHashLength)]
    public string ContentHash { get; set; } = string.Empty;

    public DateTimeOffset AcceptedAt { get; set; } = DateTimeOffset.UtcNow;
}
