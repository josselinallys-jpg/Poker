using Poker.Protocol;

namespace Poker.AI;

public sealed class BasicPokerAi
{
    public PokerAction DecideAction(PlayerState player, TableState table)
    {
        if (player.Stack <= 0)
        {
            return PokerAction.Fold("Player is out of chips.");
        }

        if (table.Pot == 0)
        {
            return PokerAction.Check("No active bet to call.");
        }

        if (player.Stack >= table.BigBlind)
        {
            return PokerAction.Call(table.BigBlind, "Reasonable call based on blind level.");
        }

        return PokerAction.Fold("Stack too low for a competitive action.");
    }
}
