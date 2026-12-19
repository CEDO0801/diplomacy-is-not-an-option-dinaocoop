# DinaoCoop

Two-player co-op mod for Diplomacy is Not an Option. Two players share one base: both build, command units and
cast spells in the same game.

This is an unofficial fan-made mod. It is not affiliated with, endorsed by or supported by Door 407 or the
publisher of the game. Diplomacy is Not an Option and its content belong to their owners. Both players need
their own copy of the game. Use the mod at your own risk and do not send bug reports for a modded game to the
developers.

## For players

### What you need

- Windows and the Steam version of the game (app 1272320), full version, no beta branch.
- **Game build 27491647 only.** The installer checks the game version and refuses any other build. After a game
  update the mod stops fitting until a new package is made.
- Both players need the same mod version (0.4.2 and 0.4.3 do not play together).
- The Fog of War DLC is not needed. Sight in the DLC is not checked to the end.

### Install

1. Close the game. In Steam under Properties > Betas choose "None" and wait for the update.
2. Download `DinaoCoop-0.4.3-Unity6.7-public.zip` from the Releases page of this repository and unpack it outside
   the game folder.
3. Double-click `Install.cmd` (German: `Installieren.cmd`). It needs .NET Framework 4.7.2 or newer, which Windows 10
   and 11 include. On the first run the bundled tool Cpp2IL reads the player's own game files once and the
   installer generates the interop assemblies from them, offline, in one to three minutes. The installer finds the game through Steam, checks the game version, moves
   older mod files (BepInEx 5 of the 0.3.x mod, `winhttp.dll`, `doorstop_config.ini`) into the backup folder
   `_vor-coop-0.4.0` inside the game folder (the name stays the same for all 0.4.x versions) and copies the mod. It does not touch save games.
   If it cannot find the game, run in the unpacked folder:
   `powershell -ExecutionPolicy Bypass -File install.ps1 -Game "<game dir>"`
4. On an update the installer replaces the content of `BepInEx\plugins`. Save other BepInEx mods first.
5. Start the game through Steam. The main menu shows "CO-OP" and the version number 0.4.3 on the right. The first
   start can take a while.

The installer and the texts of the package are in German and English; the co-op menu in the game is in German.

### Uninstall

Close the game and double-click `Deinstallieren.cmd` in the unpacked folder. It removes the mod and puts back
what was in the game folder before the first 0.4.x install. Uninstall before you switch to another game version.

### Host and join

- Host: "CO-OP" > "SPIEL HOSTEN" > "WEITER ZUM SPIEL", then start a new game or load a save. In endless mode
  start the time.
- Guest: "CO-OP", then "BEITRETEN" next to the host in the friends list. Or the host copies their code and sends
  it; the guest chooses "EINFÜGEN" and "VERBINDEN". To follow a Steam invite, close the game on the guest's PC
  first.
- The connection runs over Steam.
- Saving happens on the host. To continue later the host loads the save and the guest joins again.
- Both players change speed and pause for both. When the guest opens the research window the game pauses for
  both.
- In cutscenes both can pause; speed and skip stay with the host. The host decides campaign choices.
- Challenge missions are started by the host; the guest follows automatically.
- In the first campaign mission a left click of the host on the victory screen starts the outro.

### Known issues (0.4.3)

- Sandbox: a farm with fields placed by the guest sometimes did not reach the host in the bot test (since 0.4.0,
  not reproducible on demand). Placing the farm again works.
- Not checked by two human players yet: Steam join with two PCs and two accounts, Steam overlay "Join game",
  invite, find players, join code, invite during a running mission, long and empty friends lists. The bots use
  two local copies of the game over TCP.
- Not checked to the end: waves triggered by hand in the sandbox attack menu, sight in the DLC, the boss bar in
  campaign missions 6a and 5b.
- Challenge missions: the bot started every map together and compared the state of both sides; on part of the
  maps it also checked time, saving, loading, defeat and victory. It did not play whole missions.
- For a bug report keep `BepInEx\dinao_coop.log` and `BepInEx\LogOutput.log` of both players before the next
  start of the game.

## How it works

- Own mod, built from zero, not based on another mod.
- The host simulates the whole game. The guest is a puppet: its simulation systems are off, its units follow
  the host's snapshots, its other entities are written by a component mirror. The guest's clicks become
  commands that the host replays.
- Network: Steam. Direct TCP is used by the bot tests (`-coop host|guest`, `-coophost`, `-coopport`,
  `-coopnet steam`, `-coopsteam <id>`).

## Trees

| Folder | Version | Game | Loader |
|---|---|---|---|
| `unity67/` | 0.4.3 (current) | Steam app 1272320, full version, build 27491647, Unity 6000.7.0f1, IL2CPP | BepInEx 6 IL2CPP (be.793) with a patched Il2CppInterop.Runtime |
| `mono-0.3/` | 0.3.10 (frozen) | Steam build 26811847, Unity 2021.3, DOTS Entities 0.51, Mono | BepInEx 5.4.21 + HarmonyX |

`unity67/` is the port of the Mono mod to the Unity 6.7 version of the game. `mono-0.3/` is kept as the last
state for the old game version and gets no further work.

SHA-256 of `GameAssembly.dll` for build 27491647:
`02aaec6114a546abed47db985644cd2a3dabfdd5df0a2a2dc98821a2eb1bc4c1`. The installer of the release package checks it.

Contents:

- `unity67/Coop/`: the mod, `DinaoCoop.dll`.
- `unity67/Probe67/`: test driver plugin for the bots (TCP, JSON lines). Test copies only, never in a release.
- `unity67/bot/`: bot tests for 0.4.x (Python).
- `unity67/buildcheck.ps1`: builds a private copy of `Coop/` under `unity67/_check/<name>/`.
- `mono-0.3/Coop/`, `mono-0.3/Probe/`, `mono-0.3/bot/`: the same three parts for the Mono version.
- `third_party/Il2CppInterop/`: the source changes of the patched `Il2CppInterop.Runtime.dll`, with licence and
  origin.

Not in this repository: game files, interop and engine assemblies, BepInEx, the release package and its
installer, saves, logs, the scripts that generate the interop assemblies, and the test harness (start and stop
scripts, runners, window placement, lag proxy).

## Build

Needs the .NET SDK (the projects target `net6.0` and `netstandard2.1`) and a copy of the game with the mod loader
installed. Never build against, or copy into, a game install that is used for playing; use a separate copy.

1. Copy `Directory.Build.props.user.example` to `Directory.Build.props.user` in the repo root and set `GameDir`.
   The file is ignored by git.
2. For `unity67/`, `GameDir` must hold BepInEx 6 IL2CPP with a filled `BepInEx\interop` folder. BepInEx be.793
   cannot generate these assemblies for Unity 6000.7 by itself; they were made with a separate generation step
   whose scripts are not in this repository. A copy of the game with the release package installed has them.
3. Build:

   ```
   dotnet build unity67/Coop/DinaoCoop.csproj -c Release -o out
   dotnet build unity67/Probe67/DinaoProbe67.csproj -c Release -o out
   ```

   Or pass the path on the command line: `-p:GameDir="<game dir>"`.
4. The Mono tree sets `GameDir` in its project file, so it only takes the command-line form:

   ```
   dotnet build mono-0.3/Coop/DinaoCoop.csproj -c Release -o out -p:GameDir="<game dir>"
   ```

The build stops with an error when `GameDir` has no `BepInEx\core` folder. The two `unity67` project files still
carry a fallback `GameDir` of the machine they were written on; `Directory.Build.props.user` or `-p:GameDir`
overrides it.

`DinaoCoop.dll` goes to `<game dir>\BepInEx\plugins\DinaoCoop\`. Bump `Plugin.Version` before building a new
version. The patched `Il2CppInterop.Runtime.dll` is built as described in `third_party/Il2CppInterop/README.md`.

## Tests

The bots drive two real game copies through the probe plugin (default port 47811 for the first copy). They expect
the test kit layout of the machine they were written on (paths under `D:\coop-test\dinao-u67`) and the kit's runner
scripts, which are not part of this repository. Test-only code paths in the mod need `DINAO_COOP_TESTMODE=1`.

## QA level

Bot-tested. The 0.4.3 package holds dev build z15k. `unity67/` is its source; a few comment lines were reworded
afterwards, no code line. Bot runs on game build 27491647: all 43 challenge missions green on z15k. 0.4.3 has
not been playtested by two human players yet.

## Public package

- The release zip contains no files of the game and nothing generated from them. The installer generates the
  interop assemblies on the player's PC from the player's own game files, with Cpp2IL built from
  SamboyCoding/Cpp2IL pull request #636 (commit 984832ed, support for Unity 6000.7; not an official Cpp2IL
  release) and the tools in `unity67/public-package`.
- The zip carries a `LICENSES` folder and `THIRD-PARTY-NOTICES.txt` for every bundled component.
- `unity67/public-package` holds the installer, the player readmes, the licence texts, the sources of the interop
  tools, the Cpp2IL build notes and the package builder.

## Licence

- The mod's own code (everything outside `third_party/`) is under the MIT licence, see `LICENSE`.
- `third_party/Il2CppInterop/` is modified code of Il2CppInterop (https://github.com/BepInEx/Il2CppInterop) under
  the LGPL-3.0; licence text and origin are in that folder.
- The mod needs BepInEx 6 (https://github.com/BepInEx/BepInEx, LGPL-2.1) and the libraries it brings along. They
  are not part of this repository.
