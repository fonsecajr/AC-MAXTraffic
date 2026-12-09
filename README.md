# AC-MAXTraffic

Live traffic density controller and Traffic Jam tuner for **Assetto Corsa EVO — Free Roam (Single Player)**.

![AC-MAXTraffic in Assetto Corsa EVO Free Roam](docs/traffic-jam-screenshot.jpg)

**Community & Downloads:** [OverTake.gg](https://www.overtake.gg/downloads/ac-maxtraffic.89650/) · [Reddit (`r/assettocorsaevo`)](https://www.reddit.com/r/assettocorsaevo/comments/1ygr1c7/tool_acmaxtraffic_unlock_up_to_125_live_ai/) · [GitHub Releases](https://github.com/fonsecajr/AC-MAXTraffic/releases) · Companion app for circuits: [ACE-TrackDay](https://github.com/fonsecajr/ACE-TrackDay)

> **Important Notice:** This tool is built strictly for **Single Player Free Roam**. **Do not use it in online multiplayer sessions.** No game files on disk are ever modified — all changes happen strictly in RAM and are 100% reversible via **Reset Stock** or by restarting the game.

---

## 1. Motivation

Kunos Simulazioni introduced **Free Roam** in Assetto Corsa EVO across the Eifel region — the map, driving physics, and atmosphere are fantastic, but the stock traffic density is very sparse (~16–22 active cars even on Medium/High), leaving highways and country roads feeling empty.

**AC-MAXTraffic** unlocks the real traffic capacity already built into the ACE engine, letting you scale seamlessly from a lively Eifel cruise (50 cars) all the way up to a full **125-car traffic jam** (the engine's safe 128-slot `AwarenessSystem` ceiling) — adjusted **live while driving**, with no game restart required.

---

## 2. What It Actually Changes

**AC-MAXTraffic** never touches `AssettoCorsaEVO.exe` or `content.kspkg` on disk. At startup, a **dynamic PE64 auto-scanner** (`Services/ExeFlagScanner.cs`) automatically locates all 28 `TrafficManager.cpp` Abseil flags (`ABSL_FLAG`) and spawn control points directly from your game binary — keeping the app resilient across Kunos updates.

### Runtime Variables Controlled in RAM
| Internal ACE Flag | Stock Default | What AC-MAXTraffic Does |
| --- | --- | --- |
| `traffic_stress_cars` | `0` (off) | Sets the direct target number of simultaneous live cars (`1–125`), bypassing conservative per-viewer local caps while still respecting the engine's safe 128 awareness-slot ceiling. |
| `traffic_max_total_cars` | `80` | Scaled automatically to match your target. |
| `traffic_meters_per_car` | `50.0 m` | Lowered proportionally so country and secondary roads stay populated. |
| `traffic_min_local_cars` | `0` | Raised with your preset so smaller road segments do not stay empty. |
| `traffic_test_speed_spread` | `0.0` | Adjustable from `0%` to `±45%` — adds realistic per-car cruise speed variance so AI traffic naturally overtakes and changes lanes. |
| `traffic_lane_changes` | `true` | Toggles AI overtaking and lane changes on multi-lane roads. |
| `traffic_rage` | `true` | Toggles blocked-traffic reactions (horns and headlight flashing). |
| `traffic_debug_log` | `false` | Enables the 1/sec traffic summary (`[traffic] t=... cars=X stopped=Y`) powering the live **LIVE CARS** counter in the app header. |

---

## 3. Technical Breakdown of the Spawn Changes

During live testing, simply raising `traffic_stress_cars` was **not enough** to get past ~20–55 cars. Disassembling `TrafficManager::Update` and `TrafficSpawner::Spawn` revealed **three spawn bottlenecks** that **Traffic Jam Mode** unlocks reversibly in RAM:

1. **Fast Spawn Fill (`spawn_delay` → `0.05s/car`)**
   - When you enter Free Roam, ACE uses a fast join burst (`spawn_boost_delay = 0.05s/car`) only until 80% of the local cap is reached (e.g., 16 out of 20 cars on Medium). After that, it falls back to the slow `spawn_delay`.
   - **Traffic Jam Mode** keeps the `0.05s/car` rate active until your target car count is reached, filling 100+ cars in just a few seconds.
2. **Close-Range Spawn (`spawn_radius_min` → `150 m`)**
   - Once the initial join burst finishes, the engine raises the minimum spawn radius from `150 m` (`spawn_boost_radius_min`) to `spawn_radius_min` (a narrow outer ring far from the player), leaving very few eligible road points.
   - Keeping the minimum spawn radius at `150 m` lets the spawner continuously populate the roads around you.
3. **Tight Spawn Spacing (`12 m` minimum separation)**
   - Inside `TrafficSpawner::Spawn`, candidate spawn points are rejected if any existing car is within a large separation threshold (`Tried but failed to spawn car`). On typical Eifel roads, once 20–55 cars are present, nearly every spawn attempt fails.
   - Redirecting that threshold to an existing `12.0f` constant in `.rdata` (12 meters ≈ 2.5 car lengths — zero code cave needed, 100% reversible) prevents overlapping spawns while allowing **100–125 cars** to pack into a genuine traffic jam.
4. **Separate Country Road Speed (`1.0x–2.0x`) & Highway / Multi-Lane Boost (`1.0x–3.0x`)**
   - Stock ACE traffic cruises very slowly on both country roads and multi-lane highways (`average_speed_multi_lane` defaults to just **50 km/h**).
   - **Country / Secondary Road Speed** scales the base `speed_factor` in `TrafficSpawner::Spawn` (`1.0x–2.0x`) while leaving `curve_max_lateral_accel` (`2.5 m/s²`) untouched so village turns and tight Eifel corners remain natural and safe.
   - **Highway / Multi-Lane Boost** patches the multi-lane speed ratio (`lanes >= multi_lane_threshold`, 21-byte block in `TrafficManager`, 100% reversible) to apply an extra `1.5x–3.0x` multiplier **only on multi-lane highways** — so Autobahn stretches flow at 100–150 km/h while villages stay calm and realistic.
5. **Native Clear / Respawn (for switching to lower presets or new speeds)**
   - ACE only despawns existing cars once you drive farther than `despawn_radius` from them. Switching from `125` down to `50` or `Stock` therefore leaves already-spawned cars on the road around you.
   - The **Clear / Respawn** button (also triggered automatically when switching to a lower preset or clicking **Reset Stock**) pulses the native `despawn_radius` branch for ~250 ms — letting ACE cleanly despawn all existing cars through its own code path (properly freeing awareness slots, physics, meshes, and audio) and immediately respawn at the new target.

---

## 4. Why C# / .NET 10 WPF?

- **Zero setup for end users**: compiles to a clean native Windows executable (`AC-MAXTraffic.exe`) with no console window and no Python/Node/virtualenv dependencies.
- **Type-safe Win32 P/Invoke**: direct access to `OpenProcess`, `ReadProcessMemory`, `WriteProcessMemory`, `VirtualProtectEx`, and `CreateToolhelp32Snapshot`, with guaranteed byte restoration inside `try/finally` blocks.
- **Fast PE64 binary scanner**: using `Span<byte>` and `BinaryPrimitives`, scanning the ~112 MB `AssettoCorsaEVO.exe` takes under 0.5 seconds and caches results in `flag_cache.json` (automatically invalidated whenever the game executable changes after an update).
- **Compact native UI**: dark motorsport-styled WPF window (`780 × 510`) with zero scrollbars and instant responsiveness.

---

## 5. Potential Performance Impact (Needs Benchmarking)

> **Initial Observation:** In initial testing up to **125 simultaneous cars** (`cars=125 stopped=88`), **no noticeable FPS drop was observed**. However, **formal benchmarking is still needed** across different hardware tiers (CPU/GPU, 1080p/4K/Triples/VR) measuring average FPS, 1% lows, and 0.1% lows.

### Why the overhead is surprisingly low
- ACE traffic vehicles run a lightweight **kinematic bicycle model** along road splines and only transition to full physics upon player collision.
- The engine caps how many nearby vehicles cast full dual-cone headlights (`num_cars_full_lights`) and uses dedicated traffic meshes/LODs (`OW_car_*`).

### Where overhead may appear (what to measure)
- **CPU (gameplay / AI thread)**: 125 active vehicles increase `AwarenessSystem` conflict checks, overtaking decisions, and ground-snap raycasts (`traffic_ground_snap`), especially in dense gridlock intersections.
- **GPU / Draw Calls & VRAM**: more visible vehicles increase draw calls and vehicle shadows (`vehicleShadowQuality`, `vehicleLevelOfDetail`), with higher impact at night (headlights), in rain, or in VR.
- **Recommended test**: compare *Stock (~20)* vs *Lively Eifel (50)* vs *Rush Hour (80)* vs *Max Engine Cap (125)* on the same Eifel route using PresentMon, CapFrameX, or MSI Afterburner.

---

## 6. How to Run

### Option A — Prebuilt Release (Easiest)
1. Download the latest `.zip` from the GitHub **Releases** page and extract it anywhere.
2. Run `AC-MAXTraffic.exe` (requires Windows x64 + [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)).
3. Launch **Assetto Corsa EVO** and enter **Free Roam (Single Player)**.
4. Pick a preset (*Lively Eifel 50*, *Rush Hour 80*, *Autobahn Jam 105*, or *Max Engine Cap 125*) and click **APPLY LIVE TO ACE** (or keep **Auto-apply when ACE starts** checked).
   - Optional: click **Launch via Steam** to start ACE through `steam.exe -applaunch 3058630` with the Abseil command-line flags applied from boot.
   - Click **Reset Stock** at any time to restore all Kunos defaults and original bytes.

### Option B — Build from Source
Prerequisite: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

```powershell
git clone https://github.com/fonsecajr/AC-MAXTraffic.git
cd AC-MAXTraffic
dotnet build AC-MAXTraffic.csproj -c Release
.\Launch_AC-MAXTraffic.cmd
```

---

## 7. Playbook — How to Reproduce This Project with Gemini 4 Neon

This entire tool was researched, engineered, live-debugged, and refined in a single iterative session with **Gemini 4 Neon**. Here is the exact playbook to reproduce this workflow on similar simulation or modding tasks:

### Step 1 — Environment & Log Reconnaissance
- Point the agent at the game's user data directory (`Saved Games\ACE`) and an empty workspace.
- Inspect the latest session logs (`Logs/log-*.txt`) to locate:
  - The exact game binary path (`AssettoCorsaEVO.exe`).
  - Relevant subsystem log lines (`Traffic Options`, `Viewer 0 joined: spawn boost for 20s`, `cap 20`).
  - Binary config files (`GameModes/free_roam.freeroamoptions` encoded as protobuf).

### Step 2 — Binary Descriptor & Flag Discovery
- Extract embedded protobuf descriptors (`FreeRoamOptions`, `TrafficParams`, `TrafficSettings`) from `AssettoCorsaEVO.exe` to understand the engine's exact internal knobs without guessing.
- Locate `TrafficManager.cpp` strings and recognize the Google Abseil `ABSL_FLAG` static initializer pattern in `.text` (RIP-relative `lea` instructions), automatically extracting name, type (`bool`, `int32`, `double`), default value, and RVA for all 28 flags.

### Step 3 — Update-Proof Dynamic Scanner Prototype
- Instead of hardcoding fragile offsets that break on hotfixes, implement a PE64 scanner (`ExeFlagScanner.cs`) that dynamically rediscovers all RVAs and caches them keyed by `(FileSize, LastWriteUtc)`.
- Build the Win32 memory bridge (`AceMemoryBridge.cs`) with readback verification and a clean WPF UI.

### Step 4 — Live Evidence-Driven Debugging Loop
Testing against the running game and reading live logs/RAM resolved every real-world blocker:
1. **Symptom 1**: Direct EXE launch flags had no effect → **Root Cause**: Steam restarts the process via `SteamAPI_RestartAppIfNecessary`, dropping CLI args → **Fix**: launch via `steam.exe -applaunch 3058630`.
2. **Symptom 2**: `LIVE CARS` stayed `--` even with `traffic_debug_log = 1` → **Root Cause**: `DumpDebugLog` logged at `debug (1)` level, filtered out by `spdlog` in release builds → **Fix**: promote the summary log level to `info (2)` (1 line/sec).
3. **Symptom 3**: Live counter proved `cars=18..22` even with `traffic_stress_cars = 125` verified in RAM → **Root Cause**: disassembling `TrafficManager::Update` and `TrafficSpawner::Spawn` (with Capstone) exposed the post-boost `spawn_delay` throttle and narrow outer `spawn_radius_min` ring → **Fix**: *Fast Spawn Fill* (`0.05s`) + *Close-Range Spawn* (`150 m`).
4. **Symptom 4**: Traffic climbed to `55` cars, then stalled with `Tried but failed to spawn car` → **Root Cause**: large minimum separation distance between existing cars in `TrafficSpawner::Spawn` → **Fix**: redirect to `.rdata` `12.0f` constant → **125 live cars achieved (`cars=125 stopped=88`)**.
5. **Symptom 5**: Switching from `125` down to `50` kept already-spawned cars on screen → **Root Cause**: native despawn only removes cars beyond `despawn_radius` → **Fix**: 250 ms reversible pulse on the native despawn branch (**Clear / Respawn**).

### Step 5 — Ruthless Scope Reduction & UX Polish
- Strip out every slider, toggle, and button superseded by the core controls, leaving only **5 presets**, **2 sliders**, **4 toggles**, and **Clear / Respawn** in a compact, zero-clutter window.

---

## License

Released under the [MIT License](LICENSE).
