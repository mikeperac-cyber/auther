using System.Text.Json;
using System.Text.Json.Serialization;
using Auther.Contracts;
using Microsoft.Data.Sqlite;

namespace Auther.Core.Storage;

public sealed record LearnedCorrection(string Misheard, string Corrected, int HitCount, DateTimeOffset UpdatedAt);
public sealed record DictationArchiveEntry(string Id, string RawText, string CleanedText, string AppName, DateTimeOffset CreatedAt);

/// <summary>
/// Local SQLite store for profiles, self-learning dictation vocabulary &amp; archive,
/// OneBrain standing memory, MCP servers/allowlists, and durable resumable agent jobs/approvals.
/// Every read tolerates a single corrupt row (skipped instead of failing the whole table) and
/// every stored enum is a name, so adding enum members never remaps existing rows.
/// </summary>
public sealed class AutherDatabase : IDisposable
{
    /// <summary>Bumped whenever the schema or a stored-JSON format changes; <see cref="InitializeSchema"/> migrates older databases.</summary>
    public const int SchemaVersion = 1;

    /// <summary>
    /// Jobs waiting longer than this for an approval are failed. A week (rather than minutes) keeps
    /// the documented durable-checkpoint behaviour: stepping away must not silently discard a job.
    /// </summary>
    public static TimeSpan ApprovalTtl { get; set; } = TimeSpan.FromDays(7);

    private const string ActiveProfileKey = "config:active_profile";

    private static readonly JsonSerializerOptions Json = new()
    {
        // Enums as names (numeric ordinals from older rows still parse).
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _connectionString;

    public AutherDatabase(string? dbPath = null)
    {
        var path = dbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Auther",
            "auther.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString();
        InitializeSchema();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    /// <summary>Deserializes one stored row; a corrupt or legacy row is skipped rather than failing the whole table.</summary>
    private static T? TryReadRow<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static string ToJson<T>(T value) => JsonSerializer.Serialize(value, Json);

    private void InitializeSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS provider_profiles (
                id TEXT PRIMARY KEY,
                json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS dictation_vocabulary (
                misheard TEXT PRIMARY KEY COLLATE NOCASE,
                corrected TEXT NOT NULL,
                hit_count INTEGER NOT NULL DEFAULT 1,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS dictation_archive (
                id TEXT PRIMARY KEY,
                raw_text TEXT NOT NULL,
                cleaned_text TEXT NOT NULL,
                app_name TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS standing_memory (
                key TEXT PRIMARY KEY,
                content TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS mcp_servers (
                id TEXT PRIMARY KEY,
                json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS mcp_tool_allowlist (
                server_id TEXT NOT NULL,
                tool_name TEXT NOT NULL,
                allowed INTEGER NOT NULL,
                PRIMARY KEY (server_id, tool_name)
            );
            CREATE TABLE IF NOT EXISTS agent_jobs (
                job_id TEXT PRIMARY KEY,
                status TEXT NOT NULL,
                json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS pending_approvals (
                approval_id TEXT PRIMARY KEY,
                job_id TEXT,
                json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS agent_routines (
                routine_id TEXT PRIMARY KEY,
                json TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        // Schema versioning: a fresh database starts at the current version; an older one is migrated here.
        cmd.CommandText = "PRAGMA user_version";
        var current = Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        if (current < SchemaVersion)
        {
            // Version 1 is the initial schema above; future format changes add migration steps before this line.
            cmd.CommandText = $"PRAGMA user_version = {SchemaVersion}";
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveProfile(ProviderProfile profile)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO provider_profiles (id, json) VALUES ($id, $json)";
        cmd.Parameters.AddWithValue("$id", profile.Id);
        cmd.Parameters.AddWithValue("$json", ToJson(profile));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Profiles in creation order (rowid), so the fallback profile is stable across restarts.</summary>
    public IReadOnlyList<ProviderProfile> LoadProfiles()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM provider_profiles ORDER BY rowid";
        using var reader = cmd.ExecuteReader();
        var list = new List<ProviderProfile>();
        while (reader.Read())
        {
            if (TryReadRow<ProviderProfile>(reader.GetString(0)) is { } p) list.Add(p);
        }
        return list;
    }

    /// <summary>Remembers which profile the user activated so the app comes back on the same model and key after a restart.</summary>
    public void SaveActiveProfileId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        SaveMemory(ActiveProfileKey, id.Trim());
    }

    public string? LoadActiveProfileId()
    {
        if (LoadAllMemory().TryGetValue(ActiveProfileKey, out var id) && !string.IsNullOrWhiteSpace(id)) return id.Trim();
        return null;
    }

    public void DeleteProfile(string id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM provider_profiles WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void UpsertCorrection(string misheard, string corrected)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO dictation_vocabulary (misheard, corrected, hit_count, updated_at)
            VALUES ($m, $c, 1, $ts)
            ON CONFLICT(misheard) DO UPDATE SET
                corrected = excluded.corrected,
                hit_count = dictation_vocabulary.hit_count + 1,
                updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$m", misheard.Trim());
        cmd.Parameters.AddWithValue("$c", corrected.Trim());
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<LearnedCorrection> LoadCorrections()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT misheard, corrected, hit_count, updated_at FROM dictation_vocabulary ORDER BY hit_count DESC";
        using var reader = cmd.ExecuteReader();
        var list = new List<LearnedCorrection>();
        while (reader.Read())
        {
            try
            {
                list.Add(new LearnedCorrection(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    DateTimeOffset.Parse(reader.GetString(3))));
            }
            catch { /* one malformed row must not hide the rest of the vocabulary */ }
        }
        return list;
    }

    public void SaveDictationEntry(DictationArchiveEntry entry)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO dictation_archive (id, raw_text, cleaned_text, app_name, created_at)
            VALUES ($id, $raw, $clean, $app, $ts)
            """;
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$raw", entry.RawText);
        cmd.Parameters.AddWithValue("$clean", entry.CleanedText);
        cmd.Parameters.AddWithValue("$app", entry.AppName);
        cmd.Parameters.AddWithValue("$ts", entry.CreatedAt.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<DictationArchiveEntry> SearchDictationArchive(string query = "", int limit = 50)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(query)
            ? "SELECT id, raw_text, cleaned_text, app_name, created_at FROM dictation_archive ORDER BY created_at DESC LIMIT $lim"
            : "SELECT id, raw_text, cleaned_text, app_name, created_at FROM dictation_archive WHERE cleaned_text LIKE $q OR raw_text LIKE $q ORDER BY created_at DESC LIMIT $lim";
        if (!string.IsNullOrWhiteSpace(query))
            cmd.Parameters.AddWithValue("$q", $"%{query.Trim()}%");
        cmd.Parameters.AddWithValue("$lim", limit);
        using var reader = cmd.ExecuteReader();
        var list = new List<DictationArchiveEntry>();
        while (reader.Read())
        {
            try
            {
                list.Add(new DictationArchiveEntry(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    DateTimeOffset.Parse(reader.GetString(4))));
            }
            catch { /* skip malformed rows */ }
        }
        return list;
    }

    public void SaveMemory(string key, string content)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO standing_memory (key, content, updated_at) VALUES ($k, $c, $ts)";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$c", content);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyDictionary<string, string> LoadAllMemory()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key, content FROM standing_memory ORDER BY updated_at DESC";
        using var reader = cmd.ExecuteReader();
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            if (!reader.IsDBNull(0) && !reader.IsDBNull(1)) dict[reader.GetString(0)] = reader.GetString(1);
        }
        return dict;
    }

    public void SaveAgentTemplate(AgentTemplate template) =>
        SaveMemory($"template:{template.Id}", ToJson(template));

    public IReadOnlyList<AgentTemplate> LoadAgentTemplates()
    {
        var list = new List<AgentTemplate>();
        foreach (var (key, json) in LoadAllMemory())
        {
            if (!key.StartsWith("template:", StringComparison.Ordinal)) continue;
            if (TryReadRow<AgentTemplate>(json) is { } t) list.Add(t);
        }
        return list.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void DeleteAgentTemplate(string id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM standing_memory WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", $"template:{id}");
        cmd.ExecuteNonQuery();
    }

    private const string RecentPromptsKey = "recent:prompts";

    /// <summary>Keeps the user's 30 newest prompts (200 chars each), newest first, for daily suggestions.</summary>
    public void AppendRecentPrompt(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return;
        var trimmed = prompt.Trim();
        var list = LoadRecentPrompts().Prepend(trimmed.Length > 200 ? trimmed[..200] : trimmed).Take(30).ToList();
        SaveMemory(RecentPromptsKey, ToJson(list));
    }

    public IReadOnlyList<string> LoadRecentPrompts()
    {
        if (!LoadAllMemory().TryGetValue(RecentPromptsKey, out var json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch { return []; }
    }

    public void SaveAudioConfig(AudioConfig config) =>
        SaveMemory("config:audio", ToJson(config));

    public AudioConfig LoadAudioConfig()
    {
        var mem = LoadAllMemory();
        if (mem.TryGetValue("config:audio", out var json))
        {
            if (TryReadRow<AudioConfig>(json) is { } parsed) return parsed;
        }
        return new AudioConfig();
    }

    public void SaveAppPreferences(AppPreferences prefs) =>
        SaveMemory("config:prefs", ToJson(prefs));

    public AppPreferences LoadAppPreferences()
    {
        var mem = LoadAllMemory();
        if (mem.TryGetValue("config:prefs", out var json))
        {
            if (TryReadRow<AppPreferences>(json) is { } parsed) return parsed;
        }
        return new AppPreferences();
    }

    public void SaveMcpServer(McpServerConfig cfg)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO mcp_servers (id, json) VALUES ($id, $json)";
        cmd.Parameters.AddWithValue("$id", cfg.Id);
        cmd.Parameters.AddWithValue("$json", ToJson(cfg));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<McpServerConfig> LoadMcpServers()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM mcp_servers";
        using var reader = cmd.ExecuteReader();
        var list = new List<McpServerConfig>();
        while (reader.Read())
        {
            if (TryReadRow<McpServerConfig>(reader.GetString(0)) is { } c) list.Add(c);
        }
        return list;
    }

    public void SetMcpToolAllowlist(string serverId, string toolName, bool allowed)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO mcp_tool_allowlist (server_id, tool_name, allowed) VALUES ($s, $t, $a)";
        cmd.Parameters.AddWithValue("$s", serverId);
        cmd.Parameters.AddWithValue("$t", toolName);
        cmd.Parameters.AddWithValue("$a", allowed ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public bool IsMcpToolAllowlisted(string serverId, string toolName)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT allowed FROM mcp_tool_allowlist WHERE server_id = $s AND tool_name = $t";
        cmd.Parameters.AddWithValue("$s", serverId);
        cmd.Parameters.AddWithValue("$t", toolName);
        var val = cmd.ExecuteScalar();
        return val is long l && l == 1;
    }

    public void SaveJob(AgentJobSnapshot job)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO agent_jobs (job_id, status, json, updated_at) VALUES ($id, $st, $json, $ts)";
        cmd.Parameters.AddWithValue("$id", job.JobId);
        cmd.Parameters.AddWithValue("$st", job.Status.ToString());
        cmd.Parameters.AddWithValue("$json", ToJson(job));
        cmd.Parameters.AddWithValue("$ts", job.UpdatedAt.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AgentJobSnapshot> LoadJobs()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM agent_jobs ORDER BY updated_at DESC";
        using var reader = cmd.ExecuteReader();
        var list = new List<AgentJobSnapshot>();
        while (reader.Read())
        {
            if (TryReadRow<AgentJobSnapshot>(reader.GetString(0)) is { } j) list.Add(j);
        }
        return list;
    }

    /// <summary>
    /// Moves every job currently in <paramref name="status"/> to Failed with <paramref name="summary"/> and
    /// returns the updated snapshots. Used on startup so jobs a crash left Running cannot count forever
    /// toward the active-job limit.
    /// </summary>
    public IReadOnlyList<AgentJobSnapshot> FailJobsInStatus(AgentJobStatus status, string summary)
    {
        var updated = new List<AgentJobSnapshot>();
        foreach (var job in LoadJobs().Where(j => j.Status == status))
        {
            var failed = job with
            {
                Status = AgentJobStatus.Failed,
                PendingApprovalId = null,
                Summary = summary,
                ConversationStateJson = null,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            SaveJob(failed);
            updated.Add(failed);
        }
        return updated;
    }

    public void SavePendingApproval(ApprovalRequest req)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO pending_approvals (approval_id, job_id, json, created_at) VALUES ($id, $jid, $json, $ts)";
        cmd.Parameters.AddWithValue("$id", req.Id);
        cmd.Parameters.AddWithValue("$jid", (object?)req.JobId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$json", ToJson(req));
        cmd.Parameters.AddWithValue("$ts", (req.CreatedAt == default ? DateTimeOffset.UtcNow : req.CreatedAt).ToString("O"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Deletes one approval and returns the number of rows removed. Exactly 1 means this caller won the race against another approval surface.</summary>
    public int DeletePendingApproval(string approvalId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM pending_approvals WHERE approval_id = $id";
        cmd.Parameters.AddWithValue("$id", approvalId);
        return cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ApprovalRequest> LoadPendingApprovals()
    {
        ExpireStaleApprovals();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM pending_approvals ORDER BY created_at ASC";
        using var reader = cmd.ExecuteReader();
        var list = new List<ApprovalRequest>();
        while (reader.Read())
        {
            if (TryReadRow<ApprovalRequest>(reader.GetString(0)) is { } r) list.Add(r);
        }
        return list;
    }

    /// <summary>
    /// Deletes approval requests older than <see cref="ApprovalTtl"/> and fails any job
    /// still WaitingForApproval whose approval row no longer exists.
    /// </summary>
    private void ExpireStaleApprovals()
    {
        var cutoff = DateTimeOffset.UtcNow.Subtract(ApprovalTtl).ToString("O");
        using var conn = Open();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM pending_approvals WHERE created_at < $cutoff";
            cmd.Parameters.AddWithValue("$cutoff", cutoff);
            cmd.ExecuteNonQuery();
        }

        var staleJobs = new List<AgentJobSnapshot>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT json FROM agent_jobs WHERE status = 'WaitingForApproval'";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (TryReadRow<AgentJobSnapshot>(reader.GetString(0)) is { } j && j.PendingApprovalId is not null) staleJobs.Add(j);
            }
        }

        foreach (var job in staleJobs)
        {
            bool approvalExists;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM pending_approvals WHERE approval_id = $id";
                cmd.Parameters.AddWithValue("$id", job.PendingApprovalId);
                approvalExists = Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
            }
            if (approvalExists) continue;

            var updated = job with
            {
                Status = AgentJobStatus.Failed,
                PendingApprovalId = null,
                Summary = $"Approval was not decided within {ApprovalTtl.TotalHours:F0} hours and expired.",
                ConversationStateJson = null,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE agent_jobs SET status = $st, json = $json, updated_at = $ts WHERE job_id = $id";
            upd.Parameters.AddWithValue("$st", updated.Status.ToString());
            upd.Parameters.AddWithValue("$json", ToJson(updated));
            upd.Parameters.AddWithValue("$ts", updated.UpdatedAt.ToString("O"));
            upd.Parameters.AddWithValue("$id", updated.JobId);
            upd.ExecuteNonQuery();
        }
    }

    public void SaveRoutine(AgentRoutine routine)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO agent_routines (routine_id, json) VALUES ($id, $json)";
        cmd.Parameters.AddWithValue("$id", routine.RoutineId);
        cmd.Parameters.AddWithValue("$json", ToJson(routine));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AgentRoutine> LoadRoutines()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM agent_routines";
        using var reader = cmd.ExecuteReader();
        var list = new List<AgentRoutine>();
        while (reader.Read())
        {
            if (TryReadRow<AgentRoutine>(reader.GetString(0)) is { } r) list.Add(r);
        }
        return list;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}