# Job Manager

A code mod for [MeitouClient](https://github.com/VlcekM/MeitouClient) (not for the original Kenshi) that reworks production and jobs.

- **Production screen** with every machine you own: recipes in priority order, made without end, up to a stock, or a set number of times.
- **Limits per recipe**: lowest and highest skill, or a single worker.
- **Job settings**: pause, groups, stock limit, farthest distance.
- **Work priorities** per character, used when its own jobs have nothing to do.

Open it from the overview's Crafting tab, the **Job manager** button by the job list, or **Ctrl+J**.

## Install

1. Build it with the .NET 11 SDK: `dotnet build src -c Release`.
2. Copy `mod/JobManager` into Kenshi's `mods` folder and enable it in the launcher.

Made for MeitouClient 0.59.2.

## License

[MIT](LICENSE): use, change and share it freely, keeping the credit to the author.
