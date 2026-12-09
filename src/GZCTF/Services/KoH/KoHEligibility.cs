using System.Security.Cryptography;
using System.Text;
using GZCTF.Models.Request.Game;

namespace GZCTF.Services.KoH;

/// <summary>
/// Pure eligibility rules shared by scoring, the event stream and the proxy.
/// <para>
/// Reports are stored as the backend sent them. Teams that are not eligible
/// (not accepted, or whose division cannot view the challenge) are dropped when
/// the board is read, so a ban or an unban applies to every past and future
/// report at once and never needs the backend to cooperate.
/// </para>
/// </summary>
public static class KoHEligibility
{
    /// <summary>
    /// Stable version of an eligible set: the same set always yields the same
    /// version, across restarts and instances, so it needs no storage.
    /// </summary>
    public static string ComputeVersion(IEnumerable<int> participationIds)
    {
        var raw = string.Join(',', participationIds.Distinct().Order());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
    }

    /// <summary>
    /// Drops results of ineligible teams. For rank reports the remaining teams
    /// are re-ranked with standard competition ranking (ties are kept), so an
    /// ineligible team never occupies a rank that an eligible team would get.
    /// Returns the input list unchanged when every team is eligible.
    /// </summary>
    public static IReadOnlyList<KoHRawResult> Filter(IReadOnlyList<KoHRawResult> results,
        IReadOnlySet<int> eligible, KoHResultType resultType)
    {
        if (results.All(r => eligible.Contains(r.ParticipationId)))
            return results;

        var kept = results.Where(r => eligible.Contains(r.ParticipationId)).ToList();

        if (resultType != KoHResultType.Rank)
            return kept;

        var ranks = kept
            .Where(r => r.Rank is > 0)
            .Select(r => r.Rank!.Value)
            .Order()
            .ToArray();

        return kept.Select(r => r.Rank is int rank and > 0
                ? new KoHRawResult { ParticipationId = r.ParticipationId, Rank = 1 + CountLess(ranks, rank) }
                : r)
            .ToList();
    }

    /// <summary>
    /// Number of values strictly less than <paramref name="value"/> in a sorted array.
    /// </summary>
    private static int CountLess(int[] sorted, int value)
    {
        int low = 0, high = sorted.Length;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (sorted[mid] < value)
                low = mid + 1;
            else
                high = mid;
        }

        return low;
    }
}
