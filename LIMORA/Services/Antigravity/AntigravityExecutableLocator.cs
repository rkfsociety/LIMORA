namespace LIMORA.Services.Antigravity;

public static class AntigravityExecutableLocator
{
    public static string? Find()
    {
        var binary = OperatingSystem.IsWindows() ? "agy.exe" : "agy";

        foreach (var candidate in GetKnownCandidates(binary))
        {
            if (File.Exists(candidate)) return candidate;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(directory, binary);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static IEnumerable<string> GetKnownCandidates(string binary)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            yield return Path.Combine(localAppData, "agy", "bin", binary);
            yield return Path.Combine(localAppData, "agy", binary);
            yield return Path.Combine(localAppData, "Programs", "antigravity", binary);
            yield return Path.Combine(localAppData, "Programs", "antigravity", "resources", "bin", binary);
        }

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            yield return Path.Combine(userProfile, ".local", "bin", binary);
            yield return Path.Combine(userProfile, ".agy", "bin", binary);
        }
    }
}
