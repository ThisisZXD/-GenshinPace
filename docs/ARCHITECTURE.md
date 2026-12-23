# 架构说明（v25-hotreload）

## 组件

| 文件 | 作用 |
|---|---|
| `GenshinPace.dll` | 注入游戏的 X64 DLL：Present 节拍器、帧率字段解锁、可选逐帧日志 |
| `GenshinPaceLauncher.exe` | 提权启动器：默认挂起启动原神并注入 DLL、拉起 MacroBoost；`--attach` 支持窗口 Hook 附加 |
| `九重霜星-帧率锁定.exe` | WinForms 壳：目标帧率/日志开关、重启/附加、后台清理、Process Lasso 界面暂退、电源方案、恢复 |
| `MacroBoost.exe` | 守护进程：每秒查找名称含 `九重`/`偷2A`/`T3` 的宏进程，设为 High + E 核 `0xFF00` |

## 游戏路径检测

`launcher.cpp` 在启动游戏前按以下顺序定位 exe（不依赖开发机固定盘符）：

1. `--exe "<path>"`；
2. 同目录 `game_path.txt`（壳的「选择游戏路径」会写入 UTF-8 路径）；
3. 卸载注册表（HKLM/HKCU，含 WOW6432Node）中 DisplayName 含 `原神` 或 `Genshin Impact` 的 `InstallLocation` / `DisplayIcon` / `UninstallString`，尝试 `<root>\games\Genshin Impact Game\YuanShen.exe` 等相对路径；
4. 启动器上级目录、各固定磁盘的常见安装目录。

## 注入路径

### 默认：挂起启动 + 最小远程注入

1. 启动器以 `CREATE_SUSPENDED` 启动 `YuanShen.exe`；
2. `VirtualAllocEx` + `WriteProcessMemory` 写入 DLL 路径，`CreateRemoteThread(LoadLibraryW)` 加载 `GenshinPace.dll`；
3. `ResumeThread` 恢复游戏；
4. DLL 初始化线程创建 Dummy D3D11 SwapChain，取 `Present`（vtable[8]）与 `Present1`（vtable[22]）地址，MinHook 安装 detour；
5. 从第一帧开始接管节拍。

游戏启动后 HoYoKProtect 会阻止常规 `VirtualAllocEx`（err=5），因此默认路径要求先完全退出游戏。

### 可选：窗口 Hook 附加（参考 MIT 上游思路）

`--attach` 或壳内「附加到运行中原神」：

1. 找到运行中 `YuanShen.exe` 的 `UnityWndClass` 窗口线程；
2. 启动器 `LoadLibraryW(GenshinPace.dll)` 只取导出 `WndProc`（启动器进程 DllMain 检测到非游戏进程，不初始化节拍器/日志）；
3. `SetWindowsHookEx(WH_GETMESSAGE, WndProc, hMod, tid)` + `PostThreadMessage(WM_NULL)` 让 Windows 把 DLL 映射进游戏；
4. 游戏内 DllMain 初始化；初始化线程用 `GetModuleHandleEx(..., PIN)` 固定模块，防止 `UnhookWindowsHookEx` 后 DLL 被卸载；
5. 通过命名事件 `Local\GenshinPaceReady` 向启动器报告就绪；
6. 附加前已产生的帧不受控；Hook 启用后的帧进入节拍网格。

DLL 仅在可执行文件名包含 `YuanShen.exe` / `GenshinImpact.exe`（或诊断测试 `pace_test`）时初始化。

## 帧节拍器

- 目标 `T = target_fps`（30–1000），连续网格周期 `1,000,000 µs / T`；
- 整数分数累加器：`frac += 1,000,000; step = frac / T; frac %= T;`，间隔为 `floor(1e6/T)` 或 `ceil(1e6/T)`，平均严格等于目标；
- 384 → 2604/2605 µs；626 → 1597/1598 µs；**没有 0.5 秒窗口配额/硬上限**，`WINDOW_US=500000` 只用于诊断环 `window_count`；
- 目标时间落后时：
  - `MAX_DEBT_US = 20000`，超过 20 ms 的迟到截断；
  - `softNext = lastPresentUs + (nominalUs - catchupUs)`，`catchupUs ≈ nominalUs * 400 / 2604`（384 为 400 µs，626 约 245 µs），平滑追回而不是突发补帧；
- `WaitUntil` 纯 QPC 忙等 + `_mm_pause()`，不用 `Sleep(1)`；
- `Present` 前记录 `t_us / interval_us / wait_us / cpu` 环形缓冲，由独立日志线程写盘（可关闭）。

## 帧率解锁（可选，唯一的游戏内存写入）

`DoUnlock=0`（Fufu 插件版默认）或 `do_unlock.txt=0` 时，插件跳过 `ResolveFrameField()` 与 `GameUnlockTick()`，日志写 `UNLOCK off (pacing only)`，对游戏内存写入为零，只保留 Present 节拍；由 Fufu 自带 UnlockerIsland 等外部手段负责解锁与关闭 VSync。此时若外部解锁失效，游戏会停在原生帧率上限。

`DoUnlock=1`（独立版默认）时启用下面的字段解锁；实现思路来自 `genshin-fps-unlock`（MIT），在 `src/pace.cpp` 中以独立代码重写：

1. 解析自身 PE 头，定位 `il2cpp` 节区；
2. 在该节区搜索字节模式 `B9 3C 00 00 00 E8`；
3. 检查轨迹目标是否为 `0xE9`，沿连续的 `E8/E9` 跳转链追踪；
4. 读取最终字段指针并 `VirtualQuery` 验证为已提交、可写页；
5. `GameUnlockTick` 每 24 帧执行 `InterlockedExchange(field, 999)`；
6. 不调用任何游戏内部函数，不依赖固定 RVA；CN 7.3 实测解析到 RVA `0x5428c9c`，日志输出 `FRAME FIELD ptr=... rva=... value=...`；
7. 若特征码未找到，日志输出 `FRAME FIELD not found`，此时不会加速解锁（Present 节拍器本身仍工作）。

**要求游戏内垂直同步关闭**；本工具不调用任何游戏内部函数，也不会修改 VSync 设置。

## 调度与优先级

- 原神进程：`HIGH_PRIORITY_CLASS`、亲和 `0xFF`（8 个 P 核）；
- Present 线程：`THREAD_PRIORITY_HIGHEST`、亲和 `0xBE`（避开 CPU0 中断与 P6 日志核）；
- 日志线程：P6（`0x40`）、`BELOW_NORMAL`，每 50 ms 刷缓冲，1.5 s flush 文件；
- `MacroBoost`：High + E 核 `0xFF00`；宏名称匹配在 `src/macroblaunch.cpp` 的 `IsMacroName`；
- 壳清理：只结束固定白名单后台应用，把 `ChatGPT/codex-plus-plus/msedgewebview2/GameViewer/WindowsTerminal` 降为 Idle；
- Process Lasso：仅在 `ProcessGovernor` 存在时关闭 `ProcessLasso` 界面进程，从不结束 `ProcessGovernor`；退出壳时恢复界面；
- 电源：切换内置高性能方案，关闭核心停放、EPP=0，备份原方案到 `电源备份.json`，退出/恢复时切回。

## 日志与配置

- 独立壳同目录：`target_fps.txt`、`do_unlock.txt`、`log_frames.txt`；
- FufuLauncher 插件目录：同目录 `config.ini` 的 `[Enabled]` / `[TargetFps]` / `[DoUnlock]` / `[LogFrames]` 的 `Value` 优先于 txt（`target_src=config.ini`）；游戏启动时 `[Enabled]=0` 则 DllMain 直接返回，不创建事件/日志/线程；`[DoUnlock]=0` 时不解帧只节拍；
- **热重载（v25）**：`ConfigWatchThread` 每 500 ms 轮询配置文件指纹（`config.ini`，不存在时轮询三个 txt），检测到稳定变化后自动重载并在 `plugin.log` 打印 `CONFIG reload ...`；`TargetFps` 更换会重置网格累加器、下一槽位和 lastPresent，不重建 Hook；`LogFrames` 热开关由 `LoggerThread` 延迟打开/关闭文件；`Enabled` 运行中热切换为绕过 Hook/恢复；`DoUnlock` 0→1 时补跑 `ResolveFrameField()`；
- `plugin.log`：构建标签、帧字段解析、Hook 结果、线程信息等；
- 打开逐帧写盘后：`frames.csv`（`t_us,interval_us,wait_us,cpu`）与 `stats.csv`（按秒帧数/平均/等待/窗口计数）；
- 其余：`launcher.log`、`shell.log`、`macro_boost.log`（均在 `%LOCALAPPDATA%\GenshinPace`）。

## 版本适配

- Present/Present1 地址每次通过 Dummy D3D11 SwapChain 动态获取，不依赖游戏版本；
- 解锁依赖 `il2cpp` 特征码，比固定 RVA 更耐磨；
- 若游戏更新改变特征码，`plugin.log` 会出现 `FRAME FIELD not found`，需要更新模式常量并重新测试；
- 本版本不包含任何游戏函数 RVA/渲染/UI Hook。
