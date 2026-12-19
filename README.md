# DinaoCoop

Two-player co-op mod for Diplomacy is Not an Option (Door 407). Private repository, not for publication.

## What it is

- Own mod, built from zero. It is not based on another mod. No licence is granted; all rights stay with the owner.
- Two players, host and guest. Both need the same mod version; the host refuses other versions.
- The host simulates the whole game. The guest is a puppet: its simulation systems are off, its units follow
  the host's snapshots, its other entities are written by a component mirror. The guest's clicks become
  commands that the host replays.
- Network: Steam (join through the co-op menu, a join code or a Steam invite). Direct TCP is used by the bot tests
  (`-coop host|guest`, `-coophost`, `-coopport`, `-coopnet steam`, `-coopsteam <id>`).
- Saving happens on the host.

## Trees

| Folder | Version | Game | Loader |
|---|---|---|---|
| `unity67/` | 0.4.3 (current) | Steam app 1272320, full version, build 27491647, Unity 6000.7.0f1, IL2CPP | BepInEx 6 IL2CPP (be.793) with a patched Il2CppInterop.Runtime |
| `mono-0.3/` | 0.3.10 (frozen) | Steam build 26811847, Unity 2021.3, DOTS Entities 0.51, Mono | BepInEx 5.4.21 + HarmonyX |

`unity67/` is the port of the Mono mod to the Unity 6.7 version of the game. `mono-0.3/` is kept as the last
state for the old game version and gets no further work.

SHA-256 of `GameAssembly.dll` for build 27491647:
`02aaec6114a546abed47db985644cd2a3dabfdd5df0a2a2dc98821a2eb1bc4c1`. The installer of the release package checks it.
After a game update the interop assemblies and the package have to be made again.

Contents:

- `unity67/Coop/`: the mod, `DinaoCoop.dll`.
- `unity67/Probe67/`: test driver plugin for the bots (TCP, JSON lines). Test copies only, never in a release.
- `unity67/bot/`: bot tests for 0.4.x (Python), copied from the test kit folder `bot67-rel`.
- `unity67/buildcheck.ps1`: builds a private copy of `Coop/` under `unity67/_check/<name>/`.
- `mono-0.3/Coop/`, `mono-0.3/Probe/`, `mono-0.3/bot/`: the same three parts for the Mono version.

Not in this repository: game files, interop and engine assemblies, BepInEx, release packages and installer,
the patched Il2CppInterop.Runtime, saves, logs, and the shared test harness (start and stop scripts, runners,
window placement, lag proxy).

## Build

Needs the .NET SDK (the projects target `net6.0` and `netstandard2.1`) and a copy of the game with the mod loader
installed. Never build against, or copy into, a game install that is used for playing; use a separate copy.

1. Copy `Directory.Build.props.user.example` to `Directory.Build.props.user` in the repo root and set `GameDir`.
   The file is ignored by git. For `unity67/` the copy needs BepInEx 6 IL2CPP, started once, so that
   `BepInEx\interop` holds the generated interop assemblies.
2. Build:

   ```
   dotnet build unity67/Coop/DinaoCoop.csproj -c Release -o out
   dotnet build unity67/Probe67/DinaoProbe67.csproj -c Release -o out
   ```

   Or pass the path on the command line: `-p:GameDir="<game dir>"`.
3. The Mono tree sets `GameDir` in its project file, so it only takes the command-line form:

   ```
   dotnet build mono-0.3/Coop/DinaoCoop.csproj -c Release -o out -p:GameDir="<game dir>"
   ```

The build stops with an error when `GameDir` has no `BepInEx\core` folder. The two `unity67` project files still
carry a fallback `GameDir` of the machine they were written on; `Directory.Build.props.user` or `-p:GameDir`
overrides it.

Bump `Plugin.Version` before building a new version.

## Install

Players install the release package (zip with `Installieren.cmd` / `install.ps1`), not a build from this
repository. The installer checks the game version, backs up older mod files and copies BepInEx, the interop
assemblies and the plugin. By hand: `DinaoCoop.dll` goes to `<game dir>\BepInEx\plugins\DinaoCoop\`.

## Tests

The bots drive two real game copies through the probe plugin (default port 47811 for the first copy). They expect
the test kit layout of the machine they were written on (paths under `D:\coop-test\dinao-u67`) and the kit's runner
scripts, which are not part of this repository. Test-only code paths in the mod need `DINAO_COOP_TESTMODE=1`.

## Known issues (0.4.3)

- Sandbox: a farm with fields placed by the guest sometimes did not reach the host in the bot test (since 0.4.0,
  not reproducible on demand). Placing the farm again works.
- Only checkable with two human players, not covered by bots: Steam join with two PCs and two accounts, Steam
  overlay "Join game", invite, find players, join code, invite during a running mission, long and empty friend
  lists.

## QA level

Bot-tested. 0.4.3 was built from the `unity67/` source of this commit (dev build z15k). Bot runs on build
27491647: all 43 challenge missions green (27 runs on z15k, the other 16 maps last green on the previous dev
build z15j). Not playtested by humans yet.
