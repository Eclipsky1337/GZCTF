using System.Text.RegularExpressions;

namespace GZCTF.Services.KoH;

/// <summary>
/// Pure King of the Hill scoring rules. No database or container dependencies.
/// </summary>
public static partial class KoHScoring
{
    public const int Precision = 4;
    public const decimal MaxAbsolutePoints = 1_000_000_000m;
    public const decimal MaxAbsoluteTotal = 1_000_000_000_000m;

    public static bool IsValidRoundId(string? roundId) =>
        roundId is not null && RoundIdRegex().IsMatch(roundId);

    public static bool HasValidPrecision(decimal value) =>
        value == decimal.Round(value, Precision, MidpointRounding.AwayFromZero);

    public static bool IsValidScore(decimal value) =>
        Math.Abs(value) <= MaxAbsolutePoints && HasValidPrecision(value);

    public static bool IsValidConfiguration(decimal high, decimal low, decimal decay, int? rankLimit) =>
        high >= low && low >= 0 && high <= MaxAbsolutePoints &&
        decay is >= 0 and <= 1 && (rankLimit is null or > 0) &&
        HasValidPrecision(high) && HasValidPrecision(low) && HasValidPrecision(decay);

    public static bool IsValidNormalizationTarget(decimal target) =>
        target > 0 && target <= MaxAbsolutePoints && HasValidPrecision(target);

    public static decimal Normalize(decimal value) =>
        value == 0 ? 0.0000m : decimal.Round(value, Precision, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Normalized points are displayed as whole points.
    /// </summary>
    public static decimal RoundNormalized(decimal value) =>
        decimal.Round(value, 0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Rank awards are always whole points; fractional results are rounded half away from zero.
    /// </summary>
    public static decimal RoundRankPoints(decimal value) =>
        decimal.Round(value, 0, MidpointRounding.AwayFromZero);

    public static decimal CalculateRankPoints(int rank, decimal high, decimal low, decimal decay, int? rankLimit)
    {
        if (rank <= 0)
            throw new ArgumentOutOfRangeException(nameof(rank));

        if (rankLimit is int limit && rank > limit)
            return 0m;

        var points = rank == 1
            ? high
            : low + (high - low) * DecimalPow(decay, rank - 1);

        return RoundRankPoints(points);
    }

    private static decimal DecimalPow(decimal value, int exponent)
    {
        decimal result = 1;
        var power = (uint)exponent;

        while (power > 0)
        {
            if ((power & 1) != 0)
                result *= value;

            power >>= 1;
            if (power > 0)
                value *= value;
        }

        return result;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoundIdRegex();
}
