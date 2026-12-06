using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GZCTF.Models;
using GZCTF.Models.Request.Game;

namespace GZCTF.Services.KoH;

/// <summary>
/// Validates reporter payloads and produces the canonical raw representation
/// stored in KoHReport.RawResultsJson.
/// </summary>
public static class KoHReportReader
{
    public sealed record NormalizedReport(
        IReadOnlyList<KoHRawResult> Results,
        string ResultsJson,
        string ContentHash);

    public static bool TryNormalize(
        KoHResultType resultType,
        KoHSettlement settlement,
        string? roundId,
        IReadOnlyList<KoHGameReportItem>? items,
        bool isTest,
        out NormalizedReport? report)
    {
        report = null;

        if (!KoHScoring.IsValidRoundId(roundId) ||
            (settlement == KoHSettlement.Snapshot && roundId != "main") ||
            items is null ||
            items.Count > Limits.MaxKoHReportResults)
            return false;

        var results = new List<KoHRawResult>(items.Count);
        var participationIds = new HashSet<int>(items.Count);

        foreach (var item in items)
        {
            if (!IsValidParticipationId(item.ParticipationId, isTest) ||
                !participationIds.Add(item.ParticipationId))
                return false;

            if (resultType == KoHResultType.Rank)
            {
                if (item.Rank is not > 0 || item.Score is not null)
                    return false;

                results.Add(new KoHRawResult
                {
                    ParticipationId = item.ParticipationId,
                    Rank = item.Rank
                });
            }
            else
            {
                if (item.Score is not decimal score || item.Rank is not null ||
                    !KoHScoring.IsValidScore(score))
                    return false;

                results.Add(new KoHRawResult
                {
                    ParticipationId = item.ParticipationId,
                    Score = KoHScoring.Normalize(score)
                });
            }
        }

        results.Sort((a, b) => a.ParticipationId.CompareTo(b.ParticipationId));

        var json = JsonSerializer.Serialize(results, AppJsonSerializerContext.Default.ListKoHRawResult);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        report = new(results, json, hash);
        return true;
    }

    public static IReadOnlyList<KoHRawResult> Deserialize(string json) =>
        JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.ListKoHRawResult) ?? [];

    // Live reports must reference real (positive) participation IDs. Test reports may use
    // any non-zero ID because session teams are verified separately; the game SDK used by
    // challenge containers only accepts positive IDs, so synthetic test IDs are positive.
    private static bool IsValidParticipationId(int participationId, bool isTest) =>
        isTest ? participationId != 0 : participationId > 0;
}
