#Requires -Version 7
<#
.SYNOPSIS
    Plays one scenario in the test copy of the game, away from the real saves, and prints what the mods logged.
.DESCRIPTION
    Each profile is its own APPDATA folder under the test copy, so its saves and logs/godot.log stay separate. Pass a
    different profile to each copy of the game that runs at the same time.
.EXAMPLE
    pwsh tests/VanillaPlusUI.Driver/run.ps1 attack
#>
param(
    # The name of a file in scenarios/, without its extension.
    [Parameter(Mandatory)] [string] $Scenario,
    [string] $Character = 'IRONCLAD',
    [string] $ProfileName = 'solo',
    # Leaves Vanilla+ UI switched off, for screenshots and frame times of the plain game.
    [switch] $Vanilla,
    [int] $TimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'
$props = [xml](Get-Content "$PSScriptRoot/../../Directory.Build.user.props")
$game = $props.Project.PropertyGroup.Sts2GameDir
$appData = Join-Path $game "profiles/$ProfileName"
$userData = Join-Path $appData 'SlayTheSpire2'
$account = New-Item -ItemType Directory -Force (Join-Path $userData 'default/1')

@{
    schema_version          = 8
    language                = 'eng'
    fullscreen              = $false
    window_size             = @{ X = 1920; Y = 1080 }
    vsync                   = 'off'
    fps_limit               = 0
    limit_fps_in_background = $false
    volume_master           = 0
    skip_intro_logo         = $true
    seen_ea_disclaimer      = $true
    mod_settings            = @{
        mods_enabled = $true
        mod_list     = @(@{ id = 'VanillaPlusUI'; source = 'mods_directory'; is_enabled = -not $Vanilla })
    }
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $account 'settings.save')

$start = [Diagnostics.ProcessStartInfo]::new((Join-Path $game 'SlayTheSpire2.exe'))
$start.WorkingDirectory = $game
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.Environment['APPDATA'] = $appData
$start.ArgumentList.Add('--force-steam=off')
$start.ArgumentList.Add("--scenario=$(Resolve-Path "$PSScriptRoot/scenarios/$Scenario.txt")")
$start.ArgumentList.Add('--fast-mode=Fast')
$start.ArgumentList.Add('--seed=VANILLAPLUS')
$start.ArgumentList.Add("--character=$Character")

$process = [Diagnostics.Process]::Start($start)
# The game writes the same lines to its log, so drain the pipes and leave them unread.
$process.BeginOutputReadLine()
$process.BeginErrorReadLine()
if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
    $process.Kill()
    $process.WaitForExit()
    Write-Warning "Stopped the game after $TimeoutSeconds seconds."
}

$log = Join-Path $userData 'logs/godot.log'
Get-Content $log | Select-String '\[(Scenario|Driver|VanillaPlusUI)\]|^  .+ #\d|^\[ERROR\]' | ForEach-Object Line
Write-Output "Exit code $($process.ExitCode). Full log: $log"
exit $process.ExitCode
