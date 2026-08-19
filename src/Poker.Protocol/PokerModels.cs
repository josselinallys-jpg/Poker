using System.Text.Json.Serialization;

namespace Poker.Protocol;

public enum ActionType
{
    Check,
    Bet,
    Call,
    Raise,
    Fold,
    AllIn
}

public sealed record PokerAction(ActionType Action, int Amount, string Reason = "")
{
    public static PokerAction Fold(string reason = "") => new(ActionType.Fold, 0, reason);
    public static PokerAction Check(string reason = "") => new(ActionType.Check, 0, reason);
    public static PokerAction Call(int amount, string reason = "") => new(ActionType.Call, amount, reason);
    public static PokerAction Bet(int amount, string reason = "") => new(ActionType.Bet, amount, reason);
    public static PokerAction Raise(int amount, string reason = "") => new(ActionType.Raise, amount, reason);
    public static PokerAction AllIn(string reason = "") => new(ActionType.AllIn, 0, reason);
}

public sealed class PlayerActionRequest
{
    public PlayerActionRequest(string playerName, ActionType action, int amount, string reason = "")
    {
        PlayerName = playerName;
        Action = action;
        Amount = amount;
        Reason = reason;
    }

    public string PlayerName { get; init; }
    public ActionType Action { get; init; }
    public int Amount { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public sealed class ActionLogEntry
{
    public required string PlayerName { get; init; }
    public required ActionType Action { get; init; }
    public int Amount { get; init; }
    public string Round { get; init; } = "Pre-Flop";
}

public sealed class Card
{
    public required string Rank { get; init; }
    public required string Suit { get; init; }
    public string Display => $"{Rank}{Suit}";
}

public sealed class PlayerState
{
    // Settable (not init-only): a seat's occupant can change between a human and an AI at hand boundaries.
    public required string Name { get; set; }
    public int Stack { get; set; }
    public int Bet { get; set; }
    public bool IsDealer { get; set; }
    public bool IsActive { get; set; } = true;
    public bool HasActed { get; set; }
    public List<Card> HoleCards { get; set; } = new();
    // Total chips this player has put into the pot this hand (across all streets), used to compute side pots.
    public int TotalPotContribution { get; set; }
    // True while this seat is controlled by the server's built-in AI instead of a connected human.
    public bool IsAi { get; set; }
}

public sealed class TableState
{
    public required string TableId { get; init; }
    public List<PlayerState> Players { get; init; } = new();
    [JsonIgnore]
    public List<Card> Deck { get; set; } = new();
    public int SmallBlind { get; set; }
    public int BigBlind { get; set; }
    public int Pot { get; set; }
    public string CurrentRound { get; set; } = "Pre-Flop";
    public List<Card> CommunityCards { get; set; } = new();
    public int DealerIndex { get; set; }
    public int SmallBlindIndex { get; set; }
    public int BigBlindIndex { get; set; }
    public int CurrentPlayerIndex { get; set; }
    public string? Winner { get; set; }
    public string? WinningHand { get; set; }
    public string? FinalWinner { get; set; }
    public string? EliminatedPlayerName { get; set; }
    public List<string> ShowdownParticipants { get; set; } = new();
    public List<string> ShowdownConfirmedPlayers { get; set; } = new();
    public bool IsGameOver { get; set; }
    public List<ActionLogEntry> RecentActions { get; set; } = new();
    // Hand and player counters retained for table state and display.
    public int HandsPlayed { get; set; }
    public int BlindLevel { get; set; }
    public int AlivePlayerCount { get; set; }
    public int InitialSmallBlind { get; set; }
    public int InitialBigBlind { get; set; }
    // Total number of seats at this table; vacant seats are always kept filled by AI.
    public int MaxSeats { get; set; }
    // The table waits (no cards dealt, no blinds posted) until this many players have joined.
    public int ExpectedPlayerCount { get; set; }
    public bool GameStarted { get; set; }
}

public sealed class TexasHoldemGameState
{
    public required string TableId { get; init; }
    public required List<PlayerState> Players { get; init; }
    public required List<Card> Deck { get; init; }
    public List<Card> CommunityCards { get; init; } = new();
    public int Pot { get; set; }
    public int SmallBlind { get; set; }
    public int BigBlind { get; set; }
    public string CurrentRound { get; set; } = "Pre-Flop";
    public List<ActionLogEntry> RecentActions { get; set; } = new();
}
