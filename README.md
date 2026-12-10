# KerK - Kerbal Kneeboard

Kerbal Kneeboard (KerK for short) is a mod for Kerbal Space Program 1 that puts
flight data, maneuver planning and a delta-v planner in a web browser beside the
game: on a second screen, a tablet or another computer.

- Live telemetry: vessel, orbit, maneuver nodes, alarms and contracts.
- Maneuvers from the browser: plan the common ones, edit nodes, and let KerK
  fly the burn.
- A bar of the star system with the delta-v from where you are to every body.

## Requirements

- Kerbal Space Program 1.12

Optional:

- [MechJeb 2](https://github.com/MuMech/MechJeb2), version 2.15 (the dev release)
  or later. KerK does not need it. On a vessel that has it, the operations of
  MechJeb's Maneuver Planner are added to KerK's own, MechJeb flies the burns
  (with staging), and its readouts can be shown.
- [Kerbal Alarm Clock](https://github.com/linuxgurugamer/KerbalAlarmClock): its
  alarms are shown next to those of the game's own alarm clock.

## Install

1. Download `KerK-<version>.zip` from the
   [releases](https://github.com/subsite/KerK/releases).
2. Copy the `KerK` folder inside its `GameData` into the game's `GameData`.
3. Start the game and open <http://127.0.0.1:8090/> in a browser. The KerK
   button in the game's toolbar shows the address, and opens or copies it.

The port, the address to listen on and the update rate are set in
`GameData/KerK/PluginData/settings.cfg`. By default the panel only answers on the
computer the game runs on; set `bind = 0.0.0.0` to reach it from other devices on
your network. Anyone who can open the panel can fly your vessel, so do this only
on a network you trust.

## Build

The build needs Mono's C# compiler (`mcs`), the game, and MechJeb's DLLs (only
to compile the optional part that talks to MechJeb):

```sh
cp "<KSP>/GameData/MechJeb2/Plugins/"*.dll references/
./build.sh
```

`build.sh` explains its settings at the top. It builds into `GameData/KerK`; link
that folder into the game's `GameData` to develop against a running game, which
reloads a new build within a couple of seconds.

## Release

Releases are built on GitHub from a version tag:

```sh
echo 0.2.0 > VERSION
git commit -am "Version 0.2.0"
git tag v0.2.0
git push origin main v0.2.0
```

The workflow in `.github/workflows/build.yml` checks that the tag matches
`VERSION`, builds the mod and attaches `KerK-<version>.zip` to a new release.

## About

Author: Fredrik Welander

The delta-v numbers are those of the community delta-v map for KSP (map design
by swashlebucky, CC BY-NC-SA 4.0).

## License

Kerbal Kneeboard is free software: you can redistribute it and/or modify it under
the terms of the GNU General Public License as published by the Free Software
Foundation, either version 3 of the License, or (at your option) any later
version. It comes with no warranty. See [LICENSE](LICENSE).
