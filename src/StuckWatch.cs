using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// What a character is stuck on.
/// </summary>
public enum StuckOn : byte
{
    None,

    /// <summary>
    /// It wants to walk and does not get on.
    /// </summary>
    Way,

    /// <summary>
    /// It stands idle though work is ready for it.
    /// </summary>
    Start,

    /// <summary>
    /// It stands idle too far from its work.
    /// </summary>
    Far,
}

/// <summary>
/// Tells which characters are stuck by watching them for a while. Nothing of it is saved: after a load it watches anew. Serial phases only.
/// </summary>
sealed class StuckWatch
{
    /// <summary>
    /// How far one gets on that is not stuck, in world units (1 m), and the ticks until one that does not is: 30 s on its way, 90 s at a locked door, a
    /// game hour idle.
    /// </summary>
    const float Step = 10;
    const int OnTheWay = 900, AtADoor = 2700, Idle = 1800;

    readonly Dictionary<CharacterId, (StuckOn On, Vector3 At, long Since)> _seen = [];

    /// <summary>
    /// Looks at a character, whose work by priority stands as <paramref name="work"/>; answers what it is stuck on.
    /// </summary>
    public StuckOn Look(World world, CharacterId who, int slot, CharacterCold cold, IReadOnlyList<WorkView> work)
    {
        ref var hot = ref world.Characters.Next[slot];
        var on = May(cold) ? Suspect(hot, cold, work) : StuckOn.None;
        if (!_seen.TryGetValue(who, out var seen) || seen.On != on || on == StuckOn.Way && Vector3.DistanceSquared(seen.At, hot.Position) > Step * Step)
            _seen[who] = seen = (on, hot.Position, world.Tick);

        int limit = on != StuckOn.Way ? Idle : ((MoveFlags)hot.Flags & MoveFlags.DoorWay) != 0 ? AtADoor : OnTheWay;

        return on != StuckOn.None && world.Tick - seen.Since >= limit ? on : StuckOn.None;
    }

    /// <summary>
    /// Watches a character anew.
    /// </summary>
    public void Forget(CharacterId who) => _seen.Remove(who);

    /// <summary>
    /// Whether the character could move at all.
    /// </summary>
    static bool May(CharacterCold cold) => cold is { DiedTick: < 0, InCombat: false, IsImprisoned: false } && !CharacterFacts.Down(cold);

    static StuckOn Suspect(in CharacterHot hot, CharacterCold cold, IReadOnlyList<WorkView> work)
    {
        if (((MoveFlags)hot.Flags & MoveFlags.OnItsWay) != 0) return StuckOn.Way;
        if ((CharacterTask)hot.Task is not (CharacterTask.Idle or CharacterTask.Wander) || cold.OrderQueue.Count > 0 || cold.Running is not (null or { Implicit: true })) return StuckOn.None;
        if ((cold.Orders & CharacterOrders.Jobs) == 0 || (cold.Orders & CharacterOrders.Hold) != 0) return StuckOn.None;
        if (work.Any(w => w.State == WorkState.Ready)) return StuckOn.Start;

        return work.Any(w => w.State == WorkState.TooFar) && work.All(w => w.State is WorkState.TooFar or WorkState.NoStation or WorkState.Limits) ? StuckOn.Far : StuckOn.None;
    }

    /// <summary>
    /// The places tried around one that is stuck, in world units: up to 3 m away.
    /// </summary>
    static readonly float[] Rings = [8, 14, 20, 30];

    /// <summary>
    /// Puts a character that got caught on something a step back, to the nearest free ground on the side it came from.
    /// </summary>
    public static void StepBack(World world, int slot)
    {
        ref var hot = ref world.Characters.Next[slot];
        var back = new Vector2(hot.Position.X, hot.Position.Z) - hot.Goal;
        float angle = back.LengthSquared() > 1 ? MathF.Atan2(back.Y, back.X) : 0;
        foreach (float ring in Rings)
            foreach (float turn in new[] { 0, 0.6f, -0.6f, 1.2f, -1.2f })
            {
                float x = hot.Position.X + ring * MathF.Cos(angle + turn), z = hot.Position.Z + ring * MathF.Sin(angle + turn);
                if (!world.Walkability.IsWalkable(x, z, hot.Position.Y)) continue;

                float y = world.Walkability.GroundHeight(x, z, hot.Position.Y);
                if (MathF.Abs(y - hot.Position.Y) > ring) continue;

                (hot.Position, hot.Velocity) = (new(x, y, z), Vector3.Zero);
                return;
            }
    }
}
