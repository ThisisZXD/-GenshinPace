# Changelog

## v36-defaults

- New safe defaults (code fallbacks + Fufu config template + standalone files):
  - `PresentDedicated = 1` (was 0): Present dedicated primary core + worker mask on remaining7 primary cores; restart required;
  - `CatchupUs = 20` (was 400): gentle ~15µs? precise: 20µs per frame at 384, interval2584µs (~387fps), max ~20ms debt repaid in ~2.6s; removes 454fps bursts after preemption/hitches while preserving long-term384 grid;
  - `ReanchorMs = 10` (was 0): gaps >10ms re-anchor and skip catch-up burst; long-term average slightly lower when hitches occur; avoids secondary oscillation after the ~28ms Present preemption events;
  - `LogFrames` stays 0; Fufu package config.ini includes all new defaults; standalone files `catchup_us.txt=20`, `reanchor_ms.txt=10`, `present_dedicated.txt=1`.
- startup log build `unity-v36-defaults`; docs/friend analysis v5 updated.

## v35-dedicated

- Added optional `PresentDedicated` scheduling experiment (default off, restart required):
  - topology computes `dedicated_mask` (last primary core, e.g. AMD CPU14 = 0x4000) and `worker_mask` (remaining primary cores, e.g. 0x1555);
  - when enabled, Present thread affinity is the single dedicated core, remaining game threads in the process are restricted to worker_mask via Toolhelp snapshot + SetThreadAffinityMask; logger keeps its core (inside worker_mask); logs `Present dedicated mode...`/`worker restriction`.
  - startup topology log now includes `dedicated_mask`/`worker_mask`; startup line includes `present_dedicated=%d`.
- Confirmed from friend's `frames (1).csv` (v33-topo): 30ms long frames are wait-dominated (`wait_us≈26–30ms`, `game_part≈0.6ms`, ~12.5–13s cadence, migrated across Present's six allowed cores), i.e. Present spin-wait thread preemption, not game CPU/GPU/display; early/late phase huge intervals are loading/exit game-late events.
- Config/docs/friend analysis v4 updated; plugin build `unity-v35-dedicated`.

## v34-opt

- Added pacing tuning from run014 analysis:
  - `[CatchupUs]` (default 400, 384fps reference µs; 0 disables catch-up): scales per-frame catch-up interval `nominal - nominal*cfg/2604`; lower values spread recovery over several seconds and keep long-term 384 average without 454fps bursts.
  - `[ReanchorMs]` (default 0/off): if gap since last Present exceeds threshold, drop catch-up debt and re-anchor grid at current output; removes post-hitch overshoot but long-term average drops slightly.
  - Hot reload support; startup log adds `catchup_us=... catchup_cfg=... reanchor_ms=...`; Fufu config UI items added; standalone files `catchup_us.txt`/`reanchor_ms.txt` added.
- Docs/README/friend analysis v3 updated; plugin build `unity-v34-opt`.

## v33-topo

- Plugin `pace.cpp` now queries real CPU topology (`GetLogicalProcessorInformationEx(RelationProcessorCore)`) instead of hardcoded masks:
  - hybrid CPUs select primary threads of performance cores; current i7-13700K remains game 0xFF / present 0xBE / logger 0x40;
  - homogeneous SMT CPUs (e.g. AMD 9850X3D 8C/16T) select one primary thread per physical core, isolate Present from CPU0 and logger core, leave SMT siblings outside the game process mask; fixes old 0xFF limiting 8C/16T to 4 physical cores when Windows pairs SMT siblings adjacently.
  - Startup log prints `CPU topology cores=... hybrid=... game_mask=... present_mask=... logger_mask=... p_mask=... e_mask=...`.
- Cleaner topology fallback: on homogeneous SMT CPUs without E-cores, lowered background tools bind to SMT sibling threads + EcoQoS; hybrid behavior unchanged.
- Cleaner adds optional GameViewer/UU remote disable switch (default off): `DisableGameViewerRemote()` stops/ disables `GameViewerService`, ends GameViewer processes, finds GameViewer virtual display PnP device(s) and calls `Disable-PnpDevice`; records service/PNP actions in startup manifest; restore re-enables PNP devices/service. UI checkbox + CLI `--disable-gameviewer` + `停用UU远程.bat`.
- Cleaner standalone zip renamed `GenshinPaceCleaner-v7.zip`; plugin build tag `unity-v33-topo`; Fufu README/usage updated.

## v32-purify

- Added optional extra Defender exclusions via `extra_exclude_paths.txt` next to Cleaner (one path per line, `#` comments; supports `%ENV%` expansion); applied by Windows tune, logged, recorded in `windows_tune` restore manifest; nonexistent paths skipped.
- Soft Idle/E-core list adds `RazerAppEngine`, `SogouCloud`, `OneDrive`.
- Cleaner standalone zip renamed `GenshinPaceCleaner-v6.zip`; full package includes template `extra_exclude_paths.txt`.

## v31-purify

- Fixed UU远程/GameViewer manual launch: removed `GameViewerService` from Cleaner's startup service disable list; service stays Automatic/running while GameViewer app auto-start remains optional. This machine restored GameViewerService to Auto + Running.
- Cleaner standalone zip renamed `GenshinPaceCleaner-v5.zip`.

## v30-purify

- Added `XMouseButtonControl` (HKLM Run) and `\TRCCAppStartup` (TRCC cooling/fan control task) to startup cleanup; `GenshinPaceCleaner-v4.zip`.
- Remaining untouched by design: RazerAppEngine/Razer Game Manager Service 3 (mouse/peripherals), FlClashHelperService (proxy), ProcessGovernor + Session agent (Process Lasso core), NVIDIA/Intel services.

## v29-purify

- Expanded startup cleanup from a full scan of this machine:
  - Services: added `PBCCRCPassGuardXInputService`, `ToDesk_Service`, `Wallpaper Engine Service`, `PCManager Service Store` (optional remote/wallpaper/PC Manager/credit-plugin background services; restore supported);
  - Scheduled tasks: added `\MSIAfterburner`, `\RTSS` (previously interfered with Present pacing), `\Process Lasso Management Console (GUI)` (keep ProcessGovernor/session agent), and `\人行征信安全控件安全输入程序` (queried/disabled by exact task name due non-ASCII CSV output);
  - Soft Idle/E-core list: added `MSPCManagerService`, `MSPCManagerCore`, `GameManagerService3`;
  - sc.exe calls now quote service names (supports names with spaces).
- Cleaner standalone zip renamed `GenshinPaceCleaner-v3.zip`; CLI/UI unchanged.
- Left intentionally untouched: Razer input services/app, X-Mouse Button Control, FlClash proxy service, ProcessGovernor/session agent, TRCC cooler control (`\TRCCAppStartup`), NVIDIA/Intel services.

## v28-purify

- Added Windows system tune step to Cleaner and full shell (backup/restore via `%LOCALAPPDATA%\GenshinPace\windows_tune\manifest.tsv`):
  - Game Mode ON (`AutoGameModeEnabled=1`, `AllowAutoGameMode=1`) and Game Bar/DVR recording off (`GameDVR_Enabled=0`, `AppCaptureEnabled=0`, `HistoricalCaptureEnabled=0`, `AudioCaptureEnabled=0`);
  - UWP background apps off (`HKCU\...\BackgroundAccessApplications\GlobalUserDisabled=1`, policy `AppPrivacy\LetAppsRunInBackground=2`);
  - Widgets/news attempted via `Dsh\AllowNewsAndInterests=0` + `TaskbarDa=0`; if Windows UCPD denies the write, log the failure and leave the values untouched (not added to restore manifest) with a manual Settings hint; Defender game-dir detection validates YuanShen.exe/GenshinImpact.exe and checks `games\Genshin Impact Game`; manifest entries are only recorded after registry writes succeed;
  - Windows Update: keep valid existing ActiveHours or set 14:00–08:00, `SmartActiveHoursState=0`, disable `IsContinuousInnovationOptedIn` (HKCU+HKLM);
  - Defender exclusions for auto-detected game directory + `%LOCALAPPDATA%\GenshinPace` via PowerShell, skipping existing paths, recorded/removable on restore;
  - Disable and stop `WSearch` Windows Search indexing service with original start type/running state saved.
- Cleaner UI adds sixth checkbox; full shell adds Windows tune checkbox; CleanupAll gets `winTune` parameter; RestoreAll restores Windows tune too.
- Cleaner CLI adds `--win-tune-only` and `--win-restore-only`; package adds `Windows优化.bat` / `恢复Windows优化.bat`; standalone cleaner zip renamed `GenshinPaceCleaner-v2.zip`.
- Present pacer/plugin core unchanged (unity-v25-hotreload).

## v27-purify

- Cleaner and full shell now include "disable nonessential startup items/services/tasks (restorable)" with persistent backup manifest under `%LOCALAPPDATA%\GenshinPace\startup_backup`:
  - HKCU/HKLM/32-bit Run entries matching GameViewer, MuMuPlayerService, QuarkCloudDriveUpdater, QQMusic, DingTalk, Mozilla-Firefox, MicrosoftEdgeAutoLaunch, CodexPlusPlusWatcher, AweSun;
  - Startup folder shortcuts CodexPlusPlusWatcher.lnk, No Reload Mod Manager.lnk;
  - Services GameViewerService, MuMuRemoteService (startup type saved, stopped, set disabled);
  - Scheduled tasks matching HWiNFO, Firefox Background Update, Firefox Default Browser Agent, QuarkCloudDriveUpdaterTaskUser.
- Lowered background tools are now also detected-bound to E-cores (hybrid topology via `GetLogicalProcessorInformationEx`, e.g. 0xFF00 on i7-13700K) and enabled with Windows EcoQoS (`SetProcessInformation(ProcessPowerThrottling)`); restore resets priority Normal, all-core affinity and disables EcoQoS. Non-hybrid CPUs fall back to Idle + EcoQoS only.
- Cleaner CLI adds `--startup-clean-only`, `--startup-restore-only`, `--no-dialog`; cleaner zip adds `清理启动项.bat` and `恢复启动项.bat`; scanning reports CPU topology plus startup items/services/tasks.
- Full shell section adds the startup checkbox and updates the lower checkbox label to mention E-core/EcoQoS; RestoreAll now restores startup items too.
- Present pacer/plugin core unchanged (unity-v25-hotreload).

## v26-cleaner

- Split background cleanup/power scheduling into a standalone tool `GenshinPaceCleaner.exe` with its own UI and CLI (`--scan-only`, `--cleanup-only`, `--restore-only`), packaged as `GenshinPaceCleaner-v1.zip`; full package also includes it.
- Extracted shared `ShellOps` implementation into `src/GenshinPaceOps.cs` used by both the full shell and Cleaner.
- Expanded Idle-lowering list from the local background scan: added `node`, `codex`, `codex-computer-use-swift`, `codex-windows-sandbox-service`, `GameViewerServer`, `GameViewerHealthd`, `NVIDIA Overlay`, `HWiNFO64`, `crashpad_handler` (existing ChatGPT/codex-plus-plus/msedgewebview2/GameViewer/WindowsTerminal retained). Kill list unchanged (already includes QQ/firefox/msedge/etc.).
- Added "扫描匹配后台" scan output listing matched processes/count/memory for both kill and lower lists.
- Made restore persistent across processes: power backup file now restored by `--restore-only` and deleted after restore; lowered process names persisted to `lowered_tools.txt`; Process Lasso UI close marker persisted to `lasso_closed.txt`.
- Cleaner takes no game-injection/pacing responsibility; Fufu plugin core remains v25-hotreload.

## v25-hotreload

- Added automatic config hot reload: new `ConfigWatchThread` polls `config.ini` (or standalone txt files when `config.ini` is absent) every 500 ms, debounces writes, and applies changes without restarting the game.
- Hot-applicable settings: `[TargetFps]` resets the fractional grid accumulator/next slot cleanly; `[LogFrames]` lazily opens/closes frames.csv+stats.csv; `[DoUnlock]` 0→1 resolves the frame field on demand and 1→0 stops writes; `[Enabled]` runtime 0 pauses pacing/unlock (hooks bypassed, not unloaded) and 1 resumes.
- Logger thread now stays alive for live log toggle; log writes are serialized with a critical section; logger ring backlog is skipped when logging is enabled mid-run.
- `plugin.log` startup line adds `hot_reload=1` and BUILD `unity-v25-hotreload`; config reload logs `CONFIG reload src=...`.
- Shell hint and docs updated: configuration saved to txt files also hot reloads; no restart needed for normal target/log/unlock/enable changes. Present pacer math unchanged.

## v24-paceonly

- Added `DoUnlock` switch: standalone default `do_unlock.txt=1` (field unlock retained as fallback); Fufu plugin default `[DoUnlock] Value=0` (pacing only: no frame-rate field discovery/writes, log prints `UNLOCK off (pacing only)`; Fufu's own UnlockerIsland handles unlock/VSync).
- Shell adds a "启用内置解帧" checkbox and footer reflects 内置解帧+节拍 vs 仅节拍(外部解帧).
- Config templates/docs/README updated; Fufu plugin config includes `[DoUnlock]`; build/CI unchanged. Present pacer unchanged.

## v23-fufu

- Added optional FufuLauncher plugin config support: when `config.ini` exists next to `GenshinPace.dll`, the plugin reads `[Enabled]`, `[TargetFps]`, `[LogFrames]` `Value` fields (FufuLauncher plugin UI format) and logs `target_src=config.ini` / `log_src=config.ini`. Without `config.ini`, standalone txt configs are unchanged.
- Release package now includes `FufuPlugin/GenshinPace/` (`GenshinPace.dll` + `config.ini`) and `FufuPlugin/README.md`.
- Added `[Enabled]=0` short-circuit so Fufu users can disable the plugin without deleting files.
- Packaging docs and usage updated. No changes to the Present pacer or field-only unlock logic.

## v22-clean

- First public MIT-licensed release.
- Removed optional render-scale Hook and damage-text Hook; removed all game-internal function calls and fixed RVA fallbacks.
- Unlock now uses only the upstream-inspired `il2cpp` frame-rate field pattern (`B9 3C 00 00 00 E8`) with page validation and a 24-frame write cadence. No fixed game RVA is required.
- Present/Present1 pacing unchanged: continuous exact fractional grid (`1,000,000 µs / targetFps`), QPC spin wait, 20 ms max debt, smooth catch-up (~15% nominal interval).
- Default config: target 384, per-frame logging off; requires in-game VSync off.
- Retained: launcher with suspended injection and optional `WH_GETMESSAGE` window-hook attach (with module pin), WinForms shell, background cleanup, Process Lasso UI-only close, power plan apply/restore, MacroBoost, configurable frame targets 30–1000.
- Launcher now auto-detects the game executable via `--exe`, `game_path.txt`, Windows uninstall registry entries, launcher directory, and common fixed-drive paths; shell adds a "选择游戏路径" picker.
- License changed to MIT; third-party notices now cover MinHook (BSD-2-Clause) and genshin-fps-unlock (MIT). Repository history restarted from this clean release.
