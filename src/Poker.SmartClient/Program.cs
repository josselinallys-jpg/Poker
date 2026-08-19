using System.Net.Sockets;
using System.Text;
using Poker.AI;
using Poker.Protocol;

var playerName = args.FirstOrDefault() ?? "SmartAI";
var host = args.Length > 1 ? args[1] : "127.0.0.1";
var port = args.Length > 2 && int.TryParse(args[2], out var parsedPort) ? parsedPort : 5000;
var ai = new SmartPokerAi();

using var client = new TcpClient();
try
{
    await client.ConnectAsync(host, port);
}
catch (SocketException)
{
    Console.WriteLine($"Unable to connect to the poker server at {host}:{port}. Start the server first.");
    return;
}

using var stream = client.GetStream();
await SendAsync(stream, new ClientMessage
{
    Type = ClientMessageType.JoinTable,
    PlayerName = playerName
});

var buffer = new byte[8192];
var pendingPayload = new StringBuilder();
var lastPlayedTurn = string.Empty;
var lastActionCount = 0;
var rejectionCount = 0;
while (true)
{
    var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
    if (bytesRead == 0)
    {
        break;
    }

    pendingPayload.Append(Encoding.UTF8.GetString(buffer, 0, bytesRead));
    var payloadLines = pendingPayload.ToString().Split('\n');
    pendingPayload.Clear();
    if (payloadLines.Length > 0)
    {
        pendingPayload.Append(payloadLines[^1]);
    }

    foreach (var json in payloadLines[..^1].Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim()))
    {
        var message = ProtocolSerializer.Deserialize<ServerMessage>(json);
        if (!string.IsNullOrWhiteSpace(message?.Error))
        {
            Console.WriteLine($"Server: {message.Error}");
            rejectionCount++;
            lastPlayedTurn = string.Empty;
        }

        if (message?.TableState is null)
        {
            continue;
        }

        var table = message.TableState;
        var currentPlayer = table.Players.ElementAtOrDefault(table.CurrentPlayerIndex);
        if (table.RecentActions.Count < lastActionCount)
        {
            // A new hand started: RecentActions and blinds reset, so a stale turnKey could otherwise
            // collide with an earlier hand's and make us silently skip our own turn forever.
            lastActionCount = 0;
            lastPlayedTurn = string.Empty;
        }

        foreach (var recentAction in table.RecentActions.Skip(lastActionCount))
        {
            Console.WriteLine($"Observed: {recentAction.PlayerName} -> {recentAction.Action} {recentAction.Amount} | round={recentAction.Round}");
        }

        lastActionCount = table.RecentActions.Count;
        Console.WriteLine($"State: round={table.CurrentRound} | pot={table.Pot} | current={currentPlayer?.Name ?? "unknown"}");
        if (table.Winner is not null || currentPlayer is null ||
            !string.Equals(currentPlayer.Name, playerName, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        var turnKey = $"{table.CurrentRound}:{table.CurrentPlayerIndex}:{table.Pot}:{table.RecentActions.Count}";
        if (turnKey == lastPlayedTurn)
        {
            continue;
        }

        var player = table.Players.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, playerName, StringComparison.OrdinalIgnoreCase));
        if (player is null || !player.IsActive)
        {
            continue;
        }

        var action = rejectionCount >= 3
            ? new PlayerActionRequest(playerName, ActionType.Fold, 0, "Too many rejected actions, folding to avoid a retry loop.")
            : ai.DecideAction(player, table);
        lastPlayedTurn = turnKey;
        rejectionCount = 0;
        Console.WriteLine($"{playerName}: {action.Action} {action.Amount} ({action.Reason})");
        await SendAsync(stream, new ClientMessage
        {
            Type = ClientMessageType.PlayerAction,
            PlayerName = playerName,
            Action = action
        });
    }
}

static async Task SendAsync(NetworkStream stream, ClientMessage message)
{
    var json = ProtocolSerializer.Serialize(message);
    var bytes = Encoding.UTF8.GetBytes(json + "\n");
    await stream.WriteAsync(bytes);
}
