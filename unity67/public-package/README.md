# Public package (0.4.10, Unity 6.7)

Sources for `DinaoCoop-0.4.10-Unity6.7-public.zip`. Unlike the private package, it contains no
`BepInEx\interop` and no `BepInEx\unity-libs`. The installer makes them offline on the player's PC
from the player's own game files.

- `install.ps1`, `*.cmd`: installer and uninstaller (German/English). Needs .NET Framework 4.7.2.
- `LIES-MICH.txt`, `README.txt`: player readme, German and English.
- `LICENSES\`: licence texts and `THIRD-PARTY-NOTICES.txt`.
- `tools-src\`: source of the three interop tools (InteropGen, fixptr, fixlayout).
- `cpp2il\`: how the bundled Cpp2IL is built, package list, licence download sums.
- `build_pkg.py`: assembles the package from the private 0.4.10 package plus the parts above.

Tested on game build 27491647 with fresh game copies: the installer creates the same 152 interop files as the
tested set, the game loads the mod and the co-op bot runs pass. Uninstall leaves the game folder as before.
