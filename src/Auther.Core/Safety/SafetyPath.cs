namespace Auther.Core.Safety;

/// <summary>
/// Resolves LLM-supplied relative file paths against a trusted root directory,
/// rejecting absolute paths, drive changes, ".." traversal escapes, and reparse points
/// (symlinks/junctions) that would redirect a write outside the root.
///</summary>
public static class SafetyPath
{
    /// <summary>Default workspace root (%LOCALAPPDATA%\Auther\Jobs); mirrors Auther.Agents.JobWorkspaceManager.</summary>
    public static string DefaultJobsRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Auther",
        "Jobs");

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

        // Follow junctions/symlinks on both sides so a link inside the workspace cannot point out of it.
        var rootFull = ResolveReparsePoints(Path.GetFullPath(rootDir));
        fullPath = ResolveReparsePoints(fullPath);
        return HasRootPrefix(fullPath, rootFull, allowEqual: false);
    }

    /// <summary>True when <paramref name="fullPath"/> is one of <paramref name="roots"/> or lies beneath one of them (after resolving reparse points).</summary>
    public static bool IsInsideAnyRoot(string fullPath, IEnumerable<string> roots)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string candidate;
        try { candidate = ResolveReparsePoints(Path.GetFullPath(fullPath)); }
        catch { return false; }

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string rootFull;
            try { rootFull = ResolveReparsePoints(Path.GetFullPath(root)); }
            catch { continue; }
            if (HasRootPrefix(candidate, rootFull, allowEqual: true)) return true;
        }
        return false;
    }

    private static bool HasRootPrefix(string candidate, string root, bool allowEqual)
    {
        var c = candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var r = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (allowEqual && c.Equals(r, StringComparison.OrdinalIgnoreCase)) return true;
        return c.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               c.StartsWith(r + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves any reparse point (symlink or junction) in the deepest existing part of the path, so
    /// containment checks compare real locations. Non-existing tail segments are kept as given.
    /// </summary>
    public static string ResolveReparsePoints(string fullPath)
    {
        try
        {
            // Keep the name of a leaf that is not an existing directory (a file or a missing folder);
            // everything above it is resolved.
            var tail = new List<string>();
            var current = fullPath;
            if (!Directory.Exists(current))
            {
                var trimmed = current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var leaf = Path.GetFileName(trimmed);
                if (leaf.Length > 0) tail.Insert(0, leaf);
                current = Path.GetDirectoryName(trimmed) ?? string.Empty;
            }
            while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
            {
                tail.Insert(0, Path.GetFileName(current));
                current = Path.GetDirectoryName(current);
            }
            if (string.IsNullOrEmpty(current)) return fullPath;

            // Walk the existing chain upwards; each reparse point found is replaced by its final
            // target and the remainder of the path is re-applied beneath it.
            for (var guard = 0; guard < 16; guard++)
            {
                var changed = false;
                for (var di = new DirectoryInfo(current); di is not null; di = di.Parent)
                {
                    if ((di.Attributes & FileAttributes.ReparsePoint) == 0) continue;
                    if (di.ResolveLinkTarget(returnFinalTarget: true) is not DirectoryInfo target) break;
                    var remainder = Path.GetRelativePath(di.FullName, current);
                    current = remainder == "."
                        ? target.FullName
                        : Path.GetFullPath(Path.Combine(target.FullName, remainder));
                    changed = true;
                    break;
                }
                if (!changed) break;
            }

            var resolved = current;
            foreach (var part in tail) resolved = Path.Combine(resolved, part);
            resolved = Path.GetFullPath(resolved);

            // A symlinked FILE leaf is not a DirectoryInfo, so the walk above never sees it. Follow the
            // file link (and chains) so containment compares the real target path and cannot be escaped
            // by planting a symlink (even a dangling one) inside the workspace that points outside it.
            for (var guard = 0; guard < 16; guard++)
            {
                // LinkTarget reads the reparse data itself and works for a dangling link too, where
                // File.Exists is false. Null means this is not a link (or it cannot be read).
                string? linkTarget;
                try { linkTarget = new FileInfo(resolved).LinkTarget; }
                catch { break; }
                if (linkTarget is null) break;
                try
                {
                    resolved = Path.GetFullPath(Path.IsPathRooted(linkTarget)
                        ? linkTarget
                        : Path.Combine(Path.GetDirectoryName(resolved) ?? string.Empty, linkTarget));
                }
                catch { return string.Empty; }
            }
            return resolved;
        }
        catch
        {
            // Fail closed: a path we cannot resolve must never pass a containment check.
            return string.Empty;
        }
    }
}
