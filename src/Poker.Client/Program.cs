using System.Net.Sockets;
using System.Text;
using Poker.Protocol;

Console.WriteLine("Poker client starting...");
Console.Write("Player name: ");
var playerName = Console.ReadLine() ?? "Player";

using var client = new TcpClient();
try
{
    await client.ConnectAsync("127.0.0.1", 5000);
}
catch (SocketException)
{
    Console.WriteLine("Unable to connect to the poker server at 127.0.0.1:5000. Start the server first.");
    return;
}

using var stream = client.GetStream();

await SendAsync(stream, new ClientMessage
{
    Type = ClientMessageType.JoinTable,
    PlayerName = playerName
});

var receiveTask = Task.Run(() => ReceiveLoopAsync(stream, playerName));

while (true)
{
    Console.WriteLine("Available actions: check, bet <amount>, call, raise <amount>, fold, allin");
    Console.Write("Action: ");
    var input = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(input))
    {
        continue;
    }

    var parts = input.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    var command = parts[0].ToLowerInvariant();
    var amount = 0;

    if (command == "call" && parts.Length > 1)
    {
        Console.WriteLine("Call does not take an amount.");
        continue;
    }

    if (parts.Length > 1 && !int.TryParse(parts[1], out amount))
    {
        Console.WriteLine("Amount must be an integer.");
        continue;
    }

    ActionType actionType;
    switch (command)
    {
        case "check":
            actionType = ActionType.Check;
            break;
        case "bet":
            actionType = ActionType.Bet;
            break;
        case "call":
            actionType = ActionType.Call;
            break;
        case "raise":
            actionType = ActionType.Raise;
            break;
        case "fold":
            actionType = ActionType.Fold;
            break;
        case "allin":
            actionType = ActionType.AllIn;
            break;
        default:
            Console.WriteLine("Unknown action. Try check, bet <amount>, call, raise <amount>, fold or allin.");
            continue;
    }

    var request = new ClientMessage
    {
        Type = ClientMessageType.PlayerAction,
        PlayerName = playerName,
        Action = new PlayerActionRequest(playerName, actionType, amount, "human input")
    };

    await SendAsync(stream, request);

    if (command == "quit")
    {
        break;
    }
}

await receiveTask;

static async Task SendAsync(NetworkStream stream, ClientMessage message)
{
    var json = ProtocolSerializer.Serialize(message);
    var bytes = Encoding.UTF8.GetBytes(json + "\n");
    await stream.WriteAsync(bytes);
}

static async Task ReceiveLoopAsync(NetworkStream stream, string playerName)
{
    var buffer = new byte[4096];

    while (true)
    {
        try
        {
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
            if (bytesRead == 0)
            {
                Console.WriteLine("Disconnected from server.");
                break;
            }

            var response = Encoding.UTF8.GetString(buffer, 0, bytesRead);
            foreach (var json in response.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var message = ProtocolSerializer.Deserialize<ServerMessage>(json);
                if (message is null)
                {
                    continue;
                }

                if (message.TableState is not null)
                {
                    var currentPlayer = message.TableState.Players.ElementAtOrDefault(message.TableState.CurrentPlayerIndex);
                    var localPlayer = message.TableState.Players.FirstOrDefault(player =>
                        string.Equals(player.Name, playerName, StringComparison.OrdinalIgnoreCase));
                    var dealer = message.TableState.Players.ElementAtOrDefault(message.TableState.DealerIndex);
                    var smallBlind = message.TableState.Players.ElementAtOrDefault(message.TableState.SmallBlindIndex);
                    var bigBlind = message.TableState.Players.ElementAtOrDefault(message.TableState.BigBlindIndex);
                    Console.WriteLine($"\nTable: {message.TableState.TableId} | Pot: {message.TableState.Pot} | Round: {message.TableState.CurrentRound}");
                    Console.WriteLine($"Current turn: {currentPlayer?.Name ?? "unknown"}");
                    Console.WriteLine($"Dealer: {dealer?.Name ?? "unknown"} | Small blind: {smallBlind?.Name ?? "unknown"} | Big blind: {bigBlind?.Name ?? "unknown"}");
                    Console.WriteLine("Your cards: " + string.Join(", ", localPlayer?.HoleCards.Select(card => card.Display) ?? Enumerable.Empty<string>()));
                    if (!string.IsNullOrWhiteSpace(message.TableState.Winner))
                    {
                        Console.WriteLine($"Winner: {message.TableState.Winner}");
                        Console.WriteLine($"Winning hand: {message.TableState.WinningHand}");
                    }
                    if (message.TableState.IsGameOver)
                    {
                        Console.WriteLine("========================================");
                        Console.WriteLine($"FINAL WINNER: {message.TableState.FinalWinner ?? message.TableState.Winner ?? "unknown"}");
                        Console.WriteLine("GAME OVER: this player has all remaining chips.");
                        Console.WriteLine("========================================");
                    }
                    Console.WriteLine("Community: " + string.Join(", ", message.TableState.CommunityCards.Select(c => c.Display)));
                    Console.WriteLine("Players:");
                    foreach (var player in message.TableState.Players)
                    {
                        Console.WriteLine($"- {player.Name}: stack={player.Stack}, bet={player.Bet}, active={player.IsActive}");
                        if (player.HoleCards.Count > 0 && (message.TableState.CurrentRound == "Showdown" || message.TableState.IsGameOver))
                        {
                            Console.WriteLine($"  cards: {string.Join(", ", player.HoleCards.Select(card => card.Display))}");
                        }
                    }

                    if (message.TableState.RecentActions.Count > 0)
                    {
                        Console.WriteLine("Recent actions:");
                        foreach (var action in message.TableState.RecentActions)
                        {
                            Console.WriteLine($"- {action.PlayerName}: {action.Action} ({action.Amount}) in {action.Round}");
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(message.Error))
                {
                    Console.WriteLine($"Server: {message.Error}");
                }
                else if (!string.IsNullOrWhiteSpace(message.Message))
                {
                    Console.WriteLine($"Server: {message.Message}");
                }
            }
        }
        catch (IOException)
        {
            Console.WriteLine("Connection closed.");
            break;
        }
    }
}
