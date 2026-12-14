# SkipShift

A mod for *Hardspace: Shipbreaker* (needs BepInEx 5) that lets you skip a shift from the Career Job Board instead of flying out just to rotate the ship list.

## What it does

- Adds a button to the Career Job Board terminal (available after the tutorial, and hidden during training ships or Industrial Action).
- Clicking the button twice confirms skipping the day. You wake up in your Hab bed just like after a normal shift, and the Job Board refreshes as if returning from a normal shift.
- LYNX bills your regular daily Hab rent, equipment leases, and debt interest, plus a flat $100,000 **Unauthorized Sick Day** fee.
- Includes 5 custom LYNX wake-up voicelines (with subtitles) scolding you for taking an unscheduled sick day.

## Configuration

After launching the game once with the mod installed, you can edit `BepInEx/config/dcragusa.skipshift.cfg`:

- `SickDayPenaltyAmount` (default: `100000`) — Flat credit fee charged on top of regular daily expenses when skipping a shift.
- `EnableVoicelines` (default: `true`) — Play the custom LYNX wake-up voicelines after skipping a shift.
- `SimpleRefresh` (default: `false`) — Changes the button to **REFRESH BOARD** (without fee text) and refreshes the ship list right away upon confirmation, with no fees and without ending the day.

## Installation

- Install BepInEx for Hardspace: Shipbreaker if you haven't already.
- Get SkipShift from [Nexus Mods](https://www.nexusmods.com/games/hardspaceshipbreaker/mods/49) or the [Releases](https://github.com/dcragusa/SkipShift/releases) page.
- Extract the `SkipShift` folder (with `SkipShift.dll` and the `Audio` folder inside) into `BepInEx/plugins/` in your game directory.
- Launch the game.
