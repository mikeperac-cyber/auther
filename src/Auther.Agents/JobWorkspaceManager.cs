using Auther.Contracts;

namespace Auther.Agents;

/// <summary>
/// Manages persistent per-job workspaces under %LOCALAPPDATA%\Auther\Jobs\<job-id>\
/// containing report.md, .auther/memory.md, tmp/, and output/ (deliverables only).
/// </summary>
public sealed class JobWorkspaceManager
{
    public string JobsRoot { get; }

    public JobWorkspaceManager(string? customRoot = null)
    {
        JobsRoot = customRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Auther",
            "Jobs");
        Directory.CreateDirectory(JobsRoot);
    }

    public string CreateWorkspace(string jobId, string title, string goal)
    {
        var dir = Path.Combine(JobsRoot, jobId);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, ".auther"));
        Directory.CreateDirectory(Path.Combine(dir, "tmp"));
        Directory.CreateDirectory(Path.Combine(dir, "output"));

        var memoryPath = Path.Combine(dir, ".auther", "memory.md");
        if (!File.Exists(memoryPath))
        {
            File.WriteAllText(memoryPath, $"""
                # {title}
                - Goal: {goal}
                - Created: {DateTimeOffset.UtcNow:O}
                - Deliverables: output/
                """);
        }

        var reportPath = Path.Combine(dir, "report.md");
        if (!File.Exists(reportPath))
        {
            File.WriteAllText(reportPath, $"# {title}\n\n**Goal:** {goal}\n\n## Log\n");
        }
        return dir;
    }

    public void AppendReport(string workspacePath, string markdownSection)
    {
        var reportPath = Path.Combine(workspacePath, "report.md");
        File.AppendAllText(reportPath, $"\n### {DateTimeOffset.UtcNow:u}\n{markdownSection}\n");
    }

    public void UpdateMemory(string workspacePath, string content)
    {
        var memoryPath = Path.Combine(workspacePath, ".auther", "memory.md");
        Directory.CreateDirectory(Path.GetDirectoryName(memoryPath)!);
        File.WriteAllText(memoryPath, content);
    }

    public IReadOnlyList<string> ListOutputFiles(string workspacePath)
    {
        var outDir = Path.Combine(workspacePath, "output");
        if (!Directory.Exists(outDir)) return [];
        return Directory.GetFiles(outDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(workspacePath, f))
            .ToList();
    }
}
