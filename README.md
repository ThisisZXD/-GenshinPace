# GenshinPace（九重霜星 · 帧率锁定）v36-defaults

一个干净的 Windows 用户态《原神》帧率解锁与精确节拍工具：

- **只做两件事**：通过 `il2cpp` 特征码写入游戏帧率字段（不调用游戏内部函数）+ Hook DXGI `Present/Present1` 按连续精确网格限制帧提交节奏；
- 不 Hook 渲染倍率，不修改/隐藏伤害跳字，不改玩法数据，不加载内核驱动，不做反检测/隐藏/混淆；
- 支持任意 30–1000 FPS 目标（默认 384），配套图形壳、启动器、后台清理、Process Lasso 界面暂退、电源方案、宏进程亲和守护与可选逐帧日志。

> **重要声明**
>
> - 本项目与 miHoYo / HoYoverse 无任何关联，未获官方认可或授权。
> - 本项目不是玩法作弊工具，但**会注入游戏进程并修改帧率字段/Hook 图形 API**；这属于第三方进程修改，可能违反游戏用户协议或触发反作弊。**无法保证账号安全**，是否使用请自行评估；账号安全优先者建议只用外部/系统优化。
> - 本项目不会隐藏模块、绕过反作弊、伪造签名或冒充其他软件。

## v36-defaults 特性

- **目标帧率**：30–1000 FPS，可自由输入；快捷预设 120 / 240 / 360 / 384 / 480 / 626。
- **连续精确平均网格**：帧间隔在 `floor/ceil(1e6 / targetFps)` 微秒之间分数步进，没有 0.5 秒/1 秒窗口配额或硬上限。
  - 384 → 2604 / 2605 µs 交替（平均 384.000 FPS）
  - 626 → 1597 / 1598 µs 交替（平均 626.000 FPS）
- **节拍器**：Hook `IDXGISwapChain::Present` / `Present1`，QPC 自旋等待；落后时平滑追帧（最大债务 20 ms，每帧最多追约 15% 名义间隔）。
- **帧率解锁（可关闭，v24）**：扫描 `il2cpp` 特征码 `B9 3C 00 00 00 E8`，跟踪跳转并校验可写字段，每 24 帧写入 999；不依赖固定 RVA，不调用游戏函数。**独立版默认开启**；Fufu 插件版默认 `DoUnlock=0`（只做节拍，由 Fufu 自带插件解帧/关 VSync，本插件不写任何帧率字段）。需要内置解帧时保持游戏内垂直同步关闭。
- **启动项清理 + 后台绑 E 核（v27）**：
  - Cleaner/壳新增「禁用非必需开机启动项/服务/任务（可恢复）」：匹配并备份禁用注册表 Run 项（GameViewer、MuMuPlayerService、QuarkCloudDriveUpdater、QQMusic、DingTalk、Mozilla-Firefox、MicrosoftEdgeAutoLaunch、CodexPlusPlusWatcher、HKLM AweSun）、启动文件夹快捷方式（CodexPlusPlusWatcher、No Reload Mod Manager）、自启服务（GameViewerService、MuMuRemoteService）与计划任务（HWiNFO、Firefox Background Update/Default Browser Agent、QuarkCloudDriveUpdaterTaskUser）；备份清单在 `%LOCALAPPDATA%\GenshinPace\startup_backup`，支持跨进程恢复；
  - 后台降权时自动检测混合架构 CPU 的 E 核，将 `SoftNames` 进程绑定到 E 核（本机 i7-13700K 为 `0xFF00`）并开启 Windows EcoQoS（Efficiency Mode）；恢复时恢复 Normal、全核并关闭 EcoQoS；未检测到独立 E 核时仅降 Idle + EcoQoS；
  - 命令行新增 `--startup-clean-only`、`--startup-restore-only`、`--no-dialog`；Cleaner 包新增 `清理启动项.bat`、`恢复启动项.bat`；扫描按钮显示 CPU E 核掩码和启动项/服务/任务预览。
- **v36 安全默认值（无需手调）**：
  - `[PresentDedicated]` 默认 **1**：Present 独占一颗主核（9850X3D 为 CPU14 / 0x4000），其余原神线程走其余7颗主核（worker_mask=0x1555）；需重启游戏生效；
  - `[CatchupUs]` 默认 **20**：迟帧后每帧只追20µs（384档间隔2584µs≈387fps），不再出现旧版50帧2.204ms/454fps的短时冲高，长期平均仍384；
  - `[ReanchorMs]` 默认 **10**：间隔超过10ms直接重锚网格、不再追帧，避免大卡顿后追帧放大后续抖动（代价：丢失的那次卡顿时间不补回，长期平均略低于384）；
  - `[LogFrames]` 默认 **0**（逐帧写盘仅诊断时开）；Fufu 分享包里的 `config.ini` 已写入以上默认值，覆盖旧配置即可生效。
- **Present 独占主核实验开关（v35，默认开）**：`[PresentDedicated]`（Fufu config / 独立版 `present_dedicated.txt`）设为 1 后需重启游戏：Present 线程固定到一颗主核（AMD 9850X3D 为 CPU14，`0x4000`），其余原神线程限制到剩余 7 颗主核（`worker_mask=0x1555`），logger 仍在 CPU12；用于验证“Present 等待线程被周期抢占”是否由核间竞争/迁移导致。`frames (1).csv` 实测已确认朋友 30ms 长帧是 `wait_us≈26–30ms` 的 Present 线程被抢占（`game_part≈0.6ms`）；该开关是 A/B 用实验项，默认关闭不影响原有行为。BUILD=`unity-v35-dedicated`。
- **追帧/重锚可调（v34，基于 run014 数据）**：新增 `[CatchupUs]`（384 档基准的每帧追帧量 µs，默认 400，设 0 不追帧）与 `[ReanchorMs]`（间隔超过该 ms 时丢弃追帧债并从当前输出重锚，默认 0=关闭）；均支持 Fufu `config.ini`、独立版 `catchup_us.txt`/`reanchor_ms.txt` 和热重载。分析显示 run014 中 30ms 外部长帧后 pacer 用约 50 帧 2204µs（~454fps）追帧，会让短窗口 FPS 冲高；把 `CatchupUs` 调小（如 20–100）可显著降低冲高并保持长期均值，`ReanchorMs`（如 5–10）可完全去掉冲高但平均 FPS 略低于 384。BUILD=`unity-v34-opt`。
- **拓扑感知锁核（v33）**：插件不再写死 `0xFF/0xBE/0x40`，而是用 `GetLogicalProcessorInformationEx(RelationProcessorCore)` 读取真实物理核/SMT/混合架构拓扑：
  - Intel 13700K（8P+8E、SMT off）保持 `game=0xFF, present=0xBE, logger=0x40`；
  - AMD 9850X3D（8C/16T、全大核、SMT on）自动选择每物理核一个主线程（约 `0x5555`）、Present 线程用其余 6 个主核、logger 独占另一个主核，**不再把游戏限制在 4 个物理核**；日志新增 `CPU topology cores=... hybrid=... game_mask=... present_mask=... logger_mask=...`；
  - Cleaner 降权进程在无 E 核的 SMT CPU 上自动退化为绑定 SMT 兄弟线程 + EcoQoS；混合架构仍绑定 E 核；
  - Cleaner 新增可选开关「停用 UU远程/GameViewer 服务 + 虚拟显示」（默认关；UI 勾选或 `--disable-gameviewer` / `停用UU远程.bat`），会停止服务与进程并尝试通过 PnP 禁用 GameViewer 虚拟显示设备，恢复设置/恢复启动项时重新启用；独立包升级为 `GenshinPaceCleaner-v7.zip`。
- **额外 Defender 排除清单（v32）**：Cleaner 同目录 `extra_exclude_paths.txt` 可填写额外目录/文件（宏目录、证据/采样输出目录、PresentMon、Python/PowerShell 等），应用 Windows 优化时一并加入 Defender 排除并记录到恢复清单；软降权列表新增 `RazerAppEngine`、`SogouCloud`、`OneDrive`；独立包升级为 `GenshinPaceCleaner-v6.zip`。
- **修复 UU 远程（v31）**：`GameViewerService` 不再被 Cleaner 禁用，保持自动启动；仅禁用 GameViewer 应用自启，手动打开 UU 远程可正常使用；Cleaner 独立包升级为 `GenshinPaceCleaner-v5.zip`。
- **启动项清理补充（v30）**：新增禁用 HKLM Run `XMouseButtonControl` 与计划任务 `\TRCCAppStartup`（TRCC 散热控制）；Cleaner 独立包升级为 `GenshinPaceCleaner-v4.zip`。
- **扩展后的启动项清理（v29）**：新增禁用服务 `PBCCRCPassGuardXInputService`、`ToDesk_Service`、`Wallpaper Engine Service`、`PCManager Service Store`；新增计划任务 `\MSIAfterburner`、`\RTSS`、`\Process Lasso Management Console (GUI)`、`\人行征信安全控件安全输入程序`；软降权列表新增 `MSPCManagerService`、`MSPCManagerCore`、`GameManagerService3`；Cleaner 独立包升级为 `GenshinPaceCleaner-v3.zip`。
- **Windows 系统优化（v28，加入 Cleaner/壳，可恢复）**：游戏模式开、关闭 Game Bar 录制/后台捕获（GameDVR_Enabled/AppCapture/HistoricalCapture/AudioCapture=0）、全局关闭 UWP 后台应用（`GlobalUserDisabled=1` + `AppPrivacy\LetAppsRunInBackground=2`）、尝试关闭小组件/资讯（`Dsh\AllowNewsAndInterests=0` + `TaskbarDa=0`；Windows 11 的 UCPD 可能拒绝这两项，Cleaner 会记录失败并提示在 设置→个性化→任务栏 手动关闭）、Windows 更新保留现有活动时间或设为 14:00–08:00 并关闭智能活动时间/抢先更新、添加 Defender 排除（原神目录 + `%LOCALAPPDATA%\GenshinPace`，自动跳过已存在项）、禁用并停止 `WSearch` 搜索索引服务（可在 Cleaner 恢复）。原值/新加排除项备份在 `%LOCALAPPDATA%\GenshinPace\windows_tune\manifest.tsv`；CLI 新增 `--win-tune-only`、`--win-restore-only`，Cleaner 包提供 `Windows优化.bat` / `恢复Windows优化.bat`。
- **独立后台清理/调度小工具（v26）**：`GenshinPaceCleaner.exe`（也可单独下载 `GenshinPaceCleaner-v2.zip`）。支持扫描匹配后台、结束非必需后台、把常驻工具降为 Idle、暂退 Process Lasso 界面、关闭核心停放/EPP=0 高性能电源；`--cleanup-only` / `--restore-only` / `--scan-only` 命令行模式；Fufu 插件版不会自动应用这些系统级优化，需要在启动 Fufu/原神前运行一次 Cleaner。v26 扩展了降权列表：`node`、`codex`、`codex-computer-use-swift`、`codex-windows-sandbox-service`、`GameViewerServer`、`GameViewerHealthd`、`NVIDIA Overlay`、`HWiNFO64`、`crashpad_handler`。恢复逻辑支持跨进程持久化（电源备份、lowered_tools.txt、lasso_closed.txt）。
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
