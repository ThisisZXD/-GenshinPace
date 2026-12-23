# Changelog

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
