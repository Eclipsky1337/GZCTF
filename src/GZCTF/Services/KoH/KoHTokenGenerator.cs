using System.Security.Cryptography;

namespace GZCTF.Services.KoH;

internal static class KoHTokenGenerator
{
    private const int RandomBytes = 32;

    public static string CreateReporterToken() => Create("kohr_");

    public static string CreateTestTeamToken() => Create("koht_");

    private static string Create(string prefix) =>
        $"{prefix}{Convert.ToBase64String(RandomNumberGenerator.GetBytes(RandomBytes))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_')}";
}
