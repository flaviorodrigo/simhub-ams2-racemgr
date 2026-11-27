# SimHub AMS2 Plugins for Race Manager

Custom SimHub plugins (`.NET Framework 4.x`) built for **Automobilista 2 (AMS2)** and **Race Manager (`race_mgr`)**:

1. **`Agy.AMS2RealNames.Plugin.dll`** (`src/Agy.AMS2RealNames/AgyAMS2RealNames.cs`)
   - Translates AMS2 multiplayer/dedicated-server generic AI names and car numbers into real drivers matching each car sub-model (`M1`/`M2`/`M3`), direct class mappings (`D`), and skill tiers (`R`/`Q`/`T`) without duplicates across SimHub leaderboards and overlays.
   - Automatically orders itself before `GarySwallow` in SimHub's plugin list so overlays read the translated `Name`, `ShortName`, `Initials`, and `CarNumber`.
   - Embeds `data/AgyAMS2RealNames.dat` as a manifest resource (kept in sync with `race_mgr`'s `AiPilotConverter`).

2. **`Agy.AMS2SpRecorder.Plugin.dll`** (`src/Agy.AMS2SpRecorder/AgyAMS2SpRecorder.cs`)
   - Records single-player AMS2 qualifying and race sessions from SimHub shared memory (laps, sectors, car/track metadata) and uploads them to Race Manager (`POST /api/v1/race/ingest`).
   - Includes a SimHub WPF settings panel (`AGY SP Recorder`) with built-in WebView2 SSO login against Race Manager (`/simhub-auth`).

## Repository Layout

```text
simhub-ams2-racemgr/
├── build.ps1                                # Compiles both plugins using csc.exe
├── data/
│   └── AgyAMS2RealNames.dat                 # Real-driver mapping database
├── scripts/
│   └── update-dat.ps1                       # Refreshes R/C/Q/T entries from AMS2 CustomAIDrivers XMLs
└── src/
    ├── Agy.AMS2RealNames/
    │   └── AgyAMS2RealNames.cs
    └── Agy.AMS2SpRecorder/
        └── AgyAMS2SpRecorder.cs
```

## Prerequisites

- **Windows** with **.NET Framework 4.x** (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`)
- **SimHub** installed (default: `C:\Program Files (x86)\SimHub`), which provides:
  - `GameReaderCommon.dll`
  - `SimHub.Plugins.dll`
  - `Microsoft.Web.WebView2.Core.dll` and `Microsoft.Web.WebView2.Wpf.dll`

## Build & Deploy

Build both plugins into `dist\`:

```powershell
.\build.ps1
```

Build and deploy directly to SimHub (close SimHub first so DLLs aren't locked):

```powershell
.\build.ps1 -Deploy
```

Optional parameters:
- `-SimHubDir "C:\Program Files (x86)\SimHub"` — Custom SimHub installation path
- `-DatPath "E:\github\race_mgr\src\main\resources\AgyAMS2RealNames.dat"` — Override `.dat` source path (defaults to `data\AgyAMS2RealNames.dat`)
- `-FriendsPackDir "D:\bkp\asm2_custom\SimHub"` — Also copy built DLLs to a distribution folder

## Updating `AgyAMS2RealNames.dat`

When you install or update AMS2 Custom AI driver packs in `UserData\CustomAIDrivers\*.xml`, refresh `data\AgyAMS2RealNames.dat` (preserving `L`, `D`, and `M` entries):

```powershell
.\scripts\update-dat.ps1
```

To also copy the updated `.dat` into `race_mgr`:

```powershell
.\scripts\update-dat.ps1 -SyncToRaceMgr
```

## GitHub Actions (Self-Hosted Windows Runner)

Because the plugins reference proprietary SimHub assemblies (`GameReaderCommon.dll`, `SimHub.Plugins.dll`), [build.yml](.github/workflows/build.yml) runs on a `[self-hosted, windows]` runner:

1. In GitHub, open **Settings → Actions → Runners → New self-hosted runner (Windows)** and follow the setup commands on your Windows PC where SimHub is installed.
2. Every branch push / PR builds both DLLs via `.\build.ps1` and uploads them as workflow artifacts.
3. Pushing a `v*` tag (e.g. `v1.0.0`) automatically publishes a GitHub Release with both compiled `.dll` files attached.
