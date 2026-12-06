using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Models.Data;

/// <summary>
/// One settlement unit of a KoH Game run. A unit is created the first time a
/// roundId is accepted and keeps that round's effective revision history.
/// </summary>
[Index(nameof(SessionId), nameof(RoundId), IsUnique = true)]
[Index(nameof(SessionId), nameof(Sequence), IsUnique = true)]
[Index(nameof(ChallengeId), nameof(IsTest))]
public class KoHUnit
{
    [Key]
    public long Id { get; set; }

    /// <summary>
    /// Live state ID or test session ID
    /// </summary>
    [Required]
    public Guid SessionId { get; set; }

    /// <summary>
    /// Whether this unit belongs to a test session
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
    /// Round ID supplied by the backend
    /// </summary>
    [Required]
    [MaxLength(Limits.MaxKoHRoundIdLength)]
    public string RoundId { get; set; } = string.Empty;

    /// <summary>
    /// 1-based order in which the platform first saw this roundId
    /// </summary>
    [Required]
    public int Sequence { get; set; }

    public DateTimeOffset FirstAcceptedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset LastAcceptedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<KoHReport> Reports { get; set; } = [];
}
