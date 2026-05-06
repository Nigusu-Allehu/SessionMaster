using System.Text.Json;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SessionMaster.Data;

/// <summary>
/// Reads individual session folders on disk for live data.
/// </summary>
public class SessionFolderReader
{
    private readonly ILogger<SessionFolderReader> _logger;
    private readonly string _sessionStatePath;
    private readonly string _archivePath;
    private readonly IDeserializer _yaml;

    public SessionFolderReader(ILogger<SessionFolderReader> logger)
    {
        _logger = logger;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var customPath = Environment.GetEnvironmentVariable("COPILOT_SESSION_PATH");
        _sessionStatePath = customPath ?? Path.Combine(home, ".copilot", "session-state");
        _archivePath = Path.Combine(home, ".copilot", "session-archive");

        _yaml = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
    }

    public string SessionStatePath => _sessionStatePath;
    public string ArchivePath => _archivePath;

    public bool SessionExists(string sessionId) =>
        Directory.Exists(Path.Combine(_sessionStatePath, sessionId));

    public string GetSessionPath(string sessionId) =>
        Path.Combine(_sessionStatePath, sessionId);

    public bool IsActive(string sessionId)
    {
        var dir = Path.Combine(_sessionStatePath, sessionId);
        return Directory.Exists(dir) &&
               Directory.GetFiles(dir, "inuse.*.lock").Length > 0;
    }

    public SessionInfo? ReadWorkspaceYaml(string sessionId)
    {
        var yamlPath = Path.Combine(_sessionStatePath, sessionId, "workspace.yaml");
        if (!File.Exists(yamlPath)) return null;

        try
        {
            var text = File.ReadAllText(yamlPath);
            var dict = _yaml.Deserialize<Dictionary<string, string?>>(text);
            if (dict == null) return null;

            return new SessionInfo
            {
                Id = dict.GetValueOrDefault("id") ?? sessionId,
                Cwd = dict.GetValueOrDefault("cwd"),
                GitRoot = dict.GetValueOrDefault("git_root"),
                Repository = dict.GetValueOrDefault("repository"),
                HostType = dict.GetValueOrDefault("host_type"),
                Branch = dict.GetValueOrDefault("branch"),
                Summary = dict.GetValueOrDefault("summary"),
                CreatedAt = DateTime.TryParse(dict.GetValueOrDefault("created_at"), out var c) ? c : null,
                UpdatedAt = DateTime.TryParse(dict.GetValueOrDefault("updated_at"), out var u) ? u : null,
                IsActive = IsActive(sessionId),
                FolderPath = Path.Combine(_sessionStatePath, sessionId)
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read workspace.yaml for session {Id}", sessionId);
            return null;
        }
    }

    public List<SessionInfo> ListAllSessions()
    {
        var results = new List<SessionInfo>();
        if (!Directory.Exists(_sessionStatePath)) return results;

        foreach (var dir in Directory.GetDirectories(_sessionStatePath))
        {
            var sessionId = Path.GetFileName(dir);
            var info = ReadWorkspaceYaml(sessionId);
            if (info != null)
                results.Add(info);
        }
        return results.OrderByDescending(s => s.UpdatedAt).ToList();
    }

    public int CountTurns(string sessionId)
    {
        var eventsPath = Path.Combine(_sessionStatePath, sessionId, "events.jsonl");
        if (!File.Exists(eventsPath)) return 0;

        int count = 0;
        foreach (var line in File.ReadLines(eventsPath))
        {
            if (line.Contains("\"user.message\""))
                count++;
        }
        return count;
    }

    public List<string> ListArtifactFiles(string sessionId)
    {
        var filesDir = Path.Combine(_sessionStatePath, sessionId, "files");
        if (!Directory.Exists(filesDir)) return [];
        return Directory.GetFiles(filesDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(filesDir, f))
            .ToList();
    }

    public List<string> ListCheckpointFiles(string sessionId)
    {
        var cpDir = Path.Combine(_sessionStatePath, sessionId, "checkpoints");
        if (!Directory.Exists(cpDir)) return [];
        return Directory.GetFiles(cpDir, "*.md")
            .Where(f => !Path.GetFileName(f).Equals("index.md", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileName(f))
            .ToList();
    }

    public string? ReadCheckpointContent(string sessionId, string checkpointFile)
    {
        var path = Path.Combine(_sessionStatePath, sessionId, "checkpoints", checkpointFile);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public void MoveToArchive(string sessionId)
    {
        var source = Path.Combine(_sessionStatePath, sessionId);
        var dest = Path.Combine(_archivePath, sessionId);
        if (!Directory.Exists(source))
            throw new InvalidOperationException($"Session folder not found: {sessionId}");

        Directory.CreateDirectory(_archivePath);
        Directory.Move(source, dest);
    }

    public void CreateBackup(string sessionId, string backupSuffix = "merge-backup")
    {
        var source = Path.Combine(_sessionStatePath, sessionId);
        var dest = Path.Combine(_sessionStatePath, $"{sessionId}.{backupSuffix}");
        if (!Directory.Exists(source))
            throw new InvalidOperationException($"Session folder not found: {sessionId}");

        // If backup already exists, add a numeric suffix
        if (Directory.Exists(dest))
        {
            int i = 1;
            while (Directory.Exists($"{dest}-{i}")) i++;
            dest = $"{dest}-{i}";
        }

        CopyDirectory(source, dest);
    }

    public void CopyArtifactFiles(string sourceSessionId, string targetSessionId)
    {
        var sourceFiles = Path.Combine(_sessionStatePath, sourceSessionId, "files");
        var targetFiles = Path.Combine(_sessionStatePath, targetSessionId, "files");
        if (!Directory.Exists(sourceFiles)) return;

        Directory.CreateDirectory(targetFiles);
        foreach (var file in Directory.GetFiles(sourceFiles, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceFiles, file);
            var destFile = Path.Combine(targetFiles, relative);
            if (!File.Exists(destFile))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
                File.Copy(file, destFile);
            }
        }
    }

    public void CopyCheckpoints(string sourceSessionId, string targetSessionId)
    {
        var sourceCp = Path.Combine(_sessionStatePath, sourceSessionId, "checkpoints");
        var targetCp = Path.Combine(_sessionStatePath, targetSessionId, "checkpoints");
        if (!Directory.Exists(sourceCp)) return;

        Directory.CreateDirectory(targetCp);
        foreach (var file in Directory.GetFiles(sourceCp, "*.md"))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("index.md", StringComparison.OrdinalIgnoreCase)) continue;
            var destFile = Path.Combine(targetCp, $"merged-{name}");
            if (!File.Exists(destFile))
                File.Copy(file, destFile);
        }
    }

    public void AppendMergeEvent(string targetSessionId, string sourceSessionId)
    {
        var eventsPath = Path.Combine(_sessionStatePath, targetSessionId, "events.jsonl");
        var evt = new
        {
            type = "session.merge",
            data = new
            {
                mergedFrom = sourceSessionId,
                mergedAt = DateTime.UtcNow.ToString("O")
            },
            id = Guid.NewGuid().ToString(),
            timestamp = DateTime.UtcNow.ToString("O")
        };
        File.AppendAllText(eventsPath, "\n" + JsonSerializer.Serialize(evt));
    }

    public void UpdateSummary(string sessionId, string newSummary)
    {
        var yamlPath = Path.Combine(_sessionStatePath, sessionId, "workspace.yaml");
        if (!File.Exists(yamlPath)) return;

        var lines = File.ReadAllLines(yamlPath).ToList();
        // Quote the value to avoid YAML special character issues
        var escaped = newSummary.Replace("'", "''");
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith("summary:"))
            {
                lines[i] = $"summary: '{escaped}'";
                break;
            }
        }
        File.WriteAllLines(yamlPath, lines);
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }
}
