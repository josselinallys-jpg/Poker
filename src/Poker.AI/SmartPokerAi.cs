using Poker.Core;
using Poker.Protocol;

namespace Poker.AI;

/// <summary>
/// Heuristic AI that estimates hand strength (Chen formula pre-flop, hand ranking post-flop),
/// gates preflop entries by a position-based opening range (see joueurdepoker.fr/mains-de-depart),
/// and combines it with pot odds and stack depth to decide an action.
/// </summary>
public sealed class SmartPokerAi
{
    private const double MaxPreFlopScore = 20.0;
    private static readonly HandEvaluator Evaluator = new();
    private readonly Random _random;

    public SmartPokerAi(int? seed = null)
    {
        _random = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    // Minimum Chen score (0-20) required to enter the pot, indexed by seats still to act after this one:
    // 0=BB, 1=SB, 2=BTN, 3=CO, 4=HJ, 5=LJ, 6+=UTG, matching the ~10/13/47/24/18/13/10% opening ranges per position.
    private static readonly double[] PositionThresholds = { 4.0, 5.5, 3.5, 5.5, 6.5, 7.0, 8.0 };

    public PlayerActionRequest DecideAction(PlayerState player, TableState table)
    {
        var highestBet = table.Players
            .Where(otherPlayer => otherPlayer.IsActive)
            .Select(otherPlayer => otherPlayer.Bet)
            .DefaultIfEmpty(player.Bet)
            .Max();
        var amountToCall = Math.Max(0, highestBet - player.Bet);
        var isPreflop = table.CommunityCards.Count == 0;
        var strength = EvaluateStrength(player, table);
        var potOdds = amountToCall > 0 ? amountToCall / (double)(table.Pot + amountToCall) : 0;
        var isShortStack = player.Stack <= table.BigBlind * 8;
        var activeOpponents = Math.Max(1, table.Players.Count(otherPlayer => otherPlayer.IsActive && !ReferenceEquals(otherPlayer, player)));

        if (isPreflop && amountToCall > 0 && ComputeChenScore(player.HoleCards) < GetPositionThreshold(player, table))
        {
            return new PlayerActionRequest(player.Name, ActionType.Fold, 0, "Hand is outside this position's opening range.");
        }

        if (amountToCall == 0)
        {
            // highestBet > 0 here means the player already matched their own bet; opening again is illegal, must check.
            var canOpen = isPreflop
                ? ComputeChenScore(player.HoleCards) >= GetPositionThreshold(player, table)
                : strength >= 0.48;
            if (highestBet == 0 && canOpen && player.Stack > 0)
            {
                return Bet(player, table, strength, activeOpponents);
            }

            if (highestBet == 0 && IsBluffSpot(player, table, strength, activeOpponents))
            {
                return Bluff(player, table);
            }

            return new PlayerActionRequest(player.Name, ActionType.Check, 0, "No bet to face, hand not strong enough to open.");
        }

        if (player.Stack <= amountToCall)
        {
            return strength >= 0.35
                ? new PlayerActionRequest(player.Name, ActionType.AllIn, 0, "Not enough chips to call, hand justifies shoving.")
                : new PlayerActionRequest(player.Name, ActionType.Fold, 0, "Not enough chips to call and hand too weak.");
        }

        if (isShortStack && strength >= 0.4)
        {
            return new PlayerActionRequest(player.Name, ActionType.AllIn, 0, "Short stack push with a playable hand.");
        }

        if (strength >= 0.72 || (strength >= 0.56 && potOdds < 0.18 && _random.NextDouble() < 0.35))
        {
            return Raise(player, table, highestBet, strength, activeOpponents);
        }

        if (strength > potOdds + 0.03)
        {
            return new PlayerActionRequest(player.Name, ActionType.Call, 0, $"Hand strength {strength:F2} beats required equity {potOdds:F2}.");
        }

        return new PlayerActionRequest(player.Name, ActionType.Fold, 0, $"Hand strength {strength:F2} does not justify calling {amountToCall}.");
    }

    private static PlayerActionRequest Bet(PlayerState player, TableState table, double strength, int activeOpponents)
    {
        var target = Math.Max(table.BigBlind * 2, (int)(table.Pot * (activeOpponents > 1 ? 0.55 : 0.7)));
        var amount = Math.Clamp(target, 1, player.Stack);
        return new PlayerActionRequest(player.Name, ActionType.Bet, amount, $"Opening bet with hand strength {strength:F2}.");
    }

    private static PlayerActionRequest Raise(PlayerState player, TableState table, int highestBet, double strength, int activeOpponents)
    {
        var minimumRaise = highestBet - player.Bet + 1;
        var target = Math.Max(minimumRaise, (int)(table.Pot * (activeOpponents > 1 ? 0.65 : 0.8)));
        var amount = Math.Clamp(target, minimumRaise, player.Stack);

        return amount >= player.Stack
            ? new PlayerActionRequest(player.Name, ActionType.AllIn, 0, $"Strong hand ({strength:F2}), pushing all-in.")
            : new PlayerActionRequest(player.Name, ActionType.Raise, amount, $"Strong hand ({strength:F2}), raising for value.");
    }

    private bool IsBluffSpot(PlayerState player, TableState table, double strength, int activeOpponents)
    {
        if (table.CommunityCards.Count == 0 || player.Stack <= table.BigBlind || activeOpponents > 2 || strength >= 0.42)
        {
            return false;
        }

        var boardIsDry = table.CommunityCards
            .GroupBy(card => card.Suit)
            .All(group => group.Count() < 2) &&
            table.CommunityCards
                .Select(card => GetRankValue(card.Rank))
                .Distinct()
                .OrderBy(value => value)
                .ToList() is var boardRanks &&
            !boardRanks.Any(start => Enumerable.Range(start, 5).Count(boardRanks.Contains) >= 3);
        if (!boardIsDry)
        {
            return false;
        }

        var bluffFrequency = table.CommunityCards.Count == 3 ? 0.15 : table.CommunityCards.Count == 4 ? 0.09 : 0.04;
        return _random.NextDouble() < bluffFrequency;
    }

    private static PlayerActionRequest Bluff(PlayerState player, TableState table)
    {
        var amount = Math.Clamp(Math.Max(table.BigBlind * 2, table.Pot / 2), 1, player.Stack);
        return new PlayerActionRequest(player.Name, ActionType.Bet, amount, "Continuation bluff on a dry board.");
    }

    private static double GetPositionThreshold(PlayerState player, TableState table)
    {
        var totalSeats = table.Players.Count;
        var playerIndex = table.Players.IndexOf(player);
        if (totalSeats <= 1 || playerIndex < 0)
        {
            return 0;
        }

        // Seats still to act after this one before the big blind acts last preflop: 0=BB, 1=SB, 2=BTN, ...
        var seatsAfterPlayer = (table.BigBlindIndex - playerIndex + totalSeats) % totalSeats;
        var baseThreshold = PositionThresholds[Math.Min(seatsAfterPlayer, PositionThresholds.Length - 1)];

        // Fewer active opponents means fewer hands can beat you, so ranges widen (thresholds drop) as the table shrinks.
        var activeCount = table.Players.Count(activePlayer => activePlayer.IsActive);
        var shortHandedDiscount = Math.Max(0, 8 - activeCount) * 0.6;
        return Math.Max(baseThreshold - shortHandedDiscount, 1.0);
    }

    private static double EvaluateStrength(PlayerState player, TableState table)
    {
        if (table.CommunityCards.Count == 0)
        {
            return Math.Clamp(ComputeChenScore(player.HoleCards) / MaxPreFlopScore, 0, 1);
        }

        var cards = player.HoleCards.Concat(table.CommunityCards).ToList();
        var result = Evaluator.Evaluate(cards);
        var baseStrength = result.Rank switch
        {
            HandRank.HighCard => 0.18,
            HandRank.Pair => 0.42,
            HandRank.TwoPair => 0.62,
            HandRank.ThreeOfAKind => 0.76,
            HandRank.Straight => 0.84,
            HandRank.Flush => 0.88,
            HandRank.FullHouse => 0.95,
            HandRank.FourOfAKind => 0.98,
            HandRank.StraightFlush or HandRank.RoyalFlush => 1.0,
            _ => 0.18
        };
        var kickerBonus = result.Rank <= HandRank.TwoPair
            ? result.Values.FirstOrDefault() / 14.0 * 0.12
            : 0;
        return Math.Clamp(baseStrength + kickerBonus + DrawEquityBonus(player, table), 0, 1);
    }

    private static double DrawEquityBonus(PlayerState player, TableState table)
    {
        if (table.CommunityCards.Count >= 5)
        {
            return 0;
        }

        var cards = player.HoleCards.Concat(table.CommunityCards).ToList();
        var ranks = cards.Select(card => GetRankValue(card.Rank)).Distinct().ToList();
        var flushSuitCount = cards.GroupBy(card => card.Suit).Select(group => group.Count()).DefaultIfEmpty(0).Max();
        var straightWindow = ranks.OrderBy(value => value).Distinct().ToList();
        var hasOpenEnded = straightWindow.Any(start => Enumerable.Range(start, 5).Count(straightWindow.Contains) >= 4);
        var hasFlushDraw = flushSuitCount == 4;
        var bonus = 0.0;
        if (hasOpenEnded)
        {
            bonus += 0.12;
        }

        if (hasFlushDraw)
        {
            bonus += 0.13;
        }

        return bonus;
    }

    private static double ComputeChenScore(IReadOnlyList<Card> holeCards)
    {
        if (holeCards.Count < 2)
        {
            return 0;
        }

        var ordered = holeCards
            .Select(card => GetRankValue(card.Rank))
            .OrderDescending()
            .ToList();
        var high = ordered[0];
        var low = ordered[1];
        var isPair = high == low;
        var isSuited = holeCards[0].Suit == holeCards[1].Suit;
        var gap = high - low - 1;

        var score = high switch
        {
            14 => 10,
            13 => 8,
            12 => 7,
            11 => 6,
            10 => 5,
            _ => high / 2.0
        };

        if (isPair)
        {
            score = Math.Max(score * 2, 5);
        }

        if (isSuited)
        {
            score += 2;
        }

        if (!isPair)
        {
            score -= gap switch
            {
                0 => 0,
                1 => 1,
                2 => 2,
                3 => 4,
                _ => 5
            };

            if (gap <= 1 && high < 12)
            {
                score += 1;
            }
        }

        return Math.Max(score, 0);
    }

    private static int GetRankValue(string rank)
    {
        return rank switch
        {
            "2" => 2,
            "3" => 3,
            "4" => 4,
            "5" => 5,
            "6" => 6,
            "7" => 7,
            "8" => 8,
            "9" => 9,
            "10" => 10,
            "J" => 11,
            "Q" => 12,
            "K" => 13,
            "A" => 14,
            _ => 0
        };
    }
}
