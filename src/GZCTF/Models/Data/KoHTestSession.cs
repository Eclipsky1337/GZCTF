using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Models.Data;

/// <summary>
/// Ephemeral admin debugging session: one temporary game container plus a few
/// synthetic team tokens. Test reports never enter public scoreboards.
/// </summary>
[Index(nameof(ChallengeId))]
[Index(nameof(ReporterTokenHash), IsUnique = true)]
public class KoHTestSession
{
    /// <summary>
    /// Session ID, also used as the test report session ID
    /// </summary>
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public int ChallengeId { get; set; }

    public GameChallenge Challenge { get; set; } = null!;

    /// <summary>
    /// Result type frozen for this test session
    /// </summary>
    [Required]
    public KoHResultType ResultType { get; set; }

    /// <summary>
    /// Settlement mode frozen for this test session
    /// </summary>
    [Required]
    public KoHSettlement Settlement { get; set; }

    /// <summary>
    /// SHA-256 hash of the test reporter token
    /// </summary>
    [Required]
    [MaxLength(Limits.FileHashLength)]
    public string ReporterTokenHash { get; set; } = string.Empty;

    /// <summary>
    /// Data-protected test reporter token
    /// </summary>
    [Required]
    public string ProtectedReporterToken { get; set; } = string.Empty;

    /// <summary>
    /// Temporary game container
    /// </summary>
    public Guid? ContainerId { get; set; }

    public Container? Container { get; set; }

    /// <summary>
    /// Hash of the runtime specification used for this session
    /// </summary>
    [MaxLength(Limits.FileHashLength)]
    public string? SpecHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>
    /// When the test container, Secret and volume were cleaned up
    /// </summary>
    public DateTimeOffset? ResourcesDeletedAt { get; set; }

    public List<KoHTestTeam> Teams { get; set; } = [];

    [NotMapped]
    public bool IsActive => ClosedAt is null && DateTimeOffset.UtcNow < ExpiresAt;
}
