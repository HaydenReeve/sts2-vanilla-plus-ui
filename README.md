# Vanilla+ UI

A Slay the Spire 2 mod that forecasts the round before you end your turn: the damage each creature takes, the block that covers it, and the HP left after.

It is built to be cosmetic only: it sets `affects_gameplay` to `false`, adds no game content, and sends nothing over the network, so that it works when you are the only player in the party who has it. A co-op test confirms this before the first release.

A creature that loses HP has a line beside its health bar with everything that costs it. When your block stops every hit, your line ends in the block you have left. Point at the bar or the line to read the round in order.

The line stays once you end your turn, and each part of it goes as the game does it. If the round goes another way, the line leaves at once. While you hover, hold, or aim a card, everything shows the round after it. A card with a `?` on its corner is one that the forecast can't read.

Press F9 to switch the forecast off or on during play. If the mod runs into an error, it switches itself off and writes the reason to the game's log. F9 switches it on again.

> [!NOTE]
> Vanilla+ UI is in early development and has no release yet.

## Layout

- `src/VanillaPlusUI/` holds the mod's entry point, project file, manifest, adapter to the game, and display.
- `src/VanillaPlusUI.Core/` holds the forecast engine, which has no game references.
- `tests/VanillaPlusUI.Core.Tests/` holds the engine's unit tests.
- `tests/VanillaPlusUI.GameCode.Tests/` holds tests that play each round in the game's own code, with no window, and compare it with the forecast.
- `tests/VanillaPlusUI.Core.Benchmarks/` holds the engine's speed and allocation benchmarks.
- `tests/VanillaPlusUI.Driver/` holds a second mod that plays scripted fights, for testing in the game.
- `artifacts/` holds build output and is git-ignored.
- `.config/` holds the local .NET tool manifest.
- `.githooks/` holds the leak guard that checks commits and pushes.
- `.github/workflows/` holds the test, code quality, prose quality, issue prose, leak guard, and Dependabot merge workflows.
- `.github/actions/` holds the versions of the shared checks, and `.github/dependabot.yml` keeps them current.

## Building

Copy `Directory.Build.user.props.example` to `Directory.Build.user.props` and set `Sts2GameDir` to your game folder, then run `dotnet build`. The build copies the mod into the game's `mods` folder.

For a play test, `dotnet build src/VanillaPlusUI -c Release -p:Uat=true` keeps the log of each forecast against its result, and of what the mod costs each frame. Run the engine's tests with `dotnet test`, and its benchmarks with `dotnet run -c Release --project tests/VanillaPlusUI.Core.Benchmarks -- --filter '*' --artifacts artifacts/benchmarks`.

## Testing against the game's code

The comparison tests load the game's assemblies into the test process, play each card, power, relic, and orb for real, and fail when the forecast said otherwise. They open no window, write nothing to the game's folder, and touch no save. `dotnet test` runs them when `Sts2GameCodeDir`, or `Sts2GameDir` without it, names a folder with the game in it, and skips them otherwise. To add a comparison, set up a `Fight` and assert that `Play` finds no differences, as `RoundTests` does.

## Testing in the game

The test driver plays a scripted fight in a copy of the game, so your own saves stay untouched. It needs PowerShell 7.

1. Copy the game folder, leave only an empty `mods` folder in the copy, and set `Sts2GameDir` to the copy.
2. Run `dotnet build -p:DeployDriver=true` to put both mods in the copy. Add `-c Release` before you measure anything.
3. Run `pwsh tests/VanillaPlusUI.Driver/run.ps1 attack`, where `attack` is a file in the driver's `scenarios/` folder.

A debug build logs the forecast when the turn ends, then the result once the game has played the round: `MATCH` with the chance the forecast gave it, `MISMATCH`, or `PARTIAL` when a creature joined that the forecast didn't hold, or when a forecast creature couldn't be compared. A round that ends the fight compares HP and not block, and its result says so. `run.ps1` exits with 1 when a copy of the game fails or Vanilla+ UI logs an error or a warning. A `MISMATCH` or `PARTIAL` doesn't change the exit code, so read the results too. Each `-ProfileName` keeps its own saves and log in the copy's `profiles/` folder, and `-Vanilla` switches Vanilla+ UI off. A scenario is a list of the game's console commands plus `endturn`, `wait <seconds>`, `wait combat-started`, and `wait turn-started`. The driver adds these commands:

- `switch` turns the display off or on, as the key does.
- `board <name>` sets up one of the fixed boards that show how the display looks, with a hand-written forecast. Some are as if a card were hovered. `boards` and `board-25` take a screenshot of each board. The co-op board adds made-up teammates to the list, so it needs one copy of the game. `bars` and `powers` do the same with real forecasts, for unusual health bars and for the power icons.
- `pace <normal|fast|instant> [percent]` sets the game's fast mode and speed. `motion` uses it to catch the animations partway.
- `frames <count>` logs frame times, and `forecast <count>` logs what a forecast costs.
- `cost <label>` logs what the display cost the main thread each frame since the last call, and what the whole screen cost to draw.
- `preview <card> [creature]` shows the round as if you had played a card, and logs the forecast. It takes the card's place in your hand and the creature's place in the fight, both from 0. `preview end` goes back.
- `point at <creature> <right> <down>` runs what the game does when the mouse is over that place, measured from the right end of the creature's health bar, and logs what is there. `point focus <creature>` does the same for a controller, `point player <row>` for the co-op list, and `point card <card>` and `point hold <card>` for your hand. `point away` lets go of everything. The mouse never moves. `point` and `hover` are scenarios of it.
- `playhand` plays every card that can be played. The `fight-` scenarios use it to play whole fights.
- `diverge <net-id>` breaks a co-op run on purpose.

A scenario that starts with `players <CHARACTER> <CHARACTER>` is co-op, with two to four players. `run.ps1` starts one copy of the game per player and connects them on this machine, with Vanilla+ UI on in the host only. Every other line then starts with `host:`, `client1:`, `client2:`, `client3:`, or `all:`, and `expect in-sync` compares the state of every copy. Send console commands from one player only, and play cards with `play <card> [target]`. A run fails if any copy's state diverges, which `coop-diverge` does on purpose.

## Code quality

Once the repository is public, the code quality workflow runs the shared check in [`HaydenReeve/.github`](https://github.com/HaydenReeve/.github) on every pull request that changes code, build files, or workflows.

The check fails a pull request that introduces an error or a warning, makes a tidy file untidy, or doesn't build. A file is untidy when `jb cleanupcode` would change it. Older findings don't block, unless the pull request edits the code they point at.

To run the tools locally, install the .NET 9 SDK for the build and the .NET 10 SDK for the JetBrains tools.

1. `dotnet tool restore`
2. `dotnet build --no-incremental` lists the compiler warnings.
3. `dotnet jb inspectcode VanillaPlusUI.sln --no-build --severity=WARNING --output=artifacts/inspection.sarif --disable-settings-layers="GlobalAll;GlobalPerProduct"` writes the inspection warnings to a report.
4. `dotnet jb cleanupcode VanillaPlusUI.sln --no-build --profile="Custom: Full Cleanup" --disable-settings-layers="GlobalAll;GlobalPerProduct" --include="**/*.cs"` cleans up the code. Commit your own changes first.

The check uses the rules in `HaydenReeve/.github`. `.editorconfig`, `VanillaPlusUI.sln.DotSettings`, and `.config/dotnet-tools.json` are copies for Rider and for these commands.

## Contributing

The repository's leak guard blocks commits and pushes that contain personal or machine-specific data.

See the [hooks README](.githooks/README.md) to set it up once in each clone. The shared checks also read every pull request for a leak, a failing unit test, and new text that breaks the prose rules. Each check comments with what to fix, and can block a merge only once the repository is public.

## Licence

GPL-3.0. See `LICENSE`.
