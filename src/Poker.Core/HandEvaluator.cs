using Poker.Protocol;

namespace Poker.Core;

public enum HandRank
{
    HighCard = 1,
    Pair = 2,
    TwoPair = 3,
    ThreeOfAKind = 4,
    Straight = 5,
    Flush = 6,
    FullHouse = 7,
    FourOfAKind = 8,
    StraightFlush = 9,
    RoyalFlush = 10
}

public sealed class HandEvaluationResult
{
    public required HandRank Rank { get; init; }
    public required List<int> Values { get; init; }
    public string Summary => $"{Rank} ({string.Join(", ", Values)})";
}

public sealed class HandEvaluator
{
    public HandEvaluationResult Evaluate(IEnumerable<Card> cards)
    {
        var hand = cards.ToList();
        var best = GetFiveCardCombinations(hand)
            .Select(EvaluateFiveCard)
            .OrderByDescending(x => (int)x.Rank)
            .ThenByDescending(x => x.Values, new IntListComparer())
            .First();

        return best;
    }

    private static IEnumerable<List<Card>> GetFiveCardCombinations(IReadOnlyCollection<Card> cards)
    {
        if (cards.Count < 5)
        {
            return new[] { cards.ToList() };
        }

        var result = new List<List<Card>>();
        var items = cards.ToList();

        for (var i = 0; i <= items.Count - 5; i++)
        {
            for (var j = i + 1; j <= items.Count - 4; j++)
            {
                for (var k = j + 1; k <= items.Count - 3; k++)
                {
                    for (var l = k + 1; l <= items.Count - 2; l++)
                    {
                        for (var m = l + 1; m < items.Count; m++)
                        {
                            result.Add(new List<Card> { items[i], items[j], items[k], items[l], items[m] });
                        }
                    }
                }
            }
        }

        return result;
    }

    private static HandEvaluationResult EvaluateFiveCard(IReadOnlyCollection<Card> cards)
    {
        var ordered = cards
            .OrderByDescending(c => GetRankValue(c.Rank))
            .ToList();

        if (IsRoyalFlush(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.RoyalFlush, Values = new List<int> { 14, 13, 12, 11, 10 } };
        }

        if (IsStraightFlush(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.StraightFlush, Values = GetStraightValues(ordered) };
        }

        if (IsFourOfAKind(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.FourOfAKind, Values = GetFourOfAKindValues(ordered) };
        }

        if (IsFullHouse(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.FullHouse, Values = GetFullHouseValues(ordered) };
        }

        if (IsFlush(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.Flush, Values = GetTopValues(ordered, 5) };
        }

        if (IsStraight(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.Straight, Values = GetStraightValues(ordered) };
        }

        if (IsThreeOfAKind(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.ThreeOfAKind, Values = GetThreeOfAKindValues(ordered) };
        }

        if (IsTwoPair(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.TwoPair, Values = GetTwoPairValues(ordered) };
        }

        if (IsPair(ordered))
        {
            return new HandEvaluationResult { Rank = HandRank.Pair, Values = GetPairValues(ordered) };
        }

        return new HandEvaluationResult { Rank = HandRank.HighCard, Values = GetTopValues(ordered, 5) };
    }

    private static bool IsRoyalFlush(IReadOnlyList<Card> hand)
    {
        return IsStraightFlush(hand) && hand.Any(c => c.Rank == "A") && hand.Any(c => c.Rank == "K") && hand.Any(c => c.Rank == "Q") && hand.Any(c => c.Rank == "J") && hand.Any(c => c.Rank == "10");
    }

    private static bool IsStraightFlush(IReadOnlyList<Card> hand)
    {
        return IsFlush(hand) && IsStraight(hand);
    }

    private static bool IsFourOfAKind(IReadOnlyList<Card> hand)
    {
        return hand.GroupBy(c => c.Rank).Any(g => g.Count() == 4);
    }

    private static bool IsFullHouse(IReadOnlyList<Card> hand)
    {
        var groups = hand.GroupBy(c => c.Rank).Select(g => g.Count()).ToList();
        return groups.Contains(3) && groups.Contains(2);
    }

    private static bool IsFlush(IReadOnlyList<Card> hand)
    {
        return hand.GroupBy(c => c.Suit).Any(g => g.Count() >= 5);
    }

    private static bool IsStraight(IReadOnlyList<Card> hand)
    {
        var values = hand
            .Select(c => GetRankValue(c.Rank))
            .Distinct()
            .OrderDescending()
            .ToList();

        if (values.Contains(14) && values.Contains(5) && values.Contains(4) && values.Contains(3) && values.Contains(2))
        {
            return true;
        }

        for (var i = 0; i <= values.Count - 5; i++)
        {
            var window = values.Skip(i).Take(5).ToList();
            if (window.Count == 5 && window[0] - window[4] == 4)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsThreeOfAKind(IReadOnlyList<Card> hand)
    {
        return hand.GroupBy(c => c.Rank).Any(g => g.Count() == 3);
    }

    private static bool IsTwoPair(IReadOnlyList<Card> hand)
    {
        return hand.GroupBy(c => c.Rank).Count(g => g.Count() == 2) == 2;
    }

    private static bool IsPair(IReadOnlyList<Card> hand)
    {
        return hand.GroupBy(c => c.Rank).Any(g => g.Count() == 2);
    }

    private static List<int> GetStraightValues(IReadOnlyList<Card> hand)
    {
        var values = hand
            .Select(c => GetRankValue(c.Rank))
            .Distinct()
            .OrderDescending()
            .ToList();

        if (values.Contains(14) && values.Contains(5) && values.Contains(4) && values.Contains(3) && values.Contains(2))
        {
            return new List<int> { 5, 4, 3, 2, 1 };
        }

        for (var i = 0; i <= values.Count - 5; i++)
        {
            var window = values.Skip(i).Take(5).ToList();
            if (window.Count == 5 && window[0] - window[4] == 4)
            {
                return window;
            }
        }

        return new List<int> { values[0] };
    }

    private static List<int> GetFourOfAKindValues(IReadOnlyList<Card> hand)
    {
        var groups = hand.GroupBy(c => c.Rank)
            .OrderByDescending(g => GetRankValue(g.Key))
            .ToList();

        var quad = groups.First(g => g.Count() == 4).Key;
        var kicker = groups.First(g => g.Count() != 4).Key;
        return new List<int> { GetRankValue(quad), GetRankValue(kicker) };
    }

    private static List<int> GetFullHouseValues(IReadOnlyList<Card> hand)
    {
        var groups = hand.GroupBy(c => c.Rank)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => GetRankValue(g.Key))
            .ToList();

        return groups.Take(2).Select(g => GetRankValue(g.Key)).ToList();
    }

    private static List<int> GetThreeOfAKindValues(IReadOnlyList<Card> hand)
    {
        var groups = hand.GroupBy(c => c.Rank)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => GetRankValue(g.Key))
            .ToList();

        var trip = groups.First(g => g.Count() == 3).Key;
        var kickers = groups.Where(g => g.Count() != 3)
            .Select(g => GetRankValue(g.Key))
            .OrderDescending()
            .Take(2)
            .ToList();

        return new List<int> { GetRankValue(trip) }.Concat(kickers).ToList();
    }

    private static List<int> GetTwoPairValues(IReadOnlyList<Card> hand)
    {
        var pairs = hand.GroupBy(c => c.Rank)
            .Where(g => g.Count() == 2)
            .Select(g => GetRankValue(g.Key))
            .OrderDescending()
            .ToList();

        var kicker = hand.GroupBy(c => c.Rank)
            .Where(g => g.Count() != 2)
            .Select(g => GetRankValue(g.Key))
            .OrderDescending()
            .First();

        return pairs.Concat(new[] { kicker }).ToList();
    }

    private static List<int> GetPairValues(IReadOnlyList<Card> hand)
    {
        var pair = hand.GroupBy(c => c.Rank)
            .Where(g => g.Count() == 2)
            .Select(g => GetRankValue(g.Key))
            .OrderDescending()
            .First();

        var kickers = hand.GroupBy(c => c.Rank)
            .Where(g => g.Count() != 2)
            .Select(g => GetRankValue(g.Key))
            .OrderDescending()
            .Take(3)
            .ToList();

        return new List<int> { pair }.Concat(kickers).ToList();
    }

    private static List<int> GetTopValues(IReadOnlyList<Card> hand, int count)
    {
        return hand
            .Select(c => GetRankValue(c.Rank))
            .Distinct()
            .OrderDescending()
            .Take(count)
            .ToList();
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

    private sealed class IntListComparer : IComparer<List<int>>
    {
        public int Compare(List<int>? x, List<int>? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var max = Math.Max(x.Count, y.Count);
            for (var i = 0; i < max; i++)
            {
                var left = i < x.Count ? x[i] : 0;
                var right = i < y.Count ? y[i] : 0;
                if (left != right)
                {
                    return left.CompareTo(right);
                }
            }

            return 0;
        }
    }
}
