# Combat Forecast

A Slay the Spire 2 mod that forecasts the round before you end your turn: the damage each creature takes, the block that covers it, and the HP left after.

It is cosmetic only. It sets `affects_gameplay` to `false`, adds no game content, and sends nothing over the network, so it works when you are the only player in the party who has it.

> [!NOTE]
> Combat Forecast is in early development and has no release yet.

## Layout

- `src/CombatForecast/` holds the mod's source, project file, and manifest.
- `artifacts/` holds build output and is git-ignored.
- `.githooks/` holds the leak guard that checks commits and pushes.

## Building

Copy `Directory.Build.user.props.example` to `Directory.Build.user.props` and set `Sts2GameDir` to your game folder, then run `dotnet build`. The build copies the mod into the game's `mods` folder.

## Licence

GPL-3.0. See `LICENSE`.
