# Nuclear Option Thermal Camera 0.1

AI USAGE WARNING: Mod was fully created by GPT-6.2 Astra, Not a single human have touched the code.<!--  -->

A thermal camera mod with a stabilized White Hot view, cockpit Target MFD integration, 1×–200× zoom, contact tracking, and a bombsight. Thermal imagery is simulated, with no temperature data.

## Installation

Requires Windows x64, BepInEx 5, Mono, and Direct3D 11. Unity 6 requires URP Render Graph.

Copy `NuclearOption.ThermalCamera.dll` to `BepInEx/plugins/ThermalCamera`. Remove the old `ThermalD3D11.dll` if upgrading. The native renderer is embedded and extracted automatically to the BepInEx cache. If needed, use the launch option `-force-d3d11`.

Settings: `BepInEx/config/ThermalCamera.ini`.

## Controls

| Input | Action |
| --- | --- |
| ← / ↓ | Toggle fullscreen view / contact boxes |
| → / ↑ | Toggle bombsight / Target MFD feed |
| F8 | Switch LONG–DETAIL |
| Mouse / wheel | Aim / zoom |
| Middle mouse | Track a contact or lock a ground point |
| Game Select / Cancel | Add a target / clear the thermal lock |

The bombsight uses the game's impact prediction. Guided bombs may deviate from the displayed ballistic reference.

Mod is fully client-side so you can use it in multiplayer.

## Screenshots

**Airfield overview — 200× zoom.** Ground-stabilized White Hot view with contact boxes over the airfield.

![Airfield in White Hot at 200× zoom](images/airfield-200x.jpg)

**FGA-57 Anvil — contact tracking at 6.79 km.** A locked aircraft at 122.1× zoom, with its range and speed displayed on the HUD.

![FGA-57 Anvil tracked at 6.79 km](images/anvil-tracking.jpg)

**C-75 Mercator — long-range tracking at 97.53 km.** LONG mode at 200× zoom, with target range, speed, and heading displayed on the HUD.

![C-75 Mercator tracked at 97.53 km in LONG mode](images/mercator-long-range.jpg)

## Build

Requires .NET SDK, MinGW-w64 g++, D3DCompiler 47, and the installed game with BepInEx.

```bat
Build.bat "C:\Path\To\Nuclear Option"
```

Output: `Release/Unity6` for Unity 6, `Release` for Unity 2022.

Font: [Spleen](https://github.com/fcambus/spleen), BSD 2-Clause. Keep the included `Spleen-LICENSE.txt` with distributions.
