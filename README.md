# DinaoCoop

Two-player co-op mod for Diplomacy is Not an Option. Both players share one base: they build, command units and
cast spells in the same game.

Unofficial fan-made mod, not affiliated with or supported by Door 407 or the publisher of the game. Both players
need their own copy of the game. Please do not send bug reports for a modded game to the developers.

## For players

### What you need

- Windows and the Steam version of the game (app 1272320), full version, no beta branch.
- **Game build 27491647 only.** The installer checks it. After a game update the mod needs a new version.
- Both players need the same mod version (0.4.4 and 0.4.5 do not play together).
- The Fog of War DLC is not needed.

### Install

1. Close the game. In Steam under Properties > Betas choose "None" and wait for the update.
2. Download `DinaoCoop-0.4.5-Unity6.7-public.zip` from the Releases page and unpack it outside the game folder.
3. Double-click `Install.cmd` (German: `Installieren.cmd`). It needs .NET Framework 4.7.2 or newer (included in
   Windows 10 and 11). The first run takes one to three minutes and needs no internet. Old mod files are moved to
   `_vor-coop-0.4.0` in the game folder, `BepInEx\plugins` is replaced (back up other mods first), save games
   are not touched. If the game is not found:
   `powershell -ExecutionPolicy Bypass -File install.ps1 -Game "<game dir>"`
4. Start the game through Steam. The main menu shows "CO-OP" and 0.4.5 on the right.

The co-op menu follows the game language: German or English (English for any other language).

### Uninstall

Close the game and run `Uninstall.cmd` (German: `Deinstallieren.cmd`). It restores the game folder as it was
before the first 0.4.x install. Uninstall before switching to another game version.

### Host and join

- Host: "CO-OP" > "HOST GAME" > "CONTINUE TO GAME", then start a game or load a save. In endless mode start
  the time.
- Guest: "CO-OP", then "JOIN" next to the host. Or type or paste the host's code and press "CONNECT".
  For a Steam invite, close the game on the guest's PC first.
- Host and guest see each other's Steam name. The host can remove the guest with "KICK".
- The game is saved on the host. To continue, the host loads and the guest joins again.
- Both players can change speed and pause. In cutscenes both can pause; speed and skipping stay with the host.
- The host starts missions, makes campaign choices and starts challenge missions; the guest follows, also back to
  the main menu.
- When the guest opens the research window, the game pauses for both.

### Known issues

- Sandbox: a farm placed by the guest sometimes does not reach the host. Place it again.

For a bug report, keep `BepInEx\dinao_coop.log` and `BepInEx\LogOutput.log` of both players before the next start.

## How it works

- Built from zero, not based on another mod.
- The host simulates the game. On the guest the simulation is off: units follow the host's snapshots, other
  entities are mirrored. The guest's clicks are sent to the host as commands.
- Network: Steam. The bot tests use direct TCP (`-coop host|guest`, `-coophost`, `-coopport`, `-coopnet steam`,
  `-coopsteam <id>`).

## Contents

| Folder | Version | Game | Loader |
|---|---|---|---|
| `unity67/` | 0.4.5 (current) | build 27491647, Unity 6000.7.0f1, IL2CPP | BepInEx 6 IL2CPP (be.793), patched Il2CppInterop.Runtime |
| `mono-0.3/` | 0.3.10 (frozen) | build 26811847, Unity 2021.3, Mono | BepInEx 5.4.21 + HarmonyX |

- `unity67/Coop/`: the mod (`DinaoCoop.dll`).
- `unity67/Probe67/`: test driver plugin for the bots. Test copies only.
- `unity67/bot/`: bot tests (Python).
- `unity67/public-package/`: installer, player readmes, licence texts, interop tool sources, Cpp2IL build notes
  and the package builder.
- `mono-0.3/`: the same parts for the old Mono version.
- `third_party/Il2CppInterop/`: source changes of the patched `Il2CppInterop.Runtime.dll`.

SHA-256 of `GameAssembly.dll` for build 27491647:
`02aaec6114a546abed47db985644cd2a3dabfdd5df0a2a2dc98821a2eb1bc4c1`.

Not in this repository: game files, generated interop assemblies, BepInEx, saves, logs and the local test
scripts.

## Build

Needs the .NET SDK and a separate copy of the game with the mod installed (never the copy you play with).

1. Copy `Directory.Build.props.user.example` to `Directory.Build.props.user` and set `GameDir`, or pass
   `-p:GameDir="<game dir>"`. For `unity67/` the game copy needs a filled `BepInEx\interop` folder; installing
   the release package creates it.
2. Build:

   ```
   dotnet build unity67/Coop/DinaoCoop.csproj -c Release -o out
   dotnet build unity67/Probe67/DinaoProbe67.csproj -c Release -o out
   dotnet build mono-0.3/Coop/DinaoCoop.csproj -c Release -o out
   ```

`DinaoCoop.dll` goes to `<game dir>\BepInEx\plugins\DinaoCoop\`. The patched `Il2CppInterop.Runtime.dll` is
built as described in `third_party/Il2CppInterop/README.md`.

## Tests

The bots drive two game copies through the probe plugin (default port 47811). They expect a local test kit that
is not part of this repository. Test-only code in the mod needs `DINAO_COOP_TESTMODE=1`.

Played on two PCs over Steam. On game build 27491647 all 43 challenge missions pass the bot tests, and the
0.4.5 bot tests pass in German and English: joining with the code field, player names, kick, campaign map,
cutscenes, victory screen, following the host to the main menu, town hall upgrade, saving and loading.

## Licence

- The mod's own code (everything outside `third_party/`) is MIT, see `LICENSE`.
- `third_party/Il2CppInterop/` is modified Il2CppInterop (https://github.com/BepInEx/Il2CppInterop), LGPL-3.0.
- The release package bundles BepInEx 6 (LGPL-2.1), Il2CppInterop and Cpp2IL (MIT, built from pull request #636,
  commit 984832ed, not an official release). Licence texts are in the package's `LICENSES` folder.
