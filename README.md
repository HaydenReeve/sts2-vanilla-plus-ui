# Vanilla+ UI

<p align="center">
  <img src="assets/readme/hero.webp" width="100%" alt="The Ironclad and four enemies. The line beside his health bar shows 5 HP lost, and above End Turn are the 58 HP he ends on.">
</p>

A Slay the Spire 2 mod that shows what the round will cost before you end your turn.

It shows the damage each player and enemy takes, the block that covers it, and the HP gained or lost. It is built to be cosmetic only, so your co-op teammates don't need it.

> **Beta.** When a number is wrong, [open an issue](https://github.com/HaydenReeve/sts2-vanilla-plus-ui/issues) with a screenshot of the turn.

## Install

You need Slay the Spire 2, version 0.115.0 or later. If yours is older, switch the game to its public beta on Steam.

1. Download `VanillaPlusUI-vX.Y.Z.zip` from the [newest release](https://github.com/HaydenReeve/sts2-vanilla-plus-ui/releases/latest). Skip the `-workshop` file, which is for the Steam upload.
2. In the game's folder, create a `mods` folder if there isn't one. Unzip the download into it, so that you have `mods/VanillaPlusUI/VanillaPlusUI.dll`.
3. Turn mods on in the game. The game closes, so start it again.

The mod has only been tested on Windows.

The game uses a separate `modded` save profile when a mod loads. The first time, it copies your progress there. After that, progress in one doesn't show in the other. [Cosmetic Vanilla Saves](https://github.com/HaydenReeve/sts2-cosmetic-vanilla-saves) keeps you on your vanilla profile while every loaded mod is cosmetic.

## The line beside a health bar

The line beside your health bar starts from your current block and lists what the round does to you. It ends in the block left, the HP gained or lost, or both.

An enemy has a line when its HP will change.

<img src="assets/readme/line.webp" width="640" alt="A health bar with 10 block, an attack for 8, and 8 healing. The line ends in a gain of 8 HP and 2 block left.">

| You see | It means |
| --- | --- |
| An icon with a number | Something that hits, hurts, blocks, or heals, and by how much |
| A shield after `=` | The block left |
| A heart after `=` | The HP gained or lost |
| A skull after `=` | The creature dies, or may die when a `?` follows |

Above the End Turn button, you see the HP you gain or lose, and then a heart with the HP you end on, or a skull if you die. When your HP won't change, you see the heart alone.

When a line has no room beside its health bar, it shows one total each for block, damage, and healing. If the totals don't fit either, they go under the bar. The tooltip still lists every cause.

When the outcome depends on chance, each creature's line shows the result that costs it the most HP.

An enemy that dies before it acts has a faded intent.

Point at the bar or the line to read the round in order. With a controller, focus the creature.

When a player is about to die, the second row of the tooltip shows how much more block would save them, and the HP it would leave. The row is missing when no block can save them.

<img src="assets/readme/tooltip.webp" width="640" alt="A tooltip that lists what happens as your turn ends, then what the enemies do, with your HP and any block left after each part.">

The tooltip follows the game's language, in every language the game offers. AI wrote the translations. Corrections to the files in `src/VanillaPlusUI.Core/Localization/` are welcome.

The forecast covers the end of your turn and the enemies' turn. If an enemy is still alive as your next turn starts, the forecast also counts the HP that Crimson Mantle, Inferno, and Poison cost you then. It leaves out everything else that happens at that moment.

After you end your turn, the line stays and shows what is still to come. If the round goes differently, the line disappears.

## Hovering a card

While you hover, hold, or aim a card, the lines and the HP above End Turn show the round with that card played. If a card has several possible targets, aim it at one to see this.

- A green number is better for you, and a red number is worse.
- A faded part of the line is an attack that the card stops.
- A card with random hits shows their total. Each enemy whose result depends on chance shows a range of HP loss or its chance to die.

![Shrug It Off hovered in the hand. The block in the line is green, because playing the card leaves you more block.](assets/readme/card.webp)

## What a `?` means

A `?` means that the forecast can't be sure.

| Where | Meaning |
| --- | --- |
| After a number | The result may differ. |
| `??` beside an intent | The enemy may die before it acts. |
| On a power or relic icon | The forecast may leave out what it does. |
| On a card's corner | The forecast has no preview for this card. |

<img src="assets/readme/question-mark.webp" width="640" alt="A line that ends in a question mark, and a question mark on the Stampede icon below it.">

## Switching it off

Press F9 to switch the forecast off or on during play.

The **Vanilla+ UI** tickbox in the game's General settings, below Modding, does the same. The mod remembers your choice.

The tickbox and the tooltip are built to work with a controller. So far, only a test script has tried that.

When a forecast fails, its numbers show a `?`. Some errors during play switch the mod off instead. Press F9 or use the tickbox to switch it on again. In both cases, the mod writes the reason to the game's log.

## Sending bug reports

Tick **Send Bug Reports** in the game's General settings, and the mod sends its author anonymous reports of what goes wrong in it.

The box starts unticked, and the mod sends reports only while it is ticked. The mod asks once, on the main menu, whether you want to help, and **Yes** ticks the box.

| A report goes when | What it holds | Limit per launch |
| --- | --- | --- |
| A round ends differently from its forecast, and no `?` warned of it | The HP, block, powers, and orbs of everyone in the fight. Each player's relics, the enemies' intents, and the cards played. The encounter, the player count, the forecast, and what happened. The ID and version of each mod that changes gameplay | 5 |
| The mod hits an error or fails to start | The types of the error, where in the code it happened, what the mod was doing, and what the error did to the mod. Another mod's code shows by its name alone | 10 different ones |
| The game starts again after it ended during the mod's work | The name of that work | One of those 10 |

- **Every report** has the versions of the game and of this mod.
- **Names:** a report calls creatures, cards, and relics by the game's identifiers, and mods by their IDs or names.
- **Where it goes:** a service on Cloudflare passes each report to Axiom, which deletes it after 30 days. The service uses your IP address to limit each sender, and passes on the report alone.
- **To stop**, untick the box. Reports already sent stay in Axiom for up to 30 days.

## Co-op

The mod is built to work when you are the only player in the party who has it.

Its manifest sets `affects_gameplay` to `false`. The mod doesn't add game content, and it doesn't send the other players anything. In a scripted test, only one of three players had the mod, and their games stayed in sync.

Teammates' lines show in the party list.

<img src="assets/readme/party-list.webp" width="560" alt="The party list. The first line shows a gain of 8 HP with 21 block left, the second a loss of 14 HP, and the third 21 block left.">

## Other mods

The forecast tries to follow the cards, powers, and relics that other mods add, and marks what it can't work out with a `?`. It assumes that a mod with `affects_gameplay` set to `false` doesn't change the round.

Minty Spire 2 shows a damage number of its own, which ignores your block. If you want only one number, turn off its incoming damage setting.

## Install from source

You need the .NET 9 SDK or later, and the game installed on Windows.

1. Copy `Directory.Build.user.props.example` to `Directory.Build.user.props`.
2. Set `Sts2GameDir` to your game folder.
3. Delete the `Sts2GameCodeDir` line.
4. Run `dotnet build src/VanillaPlusUI -c Release`, which copies the mod into the game's `mods` folder. A wrong game folder skips the copy without an error.
5. Turn mods on in the game.

## Layout

Each top-level folder has one purpose.

- `src/` holds the mod and its forecast engine. The engine has no game references.
- `tests/` holds the unit tests, fight tests, benchmarks, and test driver.
- `docs/` holds the testing guide.
- `assets/readme/` holds the README art.
- `assets/workshop/` holds the Steam Workshop text, image, and gallery.
- `scripts/` holds the Steam Workshop upload script.
- `.claude/` holds settings and a skill for AI coding agents.
- `.config/` holds the local .NET tool manifest.
- `.github/` holds the workflows, shared check versions, and Dependabot settings.
- `artifacts/` receives build output and stays out of git.

## Building

The build compiles against reference assemblies from NuGet, so it works without the game.

Run `dotnet build`.

With `Sts2GameDir` or the `STS2_GAME_DIR` environment variable set, the build copies the mod into that game.

A Release build also assembles the Steam Workshop upload in `artifacts/workshop/`. It stops when an image there is 1 MB or larger, because Steam refuses those.

## Testing

The tests run at three levels, from the engine alone to the running game.

| Kind | What it does | Needs the game |
| --- | --- | --- |
| Unit tests | Test the forecast engine, and check the mod against the first three of Mega Crit's [Workshop rules](https://megacrit.com/sts2-mod-rules/). | No |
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
4. `dotnet jb cleanupcode VanillaPlusUI.sln --no-build --profile="Custom: Full Cleanup" --disable-settings-layers="GlobalAll;GlobalPerProduct" --include="src/VanillaPlusUI/YourFile.cs"` cleans up the file you name. Commit your own changes first.

Clean up only the files that you changed. A clean-up of the whole solution also reorders static fields, and some of them depend on their order.

## Contributing

A leak guard blocks commits and pushes that contain personal or machine-specific data. Set it up once in each clone with the [hooks README](https://github.com/HaydenReeve/.github/blob/main/.githooks/README.md#setup).

The shared checks read every pull request. A leak, a failing unit test, or new text that breaks the prose rules blocks the merge.

When you report a wrong number, add a screenshot of the turn. Before you attach the game's log, remove the player names and Steam IDs from it.

## Releasing

A version tag starts the release workflow, and you upload the release to the Steam Workshop from your own PC.

1. Open a pull request that sets `version` in `src/VanillaPlusUI/VanillaPlusUI.json`. In the same pull request, write the Steam change note in the `changeNote` field of `assets/workshop/workshop.json`, and include `vX.Y.Z` in it. Squash-merge the pull request.
2. Tag that commit `vX.Y.Z`.
3. Push the tag. The workflow builds the mod and creates a draft GitHub release.
4. Review the draft's notes.
5. Publish the release.
6. With Steam running and signed in, and the GitHub CLI signed in too, set `STS2_MOD_UPLOADER_DIR` to the folder that contains Mega Crit's `ModUploader.exe`. Then run the upload script from PowerShell 7.

```powershell
./scripts/Publish-Workshop.ps1 -Tag vX.Y.Z
```

Use `-FirstUpload` once to create the private Workshop item and write its ID to `assets/workshop/mod_id.txt`. Commit that file before the next release.

For a dry run, start the release workflow by hand from the Actions tab. It builds both packages, and leaves tags and releases alone.

## Licence

The mod uses the GNU Affero General Public License, version 3 only (`AGPL-3.0-only`). See [LICENSE](LICENSE).

Vanilla+ UI is an unofficial fan mod. Mega Crit doesn't endorse or support it. Mega Crit owns the game art in the images under `assets/`, and the AGPL-3.0 licence doesn't cover that art.
