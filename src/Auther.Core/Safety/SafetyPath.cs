namespace Auther.Core.Safety;

/// <summary>
/// Resolves LLM-supplied relative file paths against a trusted root directory,
/// rejecting absolute paths, drive changes, and ".." traversal escapes.
/// </summary>
public static class SafetyPath
{
    public static bool TryResolveContained(string rootDir, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return false;

        string combined;
        try
        {
            // Path.Combine returns relativePath unchanged when it is rooted — reject those outright.
            if (Path.IsPathRooted(relativePath)) return false;
            combined = Path.Combine(rootDir, relativePath);
            fullPath = Path.GetFullPath(combined);
        }
        catch
        {
            return false;
        }

        var rootFull = Path.GetFullPath(rootDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = fullPath
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return candidate.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               candidate.StartsWith(rootFull + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
