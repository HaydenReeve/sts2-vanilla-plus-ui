# Vanilla+ UI

A Slay the Spire 2 mod that forecasts the round before you end your turn: the damage each creature takes, the block that covers it, and the HP left after.

It is built to be cosmetic only: it sets `affects_gameplay` to `false`, adds no game content, and sends nothing over the network, so that it works when you are the only player in the party who has it. A co-op test confirms this before the first release.

> [!NOTE]
> Vanilla+ UI is in early development and has no release yet.

## Layout

- `src/VanillaPlusUI/` holds the mod's entry point, project file, manifest, and its adapter to the game.
- `src/VanillaPlusUI.Core/` holds the forecast engine, which has no game references.
- `tests/VanillaPlusUI.Core.Tests/` holds the engine's unit tests.
- `artifacts/` holds build output and is git-ignored.
- `.githooks/` holds the leak guard that checks commits and pushes.

## Building

Copy `Directory.Build.user.props.example` to `Directory.Build.user.props` and set `Sts2GameDir` to your game folder, then run `dotnet build`. The build copies the mod into the game's `mods` folder. Run the engine's tests with `dotnet test`.

## Linting

The lint workflow runs these checks once the repository is public. To run them locally, install the .NET 9 and .NET 10 SDKs, because the JetBrains tools need the .NET 10 runtime.

1. `dotnet tool restore`
2. `dotnet build -warnaserror` must report no warnings.
3. `dotnet jb inspectcode VanillaPlusUI.sln --no-build --severity=WARNING --output=artifacts/inspection.sarif --disable-settings-layers="GlobalAll;GlobalPerProduct"` must write a report with no results.
4. `dotnet jb cleanupcode VanillaPlusUI.sln --no-build --profile="Custom: Full Cleanup" --disable-settings-layers="GlobalAll;GlobalPerProduct"` must leave `git diff` empty.

`.editorconfig` and `VanillaPlusUI.sln.DotSettings` define the rules.

## Licence

GPL-3.0. See `LICENSE`.
