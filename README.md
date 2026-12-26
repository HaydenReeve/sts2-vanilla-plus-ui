# Vanilla+ UI

<!-- picture: hero, a fight with the line beside each health bar. Add the Mega Crit art notice under Licence with it. -->

A Slay the Spire 2 mod that shows what the round will cost before you end your turn.

It shows the damage each player and enemy takes, the block that covers it, and the HP lost. It is built to be cosmetic only, so your co-op teammates don't need it. A co-op test has yet to confirm that.

> **Beta.** Vanilla+ UI has no release yet. To try it, [install it from source](#install-from-source).

## The line beside a health bar

<!-- picture: the line beside a health bar -->

A creature that loses HP, or whose block stops every hit, has a line beside its health bar. It reads as a sum that starts with the number in the creature's block shield.

| You see | It means |
| --- | --- |
| An icon with a number | Something that hits, hurts, blocks, or heals, and by how much |
| A heart after `=` | The HP lost |
| A skull after `=` | The creature dies |
| A shield after `=` | Your block stops every hit, and this much is left |

Where chance decides, the line shows the outcome that costs that creature the most HP. A hovered card with random hits shows a range instead.

Point at the bar or the line to read the round in order. With a controller, focus the creature.

<!-- picture: the tooltip that lists the round in order -->

The forecast covers the end of your turn and the enemies' turn. It leaves out what happens as your next turn starts. After you end your turn, the line stays, and each part of it disappears as the game plays it. If the round goes differently, the line disappears.

## Hovering a card

While you hover, hold, or aim a card, the lines and intents show the round with that card played. If a card needs a target and has several to choose from, aim it to see this.

- A green number is better for you, and a red number is worse.
- A faded part of the line is an attack that the card stops.
- A card with random hits shows their total, and each enemy whose fate is left to chance shows a range of HP loss or its chance to die.

<!-- picture: a hovered card with green numbers -->

## What a `?` means

The forecast can't be sure.

| Where | Meaning |
| --- | --- |
| After a number | The result may differ. |
| `??` beside an intent | The enemy may die before it acts. |
| On a power or relic icon | The forecast may leave out what it does. |
| On a card's corner | The forecast has no preview for this card. |

A faded intent belongs to an enemy that never gets to act.

<!-- picture: a line and an icon with a question mark -->

## Switching it off

Press F9 to switch the forecast off or on during play.

When a forecast fails, its numbers carry a `?`. Some errors switch the mod off instead, and F9 switches it on again. Both write the reason to the game's log.

## Co-op

The mod is built to work when you are the only player in the party who has it.

Its manifest sets `affects_gameplay` to `false`. The mod doesn't add game content or send data over the network. A co-op test must confirm that before the first release.

Teammates' lines show in the party list.

<!-- picture: the party list with a teammate's line, with test names only -->

## Other mods

The forecast tries to follow the cards, powers, and relics that other mods add, and marks what it can't work out with a `?`. It assumes that a mod with `affects_gameplay` set to `false` doesn't change the round.

## Install from source

You need Slay the Spire 2 (version 0.115.0 or later) on Windows and the .NET 9 SDK or later.

1. Copy `Directory.Build.user.props.example` to `Directory.Build.user.props`.
2. Set `Sts2GameDir` to your game folder.
3. Delete the `Sts2GameCodeDir` line.
4. Run `dotnet build src/VanillaPlusUI -c Release`, which copies the mod into the game's `mods` folder. A wrong game folder skips the copy without an error.
5. Turn mods on in the game.

The game uses a separate `modded` save profile when a mod loads, so your usual progress doesn't show. [Cosmetic Vanilla Saves](https://github.com/HaydenReeve/sts2-cosmetic-vanilla-saves) keeps you on your vanilla profile while every loaded mod is cosmetic.

## Layout

Each top-level folder has one purpose.

- `src/` holds the mod and its forecast engine. The engine has no game references.
- `tests/` holds the unit tests, fight tests, benchmarks, and test driver.
- `docs/` holds the testing guide.
- `.claude/` holds settings and a skill for AI coding agents.
- `.config/` holds the local .NET tool manifest.
- `.githooks/` holds the leak guard that checks commits and pushes.
- `.github/` holds the workflows, shared check versions, Dependabot settings, and pull request template.
- `artifacts/` holds build output and is git-ignored.

## Building

The build compiles against reference assemblies from NuGet, so it works without the game.

Run `dotnet build`.

With `Sts2GameDir` or the `STS2_GAME_DIR` environment variable set, the build copies the mod into that game.

## Testing

The tests run at three levels, from the engine alone to the running game.

| Kind | What it does | Needs the game |
| --- | --- | --- |
| Unit tests | Test the forecast engine. | No |
| Fight tests | Play rounds in the game's own code, with no window, and compare them with the forecast. | Yes |
| In-game tests | A driver mod plays scripted fights in a copy of the game. | Yes |

Without the game, run `dotnet test tests/VanillaPlusUI.Core.Tests`. With `Sts2GameDir` set in `Directory.Build.user.props`, `dotnet test` runs the unit and fight tests. The fight tests look for the Windows version of the game. CI runs only the unit tests, because the fight tests need the game's own files.

[docs/testing.md](docs/testing.md) covers the fight tests, the in-game tests, and the benchmarks.

## Code quality

The code quality workflow runs the shared check in [`HaydenReeve/.github`](https://github.com/HaydenReeve/.github) on pull requests that change code, build files, or workflows.

The check fails a pull request that introduces an error or a warning, makes a tidy file untidy, or doesn't build. A file is untidy when `jb cleanupcode` would change it. Older findings don't block, unless the pull request edits the code they point at.

To run the tools locally, install the .NET 9 SDK for the build and the .NET 10 SDK for the JetBrains tools.

1. `dotnet tool restore`
2. `dotnet build --no-incremental` lists the compiler warnings.
3. `dotnet jb inspectcode VanillaPlusUI.sln --no-build --severity=WARNING --output=artifacts/inspection.sarif --disable-settings-layers="GlobalAll;GlobalPerProduct"` writes the inspection warnings to a report.
4. `dotnet jb cleanupcode VanillaPlusUI.sln --no-build --profile="Custom: Full Cleanup" --disable-settings-layers="GlobalAll;GlobalPerProduct" --include="**/*.cs"` cleans up the code. Commit your own changes first.

## Contributing

A leak guard blocks commits and pushes that contain personal or machine-specific data. Set it up once in each clone with the [hooks README](.githooks/README.md).

## Licence

GPL-3.0. See [LICENSE](LICENSE).

Vanilla+ UI is an unofficial fan mod. Mega Crit doesn't endorse or support it.
