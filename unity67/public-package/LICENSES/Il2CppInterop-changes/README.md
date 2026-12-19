# Il2CppInterop.Runtime, patched for Unity 6000.7

This folder holds the source changes behind the `Il2CppInterop.Runtime.dll` that this package ships in
`files\BepInEx\core`. It is third-party code and is not covered by the MIT licence of the DinaoCoop mod.

## Origin and licence

- Project: Il2CppInterop, https://github.com/BepInEx/Il2CppInterop
- Base: commit `dbda1cb353b0f4253345dc45136d170b9e50a5a0` (version 1.5.3)
- Licence: GNU Lesser General Public License, version 3 (LGPL-3.0). `..\Il2CppInterop-LICENSE.txt` is the unchanged
  `LICENSE` file of that commit; it contains the LGPL-3.0 text followed by the GPL-3.0 text it builds on.
- The copyright of Il2CppInterop stays with its authors. The changes listed below are published under the same
  licence, LGPL-3.0.

The complete source of the base version is at
https://github.com/BepInEx/Il2CppInterop/tree/dbda1cb353b0f4253345dc45136d170b9e50a5a0. Only the project
`Il2CppInterop.Runtime` was changed. The other Il2CppInterop assemblies in this package (`Il2CppInterop.Common`,
`Il2CppInterop.Generator`, `Il2CppInterop.HarmonySupport`) are the unchanged files that come with BepInEx 6
build be.793.

## Notice of modification

These files were modified or added on 2026-12-13 for the DinaoCoop mod. They are not part of the official
Il2CppInterop and are not supported by its authors.

| File | Status | What it does |
|---|---|---|
| `IL2CPP.cs` | modified copy of `Il2CppInterop.Runtime/IL2CPP.cs` | `GetIl2CppMethod` compares type names with `U67TypeNameMatches`: spaces inside generic argument lists are ignored and `!!n` / `!n` in the expected name match one type-name token. Two extra warnings in the log (`U67 stub`, `U67 miss`). |
| `IL2CPP.cs.u67.patch` | patch | The same change as a patch against the original file. It replaces the whole file because the line endings differ. |
| `Class_29_3.cs` | new file | Class struct handler `NativeClassStructHandler_29_3` for the `Il2CppClass` layout of Unity 6000.7 (`ApplicableToUnityVersionsSince("6000.7.0")`). Belongs in `Il2CppInterop.Runtime/Runtime/VersionSpecific/Class/`. |
| `Il2CppInterop.Runtime.csproj` | build file | The settings the shipped DLL was built with. The paths of the build machine are replaced by the properties `Il2CppInteropSrc` and `PackageFiles`. |

Everything else in `Il2CppInterop.Runtime` is unchanged.

## Checksums (SHA-256)

| File | SHA-256 |
|---|---|
| `IL2CPP.cs` of the base commit (not in this folder) | `1ed999d06053c5977abb2467a49b0ad65877b8d1344476ac609272a2b3e59ba7` |
| `IL2CPP.cs` (modified) | `7ec7d3dffca6b64b2632d65d53a9c5ae933bb6ebdfd99c190b00ab6332451a8f` |
| `IL2CPP.cs.u67.patch` | `515b38f19d66d92f79cb727e4dcfd732313b596c3458deb1330692615d5f5f23` |
| `Class_29_3.cs` | `8b8517febacc7e380c663189d37135398b1d231f0e797bce965b913aca97fbb5` |
| `Il2CppInterop.Runtime.dll` in `files\BepInEx\core` | `65df6c21512ce14bb439ebae03f1bc9c4ad99c26ba0216d63b97c95d5e9497c2` |

## Rebuild

1. Get the Il2CppInterop source at the base commit.
2. Replace `Il2CppInterop.Runtime/IL2CPP.cs` with the file from this folder (or apply the patch).
3. Build with the project file in this folder, for example
   `dotnet build -c Release -p:Il2CppInteropSrc=<source folder> -p:PackageFiles=<this package>\files`.
4. Put the resulting `Il2CppInterop.Runtime.dll` into `<game dir>\BepInEx\core`. Replacing the DLL of this package
   with your own build is allowed.
