# GenshinPace FufuLauncher 插件目录

这个目录用于把 GenshinPace 作为 **FufuLauncher 插件** 加载。插件核心仍是同一个 `GenshinPace.dll`（MIT，仅 Present 精确节拍 + il2cpp 帧率字段解锁），只是新增了读取同目录 `config.ini` 的能力，方便被 FufuLauncher 的插件系统识别和配置。

## 安装

1. 把整个 `GenshinPace` 文件夹复制到：
   ```
   <你的 FufuLauncher 目录>\Plugins\GenshinPace\
   ```
   确保里面有：
   - `GenshinPace.dll`
   - `config.ini`
2. 重启 FufuLauncher，它会在插件列表中识别 `GenshinPace 精确节拍`。
3. 在 FufuLauncher 的插件配置里可调整：
   - `启用 GenshinPace 节拍`（bool，默认 1；设 0 则本 DLL 完全不初始化、不装 Hook）
   - `目标帧率`（int，30–1000，默认 384；连续精确网格）
   - `启用内置解帧`（bool，Fufu 插件默认 **0**：只做 Present 节拍，由 Fufu 自带 UnlockerIsland 解帧/关 VSync；设 1 时由本插件用 il2cpp 特征码写帧率字段作为兜底）
   - `逐帧写盘`（bool，默认 0；开启后写 `%LOCALAPPDATA%\GenshinPace\frames.csv` / `stats.csv`）
   - `迟帧追帧量`（int，v36 默认 **20**；384 档基准 µs，设 0 不追帧；20 时大迟帧后用约387fps平滑追回，长期均值仍384，不再出现旧版454fps冲高）
   - `卡顿重锚阈值`（int，v36 默认 **10**；间隔超过该 ms 后丢弃追帧债并重锚网格，避免28ms抢占后追帧放大抖动；代价是丢失时间不补回、平均略低）
   - `Present独占主核`（bool，v36 默认 **1**，需重启游戏生效；Present 固定一颗主核（AMD 9850X3D 为 CPU14 / 0x4000），其余原神线程限制到其余7颗主核（0x1555））
4. **配置热重载**：在 Fufu 插件设置里修改并保存后约 0.5–1 秒内自动生效，**不需要重启原神**；`TargetFps`、`LogFrames`、`DoUnlock`、`Enabled`、`CatchupUs`、`ReanchorMs` 都支持运行时热重载。日志会打印类似：
   ```
   CONFIG reload src=config.ini target_fps=384->368 nominal_us=2717 catchup_us=417
   ```
   如果直接手动编辑 `config.ini`，保存后同样自动热重载。`Enabled=0` 在运行中表示暂停节拍/解锁并绕过 Hook（Hook 不卸载）；再改回 1 自动恢复。

## 与 Fufu 自带 UnlockerIsland 的配合

FufuLauncher 通常会同时加载它自带的 `FuFuPlugin`（`FufuLauncher.UnlockerIsland.dll`）。推荐：

- Fufu 自带插件 `解锁帧率限制` 保持开启，**目标帧率设为 999**（或 1000），`禁用垂直同步` 保持开启；
- GenshinPace 的 `目标帧率` 设为你要的精确值（如 384 / 626）。

这样由 Fufu 自带插件负责关闭 VSync/把游戏上限抬高，GenshinPace 只负责 Present 精确节拍（`启用内置解帧` 默认关闭，日志显示 `UNLOCK off (pacing only)`，不写任何游戏帧率字段）；如果 Fufu 自带插件的目标帧率也设为 384，游戏原生上限会和节拍器目标重叠，建议避免。

> 如果关闭了 Fufu 的 `解锁帧率限制` 或 Fufu 解锁失效，请把 GenshinPace 的 `启用内置解帧` 设为 1（独立版默认也是 1），由本插件写帧率字段兜底；同时需保证游戏内垂直同步关闭。

## 配置优先级

- 存在同目录 `config.ini` 时，`[TargetFps]`、`[LogFrames]`、`[DoUnlock]`、`[Enabled]` 的 `Value` 优先生效（`target_src=config.ini`）；
- 独立启动版（壳）目录没有 `config.ini`，仍使用 `target_fps.txt` / `do_unlock.txt` / `log_frames.txt`；
- 日志在 `%LOCALAPPDATA%\GenshinPace\plugin.log`，首行 `BUILD=unity-v36-defaults`，并显示 `do_unlock=0/1`、`catchup_cfg=20 reanchor_ms=10 present_dedicated=1`（新包默认）、`hot_reload=1`；随后一行 `CPU topology cores=... hybrid=... game_mask=... present_mask=... logger_mask=...` 显示按真实拓扑计算的锁核掩码（Intel 13700K 为 0xFF/0xBE/0x40；AMD 8C/16T 自动每物理核取主线程，避免只锁到4个物理核）。
- **后台清理/电源调度不会由插件自动执行**：需要时在启动 Fufu 前运行完整包/独立包中的 `GenshinPaceCleaner.exe`（或使用 `--cleanup-only` / 一键清理.bat）；它不注入游戏，应用后保持生效，可用「恢复设置」撤销。详见 `docs/CLEANER_USAGE.zh-CN.txt`。

## 安全说明

- 本项目为非官方第三方性能工具，会注入游戏进程并写入帧率字段，可能违反游戏用户协议或触发反作弊，无法保证账号安全；
- 本项目不包含内核驱动、反检测、隐藏模块或玩法作弊功能；
- 请保持游戏目录下 `HoYoKProtect.sys`、`mhypbase.dll` 等反作弊文件完整，不要删除或改名；
- 插件加载由 FufuLauncher 负责，FufuLauncher 自身的兼容性/风险与本项目无关。
