using Poker.Protocol;

namespace Poker.Core;

public sealed class PokerGameEngine
{
    private readonly Random _random = new();
    private readonly HandEvaluator _handEvaluator = new();

    public List<Card> CreateDeck()
    {
        var ranks = new[] { "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K", "A" };
        var suits = new[] { "S", "H", "D", "C" };

        var cards = new List<Card>();
        foreach (var rank in ranks)
        {
            foreach (var suit in suits)
            {
                cards.Add(new Card { Rank = rank, Suit = suit });
            }
        }

        return cards;
    }

    public TableState StartNewGame(string tableId, IEnumerable<string> playerNames, int startingStack, int smallBlind = 10, int? expectedPlayerCount = null)
    {
        var players = playerNames
            .Select((name, index) => new PlayerState
            {
                Name = name,
                Stack = startingStack,
                Bet = 0,
                IsDealer = index == 0,
                IsActive = true
            })
            .ToList();

        var table = new TableState
        {
            TableId = tableId,
            Players = players,
            Deck = new List<Card>(),
            SmallBlind = smallBlind,
            BigBlind = smallBlind * 2,
            Pot = 0,
            CurrentRound = "Pre-Flop",
            CommunityCards = new List<Card>(),
            DealerIndex = players.Count == 2 ? 1 : 0,
            CurrentPlayerIndex = 0,
            HandsPlayed = 0,
            BlindLevel = 0,
            AlivePlayerCount = players.Count,
            InitialSmallBlind = smallBlind,
            InitialBigBlind = smallBlind * 2,
            ExpectedPlayerCount = expectedPlayerCount ?? players.Count,
            GameStarted = false
        };

        TryStartGameIfReady(table);

        return table;
    }

    // Deals hole cards and posts blinds once enough players have joined; a no-op (returns false) until then.
    public bool TryStartGameIfReady(TableState table)
    {
        if (table.GameStarted || table.Players.Count < table.ExpectedPlayerCount)
        {
            return false;
        }

        table.Deck = ShuffleDeck(CreateDeck());
        foreach (var player in table.Players.Where(player => player.IsActive))
        {
            player.HoleCards = DrawCards(table.Deck, 2);
        }

        SetupBlinds(table);
        table.GameStarted = true;
        return true;
    }


    public List<Card> ShuffleDeck(IEnumerable<Card> cards)
    {
        var deck = cards.ToList();
        for (var i = deck.Count - 1; i > 0; i--)
        {
            var j = _random.Next(0, i + 1);
            (deck[i], deck[j]) = (deck[j], deck[i]);
        }

        return deck;
    }

    public TexasHoldemGameState CreateTexasHoldemGame(string tableId, IEnumerable<string> playerNames, int startingStack)
    {
        var players = playerNames
            .Select((name, index) => new PlayerState
            {
                Name = name,
                Stack = startingStack,
                Bet = 0,
                IsDealer = index == 0,
                IsActive = true
            })
            .ToList();

        var deck = ShuffleDeck(CreateDeck());

        foreach (var player in players)
        {
            player.HoleCards = DrawCards(deck, 2);
        }

        return new TexasHoldemGameState
        {
            TableId = tableId,
            Players = players,
            Deck = deck,
            Pot = 0,
            SmallBlind = 10,
            BigBlind = 20,
            CurrentRound = "Pre-Flop"
        };
    }

    public List<Card> DealCommunityCards(TexasHoldemGameState state, int count)
    {
        var result = new List<Card>();

        for (var i = 0; i < count; i++)
        {
            if (state.Deck.Count == 0)
            {
                break;
            }

            var card = state.Deck[0];
            state.Deck.RemoveAt(0);
            result.Add(card);
        }

        state.CommunityCards.AddRange(result);
        return result;
    }

    public void ApplyAction(TableState table, PlayerActionRequest request)
    {
        if (table.IsGameOver)
        {
            throw new InvalidOperationException("The game is over.");
        }

        var player = table.Players.FirstOrDefault(p => string.Equals(p.Name, request.PlayerName, StringComparison.OrdinalIgnoreCase));
        if (player is null)
        {
            throw new InvalidOperationException($"Player {request.PlayerName} does not exist at the table.");
        }

        if (table.Players.Count > 0 && table.CurrentPlayerIndex >= 0 && table.CurrentPlayerIndex < table.Players.Count)
        {
            var currentPlayer = table.Players[table.CurrentPlayerIndex];
            if (!string.Equals(currentPlayer.Name, player.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"It is {currentPlayer.Name}'s turn, not {player.Name}'s.");
            }
        }

        if (!player.IsActive)
        {
            return;
        }

        var highestBet = table.Players
            .Where(activePlayer => activePlayer.IsActive)
            .Max(activePlayer => activePlayer.Bet);
        var amountToCall = highestBet - player.Bet;

        switch (request.Action)
        {
            case ActionType.Check:
                if (amountToCall > 0)
                {
                    throw new InvalidOperationException("A player cannot check while facing a bet.");
                }

                table.RecentActions.Add(new ActionLogEntry { PlayerName = player.Name, Action = ActionType.Check, Amount = 0, Round = table.CurrentRound });
                break;

            case ActionType.Call:
                if (amountToCall <= 0)
                {
                    throw new InvalidOperationException("Call is not legal when there is no bet to match.");
                }

                if (request.Amount != 0 && request.Amount != amountToCall)
                {
                    throw new InvalidOperationException($"Call must match exactly {amountToCall} chips.");
                }

                ApplyChipTransfer(player, amountToCall, table);
                table.RecentActions.Add(new ActionLogEntry { PlayerName = player.Name, Action = ActionType.Call, Amount = amountToCall, Round = table.CurrentRound });
                break;

            case ActionType.Bet:
                if (request.Amount <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.Amount), "Bet amount must be greater than zero.");
                }

                if (highestBet > 0)
                {
                    throw new InvalidOperationException("Bet is not legal after a bet has already been made; use raise.");
                }

                ApplyChipTransfer(player, request.Amount, table);
                table.RecentActions.Add(new ActionLogEntry { PlayerName = player.Name, Action = ActionType.Bet, Amount = request.Amount, Round = table.CurrentRound });
                break;

            case ActionType.Raise:
                if (request.Amount <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.Amount), "Raise amount must be greater than zero.");
                }

                if (highestBet <= 0 || player.Bet + request.Amount <= highestBet)
                {
                    throw new InvalidOperationException("Raise must increase the current highest bet.");
                }

                ApplyChipTransfer(player, request.Amount, table);
                table.RecentActions.Add(new ActionLogEntry { PlayerName = player.Name, Action = ActionType.Raise, Amount = request.Amount, Round = table.CurrentRound });
                break;

            case ActionType.Fold:
                player.IsActive = false;
                table.RecentActions.Add(new ActionLogEntry { PlayerName = player.Name, Action = ActionType.Fold, Amount = 0, Round = table.CurrentRound });
                var remainingPlayers = table.Players.Where(activePlayer => activePlayer.IsActive).ToList();
                if (remainingPlayers.Count == 1)
                {
                    table.Winner = remainingPlayers[0].Name;
                }
                break;

            case ActionType.AllIn:
                var amountToAllIn = player.Stack;
                player.Stack = 0;
                player.Bet += amountToAllIn;
                player.TotalPotContribution += amountToAllIn;
                table.Pot += amountToAllIn;
                table.RecentActions.Add(new ActionLogEntry { PlayerName = player.Name, Action = ActionType.AllIn, Amount = amountToAllIn, Round = table.CurrentRound });
                break;

            default:
                throw new ArgumentOutOfRangeException();
        }

        player.HasActed = true;
        table.CurrentPlayerIndex = GetNextActivePlayerIndex(table, table.CurrentPlayerIndex);
    }

    // Self-healing guard: if the current seat can't actually act (folded, busted, or a stale index),
    // nobody would ever respond and the game would freeze; move on to a seat that can act.
    public void EnsureCurrentPlayerIsActionable(TableState table)
    {
        if (table.Players.Count == 0)
        {
            return;
        }

        var current = table.Players.ElementAtOrDefault(table.CurrentPlayerIndex);
        if (current is not null && current.IsActive && current.Stack > 0)
        {
            return;
        }

        table.CurrentPlayerIndex = GetNextActivePlayerIndex(table, table.CurrentPlayerIndex);
    }

    public bool IsBettingRoundComplete(TableState table)
    {
        var activePlayers = table.Players.Where(player => player.IsActive).ToList();
        if (activePlayers.Count <= 1)
        {
            return true;
        }

        var highestBet = activePlayers.Max(player => player.Bet);
        // Players who are all-in (Stack == 0) can never act again, so they can't block round completion.
        return activePlayers.Where(player => player.Stack > 0).All(player => player.HasActed && player.Bet == highestBet);
    }

    public bool IsAllInHand(TableState table)
    {
        var activePlayers = table.Players.Where(player => player.IsActive).ToList();
        if (activePlayers.Count < 2)
        {
            return false;
        }

        var fundedPlayers = activePlayers.Count(player => player.Stack > 0);
        if (fundedPlayers == 0)
        {
            return true;
        }

        // Exactly one player still has chips: no one can call or fold to any further bet from them, so once
        // they've settled the current round (called/checked) the rest of the board must run out automatically.
        // If they still owe a call/fold decision on a fresh bet, IsBettingRoundComplete correctly stays false.
        return fundedPlayers == 1 && IsBettingRoundComplete(table);
    }

    public void RunOutAllInHand(TableState table)
    {
        if (!IsAllInHand(table))
        {
            throw new InvalidOperationException("The hand cannot be run out because not all active players are all-in.");
        }

        while (table.CurrentRound != "Showdown")
        {
            AdvanceRound(table);
        }
    }

    public void AdvanceRound(TableState table)
    {
        var cardsToReveal = table.CurrentRound switch
        {
            "Pre-Flop" => 3,
            "Flop" => 1,
            "Turn" => 1,
            _ => 0
        };

        if (cardsToReveal > 0)
        {
            table.CommunityCards.AddRange(DrawCards(table.Deck, cardsToReveal));
        }

        foreach (var player in table.Players)
        {
            player.Bet = 0;
            player.HasActed = false;
        }

        table.CurrentRound = table.CurrentRound switch
        {
            "Pre-Flop" => "Flop",
            "Flop" => "Turn",
            "Turn" => "River",
            _ => "Showdown"
        };

        if (table.CurrentRound == "Showdown")
        {
            ResolveShowdown(table);
        }

        table.CurrentPlayerIndex = GetFirstPostFlopPlayerIndex(table);
    }

    public void ResolveShowdown(TableState table)
    {
        var activePlayers = table.Players.Where(player => player.IsActive).ToList();
        if (activePlayers.Count == 0)
        {
            table.Winner = null;
            table.WinningHand = null;
            return;
        }

        var evaluations = activePlayers.ToDictionary(
            player => player.Name,
            player => _handEvaluator.Evaluate(player.HoleCards.Concat(table.CommunityCards)),
            StringComparer.OrdinalIgnoreCase);
        var comparer = new HandValueComparer();

        // Side pots: chips are only contested among the players who actually put them in, capped at each
        // player's total contribution this hand, so a smaller all-in stack can never win more than it risked.
        var contributors = table.Players.Where(player => player.TotalPotContribution > 0).ToList();
        var levels = contributors.Select(player => player.TotalPotContribution).Distinct().OrderBy(value => value).ToList();

        var winnerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HandEvaluationResult? bestOverall = null;
        string? bestHandSummary = null;
        var previousLevel = 0;

        foreach (var level in levels)
        {
            var layerSize = level - previousLevel;
            previousLevel = level;
            if (layerSize <= 0)
            {
                continue;
            }

            var layerContributors = contributors.Where(player => player.TotalPotContribution >= level).ToList();
            var potAmount = layerSize * layerContributors.Count;
            var eligiblePlayers = layerContributors.Where(player => player.IsActive).ToList();
            if (potAmount <= 0 || eligiblePlayers.Count == 0)
            {
                continue;
            }

            var best = eligiblePlayers
                .OrderByDescending(player => (int)evaluations[player.Name].Rank)
                .ThenByDescending(player => evaluations[player.Name].Values, comparer)
                .First();
            var bestEvaluation = evaluations[best.Name];
            var layerWinners = eligiblePlayers
                .Where(player => evaluations[player.Name].Rank == bestEvaluation.Rank &&
                    comparer.Compare(evaluations[player.Name].Values, bestEvaluation.Values) == 0)
                .ToList();

            var share = potAmount / layerWinners.Count;
            var remainder = potAmount % layerWinners.Count;
            foreach (var winner in layerWinners)
            {
                winner.Stack += share + (remainder-- > 0 ? 1 : 0);
                winnerNames.Add(winner.Name);
            }

            if (bestOverall is null || (int)bestEvaluation.Rank > (int)bestOverall.Rank ||
                ((int)bestEvaluation.Rank == (int)bestOverall.Rank && comparer.Compare(bestEvaluation.Values, bestOverall.Values) > 0))
            {
                bestOverall = bestEvaluation;
                bestHandSummary = bestEvaluation.Summary;
            }
        }

        table.Pot = 0;
        table.Winner = winnerNames.Count > 0 ? string.Join(", ", winnerNames) : null;
        table.WinningHand = bestHandSummary;
    }

    public bool StartNextHand(TableState table)
    {
        if (table.IsGameOver)
        {
            return false;
        }

        var winners = (table.Winner ?? string.Empty)
            .Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (winners.Length > 0 && table.Pot > 0)
        {
            var share = table.Pot / winners.Length;
            var remainder = table.Pot % winners.Length;
            foreach (var player in table.Players.Where(player => winners.Contains(player.Name, StringComparer.OrdinalIgnoreCase)))
            {
                player.Stack += share + (remainder-- > 0 ? 1 : 0);
            }
        }

        var playersWithChips = table.Players.Where(player => player.Stack > 0).ToList();
        if (playersWithChips.Count < 2)
        {
            table.IsGameOver = true;
            table.FinalWinner = playersWithChips.SingleOrDefault()?.Name ?? table.Winner;
            return false;
        }

        table.AlivePlayerCount = playersWithChips.Count;
        table.HandsPlayed++;
        var nextDealerIndex = GetNextDealerIndex(table, table.DealerIndex);
        foreach (var player in table.Players)
        {
            player.IsActive = player.Stack > 0;
            player.Bet = 0;
            player.HasActed = false;
            player.HoleCards = new List<Card>();
            player.IsDealer = false;
            player.TotalPotContribution = 0;
        }

        table.DealerIndex = nextDealerIndex;
        table.Players[table.DealerIndex].IsDealer = true;
        table.Deck = ShuffleDeck(CreateDeck());
        foreach (var player in table.Players.Where(player => player.IsActive))
        {
            player.HoleCards = DrawCards(table.Deck, 2);
        }

        table.Pot = 0;
        table.CurrentRound = "Pre-Flop";
        table.CommunityCards = new List<Card>();
        table.Winner = null;
        table.WinningHand = null;
        table.FinalWinner = null;
        table.IsGameOver = false;
        table.RecentActions = new List<ActionLogEntry>();
        SetupBlinds(table);
        return true;
    }

    private void SetupBlinds(TableState table)
    {
        var activePlayers = table.Players.Where(player => player.IsActive).ToList();
        if (activePlayers.Count < 2)
        {
            return;
        }

        table.SmallBlindIndex = GetNextActivePlayerIndex(table, table.DealerIndex);
        table.BigBlindIndex = table.Players.Count == 2
            ? table.DealerIndex
            : GetNextActivePlayerIndex(table, table.SmallBlindIndex);

        ApplyBlind(table, table.SmallBlindIndex, table.SmallBlind);
        ApplyBlind(table, table.BigBlindIndex, table.BigBlind);

        table.CurrentPlayerIndex = table.Players.Count == 2
            ? table.SmallBlindIndex
            : GetNextActivePlayerIndex(table, table.BigBlindIndex);
    }

    private static void ApplyBlind(TableState table, int playerIndex, int blindAmount)
    {
        var player = table.Players[playerIndex];
        var amount = Math.Min(player.Stack, blindAmount);
        player.Stack -= amount;
        player.Bet += amount;
        player.TotalPotContribution += amount;
        table.Pot += amount;
    }

    private sealed class HandValueComparer : IComparer<List<int>>
    {
        public int Compare(List<int>? left, List<int>? right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            for (var index = 0; index < Math.Min(left.Count, right.Count); index++)
            {
                var comparison = left[index].CompareTo(right[index]);
                if (comparison != 0)
                {
                    return comparison;
                }
            }

            return left.Count.CompareTo(right.Count);
        }
    }

    private static List<Card> DrawCards(List<Card> deck, int count)
    {
        var result = new List<Card>();

        for (var i = 0; i < count && deck.Count > 0; i++)
        {
            var card = deck[0];
            deck.RemoveAt(0);
            result.Add(card);
        }

        return result;
    }

    private static void ApplyChipTransfer(PlayerState player, int amount, TableState table)
    {
        if (player.Stack < amount)
        {
            throw new InvalidOperationException($"Player {player.Name} cannot bet {amount}; stack is {player.Stack}.");
        }

        player.Stack -= amount;
        player.Bet += amount;
        player.TotalPotContribution += amount;
        table.Pot += amount;
    }

    private static int GetNextActivePlayerIndex(TableState table, int currentIndex)
    {
        if (table.Players.Count == 0)
        {
            return 0;
        }

        var nextIndex = currentIndex;
        for (var i = 0; i < table.Players.Count; i++)
        {
            nextIndex = (nextIndex + 1) % table.Players.Count;
            // All-in players (Stack == 0) have nothing left to act with; skip them.
            if (table.Players[nextIndex].IsActive && table.Players[nextIndex].Stack > 0)
            {
                return nextIndex;
            }
        }

        return currentIndex;
    }

    private static int GetFirstPostFlopPlayerIndex(TableState table)
    {
        return GetNextActivePlayerIndex(table, table.DealerIndex);
    }

    private static int GetNextPlayerIndex(TableState table, int currentIndex)
    {
        if (table.Players.Count == 0)
        {
            return 0;
        }

        return (currentIndex + 1) % table.Players.Count;
    }

    // Dealer rotation must skip permanently eliminated (Stack == 0) seats, unlike the per-hand IsActive fold
    // flag which would wrongly skip a funded player who simply folded in the hand that just ended.
    private static int GetNextDealerIndex(TableState table, int currentIndex)
    {
        if (table.Players.Count == 0)
        {
            return 0;
        }

        var nextIndex = currentIndex;
        for (var i = 0; i < table.Players.Count; i++)
        {
            nextIndex = (nextIndex + 1) % table.Players.Count;
            if (table.Players[nextIndex].Stack > 0)
            {
                return nextIndex;
            }
        }

        return currentIndex;
    }
}
