using Poker.Core;
using Poker.AI;
using Poker.Protocol;

namespace Poker.Tests;

public class TexasHoldemTests
{
    [Fact]
    public void RoyalFlush_IsHighestHand()
    {
        var evaluator = new HandEvaluator();

        var hand = new List<Card>
        {
            new() { Rank = "A", Suit = "S" },
            new() { Rank = "K", Suit = "S" },
            new() { Rank = "Q", Suit = "S" },
            new() { Rank = "J", Suit = "S" },
            new() { Rank = "10", Suit = "S" },
            new() { Rank = "2", Suit = "H" },
            new() { Rank = "3", Suit = "D" }
        };

        var result = evaluator.Evaluate(hand);

        Assert.Equal(HandRank.RoyalFlush, result.Rank);
    }

    [Fact]
    public void StraightFlush_IsRankedAboveFourOfAKind()
    {
        var evaluator = new HandEvaluator();

        var hand = new List<Card>
        {
            new() { Rank = "8", Suit = "C" },
            new() { Rank = "7", Suit = "C" },
            new() { Rank = "6", Suit = "C" },
            new() { Rank = "5", Suit = "C" },
            new() { Rank = "4", Suit = "C" },
            new() { Rank = "A", Suit = "H" },
            new() { Rank = "K", Suit = "D" }
        };

        var result = evaluator.Evaluate(hand);

        Assert.Equal(HandRank.StraightFlush, result.Rank);
    }

    [Fact]
    public void FullHouse_IsRankedAboveFlush()
    {
        var evaluator = new HandEvaluator();

        var hand = new List<Card>
        {
            new() { Rank = "Q", Suit = "S" },
            new() { Rank = "Q", Suit = "H" },
            new() { Rank = "Q", Suit = "D" },
            new() { Rank = "9", Suit = "C" },
            new() { Rank = "9", Suit = "H" },
            new() { Rank = "5", Suit = "D" },
            new() { Rank = "A", Suit = "C" }
        };

        var result = evaluator.Evaluate(hand);

        Assert.Equal(HandRank.FullHouse, result.Rank);
    }

    [Fact]
    public void ClientActionRequest_StoresActionAndChips()
    {
        var request = new PlayerActionRequest("Alice", ActionType.Raise, 150, "max raise");

        Assert.Equal("Alice", request.PlayerName);
        Assert.Equal(ActionType.Raise, request.Action);
        Assert.Equal(150, request.Amount);
        Assert.Equal("max raise", request.Reason);
    }

    [Fact]
    public void ServerGameState_IncludesTableStatePlayersAndActions()
    {
        var table = new TableState
        {
            TableId = "main",
            Players =
            [
                new PlayerState { Name = "Alice", Stack = 1000, Bet = 50, IsDealer = true, IsActive = true },
                new PlayerState { Name = "Bob", Stack = 900, Bet = 25, IsDealer = false, IsActive = true }
            ],
            SmallBlind = 10,
            BigBlind = 20,
            Pot = 75,
            CurrentRound = "Flop",
            CommunityCards =
            [
                new Card { Rank = "A", Suit = "S" },
                new Card { Rank = "K", Suit = "C" },
                new Card { Rank = "Q", Suit = "H" }
            ],
            RecentActions =
            [
                new ActionLogEntry { PlayerName = "Alice", Action = ActionType.Bet, Amount = 50, Round = "Pre-Flop" },
                new ActionLogEntry { PlayerName = "Bob", Action = ActionType.Call, Amount = 50, Round = "Pre-Flop" }
            ]
        };

        Assert.Equal(2, table.Players.Count);
        Assert.Equal(3, table.CommunityCards.Count);
        Assert.Equal(2, table.RecentActions.Count);
        Assert.Equal(ActionType.Bet, table.RecentActions[0].Action);
    }

    [Fact]
    public void ClientActionMessage_SerializesAndDeserializesRoundTrip()
    {
        var message = new ClientMessage
        {
            Type = ClientMessageType.PlayerAction,
            PlayerName = "Alice",
            Action = new PlayerActionRequest("Alice", ActionType.Raise, 150, "strong raise")
        };

        var json = ProtocolSerializer.Serialize(message);
        var roundTrip = ProtocolSerializer.Deserialize<ClientMessage>(json);

        Assert.NotNull(roundTrip);
        Assert.Equal(ClientMessageType.PlayerAction, roundTrip!.Type);
        Assert.Equal("Alice", roundTrip.PlayerName);
        Assert.Equal(ActionType.Raise, roundTrip.Action!.Action);
        Assert.Equal(150, roundTrip.Action.Amount);
    }

    [Fact]
    public void ServerStateMessage_ContainsTableStateAndActions()
    {
        var state = new ServerMessage
        {
            Type = ServerMessageType.GameState,
            TableState = new TableState
            {
                TableId = "table-1",
                Players =
                [
                    new PlayerState { Name = "Alice", Stack = 1000, Bet = 50, IsDealer = true, IsActive = true },
                    new PlayerState { Name = "Bob", Stack = 900, Bet = 50, IsDealer = false, IsActive = true }
                ],
                Pot = 100,
                CurrentRound = "Turn",
                CommunityCards =
                [
                    new Card { Rank = "A", Suit = "S" },
                    new Card { Rank = "Q", Suit = "H" },
                    new Card { Rank = "7", Suit = "D" },
                    new Card { Rank = "9", Suit = "C" }
                ],
                RecentActions =
                [
                    new ActionLogEntry { PlayerName = "Alice", Action = ActionType.Bet, Amount = 50, Round = "Turn" }
                ]
            }
        };

        var json = ProtocolSerializer.Serialize(state);
        var roundTrip = ProtocolSerializer.Deserialize<ServerMessage>(json);

        Assert.NotNull(roundTrip);
        Assert.Equal(ServerMessageType.GameState, roundTrip!.Type);
        Assert.Equal("table-1", roundTrip.TableState!.TableId);
        Assert.Equal(4, roundTrip.TableState.CommunityCards.Count);
        Assert.Equal(ActionType.Bet, roundTrip.TableState.RecentActions[0].Action);
    }

    [Fact]
    public void StartNewGame_InitializesDealerAndCurrentPlayer()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie", "Dana" }, 1000);

        Assert.Equal(0, table.DealerIndex);
        Assert.Equal(3, table.CurrentPlayerIndex);
        Assert.Equal(1, table.SmallBlindIndex);
        Assert.Equal(2, table.BigBlindIndex);
        Assert.Equal(10, table.SmallBlind);
        Assert.Equal(20, table.BigBlind);
    }

    [Fact]
    public void ApplyAction_UpdatesPotAndStackForBetAndCall()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie", "Dana" }, 1000);

        engine.ApplyAction(table, new PlayerActionRequest("Dana", ActionType.Raise, 50, "raise"));
        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Call, 0, "call"));

        Assert.Equal(130, table.Pot);
        Assert.Equal(950, table.Players[0].Stack);
        Assert.Equal(990, table.Players[1].Stack);
        Assert.Equal(980, table.Players[2].Stack);
        Assert.Equal(950, table.Players[3].Stack);
    }

    [Fact]
    public void ApplyAction_RejectsActionFromWrongPlayer()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie", "Dana" }, 1000);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Bet, 50, "bet")));

        Assert.Contains("Dana", exception.Message);
    }

    [Fact]
    public void BettingRound_AdvancesOnlyAfterAllActivePlayersAct()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);

        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Call, 0));

        Assert.Equal("Pre-Flop", table.CurrentRound);
        Assert.Equal(1, table.CurrentPlayerIndex);

        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.Check, 0));

        Assert.True(engine.IsBettingRoundComplete(table));
        engine.AdvanceRound(table);

        Assert.Equal("Flop", table.CurrentRound);
        Assert.Equal(3, table.CommunityCards.Count);
        Assert.Equal(0, table.CurrentPlayerIndex);
    }

    [Fact]
    public void HeadsUp_DealerIsBigBlindAndSmallBlindActsFirstPreFlop()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);

        Assert.Equal(1, table.DealerIndex);
        Assert.Equal(0, table.SmallBlindIndex);
        Assert.Equal(1, table.BigBlindIndex);
        Assert.Equal(0, table.CurrentPlayerIndex);
        Assert.Equal(10, table.Players[0].Bet);
        Assert.Equal(20, table.Players[1].Bet);
        Assert.Equal(30, table.Pot);
    }

    [Fact]
    public void ApplyAction_RejectsIllegalBettingAmountsAndActions()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);

        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Raise, 40));

        var wrongCall = Assert.Throws<InvalidOperationException>(() =>
            engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.Call, 25)));
        Assert.Contains("30", wrongCall.Message);

        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.Fold, 0));

        Assert.False(table.Players[1].IsActive);
        Assert.Equal(70, table.Pot);
        Assert.Equal("Alice", table.Winner);
    }

    [Fact]
    public void Call_UsesTheAmountRequiredByTheCurrentBet()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);

        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Raise, 40));
        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.Call, 0));

        Assert.Equal(100, table.Pot);
        Assert.Equal(950, table.Players[0].Stack);
    }

    [Fact]
    public void StartNewGame_DealsUniqueHoleCardsAndKeepsRemainingDeck()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        var dealtCards = table.Players.SelectMany(player => player.HoleCards).ToList();

        Assert.Equal(2, table.Players[0].HoleCards.Count);
        Assert.Equal(2, table.Players[1].HoleCards.Count);
        Assert.Equal(4, dealtCards.Select(card => card.Display).Distinct().Count());
        Assert.Equal(48, table.Deck.Count);
    }

    [Fact]
    public void AdvanceRound_ProgressesFromPreFlopToFlopToTurnToRiver()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie", "Dana" }, 1000);

        engine.AdvanceRound(table);
        Assert.Equal("Flop", table.CurrentRound);

        engine.AdvanceRound(table);
        Assert.Equal("Turn", table.CurrentRound);

        engine.AdvanceRound(table);
        Assert.Equal("River", table.CurrentRound);
    }

    [Fact]
    public void PostFlopTurnOrder_StartsAfterDealerAndEndsWithDealer()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie", "Dana" }, 1000);
        table.CurrentRound = "Flop";

        engine.AdvanceRound(table);

        Assert.Equal("Turn", table.CurrentRound);
        Assert.Equal(1, table.CurrentPlayerIndex);
        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.Check, 0));
        Assert.Equal(2, table.CurrentPlayerIndex);
        engine.ApplyAction(table, new PlayerActionRequest("Charlie", ActionType.Check, 0));
        Assert.Equal(3, table.CurrentPlayerIndex);
        engine.ApplyAction(table, new PlayerActionRequest("Dana", ActionType.Check, 0));
    }

    [Fact]
    public void ResolveShowdown_IdentifiesTheBestActivePlayer()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        table.CommunityCards = new List<Card>
        {
            new() { Rank = "A", Suit = "S" },
            new() { Rank = "K", Suit = "S" },
            new() { Rank = "Q", Suit = "S" },
            new() { Rank = "J", Suit = "S" },
            new() { Rank = "2", Suit = "D" }
        };
        table.Players[0].HoleCards =
        [
            new Card { Rank = "10", Suit = "S" },
            new Card { Rank = "3", Suit = "D" }
        ];
        table.Players[1].HoleCards =
        [
            new Card { Rank = "A", Suit = "H" },
            new Card { Rank = "A", Suit = "D" }
        ];

        engine.ResolveShowdown(table);

        // Bob's big blind exceeds Alice's small blind, so his extra chip forms an uncontested side pot he wins back.
        Assert.Equal("Alice, Bob", table.Winner);
        Assert.StartsWith("RoyalFlush", table.WinningHand);
    }

    [Fact]
    public void ShowdownStateContainsTheWinningHandResult()
    {
        var engine = new PokerGameEngine();
        var table = StartShowdownTable(engine);

        engine.ResolveShowdown(table);

        Assert.Equal("Alice, Bob", table.Winner);
        Assert.Equal(HandRank.RoyalFlush.ToString(), table.WinningHand!.Split(' ')[0]);
        Assert.Equal(2, table.Players[0].HoleCards.Count);
        Assert.Equal(2, table.Players[1].HoleCards.Count);
    }

    [Fact]
    public void ResolveShowdown_ShortAllInCannotWinMoreThanItContributed()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie" }, 1000);
        table.CurrentRound = "Showdown";
        table.CommunityCards =
        [
            new Card { Rank = "2", Suit = "H" },
            new Card { Rank = "5", Suit = "D" },
            new Card { Rank = "9", Suit = "C" },
            new Card { Rank = "K", Suit = "S" },
            new Card { Rank = "3", Suit = "D" }
        ];

        // Alice: short all-in with a weaker hand (pair of aces).
        table.Players[0].HoleCards = [new Card { Rank = "A", Suit = "S" }, new Card { Rank = "A", Suit = "H" }];
        table.Players[0].TotalPotContribution = 100;
        table.Players[0].Stack = 0;

        // Bob: covers Alice and wins with a stronger hand (three kings), betting far more than Alice put in.
        table.Players[1].HoleCards = [new Card { Rank = "K", Suit = "H" }, new Card { Rank = "K", Suit = "D" }];
        table.Players[1].TotalPotContribution = 500;
        table.Players[1].Stack = 0;

        // Charlie folded before the showdown but his dead chips still count toward the side pots he contributed to.
        table.Players[2].IsActive = false;
        table.Players[2].TotalPotContribution = 500;

        table.Pot = table.Players.Sum(player => player.TotalPotContribution);
        var bobStackBefore = table.Players[1].Stack;

        engine.ResolveShowdown(table);

        // Main pot (100 * 3 = 300) goes to Bob since he beats Alice; side pot (400 * 2 = 800, Alice not eligible) also goes to Bob.
        Assert.Equal("Bob", table.Winner);
        Assert.Equal(bobStackBefore + 1100, table.Players[1].Stack);
        Assert.Equal(0, table.Players[0].Stack);
        Assert.Equal(0, table.Pot);
    }

    [Fact]
    public void StartNextHand_DealerRotationSkipsEliminatedPlayers()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie", "Dana" }, 1000);
        table.DealerIndex = 0;
        table.Players[1].Stack = 0; // Bob is eliminated, must never receive the dealer button.

        engine.StartNextHand(table);

        Assert.Equal(2, table.DealerIndex);
        Assert.Equal("Charlie", table.Players[table.DealerIndex].Name);
        Assert.True(table.Players[table.DealerIndex].IsDealer);
    }

    private static TableState StartShowdownTable(PokerGameEngine engine)
    {
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        table.CurrentRound = "Showdown";
        table.CommunityCards = new List<Card>
        {
            new() { Rank = "A", Suit = "S" },
            new() { Rank = "K", Suit = "S" },
            new() { Rank = "Q", Suit = "S" },
            new() { Rank = "J", Suit = "S" },
            new() { Rank = "2", Suit = "D" }
        };
        table.Players[0].HoleCards =
        [
            new Card { Rank = "10", Suit = "S" },
            new Card { Rank = "3", Suit = "D" }
        ];
        table.Players[1].HoleCards =
        [
            new Card { Rank = "A", Suit = "H" },
            new Card { Rank = "A", Suit = "D" }
        ];
        return table;
    }

    [Fact]
    public void StartNextHand_RotatesDealerResetsStateAndDealsNewCards()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Fold, 0));

        Assert.Equal("Bob", table.Winner);
        Assert.True(engine.StartNextHand(table));
        Assert.Null(table.Winner);
        Assert.Equal("Pre-Flop", table.CurrentRound);
        Assert.Equal(0, table.DealerIndex);
        Assert.Equal(30, table.Pot);
        Assert.Equal(10, table.Players[1].Bet);
        Assert.Equal(20, table.Players[0].Bet);
        Assert.Empty(table.CommunityCards);
        Assert.All(table.Players, player => Assert.Equal(2, player.HoleCards.Count));
        Assert.Equal(48, table.Deck.Count);
    }

    [Fact]
    public void RandomPokerAi_ProducesActionsForTheCurrentPlayer()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        var player = table.Players[table.CurrentPlayerIndex];
        var ai = new RandomPokerAi(seed: 7);

        var action = ai.DecideAction(player, table);

        Assert.Equal(player.Name, action.PlayerName);
        Assert.Contains(action.Action, new[] { ActionType.Fold, ActionType.Check, ActionType.Call, ActionType.Raise, ActionType.AllIn });
    }

    [Fact]
    public void SmartPokerAi_PostFlopStrongMadeHandRaisesForValue()
    {
        var table = new TableState
        {
            TableId = "table-1",
            Players =
            [
                new PlayerState { Name = "Alice", Stack = 800, Bet = 200 },
                new PlayerState { Name = "Bot", Stack = 900, Bet = 100 }
            ],
            CommunityCards =
            [
                new Card { Rank = "A", Suit = "S" },
                new Card { Rank = "7", Suit = "D" },
                new Card { Rank = "2", Suit = "C" }
            ],
            Pot = 300,
            BigBlind = 20,
            CurrentRound = "Flop",
            CurrentPlayerIndex = 1
        };
        table.Players[1].HoleCards =
        [
            new Card { Rank = "A", Suit = "H" },
            new Card { Rank = "A", Suit = "D" }
        ];

        var action = new SmartPokerAi().DecideAction(table.Players[1], table);

        Assert.Contains(action.Action, new[] { ActionType.Raise, ActionType.AllIn });
    }

    [Fact]
    public void SmartPokerAi_PostFlopFlushDrawDefendsAgainstSmallBet()
    {
        var table = new TableState
        {
            TableId = "table-1",
            Players =
            [
                new PlayerState { Name = "Alice", Stack = 980, Bet = 20 },
                new PlayerState { Name = "Bot", Stack = 980, Bet = 20 }
            ],
            CommunityCards =
            [
                new Card { Rank = "A", Suit = "H" },
                new Card { Rank = "7", Suit = "H" },
                new Card { Rank = "2", Suit = "C" }
            ],
            Pot = 60,
            BigBlind = 20,
            CurrentRound = "Flop",
            CurrentPlayerIndex = 1
        };
        table.Players[0].Bet = 40;
        table.Players[1].HoleCards =
        [
            new Card { Rank = "K", Suit = "H" },
            new Card { Rank = "Q", Suit = "H" }
        ];

        var action = new SmartPokerAi().DecideAction(table.Players[1], table);

        Assert.Contains(action.Action, new[] { ActionType.Call, ActionType.Raise, ActionType.AllIn });
    }

    [Fact]
    public void AllInPlayers_RunOutBoardAndReachShowdownAutomatically()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);

        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.AllIn, 0));
        Assert.Equal("Pre-Flop", table.CurrentRound);

        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.AllIn, 0));
        Assert.True(engine.IsAllInHand(table));

        engine.RunOutAllInHand(table);

        Assert.Equal("Showdown", table.CurrentRound);
        Assert.Equal(5, table.CommunityCards.Count);
        Assert.NotNull(table.Winner);
        Assert.NotNull(table.WinningHand);
    }

    [Fact]
    public void SoleFundedPlayer_StillOwesACallDecisionAgainstAFreshAllIn()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        ResetToCleanHeadsUpState(table, aliceStack: 900, bobStack: 100);
        table.CurrentPlayerIndex = 1;

        // Bob shoves all-in; Alice still has chips and must be allowed to call or fold, not be skipped.
        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.AllIn, 0));

        Assert.False(engine.IsAllInHand(table));
    }

    [Fact]
    public void SoleFundedPlayer_RunsOutAutomaticallyOnceTheyMatchTheAllIn()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        ResetToCleanHeadsUpState(table, aliceStack: 900, bobStack: 100);
        table.CurrentPlayerIndex = 1;

        engine.ApplyAction(table, new PlayerActionRequest("Bob", ActionType.AllIn, 0));
        engine.ApplyAction(table, new PlayerActionRequest("Alice", ActionType.Call, 0));

        // Alice is the only one left with chips but nobody can respond to any further bet from her.
        Assert.True(engine.IsAllInHand(table));
    }

    private static void ResetToCleanHeadsUpState(TableState table, int aliceStack, int bobStack)
    {
        table.Players[0].Stack = aliceStack;
        table.Players[1].Stack = bobStack;
        foreach (var player in table.Players)
        {
            player.Bet = 0;
            player.HasActed = false;
            player.TotalPotContribution = 0;
        }

        table.Pot = 0;
    }

    [Fact]
    public void StartNextHand_EndsGameWhenOnlyOnePlayerHasChips()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);
        table.Players[0].Stack = 0;
        table.Players[1].Stack = 0;
        table.Winner = "Alice";
        table.Pot = 100;

        var started = engine.StartNextHand(table);

        Assert.False(started);
        Assert.True(table.IsGameOver);
        Assert.Equal("Alice", table.Winner);
        Assert.Equal("Alice", table.FinalWinner);
        Assert.Equal(100, table.Players[0].Stack);
    }

    [Fact]
    public void StartNextHand_KeepsBlindsConstantWhenAPlayerIsEliminated()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob", "Charlie" }, 1000);
        table.Players[1].Stack = 0; // Bob just busted out.
        table.Winner = "Alice";

        engine.StartNextHand(table);

        Assert.Equal(0, table.BlindLevel);
        Assert.Equal(10, table.SmallBlind);
        Assert.Equal(20, table.BigBlind);
    }

    [Fact]
    public void StartNextHand_KeepsBlindsConstantAfterMultipleHands()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Alice", "Bob" }, 1000);

        for (var hand = 1; hand < 10; hand++)
        {
            table.Winner = "Alice";
            engine.StartNextHand(table);
            Assert.Equal(0, table.BlindLevel);
        }

        table.Winner = "Alice";
        engine.StartNextHand(table);

        Assert.Equal(10, table.HandsPlayed);
        Assert.Equal(0, table.BlindLevel);
        Assert.Equal(10, table.SmallBlind);
        Assert.Equal(20, table.BigBlind);
    }

    [Fact]
    public void StartNewGame_WaitsForExpectedPlayersBeforeDealing()
    {
        var engine = new PokerGameEngine();
        var table = engine.StartNewGame("table-1", new[] { "Bot1" }, 1000, expectedPlayerCount: 3);

        Assert.False(table.GameStarted);
        Assert.Equal(0, table.Pot);
        Assert.All(table.Players, player => Assert.Empty(player.HoleCards));

        var startedTooEarly = engine.TryStartGameIfReady(table);
        Assert.False(startedTooEarly);

        table.Players.Add(new PlayerState { Name = "Alice", Stack = 1000, IsActive = true });
        Assert.False(engine.TryStartGameIfReady(table));

        table.Players.Add(new PlayerState { Name = "Bob", Stack = 1000, IsActive = true });
        var started = engine.TryStartGameIfReady(table);

        Assert.True(started);
        Assert.True(table.GameStarted);
        Assert.True(table.Pot > 0);
        Assert.All(table.Players, player => Assert.Equal(2, player.HoleCards.Count));
    }
}