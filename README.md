# Job Manager

A code mod for [MeitouClient](https://github.com/VlcekM/MeitouClient) (it does not work with the original Kenshi): a production screen for
every machine, and pause, groups, conditions, distance and priorities for jobs. Everything is saved with the game and works while paused.

## Production

The overview's Crafting tab becomes a list of every machine you own that makes something, by outpost. A machine's **Production** button, or a
bench's own **Queue...**, opens it there. Each thing a machine makes is a line; a crafting bench can have up to 20, other machines have one.

- **The list is the priority.** A bench works on the first line that is wanted and has materials for a whole piece, and goes to the next one
  when the target is reached or the materials run out. It finishes the piece it is on while materials last, then starts again from the top.
- **Infinite**: never stops. On a bench it keeps the lines below it waiting for as long as there are materials.
- **In stock**: stops while there are that many in storage, and goes on when they drop.
- **Make**: makes that many, then stops. Raise the number for more.
- **Skill levels** (optional): the lowest and highest level of the machine's skill. Wounds and gear do not count.
- **Worker** (optional): the only character for that line. A bench skips a line that nobody who could work there now may work.
- **Pause**, order, removal, and **Add a recipe** below. Hold Shift for steps of 10 (of 1 for skill levels).

Notes:

- Materials are those in the bench, in your storages and machines within the game's supply range, and carried by those who work there.
- The lines of a bench are the game's own queue, so they stay in a save opened without the mod. Crafts queued one by one become lines.
- A paused or finished farm is harvested but not replanted; a held automatic machine is not emptied. Research is left to the game.
- The Faithful interface keeps the original's Crafting tab. The rules above still hold there; the panel of a machine that makes one thing has a
  button for the mode and a bar for the number.

## Jobs

Opened with **Job manager** by the job list, or **Ctrl+J**. A job passed over keeps its place; the character takes the next one.

- **Pause** a job, a group or all. Someone carrying goods delivers them first.
- **Edit** opens a job's settings: its **group** (A-H, with buttons that act on the whole group), the **stock** at which a hauling job stops,
  **only while storage has room**, and the **farthest distance** from the worker, which can only shorten the game's own reach.
- **Priorities**: a grid of characters and kinds of work, 1 (first) to 4 (last), `-` for never. They act when a character has no job of its own
  that it can do, without adding to the list. Within a kind, the building with the fewest workers sent goes first, then the nearest. Click a kind's
  name for its room and distance settings.

Everything is looked at again every second of game time.

The engine runs only jobs that are on the list, so the mod uses one hidden place at its end. In a save opened without the mod, the job running
there at the time stays as a normal one and can be removed by hand.

## Build

Needs the .NET 11 SDK.

```powershell
dotnet build src/JobManager.csproj -c Release
```

The DLL goes to `mod/JobManager`, the folder to put in Kenshi's `mods`; then enable the mod in the launcher. Built for MeitouClient 0.59.2: a newer
one may need a newer `Meitou.References` and a rebuild, as the mod also uses internal parts of the game. In multiplayer the server and every
client need the mod.

## Code

- `JobSystem`: state, commands, the filter on the AI's choices, the regular look, saving.
- `BenchLines`, `MachineOrders`: the lines of benches, and of machines that make one thing. `WorkerLimits`: who may work them.
- `ProductionTab`, `MachinePanel`: the production screen and the button on a machine's panel. `ProductionCount`: the places in the game's production.
- `Worker`, `JobRule`, `JobRef`: what is set on a character and on a job. `StockCheck`: stocks, room and materials.
- `Fallback`, `WorkKinds`, `ReservedJob`: work by priority. `Messages`: commands and view, with their multiplayer codecs.
- `JobWindow`, `PriorityWindow`, `WindowParts`, `JobNames`: the windows.
