using GZCTF.Models.Request.Game;

namespace GZCTF.Models.Request.Edit;

public class KoHAdminStateModel
{
    public DateTimeOffset UpdateTimeUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool GameEnded { get; set; }

    public bool CanCleanupResources { get; set; }

    public List<KoHAdminChallengeModel> Challenges { get; set; } = [];

    public List<KoHTeamScoreRow> Teams { get; set; } = [];

    public List<KoHDivisionItem> Divisions { get; set; } = [];
}

public class KoHAdminChallengeModel
{
    public int ChallengeId { get; set; }

    public string Title { get; set; } = string.Empty;

    public bool IsEnabled { get; set; }

    public KoHResultType ResultType { get; set; }

    public KoHSettlement Settlement { get; set; }

    public decimal HighPoints { get; set; }

    public decimal LowPoints { get; set; }

    public decimal Decay { get; set; }

    public int? RankLimit { get; set; }

    public bool Normalize { get; set; }

    public decimal NormalizeTarget { get; set; } = 100m;

    public int ConfigVersion { get; set; }

    public DateTimeOffset? ReporterUpdatedAt { get; set; }

    /// <summary>
    /// Number of teams that may currently take part in the challenge
    /// </summary>
    public int EligibleCount { get; set; }

    /// <summary>
    /// Version of the current eligible-team list, as pushed on the event stream
    /// </summary>
    public string EligibilityVersion { get; set; } = string.Empty;

    /// <summary>
    /// Open event streams of the live backend
    /// </summary>
    public int EventSubscribers { get; set; }

    /// <summary>
    /// Eligibility version the live backend last reported working from
    /// </summary>
    public string? ReporterEligibilityVersion { get; set; }

    public DateTimeOffset? ReporterEligibilityAt { get; set; }

    /// <summary>
    /// The container can be restarted while the scoring window is open.
    /// </summary>
    public bool CanRestart { get; set; }

    /// <summary>
    /// The game can be reset (volume + live reports) once it is stopped.
    /// </summary>
    public bool CanReset { get; set; }

    public DateTimeOffset? ResourcesDeletedAt { get; set; }

    public string? ContainerEntry { get; set; }

    public bool ContainerRunning { get; set; }

    public KoHHealthStatus HealthStatus { get; set; } = KoHHealthStatus.Unknown;

    public DateTimeOffset? HealthCheckedAt { get; set; }

    public DateTimeOffset? LastReportAt { get; set; }

    public int ReportCount { get; set; }

    public KoHTestSessionModel? TestSession { get; set; }

    public DateTimeOffset? TestLastReportAt { get; set; }

    public int TestReportCount { get; set; }

    public List<KoHAdminUnitModel> Units { get; set; } = [];

    public List<KoHAdminUnitModel> TestUnits { get; set; } = [];
}

public class KoHAdminUnitModel
{
    public long UnitId { get; set; }

    public string RoundId { get; set; } = string.Empty;

    public int Sequence { get; set; }

    public int Revision { get; set; }

    public bool Effective { get; set; }

    public DateTimeOffset AcceptedAt { get; set; }

    public List<KoHAdminResultItem> Results { get; set; } = [];
}

public class KoHAdminResultItem
{
    public int ParticipationId { get; set; }

    public string? TeamName { get; set; }

    public int? Rank { get; set; }

    public decimal? Score { get; set; }

    /// <summary>
    /// Points after ineligible teams are removed (and ranks are compacted)
    /// </summary>
    public decimal Points { get; set; }

    /// <summary>
    /// The team is not eligible now, so this result is not counted
    /// </summary>
    public bool Ignored { get; set; }
}

public class KoHTestSessionModel
{
    public Guid SessionId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public string? ContainerEntry { get; set; }

    public List<KoHTestTeamModel> Teams { get; set; } = [];
}

public class KoHTestTeamModel
{
    public int ParticipationId { get; set; }

    public string TeamName { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;
}
