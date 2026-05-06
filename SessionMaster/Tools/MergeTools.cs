using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using SessionMaster.Data;

namespace SessionMaster.Tools;

[McpServerToolType]
public class MergeTools
{
    private readonly SessionStore _store;
    private readonly SessionFolderReader _folders;

    public MergeTools(SessionStore store, SessionFolderReader folders)
    {
        _store = store;
        _folders = folders;
    }

    [McpServerTool(Name = "merge_sessions"), Description("Merge artifacts (files, checkpoints) from one session into another. Creates a backup first. Does NOT merge conversation history.")]
    public string MergeSessions(
        [Description("Session ID to merge FROM (source)")] string sourceSessionId,
        [Description("Session ID to merge INTO (target)")] string targetSessionId,
        [Description("Preview what would be merged without doing it (default: true)")] bool dryRun = true)
    {
        var sourceId = Helpers.ResolveSessionId(_store, _folders, sourceSessionId);
        var targetId = Helpers.ResolveSessionId(_store, _folders, targetSessionId);

        if (sourceId == targetId)
            return "Cannot merge a session into itself.";

        var sourceInfo = _folders.ReadWorkspaceYaml(sourceId);
        var targetInfo = _folders.ReadWorkspaceYaml(targetId);

        if (sourceInfo == null) return $"Source session {sourceSessionId} not found on disk.";
        if (targetInfo == null) return $"Target session {targetSessionId} not found on disk.";

        var sourceArtifacts = _folders.ListArtifactFiles(sourceId);
        var sourceCheckpoints = _folders.ListCheckpointFiles(sourceId);

        var sb = new StringBuilder();
        sb.AppendLine($"## Merge: {sourceInfo.Summary ?? "Untitled"} → {targetInfo.Summary ?? "Untitled"}");
        sb.AppendLine();
        sb.AppendLine($"- **Source:** `{Helpers.ShortId(sourceId)}` — {sourceInfo.Summary}");
        sb.AppendLine($"- **Target:** `{Helpers.ShortId(targetId)}` — {targetInfo.Summary}");
        sb.AppendLine();

        if (sourceArtifacts.Count > 0)
        {
            sb.AppendLine($"### Artifact files to copy ({sourceArtifacts.Count}):");
            foreach (var f in sourceArtifacts)
                sb.AppendLine($"  - `{f}`");
        }
        else
        {
            sb.AppendLine("### No artifact files to copy.");
        }

        if (sourceCheckpoints.Count > 0)
        {
            sb.AppendLine($"\n### Checkpoint files to copy ({sourceCheckpoints.Count}):");
            foreach (var f in sourceCheckpoints)
                sb.AppendLine($"  - `{f}`");
        }
        else
        {
            sb.AppendLine("\n### No checkpoint files to copy.");
        }

        if (dryRun)
        {
            sb.AppendLine("\n**Dry run** — no changes made. Call again with `dryRun: false` to execute.");
            return sb.ToString();
        }

        // Execute merge
        try
        {
            _folders.CreateBackup(targetId);
            sb.AppendLine($"\n✅ Backup created at `{targetId}.merge-backup`");

            _folders.CopyArtifactFiles(sourceId, targetId);
            sb.AppendLine($"✅ Copied {sourceArtifacts.Count} artifact files");

            _folders.CopyCheckpoints(sourceId, targetId);
            sb.AppendLine($"✅ Copied {sourceCheckpoints.Count} checkpoint files (prefixed with `merged-`)");

            _folders.AppendMergeEvent(targetId, sourceId);
            sb.AppendLine("✅ Appended merge event to target events.jsonl");

            var newSummary = $"{targetInfo.Summary} [merged with: {sourceInfo.Summary}]";
            _folders.UpdateSummary(targetId, newSummary);
            sb.AppendLine($"✅ Updated target summary");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"\n❌ Merge failed: {ex.Message}");
        }

        return sb.ToString();
    }
}
