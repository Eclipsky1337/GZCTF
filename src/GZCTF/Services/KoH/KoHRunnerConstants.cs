namespace GZCTF.Services.KoH;

internal static class KoHRunnerConstants
{
    public const string RoleLabel = "gzctf.role";
    public const string GameRole = "koh-game";
    public const string TestRole = "koh-test";
    public const string GameDataPath = "/koh/data";
    public const string GameReporterSecretKey = "reporter-token";

    public static string GameContainerName(int challengeId) => $"koh-game-{challengeId}";

    public static string TestContainerName(Guid sessionId) => $"koh-test-{sessionId:N}";

    public static string GameSecretName(int challengeId) => $"koh-game-reporter-{challengeId}";

    public static string TestSecretName(Guid sessionId) => $"koh-test-reporter-{sessionId:N}";

    public static string GameVolumeName(int challengeId) => $"koh-game-data-{challengeId}";

    public static string TestVolumeName(Guid sessionId) => $"koh-test-data-{sessionId:N}";
}
