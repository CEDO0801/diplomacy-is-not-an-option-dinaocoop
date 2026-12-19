# Il2CppInterop.Runtime, patched for Unity 6000.7

This folder holds the source changes behind the `Il2CppInterop.Runtime.dll` that the DinaoCoop release package
for Unity 6.7 ships in `BepInEx\core`. It is third-party code and is not covered by the MIT licence in the root of
this repository.

## Origin and licence

- Project: Il2CppInterop, https://github.com/BepInEx/Il2CppInterop
- Base: commit `dbda1cb353b0f4253345dc45136d170b9e50a5a0` (2026-06-20, "Bump version", version 1.5.3)
- Licence: GNU Lesser General Public License, version 3 (LGPL-3.0). `LICENSE` in this folder is the unchanged
  `LICENSE` file of that commit; it contains the LGPL-3.0 text followed by the GPL-3.0 text it builds on.
- The copyright of Il2CppInterop stays with its authors. The changes listed below are published under the same
  licence, LGPL-3.0.

The complete source of the base version is at
https://github.com/BepInEx/Il2CppInterop/tree/dbda1cb353b0f4253345dc45136d170b9e50a5a0. Only the project
`Il2CppInterop.Runtime` was changed. The other Il2CppInterop assemblies in the release package
(`Il2CppInterop.Common`, `Il2CppInterop.Generator`, `Il2CppInterop.HarmonySupport`) are the unchanged files that
come with BepInEx 6 build be.793.

## Notice of modification

These files were modified or added on 2026-12-13 for the DinaoCoop mod. They are not part of the official
Il2CppInterop and are not supported by its authors.

| File | Status | What it does |
|---|---|---|
| `IL2CPP.cs` | modified copy of `Il2CppInterop.Runtime/IL2CPP.cs` | `GetIl2CppMethod` compares type names with `U67TypeNameMatches`: spaces inside generic argument lists are ignored and `!!n` / `!n` in the expected name match one type-name token. Two extra warnings in the log (`U67 stub`, `U67 miss`). |
| `IL2CPP.cs.u67.patch` | patch | The same change as a patch against the original file. It replaces the whole file because the line endings differ. |
| `Class_29_3.cs` | new file | Class struct handler `NativeClassStructHandler_29_3` for the `Il2CppClass` layout of Unity 6000.7 (`ApplicableToUnityVersionsSince("6000.7.0")`). Belongs in `Il2CppInterop.Runtime/Runtime/VersionSpecific/Class/`. |
| `Il2CppInterop.Runtime.csproj` | build file | The project file the shipped DLL was built with. Its paths are those of the build machine. |

Everything else in `Il2CppInterop.Runtime` is unchanged.

## Checksums (SHA-256)

| File | SHA-256 |
|---|---|
| `IL2CPP.cs` of the base commit (not in this folder) | `1ed999d06053c5977abb2467a49b0ad65877b8d1344476ac609272a2b3e59ba7` |
| `IL2CPP.cs` (modified) | `7ec7d3dffca6b64b2632d65d53a9c5ae933bb6ebdfd99c190b00ab6332451a8f` |
| `IL2CPP.cs.u67.patch` | `515b38f19d66d92f79cb727e4dcfd732313b596c3458deb1330692615d5f5f23` |
| `Class_29_3.cs` | `8b8517febacc7e380c663189d37135398b1d231f0e797bce965b913aca97fbb5` |
| `Il2CppInterop.Runtime.csproj` | `cac7e95e50a1a97d0717c1a3d0be6d7ea909775a8831b46ccdd881928c2a751e` |
| `LICENSE` | `5eecce16e59e24ddd9d3712012517a033f2cd0459ace22b43d5659d4624abff0` |
| `Il2CppInterop.Runtime.dll` built from it (in the 0.4.3 package) | `65df6c21512ce14bb439ebae03f1bc9c4ad99c26ba0216d63b97c95d5e9497c2` |

Checked on 2026-12-19: the original `IL2CPP.cs` used for the patch is byte-identical to the file of the base
commit on GitHub, and applying the patch to it gives exactly the modified `IL2CPP.cs` in this folder.

## Rebuild

1. Get the Il2CppInterop source at the base commit.
2. Replace `Il2CppInterop.Runtime/IL2CPP.cs` with the file from this folder (or apply the patch).
3. Build `Il2CppInterop.Runtime` with `Class_29_3.cs` added. `Il2CppInterop.Runtime.csproj` in this folder shows
   the settings that were used (`net6.0`, version `1.5.3`, references to `Il2Cppmscorlib`, `Il2CppInterop.Common`,
   `Iced` and `Microsoft.Extensions.Logging.Abstractions`); change its paths to your own.
4. Put the resulting `Il2CppInterop.Runtime.dll` into `<game dir>\BepInEx\core`. Replacing the DLL of the release
   package with your own build is allowed.
