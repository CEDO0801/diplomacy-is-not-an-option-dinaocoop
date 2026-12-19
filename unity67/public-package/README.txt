DinaoCoop 0.4.3 - co-op mod for Diplomacy is Not an Option
(Deutsch: siehe LIES-MICH.txt)

Two-player co-op: host and guest play the same game in the same castle.

Unofficial fan-made mod. It is not affiliated with, endorsed by or supported by the
developers or the publisher of the game. Both players need the game on Steam.
This package contains no game files.


Which game version
------------------
Only the Steam full version, game build 27491647, no beta branch.
The installer checks the game version and stops on any other build. After a game update
the mod fits again only once a new mod version exists.
Both players need the same mod version (0.4.3).
The installer needs .NET Framework 4.7.2 or newer. Windows 10 and 11 already include it.


Install
-------
1. Close the game. In Steam under Properties > Betas choose "None" and wait for the
   update to finish.
2. Unpack the zip file outside the game folder.
3. Double-click Install.cmd.
   - The installer looks for the game through Steam. If it cannot find it, open a command
     prompt in the unpacked folder and run:
     powershell -ExecutionPolicy Bypass -File install.ps1 -Game "<game folder>"
   - It creates the link files for the mod loader (folder BepInEx\interop) on your PC
     from your own game files (GameAssembly.dll and global-metadata.dat of the normal
     Steam version). For this the included tool Cpp2IL reads these files once; the
     installer deletes the in-between files afterwards. This needs no internet and takes
     one to three minutes.
   - It creates a backup folder "_vor-coop-0.4.0" in the game folder once. Older mod
     files (BepInEx, winhttp.dll, doorstop_config.ini) are moved there.
   - On an update it replaces the content of BepInEx\plugins. Back up other mods
     yourself first.
   - The installer does not touch save games.
4. Start the game through Steam. The main menu shows "CO-OP" and version 0.4.3 on the
   right. The first start can take a little longer.

The installer writes its messages to BepInEx\DinaoCoop-install.log in the game folder.


Uninstall
---------
Close the game and run Uninstall.cmd in the unpacked folder. The game folder is then
back in the state from before the installation.
Uninstall first before you switch to another game version.


Playing together
----------------
The co-op menu is in German. The button names below are the ones on screen.

Host:
- "CO-OP" > "SPIEL HOSTEN" > "WEITER ZUM SPIEL", then start a new game or load a save.
  In endless mode, start the time.

Guest:
- Open "CO-OP" and choose "BEITRETEN" next to the host.
- Or: the host copies the code and sends it to the guest. The guest chooses "EINFÜGEN"
  and "VERBINDEN".
- For a Steam invite, close the game on the guest's side first.

Good to know:
- The game is saved on the host. To continue later, the host loads the save and the
  guest joins again.
- In normal play both players change speed and pause for both.
- In cutscenes both can pause. Speed and skipping stay with the host.
- Campaign decisions are made by the host.
- Challenge missions are started by the host only, the guest follows automatically.
- When the guest opens the research window, the game pauses for both.


Known issues and limits
-----------------------
- Sandbox: a farm with fields placed by the guest sometimes does not reach the host.
  Place the farm again.
- Checked by automated tests on two local copies of the game. Joining over Steam with
  two PCs and two accounts, invites and the join code have not been checked by two
  players yet.
- Waves triggered by hand in the sandbox attack menu, sight in the DLC and the boss bar
  in two campaign missions are not checked to the end.
- In the first campaign mission a left click by the host on the victory screen starts
  the outro. The guest cannot skip it alone.

If something goes wrong: before the next start, both players save these files from the
game folder and attach them to the bug report:
  BepInEx\dinao_coop.log
  BepInEx\LogOutput.log


Licences
--------
The mod is under the MIT licence. The mod loader BepInEx (LGPL-2.1), Il2CppInterop
(LGPL-3.0, with a small change for Unity 6.7, source included) and further libraries are
included unchanged. The installer uses Cpp2IL (MIT, copyright Sam Byass), built without
changes from commit 984832ed of the still open pull request #636 (change by glockyco,
support for Unity 6000.7); this is not an official Cpp2IL release.
All licence texts and the list of components are in the folder
LICENSES, overview in LICENSES\THIRD-PARTY-NOTICES.txt.
The checksums of all files are in SHA256SUMS.txt.
