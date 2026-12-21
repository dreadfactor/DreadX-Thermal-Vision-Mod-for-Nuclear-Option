# Nuclear Option Thermal Camera 0.1

A thermal camera mod with a stabilized White Hot view, cockpit Target MFD integration, 1×–200× zoom, contact tracking, and a bombsight. Thermal imagery is simulated, without real temperature data.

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

## Build

Requires .NET SDK, MinGW-w64 g++, D3DCompiler 47, and the installed game with BepInEx.

```bat
Build.bat "C:\Path\To\Nuclear Option"
```

Output: `Release/Unity6` for Unity 6, `Release` for Unity 2022.

Font: [Spleen](https://github.com/fcambus/spleen), BSD 2-Clause. Keep the included `Spleen-LICENSE.txt` with distributions.
