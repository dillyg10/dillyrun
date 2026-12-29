# DillyRun on macOS (Apple Silicon)

Experimental and community-maintained. The mod itself runs on macOS once the game is loading MelonLoader, but stock MelonLoader 0.7.x does not get that far on arm64 Guildrun, so a few patches are needed.

**Tested on:** Guildrun Demo 0.5.14 (Steam, `Guildrun.app`, Unity 6000.0.64f1), Apple M4 Max, macOS 26. MelonLoader 0.7.5 built from source, DillyRun v1.5.1. Other Macs and game versions have not been tried. The Intel build under Rosetta is not covered.

**Works:** loading the mod, the Playground (including adding heroes), Advanced Stats, the hero card inspection tooltips, fight warnings.
**Does not work:** `Share` on the Match History card (it uses Windows clipboard APIs). Vector and color structs passed by value through Il2CppInterop may still be wrong (see `patches/il2cppinterop-arm64-struct-abi.patch`).

## What is patched, and why

| Component | Problem on macOS arm64 | Patch |
|---|---|---|
| `melonloader-launch.sh` | Missing `\` line continuation; must be executable | `patches/melonloader-launch.sh.patch` |
| MelonLoader bootstrap (Dobby) | il2cpp exports are bare 4-byte `b` thunks; Dobby's 16-byte patch overwrites the neighbours (SIGILL). Folded methods that share one body get hooked twice and recurse until the stack overflows | `patches/melonloader-macos-arm64.patch` (also proposed upstream, see below) |
| MelonLoader Cpp2IL step | `chmod` is applied to the deleted zip instead of the executable | same patch |
| Il2CppInterop hook discovery | It finds hook targets by disassembling x86 with Iced, which finds nothing on arm64 | the same patch adds `Il2CppInteropMacArm64HooksFix`, which pins the three needed targets by offset **for Guildrun 0.5.14 only** and verifies their prologues |
| Il2CppInterop struct passing | Assumes the Win64 rule for structs; AAPCS64 passes up to 16 bytes in registers | `patches/il2cppinterop-arm64-struct-abi.patch` |
| DillyRun | x64-only build, `GameAssembly` P/Invoke, `Nullable<T>.Value` | in this repo: `mod/dillyrun.mac.csproj`, and the code changes in `mod/` |

## Install (build it yourself)

You need Xcode command line tools, Homebrew, the .NET 10 SDK (to build MelonLoader) and `openssl@3` plus `brotli` from Homebrew (their static libraries are linked into the NativeAOT bootstrap). Work in an empty directory.

1. **Install the Mac MelonLoader once**, from the [MelonLoader releases](https://github.com/LavaGang/MelonLoader/releases), into the game folder (Steam: **Manage -> Browse local files**; the folder that contains `Guildrun.app`). This provides the layout and launcher.
2. **Build MelonLoader with the patches.**
   ~~~sh
   git clone https://github.com/LavaGang/MelonLoader.git && cd MelonLoader
   git checkout 733ce50          # the base the patch was made against
   git apply /path/to/dillyrun/macos/patches/melonloader-macos-arm64.patch
   brew install openssl@3 brotli
   mkdir -p ../staticssl
   ln -sf "$(brew --prefix openssl@3)/lib/libssl.a" "$(brew --prefix openssl@3)/lib/libcrypto.a" ../staticssl/
   ln -sf "$(brew --prefix brotli)"/lib/libbrotli{common,dec,enc}.a ../staticssl/
   LIBRARY_PATH=$PWD/../staticssl dotnet build -c Release -p:Platform=arm64 -p:ForceRID=osx-arm64 -p:Version=0.7.5
   ~~~
   Copy `Output/Release/osx-arm64/MelonLoader.Bootstrap.dylib` over the game folder's copy and sign it, or macOS refuses to load it:
   ~~~sh
   codesign --force -s - "<game folder>/MelonLoader.Bootstrap.dylib"
   ~~~
3. **Build Il2CppInterop with the struct fix.**
   ~~~sh
   git clone https://github.com/BepInEx/Il2CppInterop.git && cd Il2CppInterop
   git checkout 0d422e3
   git cherry-pick 279ffa2        # Igorchk's ABI fixes
   git apply /path/to/dillyrun/macos/patches/il2cppinterop-arm64-struct-abi.patch
   dotnet build -c Release
   ~~~
   Copy `Il2CppInterop.Runtime.dll` and `Il2CppInterop.HarmonySupport.dll` into `<game folder>/MelonLoader/net6/`.
4. **Fix the launcher.**
   ~~~sh
   cd "<game folder>" && patch -p1 < /path/to/dillyrun/macos/patches/melonloader-launch.sh.patch
   chmod +x melonloader-launch.sh
   ~~~
5. **Steam launch option** (Properties -> General): `"<game folder>/melonloader-launch.sh" %command%`
6. **First launch** takes a while: MelonLoader downloads the .NET 6 runtime and Cpp2IL and generates `MelonLoader/Il2CppAssemblies`. Quit once that finishes.
7. **Build and install DillyRun** (the .NET 6 runtime MelonLoader downloaded is used as the reference set):
   ~~~sh
   G="<game folder>"
   dotnet build mod/dillyrun.mac.csproj -c Release -p:GameDir="$G" \
     -p:Net6Runtime="$G/MelonLoader/Dependencies/dotnet/shared/Microsoft.NETCore.App/6.0.36"
   cp outputs/dillyrun.dll "$G/Mods/"
   ~~~
   Do not use the Windows `dillyrun.dll` from the releases; it is x64-only.
8. Launch Guildrun from Steam. `MelonLoader/Logs/` should show `dillyrun v1.5.1` and `[MacArm64Hooks]` lines. If you see `prologue word ... not the known GameAssembly build`, your game version differs from 0.5.14 and the hook offsets need redoing.

## Updating and uninstalling

- Reinstalling or updating MelonLoader replaces the patched bootstrap, Il2CppInterop DLLs and launcher; redo steps 2-4.
- A Guildrun update changes the offsets in `Il2CppInteropMacArm64HooksFix`; the mod then stops with the prologue warning instead of crashing.
- To uninstall, remove `Mods/dillyrun.dll`, and clear the launch option to play without MelonLoader.

## Troubleshooting

- `zsh: permission denied` on the launcher: `chmod +x melonloader-launch.sh`.
- dyld "code signature invalid" for the bootstrap: re-run the `codesign` command.
- Crash with `HandleFatalStackOverflow`: the bootstrap is missing the hook-reuse change.
- Advanced Stats says "no damage history" and the log has `Replay input unavailable: Unable to load shared library 'GameAssembly'`: use a `dillyrun.dll` built from this branch.
