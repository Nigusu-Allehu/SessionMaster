using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace SessionMaster.Data;

/// <summary>
/// Reads the global session-store.db for indexed search and session metadata.
/// </summary>
public class SessionStore
{
    private readonly ILogger<SessionStore> _logger;
    private readonly string _dbPath;

    public SessionStore(ILogger<SessionStore> logger)
    {
        _logger = logger;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var customSessionStatePath = Environment.GetEnvironmentVariable("COPILOT_SESSION_PATH");
        if (customSessionStatePath != null)
        {
            // COPILOT_SESSION_PATH points to the session-state directory;
            // session-store.db lives in its parent (the .copilot directory).
            var copilotDir = Path.GetDirectoryName(Path.GetFullPath(customSessionStatePath));
            _dbPath = Path.Combine(copilotDir!, "session-store.db");
        }
        else
        {
            _dbPath = Path.Combine(home, ".copilot", "session-store.db");
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath};Mode=ReadOnly");
        conn.Open();
        return conn;
    }

    private bool IsDbAvailable()
    {
        if (File.Exists(_dbPath)) return true;
        _logger.LogWarning("session-store.db not found at {Path}. Search and history features are unavailable until the Copilot CLI has been used at least once.", _dbPath);
        return false;
    }

    public List<SessionInfo> ListSessions(
        string? repository = null,
        string? branch = null,
        string? since = null,
        string sortBy = "updated",
        int take = 20)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        var sql = "SELECT id, cwd, repository, branch, summary, created_at, updated_at FROM sessions WHERE 1=1";
        var parameters = new List<SqliteParameter>();

        if (repository != null)
        {
            sql += " AND repository LIKE @repo";
            parameters.Add(new SqliteParameter("@repo", $"%{repository}%"));
        }
        if (branch != null)
        {
            sql += " AND branch LIKE @branch";
            parameters.Add(new SqliteParameter("@branch", $"%{branch}%"));
        }
        if (since != null && DateTime.TryParse(since, out var sinceDate))
        {
            sql += " AND updated_at >= @since";
            parameters.Add(new SqliteParameter("@since", sinceDate.ToString("O")));
        }

        sql += sortBy == "created" ? " ORDER BY created_at DESC" : " ORDER BY updated_at DESC";
        sql += " LIMIT @take";
        parameters.Add(new SqliteParameter("@take", take));

        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddRange(parameters.ToArray());

        var results = new List<SessionInfo>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new SessionInfo
            {
                Id = reader.GetString(0),
                Cwd = reader.IsDBNull(1) ? null : reader.GetString(1),
                Repository = reader.IsDBNull(2) ? null : reader.GetString(2),
                Branch = reader.IsDBNull(3) ? null : reader.GetString(3),
                Summary = reader.IsDBNull(4) ? null : reader.GetString(4),
                CreatedAt = reader.IsDBNull(5) ? null : DateTime.TryParse(reader.GetString(5), out var c) ? c : null,
                UpdatedAt = reader.IsDBNull(6) ? null : DateTime.TryParse(reader.GetString(6), out var u) ? u : null,
            });
        }
        return results;
    }

    public int GetTurnCount(string sessionId)
    {
        if (!IsDbAvailable()) return 0;
        try
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM turns WHERE session_id = @id";
            cmd.Parameters.AddWithValue("@id", sessionId);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch { return 0; }
    }

    public List<SearchResult> Search(string query, string scope = "all", int take = 10)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        var scopeFilter = scope switch
        {
            "messages" => " AND source_type = 'turn'",
            "checkpoints" => " AND source_type LIKE 'checkpoint%'",
            "files" => " AND source_type = 'checkpoint_files'",
            _ => ""
        };

        cmd.CommandText = $@"
            SELECT si.session_id, s.summary, snippet(search_index, 0, '>>>', '<<<', '...', 40) as snippet,
                   si.source_type, rank
            FROM search_index si
            LEFT JOIN sessions s ON si.session_id = s.id
            WHERE search_index MATCH @query {scopeFilter}
            ORDER BY rank
            LIMIT @take";
        cmd.Parameters.AddWithValue("@query", query);
        cmd.Parameters.AddWithValue("@take", take);

        var results = new List<SearchResult>();
        try
        {
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new SearchResult
                {
                    SessionId = reader.GetString(0),
                    Summary = reader.IsDBNull(1) ? null : reader.GetString(1),
                    Snippet = reader.IsDBNull(2) ? null : reader.GetString(2),
                    SourceType = reader.GetString(3),
                    Rank = reader.GetDouble(4)
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FTS5 search failed for query: {Query}", query);
        }
        return results;
    }

    public List<CheckpointInfo> GetCheckpoints(string sessionId)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT checkpoint_number, title, overview, history, work_done,
                   technical_details, important_files, next_steps
            FROM checkpoints WHERE session_id = @id
            ORDER BY checkpoint_number";
        cmd.Parameters.AddWithValue("@id", sessionId);

        var results = new List<CheckpointInfo>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new CheckpointInfo
            {
                Number = reader.GetInt32(0),
                Title = reader.IsDBNull(1) ? "" : reader.GetString(1),
                Overview = reader.IsDBNull(2) ? null : reader.GetString(2),
                History = reader.IsDBNull(3) ? null : reader.GetString(3),
                WorkDone = reader.IsDBNull(4) ? null : reader.GetString(4),
                TechnicalDetails = reader.IsDBNull(5) ? null : reader.GetString(5),
                ImportantFiles = reader.IsDBNull(6) ? null : reader.GetString(6),
                NextSteps = reader.IsDBNull(7) ? null : reader.GetString(7),
            });
        }
        return results;
    }

    public List<TurnInfo> GetTurns(string sessionId, int take = 100)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT turn_index, user_message, assistant_response, timestamp
            FROM turns WHERE session_id = @id
            ORDER BY turn_index
            LIMIT @take";
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.Parameters.AddWithValue("@take", take);

        var results = new List<TurnInfo>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new TurnInfo
            {
                TurnIndex = reader.GetInt32(0),
                UserMessage = reader.IsDBNull(1) ? null : reader.GetString(1),
                AssistantResponse = reader.IsDBNull(2) ? null : reader.GetString(2),
                Timestamp = reader.IsDBNull(3) ? null : DateTime.TryParse(reader.GetString(3), out var t) ? t : null,
            });
        }
        return results;
    }

    public List<SessionFileInfo> GetSessionFiles(string sessionId)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path, tool_name, turn_index FROM session_files WHERE session_id = @id ORDER BY turn_index";
        cmd.Parameters.AddWithValue("@id", sessionId);

        var results = new List<SessionFileInfo>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new SessionFileInfo
            {
                FilePath = reader.GetString(0),
                ToolName = reader.IsDBNull(1) ? null : reader.GetString(1),
                TurnIndex = reader.GetInt32(2)
            });
        }
        return results;
    }

    public List<SessionRefInfo> GetSessionRefs(string sessionId)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ref_type, ref_value FROM session_refs WHERE session_id = @id";
        cmd.Parameters.AddWithValue("@id", sessionId);

        var results = new List<SessionRefInfo>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new SessionRefInfo
            {
                RefType = reader.GetString(0),
                RefValue = reader.GetString(1)
            });
        }
        return results;
    }

    public string? ResolveSessionId(string partialId)
    {
        if (!IsDbAvailable()) return null;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM sessions WHERE id LIKE @prefix";
        cmd.Parameters.AddWithValue("@prefix", partialId + "%");

        var matches = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            matches.Add(reader.GetString(0));

        return matches.Count == 1 ? matches[0] : null;
    }

    public List<string> FindSessionsByPrefix(string partialId)
    {
        if (!IsDbAvailable()) return [];
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM sessions WHERE id LIKE @prefix";
        cmd.Parameters.AddWithValue("@prefix", partialId + "%");

        var matches = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            matches.Add(reader.GetString(0));
        return matches;
    }
}
