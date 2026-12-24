# GenshinPace（九重霜星 · 帧率锁定）v26-cleaner

一个干净的 Windows 用户态《原神》帧率解锁与精确节拍工具：

- **只做两件事**：通过 `il2cpp` 特征码写入游戏帧率字段（不调用游戏内部函数）+ Hook DXGI `Present/Present1` 按连续精确网格限制帧提交节奏；
- 不 Hook 渲染倍率，不修改/隐藏伤害跳字，不改玩法数据，不加载内核驱动，不做反检测/隐藏/混淆；
- 支持任意 30–1000 FPS 目标（默认 384），配套图形壳、启动器、后台清理、Process Lasso 界面暂退、电源方案、宏进程亲和守护与可选逐帧日志。

> **重要声明**
>
> - 本项目与 miHoYo / HoYoverse 无任何关联，未获官方认可或授权。
> - 本项目不是玩法作弊工具，但**会注入游戏进程并修改帧率字段/Hook 图形 API**；这属于第三方进程修改，可能违反游戏用户协议或触发反作弊。**无法保证账号安全**，是否使用请自行评估；账号安全优先者建议只用外部/系统优化。
> - 本项目不会隐藏模块、绕过反作弊、伪造签名或冒充其他软件。

## v26-cleaner 特性

- **目标帧率**：30–1000 FPS，可自由输入；快捷预设 120 / 240 / 360 / 384 / 480 / 626。
- **连续精确平均网格**：帧间隔在 `floor/ceil(1e6 / targetFps)` 微秒之间分数步进，没有 0.5 秒/1 秒窗口配额或硬上限。
  - 384 → 2604 / 2605 µs 交替（平均 384.000 FPS）
  - 626 → 1597 / 1598 µs 交替（平均 626.000 FPS）
- **节拍器**：Hook `IDXGISwapChain::Present` / `Present1`，QPC 自旋等待；落后时平滑追帧（最大债务 20 ms，每帧最多追约 15% 名义间隔）。
- **帧率解锁（可关闭，v24）**：扫描 `il2cpp` 特征码 `B9 3C 00 00 00 E8`，跟踪跳转并校验可写字段，每 24 帧写入 999；不依赖固定 RVA，不调用游戏函数。**独立版默认开启**；Fufu 插件版默认 `DoUnlock=0`（只做节拍，由 Fufu 自带插件解帧/关 VSync，本插件不写任何帧率字段）。需要内置解帧时保持游戏内垂直同步关闭。
- **独立后台清理/调度小工具（v26）**：`GenshinPaceCleaner.exe`（也可单独下载 `GenshinPaceCleaner-v1.zip`）。支持扫描匹配后台、结束非必需后台、把常驻工具降为 Idle、暂退 Process Lasso 界面、关闭核心停放/EPP=0 高性能电源；`--cleanup-only` / `--restore-only` / `--scan-only` 命令行模式；Fufu 插件版不会自动应用这些系统级优化，需要在启动 Fufu/原神前运行一次 Cleaner。v26 扩展了降权列表：`node`、`codex`、`codex-computer-use-swift`、`codex-windows-sandbox-service`、`GameViewerServer`、`GameViewerHealthd`、`NVIDIA Overlay`、`HWiNFO64`、`crashpad_handler`。恢复逻辑支持跨进程持久化（电源备份、lowered_tools.txt、lasso_closed.txt）。
- **配置热重载（v25）**：Fufu `config.ini` 或独立壳的 txt 配置修改后，插件约 0.5–1 秒内自动检测并应用，无需重启原神；支持 `TargetFps`、`LogFrames`、`DoUnlock`、`Enabled` 热更新。日志出现 `CONFIG reload src=...`。
- **可选逐帧日志**（默认关）：写 `%LOCALAPPDATA%\GenshinPace\frames.csv` 与 `stats.csv`；开关在壳里勾选或 Fufu 配置中切换，热重载自动开关写盘。
- **FufuLauncher 插件版**：发布包内 `FufuPlugin\GenshinPace\` 可直接复制到 `<FufuLauncher>\Plugins\`；插件读取同目录 `config.ini`（`[Enabled]` / `[TargetFps]` / `[DoUnlock]` / `[LogFrames]`），在 Fufu 插件配置界面即可调整。Fufu 模式默认 `DoUnlock=0`，只负责 Present 节拍；独立壳版用 `target_fps.txt` / `do_unlock.txt` / `log_frames.txt`，默认 `do_unlock.txt=1`。详见 `fufu-plugin/README.md`。
- **注入方式**：
  - 默认：挂起启动 `YuanShen.exe` → 最小远程 `LoadLibraryW` 注入 → 恢复运行（从第一帧开始节拍控制）；
  - 可选：`GenshinPaceLauncher.exe --attach` 或壳内「附加到运行中原神」→ `WH_GETMESSAGE` + `PostThreadMessage(WM_NULL)` 窗口 Hook 注入并 Pin 模块；不改排列、不重启。
- **调度/守护**：
  - 原神进程 High + P 核 `0xFF`；Present 线程 HIGHEST + 亲和 `0xBE`；日志线程 P6 低优先级；
  - `MacroBoost.exe` 把名称含 `九重`/`偷2A`/`T3` 的宏进程设为 High + E 核 `0xFF00`（可在 `src/macroblaunch.cpp` 的 `IsMacroName` 修改）；
  - 壳：结束固定白名单后台应用、把 ChatGPT/codex-plus-plus/msedgewebview2/GameViewer/WindowsTerminal 降为 Idle、暂退 Process Lasso 界面（只关 `ProcessLasso` 界面，保留 `ProcessGovernor`）、应用高性能电源方案（可恢复）。
- **图形壳**：深蓝冰霜风格 WinForms（.NET Framework 4.8），支持高 DPI 缩放。

## 快速开始

1. 解压到任意目录（不要放进游戏目录）。
2. 确保原神完全退出；游戏内关闭**垂直同步**，建议全屏 2560×1440 或 3840×2160。
3. 双击 `九重霜星-帧率锁定.exe`，同意 UAC；默认目标 384、逐帧日志关。
4. 点「保存并重启原神」。需要更详细的长帧数据时可勾选「逐帧写盘」后重启。
5. 保持壳打开或最小化；关闭壳会恢复 Process Lasso 界面、后台优先级和电源方案。
6. 原神已在运行时也可点「附加到运行中原神」用窗口 Hook 附加；默认挂起启动仍是从第一帧接管节拍的首选。

**游戏路径自动检测**：启动器会依次尝试：
1. `--exe "<YuanShen.exe 路径>"` 参数；
2. 壳/启动器同目录的 `game_path.txt`（UTF-8，一行完整 exe 路径；壳里点「选择游戏路径」可自动写入）；
3. Windows 卸载注册表中「原神 / Genshin Impact」的 `InstallLocation` / `DisplayIcon` / `UninstallString` 推算出的 `games\Genshin Impact Game\YuanShen.exe`（也兼容 `GenshinImpact.exe`）；
4. 启动器上级目录与各固定磁盘的常见安装位置。

因此朋友拿到压缩包不需要你本机的盘符路径；如果自动检测失败，在壳里点「选择游戏路径」选中 `YuanShen.exe` 即可（写入 `game_path.txt`）。

配置文件：`target_fps.txt`、`log_frames.txt`、`game_path.txt`（可选）、`电源备份.json`。日志：`%LOCALAPPDATA%\GenshinPace\plugin.log`、`launcher.log`、`shell.log`、`macro_boost.log`。

## 构建

前置条件：Windows 10/11 x64、PowerShell 5.1+、.NET Framework 4.8（系统自带 `csc.exe`）、固定版本 Zig 0.14.1。

```powershell
# 可选：下载并校验固定版本 Zig 0.14.1 到 tools\zig
.\scripts\Get-Zig.ps1

# 构建 dist\ 并打包 release\GenshinPace-v22-clean-win64.zip
.\build.ps1 -ZigPath .\tools\zig\zig.exe -Package
```

更多见 [docs/BUILD_AND_REPRODUCIBILITY.md](docs/BUILD_AND_REPRODUCIBILITY.md) 与 [docs/SIGNING_AND_RELEASE.md](docs/SIGNING_AND_RELEASE.md)。

## 目录结构

```
src/                    插件、启动器、宏守护、壳源码
fufu-plugin/            FufuLauncher 插件目录模板与 config.ini（构建时复制到 dist/FufuPlugin）
third_party/minhook/    内嵌 MinHook（BSD-2-Clause）
LICENSES/               第三方许可证原文
configs/                默认配置（target_fps=384, do_unlock=1, log_frames=0）
docs/                   架构、安全边界、构建可复现、签名发布、中文使用说明
scripts/                Get-Zig.ps1（固定 Zig 下载校验）
tests/                  脱敏诊断测试程序
.github/workflows/      Windows CI 构建
build.ps1               一键构建与打包
```

## 许可证与来源

- 本项目采用 **MIT License**，Copyright (c) 2026 ThisisZXD，见 [LICENSE](LICENSE)。
- 帧率字段特征码定位与窗口 Hook 附加思路参考并改编自 [34736384/genshin-fps-unlock](https://github.com/34736384/genshin-fps-unlock)（MIT，Copyright (c) 2021-Present 34736384）；MIT 声明保留在 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 `LICENSES/genshin-fps-unlock-MIT.txt`。
- MinHook 为 BSD-2-Clause（Copyright (C) 2009-2017 Tsuda Kageyu），许可证见 `third_party/minhook/LICENSE.txt` 与 `LICENSES/minhook-BSD-2-Clause.txt`。
- v22-clean 只保留 Present 节拍器与帧率字段解锁；不含渲染/UI Hook 或其他项目代码。

## 安全说明

请阅读 [docs/ANTI_CHEAT_AND_SAFETY.md](docs/ANTI_CHEAT_AND_SAFETY.md)。核心结论：

- 本工具比完整的 RTSS 功能更窄、更透明，但仍属于第三方进程注入/修改；
- 开源、可复现构建、代码签名只能提升可信度与 SmartScreen 观感，不能获得反作弊白名单，也不能保证账号安全；
- 请自己判断是否值得在常用账号上使用。
