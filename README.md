# Vanilla+ UI

<p align="center">
  <img src="assets/readme/hero.webp" width="100%" alt="The Ironclad facing four enemies. A line beside the Ironclad's health bar shows a loss of 14 HP, and lines above two enemies show the HP they lose.">
</p>

A Slay the Spire 2 mod that shows what the round will cost before you end your turn.

It shows the damage each player and enemy takes, the block that covers it, and the HP lost. It is built to be cosmetic only, so your co-op teammates don't need it.

> **Beta.** When a number is wrong, [open an issue](https://github.com/HaydenReeve/sts2-vanilla-plus-ui/issues) with a screenshot of the turn.

## Install

You need Slay the Spire 2, version 0.115.0 or later. If yours is older, switch the game to its public beta on Steam.

1. Download `VanillaPlusUI-vX.Y.Z.zip` from the [newest release](https://github.com/HaydenReeve/sts2-vanilla-plus-ui/releases/latest). Skip the `-workshop` file, which is for the Steam upload.
2. In the game's folder, create a `mods` folder if there isn't one. Unzip the download into it, so that you have `mods/VanillaPlusUI/VanillaPlusUI.dll`.
3. Turn mods on in the game. The game closes, so start it again.

The mod has only been tested on Windows.

The game uses a separate `modded` save profile when a mod loads. The first time, it copies your progress there. After that, progress in one doesn't show in the other. [Cosmetic Vanilla Saves](https://github.com/HaydenReeve/sts2-cosmetic-vanilla-saves) keeps you on your vanilla profile while every loaded mod is cosmetic.

## The line beside a health bar

A line appears beside a creature's health bar when it will lose HP, or when its block stops every hit. The line reads as a sum that starts with the creature's current block, the number in its shield icon.

<img src="assets/readme/line.webp" width="640" alt="A health bar with 7 block, then 3 more block, 19 damage, 8 damage from Vulnerable, and 3 healing, for a total of 14 HP lost.">

| You see | It means |
| --- | --- |
| An icon with a number | Something that hits, hurts, blocks, or heals, and by how much |
| A heart after `=` | The HP lost |
| A skull after `=` | The creature dies, or may die when a `?` follows |
| A shield after `=` | Your block stops every hit, and this much is left |

When the outcome depends on chance, each creature's line shows the result that costs it the most HP.

An enemy that dies before it acts has a faded intent.

Point at the bar or the line to read the round in order. With a controller, focus the creature.

<img src="assets/readme/tooltip.webp" width="640" alt="A tooltip that lists what happens as your turn ends, then what the enemies do, with your block and HP after each step.">

The tooltip follows the game's language, in every language the game offers. AI wrote the translations. Corrections to the files in `src/VanillaPlusUI.Core/Localization/` are welcome.

The forecast covers the end of your turn and the enemies' turn. It leaves out what happens as your next turn starts. After you end your turn, the line stays, and each part of it disappears as the game plays it. If the round goes differently, the line disappears.

## Hovering a card

While you hover, hold, or aim a card, the lines show the round with that card played. If a card has several possible targets, aim it at one to see this.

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

## Sending wrong forecasts

The mod can send its wrong forecasts to its author, who uses them to fix it. It sends nothing until you tick **Send Wrong Forecasts** in the game's General settings, below the mod's other tickbox.

The service that takes the reports doesn't run yet. Until it does, the settings don't show that tickbox, and the mod doesn't send anything.

| When | What the mod sends | Most for each launch |
| --- | --- | --- |
| After a round that ends differently from its forecast | The round, as described below | 5 with a `?`, and 5 without |
| After a fight | How many rounds it compared, how many were wrong, how many were right but showed a `?`, and what caused each `?`. A `?` that comes from chance alone doesn't count | 50 |

- **A round** has the HP, block, powers, orbs, and relics of everyone in the fight, and the enemies' intents. In co-op, that includes your teammates' characters. It also has the forecast and what happened, with the cards, powers, and relics behind it. It names the encounter and says how many players there were.
- **Every report** has the version of the game and of this mod. A round also has the ID and version of each mod that changes gameplay, or doesn't say whether it does. The mod's author chose that ID.
- **Never sent:** your name, your Steam ID, and your files. The same goes for your teammates'.
- **Where it goes:** a service on Cloudflare checks each report and passes it on to Axiom, where the author reads it. Axiom deletes it after 30 days.
- **Your IP address:** Cloudflare sees it, as it does for every website that it serves. The service uses it to limit how much one sender can send, and doesn't pass it on. The report doesn't contain it.
- **To stop**, untick the box. Until you do, the mod remembers the tick, even if you remove the mod and install it again.
- **What you have sent:** unticking the box drops any report that the mod hasn't finished sending. The author can't find and delete what you sent before, because nothing in it says who sent it.
- **To see the reports**, read the `Mismatch report` and `Fight count` lines in the game's log. The log also shows reports that the mod doesn't send, such as those past the limits.

If the service can't be reached or refuses a report, the mod stops sending until you next start the game.

## Co-op

The mod is built to work when you are the only player in the party who has it.

Its manifest sets `affects_gameplay` to `false`. The mod doesn't add game content, and it doesn't send the other players anything. In a scripted test, only one of three players had the mod, and their games stayed in sync.

Teammates' lines show in the party list.

<img src="assets/readme/party-list.webp" width="560" alt="The party list, with a line beside each of three players.">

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
- `.githooks/` holds the leak guard that checks commits and pushes.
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

A leak guard blocks commits and pushes that contain personal or machine-specific data. Set it up once in each clone with the [hooks README](.githooks/README.md).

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
