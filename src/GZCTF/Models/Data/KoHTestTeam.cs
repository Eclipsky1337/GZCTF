using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Models.Data;

/// <summary>
/// One synthetic team participating in a KoH test session.
/// </summary>
[Index(nameof(SessionId), nameof(SyntheticParticipationId), IsUnique = true)]
[Index(nameof(TokenHash), IsUnique = true)]
public class KoHTestTeam
{
    [Key]
    public int Id { get; set; }

    [Required]
    public Guid SessionId { get; set; }

    public KoHTestSession Session { get; set; } = null!;

    /// <summary>
    /// Negative participation ID returned by verify-team
    /// </summary>
    [Required]
    public int SyntheticParticipationId { get; set; }

    [Required]
    [MaxLength(Limits.MaxTeamNameLength)]
    public string TeamName { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 hash of the temporary team token
    /// </summary>
    [Required]
    [MaxLength(Limits.FileHashLength)]
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>
    /// Data-protected temporary team token, shown to administrators
    /// </summary>
    [Required]
    public string ProtectedToken { get; set; } = string.Empty;
}
