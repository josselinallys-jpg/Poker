using System.Text.Json;

namespace Poker.Protocol;

public enum ClientMessageType
{
    PlayerAction,
    JoinTable,
    LeaveTable,
    RequestState,
    ListTables,
    CreateTable,
    NextHand
}

public enum ServerMessageType
{
    GameState,
    TableJoined,
    Error,
    ActionResult,
    RoundStart,
    TableList
}

public sealed class ClientMessage
{
    public required ClientMessageType Type { get; init; }
    public string PlayerName { get; init; } = string.Empty;
    public PlayerActionRequest? Action { get; init; }
    // Set by human clients on JoinTable so the server can auto-shutdown once no human is left.
    public bool IsHuman { get; init; }
    // Identifies which table a JoinTable/PlayerAction/RequestState message targets.
    public string? TableId { get; init; }
    // Used only for CreateTable.
    public int MaxSeats { get; init; }
    public int SmallBlind { get; init; }
}

public sealed class ServerMessage
{
    public required ServerMessageType Type { get; init; }
    public string Message { get; init; } = string.Empty;
    public TableState? TableState { get; init; }
    public string? Error { get; init; }
    public List<TableSummary>? Tables { get; init; }
}

public sealed class TableSummary
{
    public required string TableId { get; init; }
    public int MaxSeats { get; init; }
    public int HumanCount { get; init; }
    public int SmallBlind { get; init; }
    public int BigBlind { get; init; }
    public bool IsStarted { get; init; }
}

public static class ProtocolSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(value, Options);
    }

    public static T? Deserialize<T>(string json)
    {
        return JsonSerializer.Deserialize<T>(json, Options);
    }
}
