using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Brings back those whose work by priority, as looting, a rescue or chasing an enemy, led far from home. The game gives no work at a building beyond
/// 650 m, so they would stand where that work ended. Whoever the player sent or led away stays there. Serial phases only.
/// </summary>
sealed class WayHome(World world)
{
    /// <summary>
    /// How far from its nearest storage a character counts as away, and as back again, in world units: 500 m, which leaves the rest of the base some room
    /// within the game's reach, and 300 m.
    /// </summary>
    public const float Away = 5000;
    const float Back = 3000;

    /// <summary>
    /// Looks at where the character is, and starts or ends its way home.
    /// </summary>
    public void Look(int slot, CharacterCold cold, Worker worker)
    {
        if (Nearest(world, cold, world.Characters.Next[slot].Position) is not { } home) return;

        if (worker.HomeWalk is { } walk)
        {
            if (!ReferenceEquals(cold.OrderQueue.Front, walk)) worker.HomeWalk = null;
            else if (home.Far > Back && !worker.Resting && !Treatment.Awaited(world, slot)) return;
            else
            {
                Treatment.StopWalk(world, slot, cold, walk);
                worker.HomeWalk = null;
            }
        }

        Track(cold, worker, home.Far);
        if (worker.Strayed && Idle(slot, cold, worker)) Walk(slot, cold, worker, home.Store);
    }

    /// <summary>
    /// Keeps whether it was the character's own work that led it away.
    /// </summary>
    static void Track(CharacterCold cold, Worker worker, float far)
    {
        bool ordered = !cold.FollowOrder.IsNone || cold.IsImprisoned
            || cold.OrderQueue.Count > 0 && !ReferenceEquals(cold.OrderQueue.Front, worker.Trip?.Order);
        if (far <= Away)
        {
            worker.Near = true;
            worker.NearWork = worker.Doing is not null;
            worker.Strayed = false;
        }
        else if (ordered)
        {
            worker.Near = worker.Strayed = false;
        }
        else if (worker.Near)
        {
            worker.Near = false;
            worker.Strayed = worker.NearWork || worker.Doing is not null || cold.InCombat && worker.Held.Any(h => h.Role == HeldRole.Watch);
        }
    }

    /// <summary>
    /// Whether the character has nothing to do and may walk.
    /// </summary>
    bool Idle(int slot, CharacterCold cold, Worker worker)
    {
        const CharacterOrders keep = CharacterOrders.Hold | CharacterOrders.Sneak;
        if (cold is not { DiedTick: < 0, InCombat: false, IsImprisoned: false } || CharacterFacts.Down(cold) || !cold.Carrying.IsNone) return false;
        if ((cold.Orders & CharacterOrders.Jobs) == 0 || (cold.Orders & keep) != 0) return false;
        if (worker is not { Doing: null, Trip: null, Resting: false } || cold.OrderQueue.Count > 0 || cold.HaulSite is not null) return false;
        if ((CharacterTask)world.Characters.Next[slot].Task is CharacterTask.Attack or CharacterTask.Treat) return false;

        return cold.Running is null or { Implicit: true } && !Treatment.Awaited(world, slot);
    }

    void Walk(int slot, CharacterCold cold, Worker worker, Machine store)
    {
        var goal = world.SystemOf<ProductionSystem>()?.MachineGoal(world, store.Site, world.Characters.Next[slot].Position) ?? store.Position;
        world.GiveOrder(world.Characters.IdOf(slot), TaskType.MoveCusOrdered, point: goal);
        if (cold.OrderQueue.Front is { Row: TaskType.MoveCusOrdered } order) worker.HomeWalk = order;
    }

    /// <summary>
    /// The storage of the character's side, in its base when it has one, nearest to <paramref name="from"/> and how far it is; null for none. A pure read,
    /// any thread.
    /// </summary>
    public static (Machine Store, float Far)? Nearest(World world, CharacterCold cold, Vector3 from)
    {
        (Machine Store, float Far)? best = null;
        var worker = world.SystemOf<JobSystem>()?.WorkerOf(cold);
        foreach (var machine in world.Machines.All)
        {
            if (!machine.Data.IsStorageBuilding) continue;

            float far = Vector3.DistanceSquared(machine.Position, from);
            if (best is { } so && far >= so.Far) continue;
            if (world.Buildings.Find(machine.Site) is { Complete: true } site && Fallback.Owns(world, cold, site.Owner)
                && Homes.Includes(world, worker, machine.Site)) best = (machine, far);
        }

        return best is { } nearest ? (nearest.Store, MathF.Sqrt(nearest.Far)) : null;
    }
}
