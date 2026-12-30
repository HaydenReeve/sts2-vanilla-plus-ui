#Requires -Version 7
<#
.SYNOPSIS
    Plays one scenario in the test copy of the game, away from the real saves, and prints what the mods logged.
.DESCRIPTION
    Each copy of the game gets its own APPDATA folder under the test copy, so its saves and logs/godot.log stay separate.
    A scenario that starts with a players line is co-op: every player is a copy of the game on this machine, and only the
    host has Vanilla+ UI switched on.
.EXAMPLE
    pwsh tests/VanillaPlusUI.Driver/run.ps1 attack
.EXAMPLE
    pwsh tests/VanillaPlusUI.Driver/run.ps1 coop-three
#>
param(
    # The name of a file in scenarios/, without its extension.
    [Parameter(Mandatory)] [string] $Scenario,
    # A co-op scenario names its characters itself.
    [string] $Character = 'IRONCLAD',
    # Defaults to Sts2GameDir in Directory.Build.user.props.
    [string] $GameDir,
    # The ids of other mods in the game folder to load before Vanilla+ UI, with commas between them. A mod that isn't
    # named here still loads, after it.
    [string] $LoadFirst,
    # Defaults to solo or coop. Pass different names to run two scenarios at the same time.
    [string] $ProfileName,
    # Leaves Vanilla+ UI switched off, for screenshots and frame times of the plain game.
    [switch] $Vanilla,
    # Off by default for the measuring scenarios. 30 keeps a copy light while the PC is in use.
    [int] $FpsLimit = 0,
    # How large the window is, as a multiple of 1920 x 1080. 2 shows the game as a 4K screen does.
    [int] $Scale = 1,
    [int] $TimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'
$game = $GameDir
if (-not $game) {
    $props = [xml](Get-Content "$PSScriptRoot/../../Directory.Build.user.props")
    $game = $props.Project.PropertyGroup.Sts2GameDir
}
$scenarioPath = Resolve-Path "$PSScriptRoot/scenarios/$Scenario.txt"
$players = Select-String -Path $scenarioPath -Pattern '^players\s+(.+)$'

function Start-Game([string] $AppData, [int] $NetId, [bool] $WithMod, [string[]] $Arguments) {
    $account = New-Item -ItemType Directory -Force (Join-Path $AppData "SlayTheSpire2/default/$NetId")
    @{
        schema_version          = 8
        language                = 'eng'
        fullscreen              = $false
        window_size             = @{ X = 1920 * $Scale; Y = 1080 * $Scale }
        vsync                   = 'off'
        fps_limit               = $FpsLimit
        limit_fps_in_background = $false
        volume_master           = 0
        skip_intro_logo         = $true
        seen_ea_disclaimer      = $true
        mod_settings            = @{
            mods_enabled = $true
            mod_list     = @(
                $LoadFirst -split ',' -ne '' | ForEach-Object {
                    @{ id = $_; source = 'mods_directory'; is_enabled = $true }
                }
                @{ id = 'VanillaPlusUI'; source = 'mods_directory'; is_enabled = $WithMod }
            )
        }
    } | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $account 'settings.save')
    # The mod remembers how the last run left its switch.
    Remove-Item (Join-Path $account 'mod_data/vanillaplusui*/data/switch.txt') -ErrorAction Ignore

    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $game 'SlayTheSpire2.exe'))
    $start.WorkingDirectory = $game
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['APPDATA'] = $AppData
    @(
        '--force-steam=off', "--clientId=$NetId", "--scenario=$scenarioPath", '--fast-mode=Fast', '--seed=VANILLAPLUS'
        # The mod logs the forecast and the rounds that match at the debug level.
        '-log', 'Generic', 'Debug'
    ) + $Arguments | ForEach-Object { $start.ArgumentList.Add($_) }

    $process = [Diagnostics.Process]::Start($start)
    # The game writes the same lines to its log, so drain the pipes and leave them unread.
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()
    $process
}

if ($players) {
    $profileRoot = Join-Path $game "profiles/$($ProfileName ? $ProfileName : 'coop')"
    # The copies append to files here to keep in step, so every run needs a new folder.
    $sync = Join-Path $profileRoot "sync-$(Get-Date -Format yyyyMMdd-HHmmss)"
    $count = (-split $players.Matches[0].Groups[1].Value).Count
    $copies = foreach ($i in 0..($count - 1)) {
        # The game's co-op runner fixes these names and network ids.
        $name = $i ? "client$i" : 'host'
        $appData = Join-Path $profileRoot $name
        $netId = $i ? 1000 * $i : 1
        $arguments = "--mp-peer=$name", '--mp-port=33771', "--mp-sync=$sync"
        @{ Name = $name; AppData = $appData; Process = Start-Game $appData $netId (-not $i -and -not $Vanilla) $arguments }
    }
} else {
    $appData = Join-Path $game "profiles/$($ProfileName ? $ProfileName : 'solo')"
    $process = Start-Game $appData 1 (-not $Vanilla) "--character=$Character"
    $copies = @(@{ Name = 'solo'; AppData = $appData; Process = $process })
}

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$failed = $false
while ($running = @($copies | Where-Object { -not $_.Process.HasExited })) {
    if (-not $failed -and ($copies | Where-Object { $_.Process.HasExited -and $_.Process.ExitCode })) {
        # The others would wait half an hour for a copy that failed. Give them time to log what they saw.
        $failed = $true
        $deadline = (Get-Date).AddSeconds(30)
    }
    if ((Get-Date) -gt $deadline) {
        foreach ($copy in $running) {
            $copy.Process.Kill()
            $copy.Process.WaitForExit()
            Write-Warning "Stopped $($copy.Name) at the time limit."
        }
        break
    }
    Start-Sleep -Milliseconds 200
}

$failed = $false
foreach ($copy in $copies) {
    $log = Join-Path $copy.AppData 'SlayTheSpire2/logs/godot.log'
    if ($players) { Write-Output "===== $($copy.Name)" }
    Get-Content $log | Select-String '\[(Scenario|Driver|VanillaPlusUI)\]|^  .+ #\d|^\[ERROR\]' | ForEach-Object Line
    if ($players) {
        $diverged = @(Select-String -Path $log -Pattern '^\[ERROR\] State divergence').Count
        Write-Output "State divergence reports: $diverged"
    }
    # A forecast that throws logs a warning and leaves its round without a result.
    $modFaults = @(Select-String -Path $log -Pattern '^\[(ERROR|WARN)\] \[VanillaPlusUI\]').Count
    if ($modFaults) { Write-Output "FAILED: Vanilla+ UI logged $modFaults errors or warnings." }
    Write-Output "Exit code $($copy.Process.ExitCode). Full log: $log"
    # A crashed or stopped copy can have a negative exit code.
    if ($modFaults -or $copy.Process.ExitCode) { $failed = $true }
}
exit [int]$failed
