# Cpp2IL for the public installer

The public package ships Cpp2IL in `tools\cpp2il`. The installer runs it on the player's PC to make
stand-in assemblies from the player's own `GameAssembly.dll` and `global-metadata.dat`. No game files
are in the package.

## Source

- Repository: https://github.com/SamboyCoding/Cpp2IL
- Pull request #636 "Support metadata v112 (Unity 6000.7)", change by glockyco, still open
- Commit `984832ed48308c678f86d022646b9baadc35df57`, built **unchanged**
- Licence: MIT, Copyright (c) 2020 Sam Byass. This is not an official Cpp2IL release.

## Build

- .NET SDK 10.0.405 (zip from Microsoft, unpacked, not installed)
- Telemetry off: `DOTNET_CLI_TELEMETRY_OPTOUT=1`
- NuGet sources: nuget.org and nuget.samboy.dev (for Disarm). The resolved packages (name, version,
  SHA-256 of the `.nupkg`, size, source) are in `nuget-packages.tsv`.

```
git checkout 984832ed48308c678f86d022646b9baadc35df57
dotnet restore Cpp2IL/Cpp2IL.csproj
dotnet build Cpp2IL/Cpp2IL.csproj -c Release --no-restore --artifacts-path <out> --disable-build-servers -p:UseSharedCompilation=false
```

Output used: `<out>\bin\Cpp2IL\release_net472` (25 files, no `.pdb`). `build_pkg.py` checks the count
and copies them to `tools\cpp2il`; set `DINAO_CPP2IL_BIN` to that folder.

The net472 build runs on .NET Framework 4.7.2 or newer, which is part of Windows 10 and 11.

## Installer call

```
Cpp2IL.exe --game-path <game> --exe-name "Diplomacy is Not an Option" --use-processor attributeanalyzer --output-as dummydll --output-to <stubs>
```

150 stub DLLs, 55 of them `UnityEngine*.dll`. These replace the `BepInEx\unity-libs` folder for the
interop generator. The generated interop (150 DLLs + 2 caches) is compared with
`tools\interop-expected.sha256` (MVID masked) before anything is installed.

## Licences

The licence texts of Cpp2IL and the libraries it ships with are in `LICENSES\cpp2il\`, listed in
section 5 of `LICENSES\THIRD-PARTY-NOTICES.txt`. Texts fetched from GitHub at fixed commits or taken
from the NuGet packages; their SHA-256 sums are in `licence-downloads.sha256`.
