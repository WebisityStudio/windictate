# WinDictate 0.3.3 Restricted Pilot 2 — Performance & Stability Results

- **Product:** WinDictate Restricted Pilot 0.3.3 (`v0.3.3-pilot.2`, commit `380646afc4460569a8d833f330e0972b6accff8f`)
- **Test Host:** Dell Inc. Inspiron 3881 | Intel Core i5-10400 @ 2.90 GHz (6C/12T, AVX/AVX2/FMA) | 15.74 GB RAM | Windows 11 Home 26H2 (`10.0.26300.10251`, x64)
- **Measurement Dates:** 2026-12-27 to 2026-12-28 UTC
- **Evidence Sources:** `logs/sanitised-startup-bench.txt`, `logs/sanitised-windictate.log`, live PowerShell `Stopwatch` and `.NET Process` telemetry.

---

## 1. Summary of Measured Metrics

| Metric | Sample Size (`N`) | Measurement Method | Measured Value(s) | Summary / Mean |
|---|---|---|---|---|
| **Cold launch to First-Run Notice window** | `N = 1` | `Stopwatch` from `Start-Process WinDictate.exe` until `MainWindowHandle != 0` with title | `811 ms` | **0.81 s** |
| **Startup to Hook Ready (`NoticeAcknowledged=1`)** | `N = 3` | `Stopwatch` from `Start-Process` until `Ready. Hotkey = Ctrl+Alt, hook installed` in `windictate.log` (100 ms poll) | `762 ms`, `733 ms`, `704 ms` | **733 ms (0.73 s)** |
| **Startup to Model Verified & Loaded (SHA-256 + ONNX)** | `N = 3` | `Stopwatch` from `Start-Process` until `Loaded model parakeet-tdt-0.6b-v2` in `windictate.log` (100 ms poll) | `4,143 ms`, `3,991 ms`, `4,239 ms` | **4,124 ms (4.12 s)** |
| **RAM at First-Run Notice (before model load)** | `N = 1` | `.NET Process.WorkingSet64` & `PrivateMemorySize64` | WS: `104.08 MB`, Private: `46.07 MB` | **104.08 MB WS** |
| **Idle RAM immediately post-load** | `N = 4` | `.NET Process` 1–2 s after model load | WS: `774.05`, `774.50`, `774.66`, `774.78 MB` (initial notice launch: `801.35 MB`)<br>Private: `714.93`, `715.43`, `715.59`, `715.59 MB` | **~774.5 MB WS / ~715.4 MB Private** |
| **Peak RAM during startup & model load** | `N = 4` | `.NET Process.PeakWorkingSet64` | `853.81 MB` (first run with notice), `810.84`, `811.31`, `811.44 MB` (restarts) | **853.81 MB max (811.2 MB restart mean)** |
| **Idle CPU usage (post-load)** | `N = 1` (5 s window) | Delta `TotalProcessorTime` over 5,000 ms divided by 12 logical CPUs | `0 ms` delta (`0.000%`) | **0.0%** |
| **Clean shutdown (`WinDictate.exe --exit`)** | `N = 3` | `Stopwatch` on `--exit -Wait` (1 during notice + 2 while Ready) | `358 ms` (notice), `290 ms`, `298 ms` | **315 ms overall (294 ms from Ready)** |
| **Clean shutdown (`Tray > Exit`)** | `N = 1` | `Stopwatch` from UI click on `Exit` until 0 `WinDictate` processes | `442 ms` | **0.44 s** |
| **Overnight idle stability soak (`PID 19300`)** | `N = 1` (`17.85 h`) | Continuous uptime telemetry from `2026-12-27 15:45:18Z` to `2026-12-28 09:36Z` | WS: `106.47 MB` (Windows trimmed)<br>Peak WS: `811.56 MB`<br>Private: `742.54 MB`<br>Total CPU: `10.12 s`<br>Handles: `504` \| Threads: `18` | **0 crashes, stable private commit (+27 MB over 17.85 h including 1 ad-hoc 2.2 s dictation)** |
| **Network sockets (startup, idle, UI, soak)** | Continuous (`N = 5` launches + 17.85 h) | `Get-NetTCPConnection` & `Get-NetUDPEndpoint` by PID | `0` TCP, `0` UDP across every sample | **0 connections** |

---

## 2. Raw Startup / Restart Benchmark Table (`N = 3`)

From `logs/sanitised-startup-bench.txt`:

| Run | PID | Hook Ready (ms) | Model Verified & Loaded (ms) | Idle WS (MB) | Peak WS (MB) | Idle Private (MB) | Clean `--exit` (ms) | TCP/UDP Sockets |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 14028 | 762 | 4,143 | 774.05 | 810.84 | 714.93 | 290 | 0 / 0 |
| 2 | 22132 | 733 | 3,991 | 774.50 | 811.31 | 715.43 | 298 | 0 / 0 |
| 3 | 4700 | 704 | 4,239 | 774.66 | 811.44 | 715.59 | *(left running)* | 0 / 0 |
| **Mean** | — | **733** | **4,124** | **774.40** | **811.20** | **715.32** | **294** | **0 / 0** |

---

## 3. Deferred / Not-Yet-Measured Active Dictation Metrics

Because WinDictate's `KeyboardHook.cs` blocks software-injected keystrokes (`LLKHF_INJECTED`) by design and the user deferred the live physical keyboard/microphone session (`"will test the app later"`), the following active-dictation metrics are **NOT RUN** (no values fabricated or extrapolated from CI):

| Metric | Status | Notes |
|---|---|---|
| Active CPU usage during live inference | **NOT RUN** | Requires live physical dictation (e.g., 15 s and 60 s phrases). |
| Hotkey-release to visible-text latency (short / 15 s / 60 s) | **NOT RUN** | Requires physical `Ctrl+Alt` release + editor text observation (`T-2`, `T-5`). |
| Performance across repeated consecutive dictations | **NOT RUN** | Requires repeated physical dictations (`T-3`). |
| Memory growth across prolonged active dictation load | **NOT RUN** | Idle 17.85 h soak passed cleanly; sustained active-dictation memory curve remains to be measured. |
| Microphone disconnect and reconnect behaviour | **BLOCKED** | Requires physical USB unplug/replug of `AIRHUG 21` mid-recording (`D-1`, `D-2`). |
