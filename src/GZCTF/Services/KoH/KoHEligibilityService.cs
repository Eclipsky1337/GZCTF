using GZCTF.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Services.KoH;

public sealed record KoHEligibleTeam(int ParticipationId, int TeamId, string TeamName, int? DivisionId);

/// <summary>
/// The single definition of "may take part in a KoH challenge": the participation
/// is accepted and its division may view the challenge. Used by verify-team,
/// scoring, the event stream and the proxy, so they can never disagree.
/// </summary>
public sealed class KoHEligibilityService(AppDbContext db)
{
    /// <summary>
    /// Eligible participation IDs of every requested challenge of a game.
    /// </summary>
    public async Task<Dictionary<int, HashSet<int>>> GetEligibleAsync(int gameId,
        IReadOnlyCollection<int> challengeIds, CancellationToken token = default)
    {
        var result = challengeIds.Distinct().ToDictionary(id => id, _ => new HashSet<int>());
        if (result.Count == 0)
            return result;

        var participations = await db.Participations.AsNoTracking()
            .Where(p => p.GameId == gameId && p.Status == ParticipationStatus.Accepted)
            .Select(p => new { p.Id, p.DivisionId })
            .ToListAsync(token);

        var permissions = await LoadPermissionsAsync(gameId, result.Keys, token);

        foreach (var participation in participations)
            foreach (var (challengeId, eligible) in result)
                if (permissions.CanView(participation.DivisionId, challengeId))
                    eligible.Add(participation.Id);

        return result;
    }

    public async Task<HashSet<int>> GetEligibleAsync(int gameId, int challengeId,
        CancellationToken token = default) =>
        (await GetEligibleAsync(gameId, [challengeId], token))[challengeId];

    /// <summary>
    /// Resolves a team token to an eligible team, or null when the token is unknown
    /// or the team may not take part in the challenge.
    /// </summary>
    public async Task<KoHEligibleTeam?> ResolveTeamAsync(int gameId, int challengeId, string? teamToken,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(teamToken))
            return null;

        var team = await db.Participations.AsNoTracking()
            .Where(p => p.GameId == gameId && p.Token == teamToken &&
                        p.Status == ParticipationStatus.Accepted)
            .Select(p => new KoHEligibleTeam(p.Id, p.TeamId, p.Team.Name, p.DivisionId))
            .FirstOrDefaultAsync(token);

        if (team is null)
            return null;

        var permissions = await LoadPermissionsAsync(gameId, [challengeId], token);
        return permissions.CanView(team.DivisionId, challengeId) ? team : null;
    }

    /// <summary>
    /// Whether one participation is still eligible for a challenge.
    /// </summary>
    public async Task<bool> IsEligibleAsync(int gameId, int challengeId, int participationId,
        CancellationToken token = default)
    {
        var participation = await db.Participations.AsNoTracking()
            .Where(p => p.Id == participationId && p.GameId == gameId &&
                        p.Status == ParticipationStatus.Accepted)
            .Select(p => new { p.DivisionId })
            .FirstOrDefaultAsync(token);

        if (participation is null)
            return false;

        var permissions = await LoadPermissionsAsync(gameId, [challengeId], token);
        return permissions.CanView(participation.DivisionId, challengeId);
    }

    private async Task<PermissionTable> LoadPermissionsAsync(int gameId, IEnumerable<int> challengeIds,
        CancellationToken token)
    {
        var ids = challengeIds.ToArray();

        var divisions = await db.Divisions.AsNoTracking()
            .Where(d => d.GameId == gameId)
            .Select(d => new
            {
                d.Id,
                d.DefaultPermissions,
                Configs = d.ChallengeConfigs
                    .Where(c => ids.Contains(c.ChallengeId))
                    .Select(c => new { c.ChallengeId, c.Permissions })
                    .ToList()
            })
            .ToListAsync(token);

        return new(divisions.ToDictionary(
            d => d.Id,
            d => (d.DefaultPermissions, d.Configs.ToDictionary(c => c.ChallengeId, c => c.Permissions))));
    }

    /// <summary>
    /// Mirrors <c>DivisionRepository.GetPermission</c>: no division, or an unknown
    /// one, grants everything; a per-challenge config overrides the division default.
    /// </summary>
    private sealed class PermissionTable(
        Dictionary<int, (GamePermission Default, Dictionary<int, GamePermission> Configs)> divisions)
    {
        public bool CanView(int? divisionId, int challengeId)
        {
            if (divisionId is not int id || !divisions.TryGetValue(id, out var division))
                return true;

            var permission = division.Configs.TryGetValue(challengeId, out var config)
                ? config
                : division.Default;

            return permission.HasFlag(GamePermission.ViewChallenge);
        }
    }
}
