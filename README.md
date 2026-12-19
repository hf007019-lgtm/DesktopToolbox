# 个人桌面工具箱 (DesktopToolbox V3.0)

运行于 Windows 10/11 的个人开源工具管理平台与统一启动中心，基于 C# / WPF (.NET Framework 4.8) 原生构建。

## V3.0 核心升级特性

- **GitHub 智能分析与自动部署 (`GitHubImportDialog`)**：
  - 自动读取仓库信息、Stars、Topics、README、Releases 与资产校验摘要（GitHub API 限流时自动降级公开网页与文件大小解析）。
  - **可信编译源推荐与来源披露**：对仅提供源码的上游仓库（如 `FFmpeg/FFmpeg`），结合核验映射与 README 官方渠道引导至可信构建源（如 `BtbN/FFmpeg-Builds`），明确区分官方与第三方编译来源。
  - **通用多文件安装包机制 (`ProjectAnalyzerService` + `DeploymentEngine`)**：完整识别同 Release 下的 `EXE + .bin` 分卷、`.msi + .cab` 及分卷压缩包；统一下载至同目录并校验文件大小与 SHA-256 后才启动安装；缺失分卷时阻断安装并保留已校验文件；严禁将安装器误认为最终工具，通过安装目录与系统卸载注册表精确追踪真实主程序。
  - **Python / Node.js 隔离环境**：自动创建独立 `.venv` 并安装依赖（缓存固定在 E 盘），支持 `npm / pnpm / yarn` 识别与构建，绝不污染系统全局环境。
- **工具运行形态分级与适配器体系 (`ToolAdapters`)**：
  - 区分 **GUI 桌面 / CLI 命令行 / 图形转换台 / Web 服务 / 脚本工具 / 开发组件**，避免将纯开发库或源码 SDK 伪装成可直接运行的桌面软件。
  - 区分分层验证状态与启动成功 vs 任务执行状态。
- **FFmpeg 全中文图形工作台《视频与序列帧转换器》(`FFmpegStudioWindow`)**：
  - 点击工具箱中的 FFmpeg 工具卡片时自动进入全中文可视化转换台，调用本机真实 `ffmpeg.exe` 与图像编解码引擎：
    1. **视频提取 PNG 序列帧**（支持时间段、FPS / 间隔秒数 / 帧步长、自定义分辨率、命名规则与覆盖开关）；
    2. **GIF 拆分为 PNG**（保留透明与局部更新画布还原，解析真实每帧延迟并可导出 `frames_timing.json`）；
    3. **PNG 序列帧合成 MP4**（自然排序、序列调序、FPS/分辨率与播放预览，并提示 H.264 透明通道局限）；
    4. **PNG 序列帧合成 GIF**（支持透明区域保留与 `palettegen + paletteuse` 高质量调色板优化）；
    5. **PNG 序列帧合成 APNG**（真彩色 RGBA 透明动画）；
    6. **Sprite Sheet 精灵图导出**（支持微信小游戏网格排列、自定义帧间距与统一尺寸、导出 PNG 与帧坐标 JSON 并支持循环播放预览）。
- **通用 CLI 命令行交互控制台 (`CliToolRunnerDialog`)**：
  - 支持参数模板、输入输出文件快捷拼装、实时命令预览、标准输出/错误流实时查看、停止运行与运行日志保存。
- **数据分离、安全备份与凭据加密 (`DataStoreService` + `SecretProtectionService`)**：
  - 用户数据默认存放在 `%LOCALAPPDATA%\DesktopToolbox`（与 `dist\DesktopToolbox.exe` 分离），可在设置中自由迁移目录，启动时会自动备份并安全迁移旧版 `dist\data` 数据。
  - GitHub Token 与可选 AI API Key 均采用 **Windows DPAPI (CurrentUser)** 加密持久化，绝不以明文存入 `settings.json`。
  - 支持一键“导出诊断报告”（自动脱敏凭据与 `%USERPROFILE%` 路径）。
- **Velxio 开源电路仿真器深度集成 (`VelxioManagerService` + `VelxioControlWindow` + `VelxioExtensionPack`)**：
  - 内置“嵌入式与电路仿真”分类（`cat_embedded`），自动识别 `davidmonterocrespo24/velxio` 仓库并支持优先 Docker Compose（数据卷绑定至 E 盘 `docker-data/`）或 Windows E 盘原生模式（独立 Python `.venv` + Vite 前端静态构建）部署。
  - 提供独立控制窗口支持一键启停、重启、更新重建、端口冲突检测、服务端日志查看及完整安全卸载。
  - 遵循 AGPL v3 开源协议注入本地扩展模块（`/api/local-ext/*` 与页面右下角悬浮助手），支持本地 `.vlx` 工程持久化保存/导入/导出、自定义 OpenAI 兼容大模型 API（DPAPI 加密保存）、ESP32-C6 开发板注册以及 STM32/Raspberry Pi Linux 开源 QEMU/Renode 桥接。
  - **环境边界说明**：若宿主机未安装 Docker Desktop，将自动切换至 Windows E 盘原生模式运行；AVR / RP2040 / SPICE 浏览器端仿真与本地 AI/项目保存均可直接运行，而 STM32 硬件仿真与 Raspberry Pi Linux 完整启动需自行放置开源 `qemu-system-arm` / `qemu-system-aarch64` 与 Linux 镜像至 `E:\APP\DesktopToolboxTools\velxio\tools\` 或 `boot-images\`（工具箱内会真实探测并展示状态，绝不虚标可用）。

## 使用与数据备份恢复说明

1. **工具启动与管理**：双击工具卡片或列表项启动对应软件；右键菜单可打开“终端参数控制台”、“检查更新”、“修复运行环境”、“导出诊断报告”或“安全卸载受管目录”。
2. **数据备份与恢复**：
   - 默认数据目录：`%LOCALAPPDATA%\DesktopToolbox`（托管工具安装目录默认：`E:\APP\DesktopToolboxTools`）。
   - 打开左侧 **设置与数据管理** → 点击 **立即创建备份** 可随时生成快照至 `backups\`；选择历史备份点击 **从此备份恢复**（恢复前会自动二次备份当前状态）。
   - 如需转移整套软件配置，可使用 **迁移数据目录...** 或 **导出配置 (已脱敏)**。
3. **编译构建方式**：
   - 使用系统内置 MSBuild 编译：
     `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe E:\Projects\DesktopToolbox\DesktopToolbox.csproj /p:Configuration=Release /t:Rebuild`
   - 输出位于 `bin\Release\DesktopToolbox.exe`，同步复制至 `dist\DesktopToolbox.exe`。
