using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Leaves those who work by priority and are badly hurt without work, so that the game's own "Sleep when injured" puts them to bed, which it does only for
/// one with nothing to do. The game walks them there, wakes them for an enemy and gets them up healed. Serial phases only.
/// </summary>
static class BedRest
{
    /// <summary>
    /// The share of its health in the worst part below which a character is to rest, and above which it is well again: the game's own mark.
    /// </summary>
    const float Bad = 0.5f, Well = RowStates.RestedPast;

    /// <summary>
    /// The least the game's danger score is when the danger is to the character itself.
    /// </summary>
    const float Threat = 1;

    /// <summary>
    /// Whether the character is to rest now.
    /// </summary>
    public static bool Wanted(World world, int slot, CharacterCold cold, Worker worker)
    {
        bool inBed = cold.InSomething == HeldState.Bed;
        float health = Health(cold);
        worker.Unwell = worker.Unwell ?? inBed ? health <= Well : health < Bad;
        if (worker.Unwell != true || !Free(world, slot, cold) || InDanger(world, slot, cold)) return false;
        if (inBed) return true;

        return ProductionSystem.WantsBed(world, world.SystemOf<PopulationSystem>()?.Data, slot, cold)
            && world.SystemOf<BedSystem>()?.FindFor(world, slot) is not null;
    }

    /// <summary>
    /// Starts the way to the bed for one that is to rest and does nothing else, as the game does. Left to the game it would first bring what it carries to a
    /// storage, however far and however lame it is. One that stands still for a medic goes on standing.
    /// </summary>
    public static void Send(World world, int slot, CharacterCold cold)
    {
        if (cold.InSomething == HeldState.Bed || cold.OrderQueue.Count > 0 || !cold.FollowOrder.IsNone) return;
        if ((CharacterTask)world.Characters.Next[slot].Task is CharacterTask.Attack or CharacterTask.Treat) return;
        if (cold.Running is { } run && (run.Row == TaskType.GoHomeAndGoToBed || !run.Implicit)) return;
        if (world.SystemOf<BedSystem>()?.FindFor(world, slot) is not { } bed) return;

        world.SystemOf<ProductionSystem>()?.StartImplicit(world, slot, TaskType.GoHomeAndGoToBed, bed.Id);
    }

    /// <summary>
    /// Whether a job goes on while its character is to rest: helping someone hurt or down comes first.
    /// </summary>
    public static bool Allows(WorkKind? kind) => kind is WorkKind.Medic or WorkKind.Rescue;

    /// <summary>
    /// The health of the character's worst part as a share of its best, 1 for full. A robotic part takes repairs, a stump or a crushed limb never heals.
    /// </summary>
    static float Health(CharacterCold cold)
    {
        if (cold is not { Medical: { } medical, Race: { } race }) return 1;

        float worst = 1;
        foreach (var part in medical.Parts)
            if (!part.IsRobotic(race) && part.Limb is not (LimbState.Stump or LimbState.Crushed) && part.MaxHp > 0)
                worst = Math.Min(worst, (part.Flesh - part.Stun) / part.MaxHp);

        return worst;
    }

    /// <summary>
    /// Whether the game may put the character to bed: the tests of its idle jobs. One the player has selected is left at work, unless it is resting.
    /// </summary>
    static bool Free(World world, int slot, CharacterCold cold)
    {
        const CharacterOrders keep = CharacterOrders.Hold | CharacterOrders.Sneak;
        if (cold is not { DiedTick: < 0, InCombat: false, IsImprisoned: false } || CharacterFacts.Down(cold) || !cold.Carrying.IsNone) return false;
        if ((cold.Orders & CharacterOrders.Jobs) == 0 || (cold.Orders & keep) != 0 || (SquadAiRules.For(world, cold) & SquadAi.Sleep) == 0) return false;

        return cold.InSomething == HeldState.Bed || cold.Running is { Implicit: true, Row: TaskType.GoHomeAndGoToBed }
            || !world.Players.Selects(world.Characters.IdOf(slot));
    }

    /// <summary>
    /// Whether something threatens the character itself: an enemy in sight, an alarm, a stranger in its home. The game's score is below that mark for
    /// an ally in a fight elsewhere, which would keep the wounded up nearly all the time.
    /// </summary>
    static bool InDanger(World world, int slot, CharacterCold cold) =>
        cold.Ai is { } mind && AiSystem.BoardOf(mind, mind.Squad) is { } board && world.SystemOf<AiSystem>()?.SleepDanger(world, board, slot, cold) >= Threat;
}
