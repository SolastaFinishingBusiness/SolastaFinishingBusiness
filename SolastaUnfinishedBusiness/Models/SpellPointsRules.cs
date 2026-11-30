using System;

namespace SolastaUnfinishedBusiness.Models;

// The arithmetic of the spell points variant, with no game types: the same inputs give the same result on every
// computer, so the callers that feed it saved or command-carried state stay in step in multiplayer. It is also
// compiled into Tests/SpellPointsChecks, which is why it references nothing else of the mod.
internal static class SpellPointsRules
{
    // Highest spell level there is; also the last index of the cost table.
    internal const int MaxSpellLevel = 9;

    // Points a spell of each level costs, indexed by the spell level (index 0, cantrips, costs nothing).
    internal static readonly int[] CostByLevel = [0, 2, 3, 5, 6, 7, 9, 10, 11, 13];

    internal enum PoolChange
    {
        // Takes points away. The pool stops at 0.
        Spend,

        // Gives points back up to the maximum. A pool already above its maximum keeps what it has.
        Recover,

        // Gives points with no upper limit (a bonus spell slot turned into points).
        Bonus,

        // Sets the pool to its maximum (a pool that was just created).
        Initialize,

        // Brings a pool that is below 0 back to 0 and changes nothing else.
        Repair
    }

    // The outcome of one change to the pool.
    internal struct PoolResult
    {
        // The pool after the change. Never below 0.
        internal int Applied;

        // What the pool would have been without the floor at 0. Equal to Applied unless Floored is set.
        internal int Attempted;

        // Set when the change, or the value the pool already had, was below 0 and was raised to 0.
        internal bool Floored;
    }

    // Works out the pool after a change of the given kind. "amount" is never negative: it is the cost for Spend
    // and the grant for Recover and Bonus, and is ignored by Initialize and Repair.
    internal static PoolResult ChangePool(PoolChange kind, int current, int amount, int maximum)
    {
        amount = Math.Max(0, amount);

        int attempted;

        switch (kind)
        {
            case PoolChange.Spend:
                attempted = current - amount;
                break;
            case PoolChange.Recover:
                // The room left under the maximum limits the grant. A pool above the maximum (bonus points) has
                // no room, so the grant is 0 and nothing is taken away.
                attempted = current + Math.Max(0, Math.Min(amount, maximum - current));
                break;
            case PoolChange.Bonus:
                attempted = current + amount;
                break;
            case PoolChange.Initialize:
                attempted = maximum;
                break;
            default:
                attempted = current;
                break;
        }

        return new PoolResult
        {
            Applied = Math.Max(0, attempted), Attempted = attempted, Floored = attempted < 0
        };
    }
}
