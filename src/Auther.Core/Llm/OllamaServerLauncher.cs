using System.Diagnostics;

namespace Auther.Core.Llm;

/// <summary>
/// Starts a locally installed Ollama daemon when the active local Ollama profile is unreachable.
/// Only loopback URLs are auto-started; remote/cloud endpoints are never touched.
/// </summary>
public static class OllamaServerLauncher
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient ProbeHttp = new() { Timeout = TimeSpan.FromSeconds(2) };
    private static DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;

    /// <summary>True when the URL points at this machine's Ollama (localhost/127.0.0.1/::1).</summary>
    public static bool IsLoopbackOllamaUrl(string baseUrl)
    {
        try
        {
            var host = new Uri(UniversalLlmRouter.GetOllamaOrigin(baseUrl)).Host.Trim('[', ']');
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || host.Equals("::1", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Finds ollama.exe from AUTHER_OLLAMA_EXE, the default per-user install, Program Files, or PATH.</summary>
    public static string? FindOllamaExecutable()
    {
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable("AUTHER_OLLAMA_EXE"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ollama", "ollama.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Ollama", "ollama.exe"),
        };

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim().Trim('"'), "ollama.exe")); }
            catch { }
        }

        foreach (var candidate in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    return candidate;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// If Ollama is not answering at <paramref name="baseUrl"/>, starts `ollama.exe serve` hidden and waits up to
    /// ~10 s for /api/tags to answer. Returns true when a server is reachable afterwards.
    /// </summary>
    public static async Task<bool> TryStartAsync(string baseUrl, Action<string>? trace = null, CancellationToken ct = default)
    {
        if (!IsLoopbackOllamaUrl(baseUrl)) return false;
        var origin = UniversalLlmRouter.GetOllamaOrigin(baseUrl);
        if (await IsRespondingAsync(origin, ct)) return true;

        var exe = FindOllamaExecutable();
        if (exe is null)
        {
            trace?.Invoke("ollama autostart: executable not found (set AUTHER_OLLAMA_EXE or install Ollama)");
            return false;
        }

        await Gate.WaitAsync(ct);
        try
        {
            if (await IsRespondingAsync(origin, ct)) return true;
            if (DateTimeOffset.UtcNow - _lastAttempt < TimeSpan.FromSeconds(15)) return false;
            _lastAttempt = DateTimeOffset.UtcNow;

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty,
            };
            psi.ArgumentList.Add("serve");
            var proc = Process.Start(psi);
            if (proc is null)
            {
                trace?.Invoke("ollama autostart: process did not start");
                return false;
            }

            // Drain both pipes so the daemon can never block on a full buffer.
            _ = Task.Run(async () => { try { await proc.StandardOutput.ReadToEndAsync(); } catch { } });
            _ = Task.Run(async () => { try { await proc.StandardError.ReadToEndAsync(); } catch { } });

            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(500, ct);
                if (await IsRespondingAsync(origin, ct))
                {
                    trace?.Invoke($"ollama autostart: started (pid {proc.Id})");
                    return true;
                }
                if (proc.HasExited) break;
            }
            trace?.Invoke("ollama autostart: server did not answer within 10s");
            return false;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            trace?.Invoke($"ollama autostart failed: {ex.Message}");
            return false;
        }
        finally { Gate.Release(); }
    }

    private static async Task<bool> IsRespondingAsync(string origin, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(1.5));
            using var resp = await ProbeHttp.GetAsync($"{origin}/api/tags", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
