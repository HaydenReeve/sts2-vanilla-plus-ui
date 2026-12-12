# Combat Forecast

A Slay the Spire 2 mod that forecasts the round before you end your turn: the damage each creature takes, the block that covers it, and the HP left after.

It is built to be cosmetic only: it sets `affects_gameplay` to `false`, adds no game content, and sends nothing over the network, so that it works when you are the only player in the party who has it. A co-op test confirms this before the first release.

> [!NOTE]
> Combat Forecast is in early development and has no release yet.

## Layout

- `src/CombatForecast/` holds the mod's entry point, project file, and manifest.
- `src/CombatForecast.Core/` holds the forecast engine, which has no game references.
- `tests/CombatForecast.Core.Tests/` holds the engine's unit tests.
- `artifacts/` holds build output and is git-ignored.
- `.githooks/` holds the leak guard that checks commits and pushes.

## Building

Copy `Directory.Build.user.props.example` to `Directory.Build.user.props` and set `Sts2GameDir` to your game folder, then run `dotnet build`. The build copies the mod into the game's `mods` folder. Run the engine's tests with `dotnet test`.

## Licence

GPL-3.0. See `LICENSE`.
