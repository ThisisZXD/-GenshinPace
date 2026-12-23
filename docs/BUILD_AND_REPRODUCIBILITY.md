# 构建与可复现性

## 环境要求

- Windows 10 / 11 x64；
- PowerShell 5.1 或 PowerShell 7；
- .NET Framework 4.8 自带 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（用于编译壳）；
- Zig **0.14.1**（x86_64-windows），下载地址与 SHA-256 已固定在 `scripts/Get-Zig.ps1`：
  - URL: `https://ziglang.org/download/0.14.1/zig-x86_64-windows-0.14.1.zip`
  - SHA-256: `554f5378228923ffd558eac35e21af020c73789d87afeabf4bfd16f2e6feed2c`

MinHook 源码已内嵌于 `third_party/minhook`（BSD-2-Clause），不依赖网络下载。脚本会检查 Zig 版本必须为 0.14.1。

## 一键构建

```powershell
# 1) 下载并校验固定 Zig（约 50 MB）
.\scripts\Get-Zig.ps1

# 2) 构建 dist/ 并生成 release/GenshinPace-v25-hotreload-win64.zip
.\build.ps1 -ZigPath .\tools\zig\zig.exe -Package
```

也可以使用环境变量 `ZIG_PATH`，或把 `zig.exe` 放到 `PATH`/`tools\zig\zig.exe` 后直接：

```powershell
.\build.ps1 -Package
```

其他参数：

- `-OutDir <path>`：输出目录（默认 `dist`，脚本只会清理仓库内的输出目录）；
- `-SkipShell`：只构建插件/启动器/宏守护（无 .NET Framework 环境时）；
- `-BuildTests`：把 `tests/pace_test.cpp` 编译到 `build\tests\pace_test.exe`。

## 构建流程

1. `zig cc -target x86_64-windows-gnu -O2` 编译 MinHook：`buffer.c`、`hook.c`、`trampoline.c`、`hde/hde64.c`；
2. `zig c++ -O2 -std=c++17 -fms-extensions` 编译 `src/pace.cpp`，链接 MinHook 生成 `GenshinPace.dll`（`-ld3d11 -ldxgi -luser32 -lgdi32 -lwinmm -static`）；
3. 编译 `src/launcher.cpp`、`src/macroblaunch.cpp`（`-municode -static -s`）；
4. 用 .NET Framework `csc.exe` 编译 `src/GenshinPaceShell.cs`（`/optimize+ /codepage:65001`）；
5. 复制 `configs/`、`LICENSE`、`README.md`、`THIRD_PARTY_NOTICES.md`、`docs/USAGE.zh-CN.txt`（输出名 `使用说明.txt`）；
6. 生成 `SHA256SUMS.txt`；`-Package` 时生成 zip 并打印其 SHA-256。

## 可复现性说明（如实披露）

**可以做到相对稳定的部分：**
- C/C++ 组件使用固定 Zig 0.14.1、固定 MinHook 源码、固定编译参数；
- 源码、配置、资源全部在仓库内；无网络依赖（除首次获取 Zig）；
- 构建脚本每次清理输出目录并生成逐文件 SHA-256；
- CI 使用固定 runner 镜像（`windows-2022`）可减少环境差异。

**目前仍不能保证逐字节可复现的部分（如实披露，已实测）：**
- 同一台机器、同一份源码连续两次运行 `build.ps1`，`GenshinPace.dll` 与壳 EXE 的 SHA-256 都可能发生变化（PE 时间戳/链接器/编译器元数据等差异）；因此本仓库目前**不是逐字节可复现构建**；
- 壳使用 Windows 自带的旧版 .NET Framework `csc.exe`（不支持 `/deterministic`）；不同 Windows build 的 csc 版本也可能不同；
- Zig/链接器可能嵌入时间戳、路径或随机标识；
- GitHub Actions runner 镜像会不定期更新。

因此：**不要声称“绝对逐字节可复现”**。当前发布策略是：

1. 公开完整源码、工具链版本和构建命令；
2. 发布 `SHA256SUMS.txt`，并在 release notes 中记录构建环境（Windows build、Zig 版本、csc 版本）；
3. 用户可在自己机器重编，功能/哈希前缀可对照；如后续需要严格可复现，建议：
   - 把壳迁移到固定版本 .NET SDK（Roslyn `/deterministic`）或 C++ Win32；
   - 固定构建路径（map root）与 `SOURCE_DATE_EPOCH` 类型的可复现构建流程；
   - 在 CI 中构建两次比对哈希。

## 校验发布物

```powershell
# 在解压目录内
Get-FileHash .\GenshinPace.dll -Algorithm SHA256
Get-FileHash .\GenshinPaceLauncher.exe -Algorithm SHA256
Get-FileHash .\MacroBoost.exe -Algorithm SHA256
Get-FileHash .\九重霜星-帧率锁定.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

或在 PowerShell 中依据 `SHA256SUMS.txt` 逐行核验（注意文件名编码）。

## CI

`.github/workflows/build.yml` 在 `windows-2022` 上：

1. checkout；
2. 运行 `scripts/Get-Zig.ps1`；
3. 运行 `build.ps1 -Package`；
4. 上传 `release/*.zip` 与 `dist/SHA256SUMS.txt` 作为 artifact。

签名步骤见 `docs/SIGNING_AND_RELEASE.md`，默认不启用（需要仓库 secrets 与 SignPath 项目配置）。

