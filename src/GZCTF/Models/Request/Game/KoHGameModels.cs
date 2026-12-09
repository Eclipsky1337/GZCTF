using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using GZCTF.Models;

namespace GZCTF.Models.Request.Game;

/// <summary>
/// Reporter request for verifying a team's participation token
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class KoHTeamVerificationRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(Limits.MaxKoHTeamTokenLength)]
    public string TeamToken { get; set; } = string.Empty;
}

/// <summary>
/// Reporter request for one complete settlement unit
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class KoHGameReportRequest : IValidatableObject
{
    [Range(1, int.MaxValue)]
    public int Revision { get; set; }

    [Required]
    public List<KoHGameReportItem>? Results { get; set; }

    /// <summary>
    /// Optional: the <c>version</c> of the last eligibility event the backend applied.
    /// Only used to show admins whether the game has caught up with a ban.
    /// </summary>
    [MaxLength(64)]
    public string? EligibilityVersion { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Results is { Count: > Limits.MaxKoHReportResults })
            yield return new ValidationResult(
                $"A settlement unit cannot contain more than {Limits.MaxKoHReportResults} results.",
                [nameof(Results)]);
    }
}

/// <summary>
/// One raw result supplied by the reporter
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class KoHGameReportItem
{
    /// <summary>
    /// Participation ID; negative values are only valid in test sessions
    /// </summary>
    public int ParticipationId { get; set; }

    public int? Rank { get; set; }

    public decimal? Score { get; set; }
}

/// <summary>
/// Canonical raw result stored in KoHReport.RawResultsJson
/// </summary>
public sealed class KoHRawResult
{
    public int ParticipationId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Rank { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Score { get; set; }
}

public record KoHTeamVerificationModel(int ParticipationId, int TeamId, string TeamName, int? DivisionId);

public record KoHGameReportResponse(string RoundId, int Revision, string Status);

public record KoHGameError(string Code, int? CurrentRevision = null);
