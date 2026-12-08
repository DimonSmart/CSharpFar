namespace CSharpFar.Core.Models;

public sealed class CommandHistoryItem
{
    public required string Command { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ShellId { get; init; }
    public required string WorkingDirectory { get; init; }
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
}
