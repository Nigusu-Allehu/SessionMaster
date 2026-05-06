# SessionMaster — MCP Server Design

An MCP server that gives LLMs (and you) full visibility and control over your GitHub Copilot CLI session history.

## Problem

Copilot CLI sessions accumulate in `~/.copilot/session-state/` with no easy way to:
- See what you worked on across sessions at a glance
- Resume a session by topic instead of hunting for a UUID
- Combine related sessions that were split across restarts
- Clean up stale/abandoned sessions
- Pull context from a past session into a new conversation

## Data Sources

### On-disk session folders (`~/.copilot/session-state/<uuid>/`)

Each session folder contains:

| File | Purpose | Key Fields |
|------|---------|------------|
| `workspace.yaml` | Session metadata | `id`, `cwd`, `git_root`, `repository`, `branch`, `summary`, `created_at`, `updated_at` |
| `events.jsonl` | Full event stream | `user.message`, `assistant.turn_start`, `assistant.message`, `tool.execution_start/end`, `session.start/resume` |
| `checkpoints/index.md` | Checkpoint table | Checkpoint #, title, file path |
| `checkpoints/*.md` | Checkpoint details | Full overview, history, work done, technical details, next steps |
| `files/` | Session artifacts | plan.md, paste files, generated artifacts |
| `vscode.metadata.json` | VS Code metadata | `writtenToDisc`, `firstUserMessage` |
| `rewind-snapshots/` | Rewind backups | File snapshots for undo |
| `session.db` | Per-session SQLite | Todos, custom tables created during session |

### Global session store (`~/.copilot/session-store.db`)

Pre-indexed SQLite database with:
- `sessions` — id, cwd, repository, branch, summary, created_at, updated_at
- `turns` — session_id, turn_index, user_message, assistant_response
- `checkpoints` — session_id, checkpoint_number, title, overview, history, work_done, technical_details, important_files, next_steps
- `session_files` — session_id, file_path, tool_name, turn_index
- `session_refs` — session_id, ref_type (commit/pr/issue), ref_value
- `search_index` — FTS5 full-text search across all session content

## Architecture

```
┌──────────────────────────────────────────────────────────┐
│                    SessionMaster MCP                     │
│                   (C# / .NET 10 / stdio)                 │
├──────────────────────────────────────────────────────────┤
│                                                          │
│  SessionStore         SessionManager        ProcessRunner│
│  ┌──────────────┐     ┌──────────────┐     ┌───────────┐│
│  │ Read YAML    │     │ List/Filter  │     │ copilot   ││
│  │ Read JSONL   │     │ Merge folders│     │ --resume  ││
│  │ Query SQLite │     │ Clean up     │     │ CLI exec  ││
│  │ FTS5 search  │     │ Archive      │     │           ││
│  └──────────────┘     └──────────────┘     └───────────┘│
│                                                          │
│  Tools (MCP)                                             │
│  ┌──────────────────────────────────────────────────────┐│
│  │ list_sessions     │ get_session_summary              ││
│  │ search_sessions   │ get_session_context              ││
│  │ resume_session    │ merge_sessions                   ││
│  │ clean_sessions    │ archive_session                  ││
│  └──────────────────────────────────────────────────────┘│
└──────────────────────────────────────────────────────────┘
```

## MCP Tools

### 1. `list_sessions` — Browse all sessions

Lists sessions with summary, repo, branch, timestamps, and status.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `repository` | string? | null | Filter by repo name (substring match) |
| `branch` | string? | null | Filter by branch (substring match) |
| `status` | string? | null | `"active"` (has lock file), `"inactive"`, or null for all |
| `since` | string? | null | ISO-8601 date — only sessions updated after this |
| `take` | int | 20 | Max results |
| `sortBy` | string | `"updated"` | `"updated"`, `"created"` |

**Returns:** Table of sessions with: id (short 8-char prefix), summary, repository, branch, updated_at, status, turn_count.

### 2. `search_sessions` — Find sessions by topic

Full-text search across session content using the session-store.db FTS5 index.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `query` | string | *required* | Search terms (supports FTS5 OR/AND syntax) |
| `scope` | string | `"all"` | `"messages"`, `"checkpoints"`, `"files"`, `"all"` |
| `take` | int | 10 | Max results |

**Returns:** Matching sessions ranked by relevance with snippet previews.

### 3. `get_session_summary` — Deep summary of one session

Reads the session's workspace.yaml, checkpoint overviews, and turn messages to produce a structured summary the LLM can reason over.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `sessionId` | string | *required* | Full or partial (8+ char prefix) session UUID |

**Returns:** Structured object with:
- Metadata (repo, branch, cwd, dates)
- Summary from workspace.yaml
- Checkpoint summaries (title + overview for each)
- First/last user messages
- Files created/edited
- Linked commits/PRs/issues
- Turn count and duration

### 4. `get_session_context` — Inject a past session as LLM context

Retrieves a comprehensive summary of a session and formats it as context the LLM can use in the current conversation. This is the "use session X as context" feature.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `sessionId` | string | *required* | Full or partial session UUID |
| `detail` | string | `"standard"` | `"brief"` (summary only), `"standard"` (+ checkpoints), `"full"` (+ key turns) |

**Returns:** A formatted context block containing:
- Session metadata and summary
- What was accomplished (from checkpoints)
- Key decisions made
- Files changed
- Unfinished work / next steps
- Enough detail for the LLM to "continue where it left off"

### 5. `resume_session` — Resume a session by topic or ID

Finds the session and launches `copilot --resume=<session-id>`.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `sessionId` | string? | null | Full or partial session UUID |
| `topic` | string? | null | Search term to find the session by topic |

**Behavior:**
1. If `sessionId` provided → validate it exists, return the resume command
2. If `topic` provided → search sessions, return top match with the resume command
3. If ambiguous (multiple matches) → return candidates and ask user to pick
4. Returns: `copilot --resume=<full-uuid>` command string (does not auto-execute for safety)

> **Note:** The tool returns the command to run rather than executing it directly, because launching a new Copilot session from within an MCP tool would conflict with the currently running session.

### 6. `merge_sessions` — Combine two sessions

Merges artifacts from two sessions into a new combined session folder.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `sourceSessionId` | string | *required* | Session to merge FROM |
| `targetSessionId` | string | *required* | Session to merge INTO |
| `dryRun` | bool | true | Preview what would be merged without doing it |

**Behavior:**
1. Reads both sessions' workspace.yaml, events.jsonl, checkpoints, and files
2. In dry-run mode: returns a diff showing what would be combined
3. In merge mode:
   - Creates a backup of the target session folder
   - Copies `files/` artifacts from source into target (no overwrite)
   - Appends source checkpoint entries to target's checkpoint index
   - Copies source checkpoint .md files into target
   - Appends a `session.merge` event to target's events.jsonl recording the merge
   - Updates target's workspace.yaml `summary` to note the merge
4. Does NOT merge events.jsonl conversation history (too complex, risk of corruption)
5. Returns: summary of what was merged and backup location

### 7. `clean_sessions` — Clean up session history

Remove old, empty, or abandoned sessions.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `olderThan` | string? | null | ISO-8601 date or duration like `"30d"`, `"7d"` |
| `emptyOnly` | bool | false | Only remove sessions with zero turns |
| `dryRun` | bool | true | Preview what would be deleted |

**Behavior:**
1. Scans session-state folder for candidates
2. Never deletes sessions with an active lock file (`inuse.*.lock`)
3. In dry-run mode: lists sessions that would be removed with their summaries
4. In clean mode:
   - Moves sessions to `~/.copilot/session-archive/` (soft delete, not permanent)
   - Returns count and list of archived sessions
5. Optional: `permanent: true` flag to skip archive and delete outright (requires confirmation via dry-run first)

### 8. `archive_session` — Archive a specific session

Move a single session to the archive folder for safekeeping.

| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| `sessionId` | string | *required* | Session to archive |

**Behavior:** Moves the session folder to `~/.copilot/session-archive/<uuid>/`.

## Project Structure

```
N:\MyMcp\SessionMaster\
├── SessionMaster.sln
├── design.md                    ← this file
└── SessionMaster\
    ├── SessionMaster.csproj
    ├── Program.cs               ← Host setup, MCP registration
    ├── .mcp\
    │   └── server.json          ← MCP server manifest
    ├── README.md
    ├── Data\
    │   ├── SessionStore.cs      ← Reads session-store.db (SQLite, FTS5)
    │   ├── SessionFolder.cs     ← Reads individual session folders (YAML, JSONL)
    │   └── Models.cs            ← SessionInfo, CheckpointInfo, TurnInfo, etc.
    └── Tools\
        ├── BrowseTools.cs       ← list_sessions, search_sessions, get_session_summary
        ├── ContextTools.cs      ← get_session_context
        ├── ResumeTools.cs       ← resume_session
        ├── MergeTools.cs        ← merge_sessions
        ├── CleanTools.cs        ← clean_sessions, archive_session
        └── Helpers.cs           ← Shared formatting, UUID resolution
```

## Key Design Decisions

### 1. Read from both session-store.db AND raw folders
The session-store.db has indexed/searchable data but may lag behind disk. For individual session details (`get_session_summary`), we read workspace.yaml and checkpoints directly. For search, we use FTS5.

### 2. Resume returns a command, doesn't execute
Launching `copilot --resume` from within an MCP server would create a nested session conflict. Instead, the tool returns the command string for the user to run.

### 3. Merge is conservative
We merge artifacts (files, checkpoints) but not conversation history. The events.jsonl format has parent-child event chains that would break if naively concatenated. The merged session gets a note explaining the merge.

### 4. Clean uses soft-delete by default
Sessions are moved to an archive folder, not permanently deleted. Users can recover if needed.

### 5. Session ID resolution
All tools accept partial UUIDs (8+ characters). The resolver checks for unique prefix matches and errors on ambiguity.

### 6. Configurable session path
Default: `~/.copilot/session-state/`. Overridable via environment variable `COPILOT_SESSION_PATH` for non-standard installs.

## Dependencies

| Package | Version | Purpose |
|---------|---------|---------|
| `Microsoft.Extensions.Hosting` | 10.0.0-preview.* | Host builder, DI, logging |
| `ModelContextProtocol` | 0.3.0-preview.3 | MCP server SDK (stdio transport) |
| `Microsoft.Data.Sqlite` | 10.0.0-preview.* | Read session-store.db and per-session DBs |
| `YamlDotNet` | 16.* | Parse workspace.yaml |

## Example Interactions

### "What have I been working on?"
```
User: "What sessions do I have?"
→ LLM calls list_sessions()
→ Returns table of 20 most recent sessions with summaries
```

### "Resume the NuGet restore perf investigation"
```
User: "Resume my perf investigation session"
→ LLM calls search_sessions(query: "perf investigation restore")
→ Finds session ddad3ff0 "Bisected to runtime threadpool semaphore"
→ LLM calls resume_session(sessionId: "ddad3ff0")
→ Returns: "Run: copilot --resume=ddad3ff0-bdcd-46f4-8dc5-4ca9a649f16c"
```

### "Use my ETLReader review session as context"
```
User: "Use the session where I reviewed ETLReader as context for this conversation"
→ LLM calls search_sessions(query: "ETLReader review")
→ Finds session 142207e1
→ LLM calls get_session_context(sessionId: "142207e1", detail: "full")
→ Returns formatted context block the LLM injects into its reasoning
```

### "Clean up old sessions"
```
User: "Clean up sessions older than 30 days"
→ LLM calls clean_sessions(olderThan: "30d", dryRun: true)
→ Returns: "Would archive 42 sessions. Oldest: 2026-01-15. Newest: 2026-03-01."
User: "Go ahead"
→ LLM calls clean_sessions(olderThan: "30d", dryRun: false)
→ Returns: "Archived 42 sessions to ~/.copilot/session-archive/"
```

### "Merge these two sessions"
```
User: "Merge my two NuGet sessions together"
→ LLM calls search_sessions(query: "NuGet")
→ Returns multiple matches, asks user to pick source and target
→ LLM calls merge_sessions(sourceSessionId: "96b4aefb", targetSessionId: "ddad3ff0", dryRun: true)
→ Returns preview of what would be merged
User: "Do it"
→ LLM calls merge_sessions(..., dryRun: false)
→ Returns: "Merged. Backup at ~/.copilot/session-state/ddad3ff0.../merge-backup/"
```
