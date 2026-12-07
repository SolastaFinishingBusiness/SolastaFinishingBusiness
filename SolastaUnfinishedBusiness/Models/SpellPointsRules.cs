using System;

namespace SolastaUnfinishedBusiness.Models;

// The arithmetic of the spell points variant, with no game types: the same inputs give the same result on every
// computer, so the callers that feed it saved or command-carried state stay in step in multiplayer. It is also
// compiled into Tests/SpellPointsChecks, which is why it references nothing else of the mod.
internal static class SpellPointsRules
{
    // Highest spell level there is; also the last index of the cost table.
    internal const int MaxSpellLevel = 9;

    // Spell levels from this one up can be cast with points only once per long rest each.
    internal const int FirstOncePerRestLevel = 6;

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
        Repair,

        // Puts back a value read from the pool earlier, after the game rebuilt and recharged the power.
        Restore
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
    // the grant for Recover and Bonus and the saved value for Restore, and is ignored by Initialize and Repair.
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
            case PoolChange.Restore:
                attempted = amount;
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

    // The pool to put back after a hero's powers were rebuilt and the pool's maximum may have changed (a level
    // down lowers it). Points above the old maximum were bonus points and are kept as they were; a pool within
    // its old maximum stays within the new one.
    internal static int RestoredPool(int saved, int oldMaximum, int newMaximum)
    {
        saved = Math.Max(0, saved);

        return saved > oldMaximum ? saved : Math.Min(saved, newMaximum);
    }

    // The slot level whose cost a slot recovery gives in points: one slot of the highest level the feature could
    // recover. "slotsCapital" is the total of slot levels the feature may recover, so no single slot can be
    // higher; "featureMaxLevel" is the feature's own limit; "highestLevel" is the highest level the caster has.
    internal static int RecoveryGrantLevel(int slotsCapital, int featureMaxLevel, int highestLevel)
    {
        return Math.Max(0, Math.Min(Math.Min(slotsCapital, featureMaxLevel), Math.Min(highestLevel, MaxSpellLevel)));
    }

    // Whether the pool can pay for a spell of this level: the level is one the caster's shared spellcasting
    // reaches, the pool holds its cost, and a level that works once per long rest hasn't been used since the last
    // one. "usedOncePerRest" is indexed by spell level; entries below FirstOncePerRestLevel are ignored.
    internal static bool CanPoolPay(int pool, int level, int highestLevel, bool[] usedOncePerRest)
    {
        if (level < 1 || level > highestLevel || level > MaxSpellLevel)
        {
            return false;
        }

        if (pool < CostByLevel[level])
        {
            return false;
        }

        return level < FirstOncePerRestLevel || usedOncePerRest == null || !usedOncePerRest[level];
    }

    // The slot table reads a level as used up when its used count reaches its capacity. With spell points a
    // shared level has a capacity of 1, so this function marks a level the pool can't pay for as used (1) and one
    // it can pay for as free (0). Pact slots share the same table: every level up to the pact slot level also
    // counts the pact slots already spent, on top of the marker.
    //
    // The result has one entry for every level from 1 to max(highestLevel, pactLevel), at index level - 1, zero
    // entries included, so the caller always writes the same keys whatever the pool holds.
    internal static int[] BuildUsedSlots(
        int pool, int highestLevel, bool[] usedOncePerRest, int pactLevel, int pactUsed)
    {
        highestLevel = Math.Min(Math.Max(0, highestLevel), MaxSpellLevel);
        pactLevel = Math.Min(Math.Max(0, pactLevel), MaxSpellLevel);
        pactUsed = Math.Max(0, pactUsed);

        var result = new int[Math.Max(highestLevel, pactLevel)];

        for (var level = 1; level <= result.Length; level++)
        {
            var used = 0;

            if (level <= highestLevel && !CanPoolPay(pool, level, highestLevel, usedOncePerRest))
            {
                used++;
            }

            if (level <= pactLevel)
            {
                used += pactUsed;
            }

            result[level - 1] = used;
        }

        return result;
    }

    // Reads the level VI to IX entries of a slot table written before the once-per-rest uses were stored on their
    // own. Such an entry was set both when the level was really cast and when the pool could no longer pay for
    // it, and the two can't always be told apart: a recovery could raise the pool again without clearing a
    // "can't pay" marker. The tie-breaker: an entry counts as a cast when the pool can pay for the level now, and
    // as a "can't pay" marker, which frees the level once the pool can pay, when it can't. "oldUsed" is indexed
    // by spell level.
    internal static bool[] ReadOldOncePerRestUses(int pool, int highestLevel, int[] oldUsed)
    {
        var result = new bool[MaxSpellLevel + 1];

        for (var level = FirstOncePerRestLevel; level <= MaxSpellLevel && level <= highestLevel; level++)
        {
            result[level] = oldUsed != null && level < oldUsed.Length && oldUsed[level] > 0 &&
                            pool >= CostByLevel[level];
        }

        return result;
    }

    // The free use a cast of a Wizard's signature spell takes, or 0 when none is left for it. Each of the two
    // signature spells has one free cast at its own level between rests, and one number holds both: 1 stands for
    // the first spell's free cast and 2 for the second's, so 3 means both are left, 2 only the second's, 1 only
    // the first's. "index" is the spell's place among the signature spells.
    internal static int SignatureFreeCastUse(int index, int remainingUses)
    {
        return index switch
        {
            0 when remainingUses is 1 or 3 => 1,
            1 when remainingUses is 2 or 3 => 2,
            // not a signature spell (the list holds two), or its free cast is used
            _ => 0
        };
    }

    // Whether a pact slot pays, for a caster who has both pact slots and another kind of spellcasting.
    // - A pact slot can pay when one is left and the spell is cast at the pact slot level, or below it unless
    //   pact slots are spent first (then only the exact level qualifies).
    // - Below the pact slot level the other spellcasting (shared slots, a slot made with Flexible Casting, or the
    //   points pool) always pays first: a pact slot pays there only when the other can't, whatever Shift says.
    // - At the pact slot level it pays when the other spellcasting can't, when pact slots are spent first, or when
    //   the player chose it: by default a Warlock spell uses a pact slot and any other spell doesn't, and Shift
    //   swaps that.
    internal static bool PactSlotPays(
        bool pactSlotLeft, int slotLevel, int pactLevel, bool otherCanPay, bool pactSlotsFirst,
        bool warlockSpellList, bool shift)
    {
        var canPay = pactSlotLeft &&
                     ((!pactSlotsFirst && slotLevel <= pactLevel) || slotLevel == pactLevel);
        var chosen = !otherCanPay || pactSlotsFirst ||
                     (slotLevel == pactLevel && (warlockSpellList ? !shift : shift));

        return canPay && chosen;
    }

    // A hero's own choice of casting system. It is saved and sent with the hero as a number, so the values must
    // never change. Waiting: the hero has no choice yet and takes the default once it is known on this computer.
    internal enum Choice
    {
        Waiting = 0,
        Slots = 1,
        Points = 2
    }

    // The choice a hero read from a save or the network had. "choiceField" is the choice element, when it was there;
    // "modeField" the older element that held whether the hero cast with points, when it was there. A save written
    // before the choice element existed takes its choice from the older element, an explicit false included; a hero
    // with neither has no choice yet. A number that isn't a choice reads as no choice.
    internal static Choice ReadChoice(int? choiceField, bool? modeField)
    {
        if (choiceField.HasValue)
        {
            return choiceField.Value is (int)Choice.Slots or (int)Choice.Points
                ? (Choice)choiceField.Value
                : Choice.Waiting;
        }

        if (modeField.HasValue)
        {
            return modeField.Value ? Choice.Points : Choice.Slots;
        }

        return Choice.Waiting;
    }

    // The choice a hero with none takes: the default system ("defaultPoints").
    internal static Choice Resolve(Choice choice, bool defaultPoints)
    {
        return choice != Choice.Waiting ? choice : defaultPoints ? Choice.Points : Choice.Slots;
    }

    // Whether a hero casts with points: it chose points and its classes give a pool ("qualifies"). A hero whose
    // classes give no pool yet (a 2014 Paladin 1) keeps its choice and casts with slots until they do.
    internal static bool UsesPoints(Choice choice, bool qualifies)
    {
        return choice == Choice.Points && qualifies;
    }

    // The ways a class's levels count towards the caster level that sizes the pool.
    internal enum Progression
    {
        None,
        Full,
        Half,
        HalfRoundUp,
        OneThird
    }

    // The caster level a single spellcasting class gives: a half caster from its level 2 (or from level 1 when it
    // follows the half-round-up progression), a third caster from its first level.
    internal static int SingleClassCasterLevel(Progression progression, int classLevel)
    {
        if (classLevel <= 0)
        {
            return 0;
        }

        return progression switch
        {
            Progression.Full => classLevel,
            Progression.Half when classLevel <= 1 => 0,
            Progression.Half => (classLevel + 1) / 2,
            Progression.HalfRoundUp => (classLevel + 1) / 2,
            Progression.OneThird => (classLevel + 2) / 3,
            _ => 0
        };
    }
}
