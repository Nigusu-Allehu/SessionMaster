namespace SessionMaster.Data;

public record SessionInfo
{
    public string Id { get; init; } = "";
    public string? Cwd { get; init; }
    public string? GitRoot { get; init; }
    public string? Repository { get; init; }
    public string? HostType { get; init; }
    public string? Branch { get; init; }
    public string? Summary { get; init; }
    public DateTime? CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public bool IsActive { get; init; }
    public int TurnCount { get; init; }
    public string? FolderPath { get; init; }
}

public record CheckpointInfo
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string? Overview { get; init; }
    public string? History { get; init; }
    public string? WorkDone { get; init; }
    public string? TechnicalDetails { get; init; }
    public string? ImportantFiles { get; init; }
    public string? NextSteps { get; init; }
}

public record TurnInfo
{
    public int TurnIndex { get; init; }
    public string? UserMessage { get; init; }
    public string? AssistantResponse { get; init; }
    public DateTime? Timestamp { get; init; }
}

public record SessionFileInfo
{
    public string FilePath { get; init; } = "";
    public string? ToolName { get; init; }
    public int TurnIndex { get; init; }
}

public record SessionRefInfo
{
    public string RefType { get; init; } = "";
    public string RefValue { get; init; } = "";
}

public record SearchResult
{
    public string SessionId { get; init; } = "";
    public string? Summary { get; init; }
    public string? Snippet { get; init; }
    public string SourceType { get; init; } = "";
    public double Rank { get; init; }
}

public record SessionDetail
{
    public SessionInfo Info { get; init; } = new();
    public List<CheckpointInfo> Checkpoints { get; init; } = [];
    public List<TurnInfo> Turns { get; init; } = [];
    public List<SessionFileInfo> Files { get; init; } = [];
    public List<SessionRefInfo> Refs { get; init; } = [];
}
