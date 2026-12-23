DinaoCoop 0.4.10 - co-op mod for Diplomacy is Not an Option
(Deutsch: LIES-MICH.txt)

Two players play the same game in the same castle.

Unofficial fan-made mod, not affiliated with the developers or the publisher of the game.
Both players need the game on Steam. This package contains no game files.


Requirements
------------
- Steam full version, game build 27604689, no beta branch. The installer checks this.
- Both players need mod version 0.4.10.
- .NET Framework 4.7.2 or newer (included in Windows 10 and 11).


Install
-------
1. Close the game. In Steam under Properties > Betas choose "None".
2. Unpack the zip file outside the game folder.
3. Double-click Install.cmd.
   On the first run the installer generates the mod loader files from your game (one to
   three minutes, no internet needed). Old mod files are backed up in the game folder
   under "_vor-coop-0.4.0". BepInEx\plugins is replaced, back up other mods first.
   Save games are not touched.
   If it cannot find the game:
     powershell -ExecutionPolicy Bypass -File install.ps1 -Game "<game folder>"
4. Start the game through Steam. The main menu shows "CO-OP" and 0.4.10 on the right.

Installer log: BepInEx\DinaoCoop-install.log in the game folder.


Uninstall
---------
Close the game and run Uninstall.cmd. Uninstall before switching to another game version.


Playing together
----------------
The co-op menu follows the game language (German or English, English for any other
language). The button names below are the English ones.

Host: "CO-OP" > "HOST GAME" > "CONTINUE TO GAME", then start a game or load a save.
In endless mode, start the time.

Guest: under "CO-OP" choose "JOIN" next to the host, or type the host's code into
the field (or use "PASTE") and press "CONNECT". For a Steam invite, close the game on the guest's PC first.

- Host and guest see each other's Steam name. The host can remove the guest with "KICK".
- The game is saved on the host. To continue, the host loads and the guest joins again.
- Both players can change speed and pause. In cutscenes both can pause; speed and
  skipping stay with the host.
- Missions, campaign decisions and challenge missions are started by the host. When the
  host goes to the main menu, the guest follows.
- When the guest opens the research window, the game pauses for both.


Known issues
------------
- Sandbox: a farm placed by the guest sometimes does not reach the host. Place it again.

Bug reports: both players keep BepInEx\dinao_coop.log and BepInEx\LogOutput.log before
the next start and attach them.


Licences
--------
Mod: MIT. Included: BepInEx (LGPL-2.1), Il2CppInterop (LGPL-3.0, with a small change for
Unity 6.7, source included) and Cpp2IL (MIT, built from pull request #636, commit
984832ed, not an official release) with its libraries. All licence texts are in the
LICENSES folder, overview in LICENSES\THIRD-PARTY-NOTICES.txt. Checksums in SHA256SUMS.txt.
