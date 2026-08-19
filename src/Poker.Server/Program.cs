using System.Net;
using System.Net.Sockets;
using System.Text;
using Poker.AI;
using Poker.Core;
using Poker.Protocol;
using Poker.Server;

ServerLogger.Log("Poker lobby server booting...");

var port = ParsePort(args);
var lobby = new Lobby();
var server = new LobbyTcpServer(lobby, port);
await server.StartAsync();

static int ParsePort(string[] args)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i] == "--port" && int.TryParse(args[i + 1], out var port))
        {
            return port;
        }
    }

    return 5000;
}

/// <summary>Registry of all hosted tables. Tables are created on demand and destroyed once their last human leaves.</summary>
internal sealed class Lobby
{
    private readonly Dictionary<string, HostedTable> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<NetworkStream, (HostedTable Table, string PlayerName)> _connections = new();
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _nextTableNumber = 1;

    public async Task<List<TableSummary>> ListTablesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            return _tables.Values.Select(table => table.GetSummary()).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<TableSummary> CreateTableAsync(int maxSeats, int smallBlind)
    {
        await _lock.WaitAsync();
        try
        {
            var id = $"table-{_nextTableNumber++}";
            var table = new HostedTable(id, maxSeats, smallBlind);
            _tables[id] = table;
            ServerLogger.Log($"Table created: {id} | seats={maxSeats} | blinds={smallBlind}/{smallBlind * 2}");
            return table.GetSummary();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<(HostedTable? Table, string? Error)> JoinAsync(string tableId, string playerName, bool isHuman, NetworkStream stream)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_tables.TryGetValue(tableId, out var table))
            {
                return (null, $"Table '{tableId}' introuvable.");
            }

            var error = table.Join(playerName, isHuman, stream);
            if (error is not null)
            {
                return (null, error);
            }

            if (isHuman)
            {
                _connections[stream] = (table, playerName);
            }

            return (table, null);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task HandleDisconnectAsync(NetworkStream stream)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_connections.Remove(stream, out var entry))
            {
                return;
            }

            entry.Table.RemoveHuman(entry.PlayerName);
            ServerLogger.Log($"Client disconnected: {entry.PlayerName} (table {entry.Table.Id})");
            if (entry.Table.HumanCount == 0)
            {
                _tables.Remove(entry.Table.Id);
                ServerLogger.Log($"Table destroyed (no human left): {entry.Table.Id}");
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string?> ApplyActionAsync(string tableId, string playerName, PlayerActionRequest action)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_tables.TryGetValue(tableId, out var table))
            {
                return $"Table '{tableId}' introuvable.";
            }

            return table.ApplyHumanAction(playerName, action);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<(HostedTable? Table, string? Error)> ConfirmNextHandAsync(string tableId, string playerName)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_tables.TryGetValue(tableId, out var table))
            {
                return (null, $"Table '{tableId}' introuvable.");
            }

            var error = table.ConfirmNextHand(playerName);
            return (table, error);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<HostedTable?> FindTableAsync(string tableId)
    {
        await _lock.WaitAsync();
        try
        {
            return _tables.GetValueOrDefault(tableId);
        }
        finally
        {
            _lock.Release();
        }
    }
}

/// <summary>
/// One live poker table: fixed seat count, always kept full by AI, starts once the first human joins,
/// swaps a human into the weakest AI seat at the next hand boundary, and refills any busted seat with AI.
/// </summary>
internal sealed class HostedTable
{
    private const int StartingStack = 1000;
    private const int ShowdownDisplayMilliseconds = 15000;
    private readonly PokerGameEngine _engine = new();
    private readonly SmartPokerAi _ai = new();
    private readonly Dictionary<string, NetworkStream> _humanConnections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _pendingHumanJoins = new();
    private int _aiSeatCounter;
    private bool _showdownAdvanceScheduled;
    private int _showdownGeneration;

    public string Id { get; }
    public int MaxSeats { get; }
    public TableState State { get; }
    public int HumanCount => _humanConnections.Count;
    public bool IsShowdown => State.CurrentRound == "Showdown";

    public HostedTable(string id, int maxSeats, int smallBlind)
    {
        Id = id;
        MaxSeats = Math.Max(maxSeats, 2);
        _aiSeatCounter = MaxSeats;
        var aiNames = Enumerable.Range(1, MaxSeats).Select(index => $"IA {index}").ToArray();
        // expectedPlayerCount is set impossibly high so no cards are dealt until a human actually joins.
        State = _engine.StartNewGame(id, aiNames, StartingStack, smallBlind, int.MaxValue);
        State.MaxSeats = MaxSeats;
        foreach (var player in State.Players)
        {
            player.IsAi = true;
        }
    }

    public TableSummary GetSummary() => new()
    {
        TableId = Id,
        MaxSeats = MaxSeats,
        HumanCount = HumanCount,
        SmallBlind = State.SmallBlind,
        BigBlind = State.BigBlind,
        IsStarted = State.GameStarted
    };

    public string? Join(string playerName, bool isHuman, NetworkStream stream)
    {
        if (!isHuman)
        {
            return "Only human players can join through JoinTable.";
        }

        if (_humanConnections.ContainsKey(playerName))
        {
            _humanConnections[playerName] = stream;
            return null;
        }

        var humanSeats = State.Players.Count(player => !player.IsAi);
        if (humanSeats >= MaxSeats)
        {
            return "Cette table est déjà pleine de joueurs humains.";
        }

        _humanConnections[playerName] = stream;

        if (!State.GameStarted)
        {
            SeatHumanImmediately(playerName);
        }
        else
        {
            _pendingHumanJoins.Add(playerName);
        }

        return null;
    }

    public void RemoveHuman(string playerName)
    {
        _humanConnections.Remove(playerName);
        _pendingHumanJoins.RemoveAll(name => string.Equals(name, playerName, StringComparison.OrdinalIgnoreCase));
    }

    public string? ApplyHumanAction(string playerName, PlayerActionRequest action)
    {
        if (!_humanConnections.ContainsKey(playerName))
        {
            return "You are not seated at this table.";
        }

        if (IsShowdown)
        {
            return "Le showdown est en cours.";
        }

        var error = ApplyEngineAction(playerName, action);
        if (error is not null)
        {
            return error;
        }

        AdvanceHandIfNeeded();
        DriveAutoPlayedTurns();
        return null;
    }

    // Immediately plays out every seat that isn't a connected human (AI seats, and any human who disconnected
    // mid-hand), advancing hands as needed, until it's a genuinely connected human's turn or nobody can act.
    public void DriveAutoPlayedTurns()
    {
        var guard = 0;
        while (State.GameStarted && !State.IsGameOver && !IsShowdown && guard++ < 1000)
        {
            if (!State.Players.Any(player => !player.IsAi && _humanConnections.ContainsKey(player.Name)))
            {
                ServerLogger.Log($"[{Id}] Auto-play paused: no connected human seats remain.");
                break;
            }

            var current = State.Players.ElementAtOrDefault(State.CurrentPlayerIndex);
            if (current is null || !IsAutoPlayed(current))
            {
                break;
            }

            var action = _ai.DecideAction(current, State);
            var error = ApplyEngineAction(current.Name, action);
            if (error is not null)
            {
                // Should not normally happen (the AI only offers legal actions), but never loop forever on one.
                ServerLogger.Log($"[{Id}] Auto-play action rejected for {current.Name}: {error}");
                break;
            }

            AdvanceHandIfNeeded();
        }
    }

    private bool IsAutoPlayed(PlayerState player) => player.IsAi || !_humanConnections.ContainsKey(player.Name);

    private string? ApplyEngineAction(string playerName, PlayerActionRequest action)
    {
        try
        {
            _engine.ApplyAction(State, action);
            ServerLogger.Log($"[{Id}] {playerName} -> {action.Action} {action.Amount} | round={State.CurrentRound} | pot={State.Pot} | next={State.Players.ElementAtOrDefault(State.CurrentPlayerIndex)?.Name ?? "unknown"}");

            if (_engine.IsAllInHand(State))
            {
                _engine.RunOutAllInHand(State);
                ServerLogger.Log($"[{Id}] All-in runout: winner={State.Winner ?? "pending"}");
            }
            else if (State.Winner is null && _engine.IsBettingRoundComplete(State))
            {
                _engine.AdvanceRound(State);
            }

            if (IsShowdown)
            {
                CaptureShowdownParticipants();
            }

            return null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return exception.Message;
        }
    }

    private void AdvanceHandIfNeeded(bool allowShowdown = false)
    {
        if (State.Winner is null || (IsShowdown && !allowShowdown))
        {
            return;
        }

        var winner = State.Winner;
        RefillBustedSeats();
        ApplyPendingHumanJoins();
        _engine.StartNextHand(State);
        State.IsGameOver = false; // seats are always refilled; this table never truly ends.
        State.ShowdownParticipants.Clear();
        State.ShowdownConfirmedPlayers.Clear();
        ServerLogger.Log($"[{Id}] Hand ended: winner={winner} | dealer={State.Players.ElementAtOrDefault(State.DealerIndex)?.Name ?? "unknown"}");
    }

    private void CaptureShowdownParticipants()
    {
        if (State.ShowdownParticipants.Count > 0)
        {
            return;
        }

        State.ShowdownParticipants = State.Players
            .Where(player => !player.IsAi && _humanConnections.ContainsKey(player.Name))
            .Select(player => player.Name)
            .ToList();
        State.ShowdownConfirmedPlayers.Clear();
    }

    public string? ConfirmNextHand(string playerName)
    {
        if (!IsShowdown)
        {
            return "Aucun showdown en attente.";
        }

        if (!State.ShowdownParticipants.Contains(playerName, StringComparer.OrdinalIgnoreCase))
        {
            return "Tu ne participes pas à ce showdown.";
        }

        if (!State.ShowdownConfirmedPlayers.Contains(playerName, StringComparer.OrdinalIgnoreCase))
        {
            State.ShowdownConfirmedPlayers.Add(playerName);
        }

        if (State.ShowdownParticipants.All(player => State.ShowdownConfirmedPlayers.Contains(player, StringComparer.OrdinalIgnoreCase)))
        {
            AdvanceHandIfNeeded(allowShowdown: true);
            _showdownAdvanceScheduled = false;
            _showdownGeneration++;
        }

        return null;
    }

    public int? TryScheduleShowdownAdvance()
    {
        if (!IsShowdown || _showdownAdvanceScheduled)
        {
            return null;
        }

        _showdownAdvanceScheduled = true;
        return ++_showdownGeneration;
    }

    public async Task<bool> AdvanceAfterShowdownAsync(int generation)
    {
        await Task.Delay(ShowdownDisplayMilliseconds);
        if (generation != _showdownGeneration || !IsShowdown)
        {
            return false;
        }

        AdvanceHandIfNeeded(allowShowdown: true);
        _showdownAdvanceScheduled = false;
        return true;
    }

    // Any seat (human or AI) that busted is handed to a fresh AI; a disconnected human's orphaned seat is
    // also reclaimed here so the table never waits on someone who is no longer there.
    private void RefillBustedSeats()
    {
        var winners = (State.Winner ?? string.Empty)
            .Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var player in State.Players.Where(player =>
            (player.Stack <= 0 && !winners.Contains(player.Name, StringComparer.OrdinalIgnoreCase)) ||
            (!player.IsAi && !_humanConnections.ContainsKey(player.Name))))
        {
            var replacedHumanName = player.IsAi ? null : player.Name;
            player.Name = $"IA {++_aiSeatCounter}";
            player.IsAi = true;
            player.Stack = StartingStack;
            if (replacedHumanName is not null)
            {
                State.EliminatedPlayerName = replacedHumanName;
            }
        }
    }

    private void ApplyPendingHumanJoins()
    {
        foreach (var humanName in _pendingHumanJoins.ToList())
        {
            if (!_humanConnections.ContainsKey(humanName))
            {
                continue;
            }

            SeatHumanImmediately(humanName);
        }

        _pendingHumanJoins.Clear();
    }

    private void SeatHumanImmediately(string humanName)
    {
        var aiSeat = State.Players.Where(player => player.IsAi).OrderBy(player => player.Stack).FirstOrDefault();
        if (aiSeat is null)
        {
            return;
        }

        aiSeat.Name = humanName;
        aiSeat.IsAi = false;

        if (!State.GameStarted)
        {
            State.ExpectedPlayerCount = State.Players.Count;
            _engine.TryStartGameIfReady(State);
        }
    }

    public TableState CreateView(string playerName)
    {
        var revealHands = State.CurrentRound == "Showdown" || State.IsGameOver;
        return new TableState
        {
            TableId = State.TableId,
            Players = State.Players.Select(player => new PlayerState
            {
                Name = player.Name,
                Stack = player.Stack,
                Bet = player.Bet,
                IsDealer = player.IsDealer,
                IsActive = player.IsActive,
                HasActed = player.HasActed,
                IsAi = player.IsAi,
                HoleCards = string.Equals(player.Name, playerName, StringComparison.OrdinalIgnoreCase) || (revealHands && player.IsActive)
                    ? player.HoleCards.ToList()
                    : new List<Card>()
            }).ToList(),
            SmallBlind = State.SmallBlind,
            BigBlind = State.BigBlind,
            Pot = State.Pot,
            CurrentRound = State.CurrentRound,
            CommunityCards = State.CommunityCards.ToList(),
            DealerIndex = State.DealerIndex,
            SmallBlindIndex = State.SmallBlindIndex,
            BigBlindIndex = State.BigBlindIndex,
            CurrentPlayerIndex = State.CurrentPlayerIndex,
            Winner = State.Winner,
            WinningHand = State.WinningHand,
            FinalWinner = State.FinalWinner,
            EliminatedPlayerName = string.Equals(State.EliminatedPlayerName, playerName, StringComparison.OrdinalIgnoreCase)
                ? State.EliminatedPlayerName
                : null,
            IsGameOver = State.IsGameOver,
            RecentActions = State.RecentActions.ToList(),
            HandsPlayed = State.HandsPlayed,
            BlindLevel = State.BlindLevel,
            InitialSmallBlind = State.InitialSmallBlind,
            InitialBigBlind = State.InitialBigBlind,
            ShowdownParticipants = State.ShowdownParticipants.ToList(),
            ShowdownConfirmedPlayers = State.ShowdownConfirmedPlayers.ToList(),
            MaxSeats = State.MaxSeats,
            ExpectedPlayerCount = State.ExpectedPlayerCount,
            GameStarted = State.GameStarted
        };
    }

    public IEnumerable<KeyValuePair<string, NetworkStream>> HumanConnections => _humanConnections;
}

internal sealed class LobbyTcpServer
{
    private readonly Lobby _lobby;
    private readonly int _port;

    public LobbyTcpServer(Lobby lobby, int port)
    {
        _lobby = lobby;
        _port = port;
    }

    public async Task StartAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, _port);
        listener.Start();
        ServerLogger.Log($"Lobby server listening on 127.0.0.1:{_port}");

        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            ServerLogger.Log($"Client connected: {client.Client.RemoteEndPoint}");
            _ = HandleClientAsync(client);
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var stream = client.GetStream();
        var buffer = new byte[4096];

        while (true)
        {
            try
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (bytesRead == 0)
                {
                    break;
                }

                var payload = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                foreach (var json in payload.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var message = ProtocolSerializer.Deserialize<ClientMessage>(json);
                    if (message is null)
                    {
                        await SendAsync(stream, new ServerMessage { Type = ServerMessageType.Error, Error = "Invalid JSON message." });
                        continue;
                    }

                    await HandleMessageAsync(message, stream);
                }
            }
            catch (IOException)
            {
                break;
            }
            catch (Exception exception)
            {
                ServerLogger.Log($"Unhandled error in client read loop: {exception}");
            }
        }

        await _lobby.HandleDisconnectAsync(stream);
    }

    private async Task HandleMessageAsync(ClientMessage message, NetworkStream stream)
    {
        try
        {
            switch (message.Type)
            {
                case ClientMessageType.ListTables:
                    await SendAsync(stream, new ServerMessage { Type = ServerMessageType.TableList, Tables = await _lobby.ListTablesAsync() });
                    break;

                case ClientMessageType.CreateTable:
                    var created = await _lobby.CreateTableAsync(message.MaxSeats, message.SmallBlind);
                    await SendAsync(stream, new ServerMessage { Type = ServerMessageType.TableList, Tables = await _lobby.ListTablesAsync(), Message = created.TableId });
                    break;

                case ClientMessageType.JoinTable:
                    if (string.IsNullOrWhiteSpace(message.TableId))
                    {
                        await SendAsync(stream, new ServerMessage { Type = ServerMessageType.Error, Error = "No table id provided." });
                        break;
                    }

                    var (table, joinError) = await _lobby.JoinAsync(message.TableId, message.PlayerName, message.IsHuman, stream);
                    if (joinError is not null || table is null)
                    {
                        await SendAsync(stream, new ServerMessage { Type = ServerMessageType.Error, Error = joinError ?? "Unable to join the table." });
                        break;
                    }

                    table.DriveAutoPlayedTurns();
                    await SendAsync(stream, new ServerMessage
                    {
                        Type = ServerMessageType.TableJoined,
                        Message = $"{message.PlayerName} joined {table.Id}.",
                        TableState = table.CreateView(message.PlayerName)
                    });
                    await BroadcastAsync(table);
                    ScheduleShowdownAdvance(table);
                    break;

                case ClientMessageType.RequestState:
                    if (message.TableId is not null)
                    {
                        var requested = await _lobby.FindTableAsync(message.TableId);
                        if (requested is not null)
                        {
                            await SendAsync(stream, new ServerMessage { Type = ServerMessageType.GameState, TableState = requested.CreateView(message.PlayerName) });
                        }
                    }

                    break;

                case ClientMessageType.NextHand:
                    if (message.TableId is null)
                    {
                        await SendAsync(stream, new ServerMessage { Type = ServerMessageType.Error, Error = "No table id provided." });
                        break;
                    }

                    var confirmation = await _lobby.ConfirmNextHandAsync(message.TableId, message.PlayerName);
                    if (confirmation.Error is not null || confirmation.Table is null)
                    {
                        await SendAsync(stream, new ServerMessage
                        {
                            Type = ServerMessageType.Error,
                            Error = confirmation.Error ?? "Unable to validate the showdown.",
                            TableState = confirmation.Table?.CreateView(message.PlayerName)
                        });
                        break;
                    }

                    confirmation.Table.DriveAutoPlayedTurns();
                    await BroadcastAsync(confirmation.Table);
                    break;

                case ClientMessageType.PlayerAction:
                    if (message.Action is null || message.TableId is null)
                    {
                        await SendAsync(stream, new ServerMessage { Type = ServerMessageType.Error, Error = "No action payload or table id provided." });
                        break;
                    }

                    var actionError = await _lobby.ApplyActionAsync(message.TableId, message.PlayerName, message.Action);
                    var actedTable = await _lobby.FindTableAsync(message.TableId);
                    if (actionError is not null)
                    {
                        await SendAsync(stream, new ServerMessage
                        {
                            Type = ServerMessageType.Error,
                            Error = actionError,
                            TableState = actedTable?.CreateView(message.PlayerName)
                        });
                        break;
                    }

                    if (actedTable is not null)
                    {
                        await BroadcastAsync(actedTable);
                        ScheduleShowdownAdvance(actedTable);
                    }

                    break;

                default:
                    await SendAsync(stream, new ServerMessage { Type = ServerMessageType.Error, Error = $"Message type {message.Type} is not supported." });
                    break;
            }
        }
        catch (Exception exception)
        {
            ServerLogger.Log($"Unhandled error while processing {message.Type} from {message.PlayerName}: {exception}");
        }
    }

    private void ScheduleShowdownAdvance(HostedTable table)
    {
        var generation = table.TryScheduleShowdownAdvance();
        if (generation is null)
        {
            return;
        }

        _ = AdvanceShowdownAsync(table, generation.Value);
    }

    private async Task AdvanceShowdownAsync(HostedTable table, int generation)
    {
        if (!await table.AdvanceAfterShowdownAsync(generation))
        {
            return;
        }

        table.DriveAutoPlayedTurns();
        await BroadcastAsync(table);
    }

    private static async Task BroadcastAsync(HostedTable table)
    {
        foreach (var connection in table.HumanConnections.ToList())
        {
            try
            {
                await SendAsync(connection.Value, new ServerMessage
                {
                    Type = ServerMessageType.GameState,
                    TableState = table.CreateView(connection.Key)
                });
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
            {
                ServerLogger.Log($"Failed to send state to {connection.Key} on table {table.Id}, connection appears dead: {exception.Message}");
            }
        }
    }

    private static async Task SendAsync(NetworkStream stream, ServerMessage message)
    {
        var json = ProtocolSerializer.Serialize(message);
        var data = Encoding.UTF8.GetBytes(json + "\n");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(data, timeout.Token);
    }
}
