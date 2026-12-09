using System.ComponentModel.DataAnnotations;
using GZCTF.Extensions;

namespace GZCTF.Models.Request.Edit;

/// <summary>
/// Challenge update information (Edit)
/// </summary>
public class ChallengeUpdateModel
{
    /// <summary>
    /// Challenge title
    /// </summary>
    [MinLength(1, ErrorMessageResourceName = nameof(Resources.Program.Model_TitleTooShort),
        ErrorMessageResourceType = typeof(Resources.Program))]
    public string? Title { get; set; }

    /// <summary>
    /// Challenge content
    /// </summary>
    public string? Content { get; set; }

    /// <summary>
    /// Flag template, used to generate Flag based on Token and challenge/game information
    /// </summary>
    [MaxLength(Limits.MaxFlagTemplateLength, ErrorMessageResourceName = nameof(Resources.Program.Model_FlagTooLong),
        ErrorMessageResourceType = typeof(Resources.Program))]
    public string? FlagTemplate { get; set; }

    /// <summary>
    /// Challenge category
    /// </summary>
    public ChallengeCategory? Category { get; set; }

    /// <summary>
    /// Challenge hints
    /// </summary>
    public List<string>? Hints { get; set; }

    /// <summary>
    /// Is the challenge enabled
    /// </summary>
    public bool? IsEnabled { get; set; }

    /// <summary>
    /// Unified file name
    /// </summary>
    public string? FileName { get; set; }

    /// <summary>
    /// The deadline of the challenge, null means no deadline
    /// </summary>
    public DateTimeOffset? DeadlineUtc { get; set; }

    /// <summary>
    /// Maximum number of flag submissions allowed per team for this challenge (0 = no limit)
    /// </summary>
    [Range(0, 10000, ErrorMessageResourceName = nameof(Resources.Program.Model_OutOfRange),
        ErrorMessageResourceType = typeof(Resources.Program))]
    public int? SubmissionLimit { get; set; }

    /// <summary>
    /// Container image name and tag
    /// </summary>
    public string? ContainerImage { get; set; }

    /// <summary>
    /// Memory limit (MB)
    /// </summary>
    [Range(32, 1048576, ErrorMessageResourceName = nameof(Resources.Program.Model_OutOfRange),
        ErrorMessageResourceType = typeof(Resources.Program))]
    public int? MemoryLimit { get; set; }

    /// <summary>
    /// CPU limit (0.1 CPUs)
    /// </summary>
    [Range(1, 1024, ErrorMessageResourceName = nameof(Resources.Program.Model_OutOfRange),
        ErrorMessageResourceType = typeof(Resources.Program))]
    public int? CPUCount { get; set; }

    /// <summary>
    /// Storage limit (MB)
    /// </summary>
    [Range(0, 1048576, ErrorMessageResourceName = nameof(Resources.Program.Model_OutOfRange),
        ErrorMessageResourceType = typeof(Resources.Program))]
    public int? StorageLimit { get; set; }

    /// <summary>
    /// Container exposed port
    /// </summary>
    public int? ExposePort { get; set; }

    /// <summary>
    /// Container network mode
    /// </summary>
    public NetworkMode? NetworkMode { get; set; }

    /// <summary>
    /// KoH result type; locked after the first live report
    /// </summary>
    public KoHResultType? KoHResultType { get; set; }

    /// <summary>
    /// KoH settlement mode; locked after the first live report
    /// </summary>
    public KoHSettlement? KoHSettlement { get; set; }

    /// <summary>
    /// KoH points for rank 1
    /// </summary>
    [Range(typeof(decimal), "0", "1000000000")]
    public decimal? KoHHighPoints { get; set; }

    /// <summary>
    /// KoH lower bound of the rank decay curve
    /// </summary>
    [Range(typeof(decimal), "0", "1000000000")]
    public decimal? KoHLowPoints { get; set; }

    /// <summary>
    /// KoH rank decay factor
    /// </summary>
    [Range(typeof(decimal), "0", "1")]
    public decimal? KoHDecay { get; set; }

    /// <summary>
    /// Maximum scoring rank; zero clears the limit
    /// </summary>
    [Range(0, int.MaxValue)]
    public int? KoHRankLimit { get; set; }

    /// <summary>
    /// Whether to normalize the final challenge points so the top team scores KoHNormalizeTarget
    /// </summary>
    public bool? KoHNormalize { get; set; }

    /// <summary>
    /// Target points of the top team when normalization is enabled
    /// </summary>
    [Range(typeof(decimal), "0.0001", "1000000000")]
    public decimal? KoHNormalizeTarget { get; set; }

    internal bool HasKoHConfiguration =>
        KoHResultType is not null || KoHSettlement is not null || KoHHighPoints is not null ||
        KoHLowPoints is not null || KoHDecay is not null || KoHRankLimit is not null ||
        KoHNormalize is not null || KoHNormalizeTarget is not null;

    /// <summary>
    /// Is traffic capture enabled (disabled by default)
    /// </summary>
    public bool? EnableTrafficCapture { get; set; }

    /// <summary>
    /// Is blood bonus disabled (enable by default)
    /// </summary>
    public bool? DisableBloodBonus { get; set; }

    /// <summary>
    /// Initial score
    /// </summary>
    public int? OriginalScore { get; set; }

    /// <summary>
    /// Minimum score rate
    /// </summary>
    [Range(0, 1)]
    public double? MinScoreRate { get; set; }

    /// <summary>
    /// Difficulty coefficient
    /// </summary>
    public double? Difficulty { get; set; }

    /// <summary>
    /// Check if hints are updated
    /// </summary>
    /// <param name="originalHash">Original hash</param>
    /// <returns></returns>
    internal bool IsHintUpdated(int? originalHash) =>
        Hints is not null && Hints.GetSetHashCode() != originalHash;

    /// <summary>
    /// Check if the Flag template is valid
    /// </summary>
    /// <returns></returns>
    internal bool IsValidFlagTemplate() =>
        !string.IsNullOrWhiteSpace(FlagTemplate) && new DynamicFlagGenerator(FlagTemplate).IsValid();
}
