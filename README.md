# Job Manager

A code mod for [MeitouClient](https://github.com/VlcekM/MeitouClient) (not for the original Kenshi) that reworks production and jobs.

- **Production screen** with every machine you own, found by its name or by what it can make, with its mode and limits in the list: recipes in priority order, made without end, up to a stock, or a set number of times. Double click a machine to move the camera there. Drag recipes to reorder them, or copy a whole queue to another machine.
- **Limits per recipe**: lowest and highest skill, or a single worker.
- **Job settings**: pause, groups, stock limit, farthest distance.
- **Work priorities** per character, listed by squad with everyone's skill levels, used when its own jobs have nothing to do. One button sets everyone up by skill.
- **Close to home**: those who loot by priority leave alone animals farther than 300 m from your storages; click **Loot** on the Priorities page to change it.
  Whoever its own work led far away walks back when idle. Characters you sent away stay where they are.
- **Put away**: those who work by priority take gear and materials they do not need to your storages, before other work and now and then.
  What they wear, food, water, medicine, bolts, the materials of their work and what their loadout still wants stay. Turn it off on the Priorities page.
- **Rest when badly hurt**: those who work by priority leave their work for a free bed once bandaged and below half health in some part, and go back to
  it healed. Medic and rescue work come first, and nobody lies down with an enemy in sight. It needs the game's *Sleep when injured*. Turn it off on the
  Priorities page.
- **Several bases**: each outpost, and your houses in each town, is a base of its own. Choose one at the top of the window, or all. Machines, sets,
  missing materials and what is kept in stock go by base.
- **Resources of the land**: a rock your characters once mined stays yours and counts as a machine, or even a base. **Remove** takes it out of the
  lists of all my mods, and nobody works it by priority. Choose *Removed* in the list of states to restore it, or give someone a job there.
- **A base for everyone**: each squad belongs to a base, at first the nearest, and a character can have another of its own. By priority they work, haul
  and store there alone. Choose *any base* to have them work wherever they are. Set it on the Priorities page, or for one character on the Crew page.
- **Missing materials**: tick *Make missing materials too* on the Machines page, and what a recipe lacks is made as well, at the benches and machines
  that can, only as long as it is needed.
- **Crew page**: what every character does now, what comes next, and why the idle ones have nothing to do. Open it with **Ctrl+K**. A character that
  is stuck is reported with the reason, and **Free** gets it going again.
- **Sets**: with [Loadout Manager](https://github.com/luke1992/kenshi-loadout-manager), make whole loadouts: a number, a stock to keep, or without end,
  at the top or the end of the benches' queues, and each piece by its best crafter.
- **Stockpiles**: with [Stock Overview](https://github.com/luke1992/kenshi-stock-overview), the resources you mark there are kept: the work that would
  spend them waits, and says so.

All my mods for the base share one window with a tab for each: open it with the **BASE** button at the bottom right, from the overview's Crafting
tab, the **Job manager** button by the job list, or with **Ctrl+J**.

## Install

1. Download the zip from the [latest release](https://github.com/luke1992/kenshi-job-manager/releases/latest).
2. Extract it into Kenshi's `mods` folder, so that you get `mods/JobManager`, and enable the mod in the launcher.
3. Do the same with [Base Core](https://github.com/luke1992/kenshi-base-core), which it needs, and put that **above** it in the mod list.

Made for MeitouClient 0.59.2. To build it yourself: `dotnet build src -c Release` (.NET 11 SDK) puts the DLL into `mod/JobManager`. It needs Base Core's repository beside it, built first.

## License

[MIT](LICENSE): use, change and share it freely, keeping the credit to the author.
