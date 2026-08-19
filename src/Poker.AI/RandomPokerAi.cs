using Poker.Protocol;

namespace Poker.AI;

public sealed class RandomPokerAi
{
    private readonly Random _random;

    public RandomPokerAi(int? seed = null)
    {
        _random = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public PlayerActionRequest DecideAction(PlayerState player, TableState table)
    {
        var highestBet = table.Players
            .Where(otherPlayer => otherPlayer.IsActive)
            .Select(otherPlayer => otherPlayer.Bet)
            .DefaultIfEmpty(player.Bet)
            .Max();
        var amountToCall = Math.Max(0, highestBet - player.Bet);
        var actions = new List<PlayerActionRequest>
        {
            new(player.Name, ActionType.Fold, 0, "Random action")
        };

        if (amountToCall == 0)
        {
            actions.Add(new PlayerActionRequest(player.Name, ActionType.Check, 0, "Random action"));
            if (highestBet == 0 && player.Stack > 0)
            {
                actions.Add(new PlayerActionRequest(player.Name, ActionType.Bet, RandomAmount(player.Stack), "Random action"));
            }
        }
        else if (player.Stack >= amountToCall)
        {
            actions.Add(new PlayerActionRequest(player.Name, ActionType.Call, 0, "Random action"));
            var minimumRaise = highestBet - player.Bet + 1;
            if (player.Stack >= minimumRaise)
            {
                actions.Add(new PlayerActionRequest(player.Name, ActionType.Raise, RandomAmount(minimumRaise, player.Stack), "Random action"));
            }
        }

        if (player.Stack > 0)
        {
            actions.Add(new PlayerActionRequest(player.Name, ActionType.AllIn, 0, "Random action"));
        }

        return actions[_random.Next(actions.Count)];
    }

    private int RandomAmount(int maximum)
    {
        return _random.Next(1, maximum + 1);
    }

    private int RandomAmount(int minimum, int maximum)
    {
        return _random.Next(minimum, maximum + 1);
    }
}