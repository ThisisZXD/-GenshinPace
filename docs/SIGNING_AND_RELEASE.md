# 发布、代码签名与 SignPath 指引

## 发布前检查清单

1. 更新 `VERSION`（如 `v25-hotreload`）与 `CHANGELOG.md`；
2. 运行 `.\build.ps1 -Package`，得到 `dist/` 与 `release/GenshinPace-<version>-win64.zip`；
3. 在干净虚拟机或另一台 Windows 上从源码构建一次，核对功能与 `SHA256SUMS.txt`；
4. 记录构建环境（Windows 版本、Zig 0.14.1、csc 文件名/版本）；
5. 检查仓库中无个人路径、密钥、日志、`电源备份.json`、`frames.csv`、`stats.csv`；
6. 确认 `LICENSE`（MIT）与 `THIRD_PARTY_NOTICES.md`、`LICENSES/` 完整；
7. 创建 git tag（如 `v25-hotreload`），上传源码 zip 与 release zip + 对应 SHA-256；
8. 在 release notes 中再次写明：非官方、可能违反 ToS、无法保证账号安全、不是反作弊白名单。

## SignPath 免费开源签名

上游 `34736384/genshin-fps-unlock` 使用了 SignPath 的免费开源签名服务。本项目也可以按同样路线准备（是否获批由其审核决定）：

### 可申请的方向

- **SignPath Foundation / SignPath.io 的开源免费签名计划**：通常要求项目是真实开源项目、使用 OSI 认可许可证（本项目 MIT 符合 OSI）、公开仓库、可复现/自动化构建、通过 CI 提交签名请求；
- 需要配置 GitHub Actions / Azure DevOps 等 CI 的签名步骤、签名策略（哪些二进制、由哪个构建触发）、组织/身份核验；
- 通常需要一个 GitHub Actions workflow 使用 SignPath 提供的 action 提交签名请求，等待审批后下载已签名 artifact。

### 能带来的收益

- 给 EXE/DLL 提供 Authenticode 签名与时间戳；Windows 可验证发布者和完整性；
- 降低 SmartScreen「未知发布者」警告、部分杀毒软件启发式误报的概率；
- 用户能直观看到签名身份，便于区分可信发布与二次打包；
- 可用于向安全厂商提交误报申诉时证明发布来源与可审计性；
- 配合公开源码与可复现构建，显著提升工具透明度与社区信任。

### 不能带来的收益（必须如实说明）

- **不是反作弊白名单**，不会让 HoYoKProtect 或 miHoYo 自动放行；
- 不会改变「注入/修改游戏进程」这一事实，也不能保证账号安全；
- 新发布者没有 RTSS/MSI 那样的长期信誉；
- 不能伪造签名、冒用其他厂商签名或把未签名文件伪装成已签名；
- SignPath 的签名动作应只对 CI 从本仓库源码构建出的产物执行，避免对二次修改/来路不明二进制签名。

### 可选的签名材料

- 若开源签名不适用，也可使用正规代码签名证书（OV/EV）或 SignPath 等托管签名服务；
- 对每个发布文件签名后重新生成 `SHA256SUMS.txt` 并在 release notes 公布；
- 将 `.github/workflows/build.yml` 中注释的 SignPath 步骤接入真实的项目配置；不要把证书私钥、API token 或 secrets 提交到仓库。

## 常见误报处理

如果 Microsoft Defender / 杀毒软件误报：

1. 使用微软的 Defender 误报提交表单/渠道，附上源码仓库、构建说明、SHA-256、签名信息；
2. 不要通过加壳、混淆、随机化二进制或冒充签名来绕过检测；
3. 在 issue 中说明构建方式，便于社区复核。

## 版本与兼容性声明模板

Release notes 建议包含：

- 支持的游戏版本与镜像指纹（当前 CN 7.3：`SizeOfImage=0x164BE000`，`TimeDateStamp=0x6B0FE040`）；
- 默认安全配置（渲染倍率关、伤害跳字关、日志关）；
- 已知限制：需要游戏内 VSync 关闭；游戏更新可能导致 Hook 失效；
- 安全声明：非官方、第三方注入可能违反 ToS、无法保证账号安全；
- SHA-256 列表与构建环境。

