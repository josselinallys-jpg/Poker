using System.Collections.ObjectModel;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Poker.Protocol;

namespace Poker.DesktopClient;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<string> _communityCards = new();
    private readonly ObservableCollection<string> _holeCards = new();
    private readonly ObservableCollection<PlayerRow> _players = new();
    private readonly ObservableCollection<BetRow> _bets = new();
    private readonly ObservableCollection<string> _actions = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private string _playerName = string.Empty;
    private string _tableId = string.Empty;
    private string _pendingPayload = string.Empty;
    private TableState? _table;

    public MainWindow()
    {
        InitializeComponent();
        CommunityCardsList.ItemsSource = _communityCards;
        PlayersList.ItemsSource = _players;
        BetsList.ItemsSource = _bets;
        ActionsList.ItemsSource = _actions;
        SetActionButtons(false);

        // Optional launcher-provided args: <playerName> [host] [port], auto-connecting once loaded.
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]))
        {
            PlayerNameBox.Text = args[1];
        }

        if (args.Length > 2 && !string.IsNullOrWhiteSpace(args[2]))
        {
            HostBox.Text = args[2];
        }

        if (args.Length > 3 && !string.IsNullOrWhiteSpace(args[3]))
        {
            PortBox.Text = args[3];
        }

        if (args.Length > 4 && !string.IsNullOrWhiteSpace(args[4]))
        {
            TableIdBox.Text = args[4];
        }

        if (args.Length > 1)
        {
            Loaded += async (_, _) => await ConnectAsync();
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e) => await ConnectAsync();

    private async Task ConnectAsync()
    {
        if (_stream is not null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(PlayerNameBox.Text) || !int.TryParse(PortBox.Text, out var port) || string.IsNullOrWhiteSpace(TableIdBox.Text))
        {
            StatusText.Text = "Enter a player name, a valid port, and a table id.";
            return;
        }

        try
        {
            _playerName = PlayerNameBox.Text.Trim();
            _tableId = TableIdBox.Text.Trim();
            _client = new TcpClient();
            await _client.ConnectAsync(HostBox.Text.Trim(), port);
            _stream = _client.GetStream();
            ConnectButton.Content = "Connected";
            SetActionButtons(false);
            StatusText.Text = "Connected. Waiting for table state...";
            await SendAsync(new ClientMessage { Type = ClientMessageType.JoinTable, PlayerName = _playerName, IsHuman = true, TableId = _tableId });
            _ = ReceiveLoopAsync(_stream);
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Connection failed: {exception.Message}";
            Disconnect();
        }
    }

    private async Task ReceiveLoopAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (bytesRead == 0)
                {
                    break;
                }

                _pendingPayload += Encoding.UTF8.GetString(buffer, 0, bytesRead);
                var lines = _pendingPayload.Split('\n');
                _pendingPayload = lines[^1];

                // Coalesce same-batch state updates into the latest one only, and dispatch without awaiting the UI
                // thread: the network read loop must never stall behind rendering, or the socket falls permanently
                // behind and the client freezes on a stale state while the server has moved on.
                ServerMessage? latestState = null;
                foreach (var line in lines[..^1].Where(line => !string.IsNullOrWhiteSpace(line)))
                {
                    var message = ProtocolSerializer.Deserialize<ServerMessage>(line.Trim());
                    if (message is null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(message.Error))
                    {
                        if (latestState is not null)
                        {
                            var stateToApply = latestState;
                            _ = Dispatcher.BeginInvoke(() => SafeHandleMessage(stateToApply));
                            latestState = null;
                        }

                        _ = Dispatcher.BeginInvoke(() => SafeHandleMessage(message));
                    }
                    else
                    {
                        latestState = message;
                    }
                }

                if (latestState is not null)
                {
                    _ = Dispatcher.BeginInvoke(() => SafeHandleMessage(latestState));
                }
            }
        }
        catch (Exception exception)
        {
            await Dispatcher.InvokeAsync(() => StatusText.Text = $"Connection closed: {exception.Message}");
        }
        finally
        {
            await Dispatcher.InvokeAsync(Disconnect);
        }
    }

    private void SafeHandleMessage(ServerMessage message)
    {
        try
        {
            HandleMessage(message);
        }
        catch (Exception exception)
        {
            // A rendering bug must never silently freeze the UI thread or crash the whole app.
            StatusText.Text = $"UI update failed: {exception.Message}";
        }
    }

    private void HandleMessage(ServerMessage message)
    {
        var error = message.Error;
        if (!string.IsNullOrWhiteSpace(message.Error))
        {
            StatusText.Text = message.Error;
        }

        if (message.TableState is null)
        {
            return;
        }

        _table = message.TableState;
        var currentPlayer = _table.Players.ElementAtOrDefault(_table.CurrentPlayerIndex);
        var localPlayer = _table.Players.FirstOrDefault(player => string.Equals(player.Name, _playerName, StringComparison.OrdinalIgnoreCase));
        var currentBets = _table.Players.Sum(player => player.Bet);
        PotChipText.Text = Math.Max(0, _table.Pot - currentBets).ToString();
        _communityCards.Reset(_table.CommunityCards.Select(card => CardAsset(card.Display)));
        _players.Reset(_table.Players.Select((player, index) => new PlayerRow(
            player,
            player.Name == currentPlayer?.Name,
            _table.RecentActions.LastOrDefault(action => string.Equals(action.PlayerName, player.Name, StringComparison.OrdinalIgnoreCase)),
            index,
            _table.Players.Count)));
        _bets.Reset(_table.Players
            .Select((player, index) => new BetRow(player, index, _table.Players.Count))
            .Where(bet => bet.IsVisible));
        _actions.Reset(_table.RecentActions.Select(action => $"{action.PlayerName}: {action.Action} {action.Amount} ({action.Round})"));
        if (_table.CurrentRound == "Showdown")
        {
            _actions.Add($"SHOWDOWN: {_table.Winner ?? "result pending"} - {_table.WinningHand ?? "evaluating"}");
        }
        var wasEliminated = string.Equals(_table.EliminatedPlayerName, _playerName, StringComparison.OrdinalIgnoreCase);
        var isShowdownParticipant = _table.CurrentRound == "Showdown" &&
            _table.ShowdownParticipants.Contains(_playerName, StringComparer.OrdinalIgnoreCase);
        var hasConfirmedShowdown = _table.ShowdownConfirmedPlayers.Contains(_playerName, StringComparer.OrdinalIgnoreCase);
        NextHandButton.Visibility = isShowdownParticipant && !hasConfirmedShowdown && !wasEliminated
            ? Visibility.Visible
            : Visibility.Collapsed;
        CloseTableButton.Visibility = wasEliminated ? Visibility.Visible : Visibility.Collapsed;

        if (wasEliminated)
        {
            StatusText.Text = "Tu as perdu. Tu peux fermer la table.";
            SetActionButtons(false);
        }
        else if (_table.IsGameOver)
        {
            StatusText.Text = $"FINAL WINNER: {_table.FinalWinner ?? _table.Winner ?? "unknown"}";
            SetActionButtons(false);
        }
        else if (!_table.GameStarted)
        {
            StatusText.Text = $"En attente des autres joueurs ({_table.Players.Count}/{_table.ExpectedPlayerCount})...";
            SetActionButtons(false);
        }
        else if (localPlayer is not null && !localPlayer.IsActive && localPlayer.Stack == 0)
        {
            StatusText.Text = "You have been eliminated. Spectating the rest of the game...";
            SetActionButtons(false);
        }
        else if (_table.CurrentRound == "Showdown")
        {
            StatusText.Text = hasConfirmedShowdown
                ? "Showdown validé. En attente des autres joueurs..."
                : $"Showdown: {_table.Winner ?? "result pending"} - {_table.WinningHand ?? "evaluating"}";
            SetActionButtons(false);
        }
        else if (string.Equals(currentPlayer?.Name, _playerName, StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Your turn.";
            SetActionButtons(localPlayer?.IsActive == true);
        }
        else
        {
            StatusText.Text = $"Waiting for {currentPlayer?.Name ?? "the next player"}.";
            SetActionButtons(false);
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            StatusText.Text = error;
        }
    }

    private async void CheckButton_Click(object sender, RoutedEventArgs e) => await SendActionAsync(ActionType.Check);
    private async void CallButton_Click(object sender, RoutedEventArgs e) => await SendActionAsync(ActionType.Call);
    private async void BetButton_Click(object sender, RoutedEventArgs e) => await SendActionAsync(ActionType.Bet, true);
    private async void RaiseButton_Click(object sender, RoutedEventArgs e) => await SendActionAsync(ActionType.Raise, true);
    private async void FoldButton_Click(object sender, RoutedEventArgs e) => await SendActionAsync(ActionType.Fold);
    private async void AllInButton_Click(object sender, RoutedEventArgs e) => await SendActionAsync(ActionType.AllIn);
    private async void NextHandButton_Click(object sender, RoutedEventArgs e)
    {
        NextHandButton.Visibility = Visibility.Collapsed;
        await SendAsync(new ClientMessage { Type = ClientMessageType.NextHand, PlayerName = _playerName, TableId = _tableId });
    }
    private void CloseTableButton_Click(object sender, RoutedEventArgs e) => Close();

    private async Task SendActionAsync(ActionType action, bool requiresAmount = false)
    {
        if (_stream is null || _table is null)
        {
            return;
        }

        var amount = 0;
        if (requiresAmount && !int.TryParse(AmountBox.Text, out amount))
        {
            StatusText.Text = "Enter a valid amount.";
            return;
        }

        SetActionButtons(false);
        await SendAsync(new ClientMessage
        {
            Type = ClientMessageType.PlayerAction,
            PlayerName = _playerName,
            TableId = _tableId,
            Action = new PlayerActionRequest(_playerName, action, amount, "desktop input")
        });
    }

    private async Task SendAsync(ClientMessage message)
    {
        if (_stream is null)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(ProtocolSerializer.Serialize(message) + "\n");
        await _stream.WriteAsync(bytes);
    }

    private static string CardAsset(string display)
    {
        return $"/Poker.DesktopClient;component/Assets/{display}.png";
    }

    private void SetActionButtons(bool isMyTurn)
    {
        var localPlayer = isMyTurn
            ? _table?.Players.FirstOrDefault(player => string.Equals(player.Name, _playerName, StringComparison.OrdinalIgnoreCase))
            : null;

        if (_table is null || localPlayer is null || !localPlayer.IsActive)
        {
            CheckButton.IsEnabled = false;
            CallButton.IsEnabled = false;
            BetButton.IsEnabled = false;
            RaiseButton.IsEnabled = false;
            FoldButton.IsEnabled = false;
            AllInButton.IsEnabled = false;
            AmountBox.IsEnabled = false;
            return;
        }

        var highestBet = _table.Players.Where(player => player.IsActive).Select(player => player.Bet).DefaultIfEmpty(0).Max();
        var amountToCall = Math.Max(0, highestBet - localPlayer.Bet);
        var minimumRaise = highestBet - localPlayer.Bet + 1;

        var canCheck = amountToCall == 0;
        var canCall = amountToCall > 0 && localPlayer.Stack > 0;
        var canBet = highestBet == 0 && localPlayer.Stack > 0;
        var canRaise = highestBet > 0 && localPlayer.Stack >= minimumRaise;
        var canAllIn = localPlayer.Stack > 0;

        CheckButton.IsEnabled = canCheck;
        CallButton.IsEnabled = canCall;
        BetButton.IsEnabled = canBet;
        RaiseButton.IsEnabled = canRaise;
        FoldButton.IsEnabled = true;
        AllInButton.IsEnabled = canAllIn;
        AmountBox.IsEnabled = canBet || canRaise;

        if (canBet)
        {
            AmountBox.Text = Math.Clamp(Math.Max(_table.Pot, 1), 1, localPlayer.Stack).ToString();
        }
        else if (canRaise)
        {
            AmountBox.Text = Math.Clamp(_table.Pot * 2, minimumRaise, localPlayer.Stack).ToString();
        }
    }

    private void Disconnect()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        ConnectButton.Content = "Connect";
        SetActionButtons(false);
    }

    protected override void OnClosed(EventArgs e)
    {
        Disconnect();
        base.OnClosed(e);
    }
}

public sealed class PlayerRow
{
    public string Name { get; }
    public int Stack { get; }
    public IReadOnlyList<CardVisual> Cards { get; }
    public double PositionX { get; }
    public double PositionY { get; }
    public double BoxWidth { get; }
    public double ChipWidth { get; }
    public double ChipHeight { get; }
    public string BorderColor { get; }
    public string LastAction { get; }
    public string ChipAsset { get; }
    public string ChipValue { get; }
    public Visibility DealerTokenVisibility { get; }

    public PlayerRow(PlayerState player, bool isCurrent, ActionLogEntry? lastAction, int index, int playerCount)
    {
        Name = isCurrent ? $"> {player.Name}" : player.Name;
        Stack = player.Stack;
        LastAction = lastAction is null ? "No action yet" : $"last: {lastAction.Action} {lastAction.Amount}";
        BorderColor = isCurrent ? "#E6B85C" : "#31545B";
        ChipAsset = "/Poker.DesktopClient;component/Assets/chip100.png";
        ChipValue = player.Stack.ToString();
        DealerTokenVisibility = player.IsDealer ? Visibility.Visible : Visibility.Collapsed;
        (PositionX, PositionY) = GetPosition(index, playerCount);
        (BoxWidth, _) = SeatLayout.GetPlayerBoxSize(playerCount);
        (ChipWidth, ChipHeight) = SeatLayout.GetChipSize(playerCount);
        var (cardWidth, cardHeight) = SeatLayout.GetCardSize(playerCount);
        Cards = player.HoleCards.Count > 0
            ? player.HoleCards.Select(card => new CardVisual(CardAsset(card.Display), cardWidth, cardHeight)).ToList()
            : player.IsActive
                ? new[] { new CardVisual(CardAsset("back"), cardWidth, cardHeight), new CardVisual(CardAsset("back"), cardWidth, cardHeight) }
                : Array.Empty<CardVisual>();
    }

    private static string CardAsset(string display)
    {
        return $"/Poker.DesktopClient;component/Assets/{display}.png";
    }

    private static (double X, double Y) GetPosition(int index, int playerCount)
    {
        return SeatLayout.GetPlayerPosition(index, playerCount);
    }
}

public sealed record CardVisual(string Asset, double Width, double Height);

public sealed class BetRow
{
    public string BetValue { get; }
    public string ChipAsset { get; } = "/Poker.DesktopClient;component/Assets/chip100.png";
    public bool IsVisible { get; }
    public double PositionX { get; }
    public double PositionY { get; }

    public BetRow(PlayerState player, int index, int playerCount)
    {
        BetValue = player.Bet.ToString();
        IsVisible = player.Bet > 0 && player.IsActive;
        (PositionX, PositionY) = GetPosition(index, playerCount);
    }

    private static (double X, double Y) GetPosition(int index, int playerCount)
    {
        return SeatLayout.GetBetPosition(index, playerCount);
    }
}

/// <summary>Computes seat/bet positions evenly spread around the table oval for 2 to 8 players.</summary>
internal static class SeatLayout
{
    public static (double X, double Y) GetPlayerPosition(int index, int playerCount)
    {
        var radians = GetSeatAngleRadians(index, playerCount);
        return (348 + 348 * Math.Cos(radians), 209 + 201 * Math.Sin(radians));
    }

    public static (double X, double Y) GetBetPosition(int index, int playerCount)
    {
        var radians = GetSeatAngleRadians(index, playerCount);
        return (419 + 210 * Math.Cos(radians), 278 + 95 * Math.Sin(radians));
    }

    // 7-8 seats need smaller boxes/cards to fit the angular spacing without overlapping.
    public static (double Width, double Height) GetPlayerBoxSize(int playerCount)
    {
        return playerCount >= 7 ? (150, 128) : (204, 158);
    }

    public static (double Width, double Height) GetCardSize(int playerCount)
    {
        return playerCount >= 7 ? (42, 59) : (58, 81);
    }

    public static (double Width, double Height) GetChipSize(int playerCount)
    {
        return playerCount >= 7 ? (30, 22) : (42, 30);
    }

    private static double GetSeatAngleRadians(int index, int playerCount)
    {
        var count = Math.Max(playerCount, 1);
        // Heads-up keeps the classic left/right layout instead of top/bottom.
        var degrees = count == 2
            ? (index == 0 ? 180 : 0)
            : -90 + index * (360.0 / count);
        return degrees * Math.PI / 180.0;
    }
}

internal static class CollectionExtensions
{
    public static void Reset<T>(this ObservableCollection<T> collection, IEnumerable<T> values)
    {
        collection.Clear();
        foreach (var value in values)
        {
            collection.Add(value);
        }
    }
}
