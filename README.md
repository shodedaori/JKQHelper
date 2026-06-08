# JKQHelper

BepInEx plugin for `Jump King Quest`.

Current features:

- Charge bar overlay using live player state.
- Charge tick marks for common charge frames.
- Launch angle display.
- Debug-only probe overlay for checking the UI render path.
- Optional F1 fly mode for local testing.

## Requirements

For using a released DLL:

- Windows
- `Jump King Quest`
- BepInEx installed in the game directory

For building from source:

- .NET SDK with MSBuild support
- .NET Framework 4.7.2 Developer Pack / targeting pack

## Use Released DLL

Use this section if you downloaded a prebuilt `JKQHelper.dll` and do not want to build the project yourself.

1. Install BepInEx for the game.

   Download the correct BepInEx build for a Windows Unity Mono game, then extract it into the game root directory:

   ```text
   <GameDir>\
   ```

   After extraction, the game directory should contain BepInEx files such as:

   ```text
   <GameDir>\BepInEx\
   <GameDir>\doorstop_config.ini
   <GameDir>\winhttp.dll
   ```

2. Start the game once.

   This lets BepInEx finish first-time setup and create its folders/config files, including:

   ```text
   <GameDir>\BepInEx\config\
   <GameDir>\BepInEx\plugins\
   <GameDir>\BepInEx\LogOutput.log
   ```

3. Close the game.

4. Copy the released plugin DLL into the plugins folder:

   ```text
   <GameDir>\BepInEx\plugins\JKQHelper.dll
   ```

5. Start the game again.

   If the plugin loaded, BepInEx should create this plugin config file:

   ```text
   <GameDir>\BepInEx\config\com.yourname.jkqhelper.cfg
   ```

   You can also check:

   ```text
   <GameDir>\BepInEx\LogOutput.log
   ```

   Look for:

   ```text
   Loading [JKQ Helper 1.0.0]
   ```

## Build

The project does not store a local game path. Provide the game directory at build time.

Example:

```powershell
dotnet msbuild .\JKQHelper.csproj /t:Rebuild /p:Configuration=Release /p:GameDir="E:\Program Files (x86)\Steam\steamapps\common\JUMP KING QUEST"
```

You can also set an environment variable instead of passing `GameDir` every time:

```powershell
$env:JKQ_GAME_DIR = "E:\Program Files (x86)\Steam\steamapps\common\JUMP KING QUEST"
dotnet msbuild .\JKQHelper.csproj /t:Rebuild /p:Configuration=Release
```

The build expects these files to exist:

- `<GameDir>\BepInEx\core\BepInEx.dll`
- `<GameDir>\BepInEx\core\0Harmony.dll`
- `<GameDir>\JKQ_Data\Managed\Assembly-CSharp.dll`
- `<GameDir>\JKQ_Data\Managed\UnityEngine.CoreModule.dll`
- `<GameDir>\JKQ_Data\Managed\UnityEngine.UIModule.dll`
- `<GameDir>\JKQ_Data\Managed\Unity.TextMeshPro.dll`

## Install

Build output:

```text
bin\Release\JKQHelper.dll
```

Install it to:

```text
<GameDir>\BepInEx\plugins\JKQHelper.dll
```

Start the game once to let BepInEx generate the config file:

```text
<GameDir>\BepInEx\config\com.yourname.jkqhelper.cfg
```

## Configuration

Debug probe is disabled by default:

```ini
[Debug]
ShowProbe = false
```

Set it to `true` only when you need to verify whether the plugin can render UI in-game.

## Controls

- `F1`: toggle fly mode
- Arrow keys: move while fly mode is enabled
- `LeftCtrl`: faster fly movement

## Development Notes

The project references game assemblies through MSBuild properties:

- `GameDir`: game root directory
- `ManagedDir`: defaults to `$(GameDir)\JKQ_Data\Managed`

Do not commit machine-specific paths. Use `/p:GameDir=...`, `JKQ_GAME_DIR`, or a local IDE setting.
