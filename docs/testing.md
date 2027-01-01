# Testing

This guide covers the fight tests, the in-game tests, and the benchmarks.

## Fight tests

The fight tests compare the forecast with the game's own code.

They load the game's assemblies into the test process and play cards, powers, relics, and orbs for real. A test fails when the result differs from the forecast. The tests don't open a window, write to the game's folder, or touch a save.

`dotnet test` reads the game from `Sts2GameCodeDir`, or from `Sts2GameDir` when that is unset. Set either one in `Directory.Build.user.props`.

To add a comparison, set up a `Fight` and assert that the list of differences from `Play` is empty, as `RoundTests` does.

## In-game tests

The test driver plays a scripted fight in a copy of the game.

`run.ps1` gives that copy its own `APPDATA` folder, so your saves stay untouched. It needs PowerShell 7 and opens a game window.

1. Copy the game folder.
2. Leave an empty `mods` folder in the copy.
3. In `Directory.Build.user.props`, set `Sts2GameDir` to the copy, and delete the `Sts2GameCodeDir` line or point it at a game.
4. Run `dotnet build -p:DeployDriver=true` to put both mods in the copy. Add `-c Release` before you measure anything.
5. Run `pwsh tests/VanillaPlusUI.Driver/run.ps1 attack`. `attack` is a file in the driver's `scenarios/` folder.

`-ProfileName` gives a run its own saves and log in the copy's `profiles/` folder. `-Vanilla` switches Vanilla+ UI off.

### Results

Debug and play-test builds compare each round with its forecast. Other builds do so only while **Send Bug Reports** is ticked.

Each round's forecast is the last one of the players' turn, taken once every player has ended their turn.

| Result | Level | Meaning |
| --- | --- | --- |
| `MATCH` | Debug | The round matches the forecast. The result gives the chance the forecast gave it. |
| `MISMATCH` | Info | The round differs. |
| `BLOCK MISMATCH` | Info | The fight ended, and only the HP matches. |
| `PARTIAL` | Debug | A creature can't be compared, or one joined that the forecast didn't hold. |

A round that ends the fight still compares block. When only the HP fits, the result is `BLOCK MISMATCH`.

- **After a right round**, debug and play-test builds log each creature's gains and losses of HP, and what it ends on.
- **When a round has a `?`**, debug and play-test builds log each reason for it, once in a fight. A reason is a power, a relic, a rule, or a patch on a command or a turn.
- **After a wrong round**, a `Mismatch report` line holds the round as JSON. `MismatchReport` lists its fields. The report names creatures and cards by the game's identifiers, and mods by their manifest IDs. The mod sends it only if you ticked the box and no `?` warned of the wrong round.
- **As the fight ends**, debug and play-test builds log how many rounds were right, wrong, and without a forecast. A `PARTIAL` round counts as right.
- **After a lost fight**, the log leaves out the living enemies. It doesn't judge the round of an abandoned run.
- **At the debug level**, the log also has the forecast. The game shows that level only when it starts with `-log Generic Debug`, which `run.ps1` adds.

`run.ps1` exits with 1 when a copy of the game fails, or when Vanilla+ UI logs an error or a warning. `MISMATCH` and `PARTIAL` don't change the exit code, so read the results.

For a play test, `dotnet build src/VanillaPlusUI -c Release -p:Uat=true` keeps the forecast log and logs what the mod costs each frame.

### Reports

A ticked **Send Bug Reports** box sends to the live service, whose address is in `ReportSwitch.SERVICE`.

The unit tests send to `FakeService` on your own PC instead. A copy of the game sends to the live service once the box is ticked, by hand or by `question yes`. Leave it unticked there, or build the mod with another address. With an empty address, the settings don't show the box.

The service keeps its own copies of `every-field.json` and `every-error.json` from `tests/VanillaPlusUI.Core.Tests/Reports/`. It drops any field that they don't have. Add a new field to the service first, and then to the mod and the matching file here.

When a report gets data that the README doesn't list, give `ReportSwitch.saved` a new file name. The box is then unticked again and the question comes back for everyone, so players choose with the new facts in front of them.

Give each run of the `report-question` scenarios a new `-ProfileName`, because the mod asks a profile only once.

The tickbox's words are in English in every language file until someone translates them. `TipPhrasesTests` expects that.

`ReportSwitch.Tell` reports an error, and `Failsafe` calls it for each error that skips a step or switches the mod off. A new `catch` that only logs should call it too. Build an error's report from its types and stack alone, because its message can contain a player's name or a path.

While the box is ticked, `LastWork` keeps the name of the work in progress in `VanillaPlusUI.last-work`, in the game's user data folder. The next launch reports a name that is still there. It follows only the main thread, and only from the main menu on. It can't tell a crash in the mod's work from anything else that ends the game at that moment, such as a power cut.

### Scenarios

A scenario is a list of the game's console commands, plus `endturn`, `wait <seconds>`, `wait combat-started`, and `wait turn-started`. The driver adds these commands.

| Command | Does |
| --- | --- |
| `switch` | Switches the display off or on, as F9 does. |
| `language <code>` | Changes the game's language during a fight, such as to `zhs`. |
| `settings <open\|row\|press\|close> [reports]` | Opens the game's settings in a run or on the main menu, goes to the Vanilla+ UI tickbox in them, presses it, or closes them. With `reports`, it goes to **Send Bug Reports** or presses that. |
| `question <yes\|no>` | Answers the question about bug reports on the main menu. |
| `board <name>` | Sets up a fixed board with a hand-written forecast. The `boards` and `board-25` scenarios take a screenshot of each. |
| `preview <card> [creature]` | Shows the round as if you played a card. `preview end` goes back. |
| `point ...` | Hovers a place, a card, or a co-op row, without moving the mouse. |
| `playhand` | Plays every card that can be played. |
| `pace <normal\|fast\|instant> [percent]` | Sets the game's fast mode and speed. |
| `frames <count>` | Logs frame times. |
| `forecast <count>` | Logs what a forecast costs. |
| `cost <label>` | Logs what the display cost each frame since the last call. |
| `fault <on\|off>` | Makes the display throw, or stops it. |
| `diverge <net-id>` | Breaks a co-op run on purpose. |

`preview` and `point` take places in your hand and in the fight, counted from 0. `point` takes these forms:

- `point at <creature> <right> <down>`, measured from the right end of the creature's health bar
- `point focus <creature>`, as a controller does
- `point player <row>`, for the co-op list
- `point card <card>` and `point hold <card>`, for your hand
- `point away`, to let go

`board coop` adds made-up teammates, so it needs only one copy of the game. The `mods-intents` and `uat-mods` scenarios need the HextechRunes mod. The `bars` and `powers` scenarios use real forecasts to show unusual health bars and the power icons.

### Co-op

A scenario that starts with `players <CHARACTER> <CHARACTER>` is co-op, with two to four players.

`run.ps1` starts one copy of the game for each player and connects them on this machine. Only the host has Vanilla+ UI switched on.

- Start each line after `players` with `host:`, `client1:`, `client2:`, `client3:`, or `all:`.
- Send console commands from one player only.
- Play cards with `play <card> [target]`.
- `expect in-sync` compares the state of every copy.

A run fails when any copy's state diverges. The `coop-diverge` scenario does that on purpose.

## Benchmarks

The benchmarks measure the engine's speed and allocations.

```sh
dotnet run -c Release --project tests/VanillaPlusUI.Core.Benchmarks -- --filter '*' --artifacts artifacts/benchmarks
```
