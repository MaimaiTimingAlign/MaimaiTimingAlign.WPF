# maimai Timing Align 桌面端

**maimai Timing Align** 的 Windows 桌面客户端（WPF / .NET 9），用于将手元录像与外部音源（谱面确认视频或纯音频）自动对齐时间轴、混音并导出 MP4。

所有音视频分析与合成均在本地完成，直接读取原文件，无需启动后端服务或上传大体积素材。

## 功能特性

- **素材导入与谱面检索**：支持拖入本地录像与音频/视频音源；也可按曲名、别名、假名读音或曲师搜索谱面，直接下载 B 站谱面确认视频作为音源。
- **自动时间轴对齐**：支持限定录像搜索区间与音源截取范围，提供综合、频谱峰值指纹、分频带匹配三种算法，自动分析候选插入点。
- **同步试听与毫秒级微调**：内置 LibVLC 播放组件，免装额外解码器；支持开头/结尾/当前位置同步试听、`±1 / ±10 / ±100 ms` 偏移微调、手动指定插入点，以及原声与音源的独立增益（0–4×）和静音控制。
- **轻度剪辑**：对齐后可在剪辑台按时间段标记「裁掉选段」（移除音画）或「禁音选段」（保留画面），预览无误后直接导出成片。
- **草稿自动保存**：工作进度自动落盘，意外退出或重启程序后可恢复上次状态。

## 安装

在 Releases 页面获取最新版本：

- **安装包（`*-x64-setup.exe`）**：内置主程序、FFmpeg 与 .NET 9 Windows Desktop Runtime，支持离线安装（已安装兼容运行时的系统会自动跳过）。
- **便携版（`*.zip`）**：解压后运行 `MaimaiTimingAlign.WPF.exe`。非自包含包需系统已安装 [.NET 9 Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)。

> 程序按 **设置页指定目录 → 程序目录 `ffmpeg/` → 系统 `PATH`** 的顺序查找 `ffmpeg.exe` 与 `ffprobe.exe`（安装包与默认便携包均已内置）。

## 使用说明

1. **导入素材**：在「素材」页选择或拖入手元录像与音源文件，或点击「按谱面导入…」检索并下载谱面视频。
2. **选区分析**：在「选区分析」页按需缩小录像搜索范围、裁剪音源区间，选择对齐算法（默认推荐「综合模式」）后点击「开始分析」。
3. **试听调整**：在「试听调整」页选择候选点（或切换手动模式指定位置），微调毫秒偏移与双轨音量，分段试听确认同步效果。
4. **剪辑（可选）**：点击「将当前混音放入剪辑台」，在「剪辑」页框选区间进行裁切或静音处理并预览。
5. **导出**：在「导出」页勾选确认项后导出 MP4；若使用了剪辑台，直接在「剪辑」页点击「导出剪辑 MP4…」。

应用配置、未完成草稿及谱面音源缓存均保存在 `%LocalAppData%\MaimaiTimingAlign\`。可在「设置」页调整外观主题、默认输出目录、文件名模板（支持 `{video}`、`{source}`、`{type}` 占位符）及自定义 FFmpeg 目录。

## 开发与构建

### 环境要求

- Windows 10 / 11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- `ffmpeg` 与 `ffprobe`（配置到系统 `PATH`，或在程序设置页中指定路径）

### 源码依赖与本地运行

项目通过相对路径引用后端仓库的核心库 `MaimaiTimingAlign.Core`，目录需保持同级结构：

```text
<workspace>/
├── backend/src/MaimaiTimingAlign.Core/
└── wpf/src/MaimaiTimingAlign.WPF/
```

从主仓库克隆时结构已对齐；若单独克隆本仓库，请将 `backend` 仓库置于同级目录（或修改 `MaimaiTimingAlign.WPF.csproj` 中的引用路径）。

在 `wpf/` 目录下运行：

```powershell
dotnet run --project src/MaimaiTimingAlign.WPF
```

也可在主仓库根目录使用 Visual Studio 或 JetBrains Rider 打开 `MaimaiTimingAlign.sln` 进行调试。

### 打包发布

打包前需准备一份静态编译的 FFmpeg 发行包（根目录或 `bin/` 子目录内包含 `ffmpeg.exe`、`ffprobe.exe`，根目录包含 `LICENSE`）。

**便携版（`publish.ps1`）**

```powershell
# 框架依赖版（需目标机器安装 .NET 9 Desktop Runtime）
.\publish.ps1 -FfmpegDirectory "C:\tools\ffmpeg-release"

# 自包含版（内置 .NET 运行时）
.\publish.ps1 -FfmpegDirectory "C:\tools\ffmpeg-release" -SelfContained

# 不内置 FFmpeg
.\publish.ps1 -SkipFfmpeg
```

默认输出到 `bin/publish/win-x64/` 并生成同名 `.zip` 压缩包（附带 `ffmpeg/SOURCE.txt` 记录 FFmpeg 版本信息）。可通过 `-Runtime win-arm64`、`-Version`、`-OutputDirectory`、`-SkipArchive` 调整构建参数。

**离线安装包（`build-installer.ps1`）**

```powershell
.\build-installer.ps1 -FfmpegDirectory "C:\tools\ffmpeg-release"
```

基于 WiX Toolset 构建应用 MSI 与 Burn 离线安装程序，输出为 `bin/installer/maimai-timing-align-<Version>-x64-setup.exe`。

- 版本号默认读取 `Version.props`，可通过 `-Version <主.次.构建>` 覆盖。
- 脚本会自动从微软官方下载对应版本的 `.NET 9 Desktop Runtime` 安装程序并校验 SHA-512，也可通过 `-DesktopRuntimeInstaller` 指定本地已下载的文件。

### 目录结构

```text
wpf/
├── src/MaimaiTimingAlign.WPF/
│   ├── Views/                # 主窗口、剪辑台、草稿恢复、谱面导入窗口与设置页
│   ├── Controls/             # LibVLC 播放器、区间编辑器、时间线控件
│   ├── Features/ChartAudio/  # 谱面目录缓存与 B 站音源视频下载
│   ├── ViewModels/           # 工作区状态、混音区间与增益计算
│   ├── Settings/             # 本地设置读写与文件名模板
│   ├── Utilities/            # 微秒级时间戳解析与格式化
│   └── Assets/               # 应用图标资源
├── installer/                # WiX MSI 工程、Burn 捆绑包与自定义安装界面 (SetupUI)
├── publish.ps1               # 便携版发布脚本
├── build-installer.ps1       # 离线安装包构建脚本
└── Version.props             # 统一版本号定义
```
