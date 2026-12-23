# Changelog

## v22-clean

- First public MIT-licensed release.
- Removed optional render-scale Hook and damage-text Hook; removed all game-internal function calls and fixed RVA fallbacks.
- Unlock now uses only the upstream-inspired `il2cpp` frame-rate field pattern (`B9 3C 00 00 00 E8`) with page validation and a 24-frame write cadence. No fixed game RVA is required.
- Present/Present1 pacing unchanged: continuous exact fractional grid (`1,000,000 µs / targetFps`), QPC spin wait, 20 ms max debt, smooth catch-up (~15% nominal interval).
- Default config: target 384, per-frame logging off; requires in-game VSync off.
- Retained: launcher with suspended injection and optional `WH_GETMESSAGE` window-hook attach (with module pin), WinForms shell, background cleanup, Process Lasso UI-only close, power plan apply/restore, MacroBoost, configurable frame targets 30–1000.
- Launcher now auto-detects the game executable via `--exe`, `game_path.txt`, Windows uninstall registry entries, launcher directory, and common fixed-drive paths; shell adds a "选择游戏路径" picker.
- License changed to MIT; third-party notices now cover MinHook (BSD-2-Clause) and genshin-fps-unlock (MIT). Repository history restarted from this clean release.
