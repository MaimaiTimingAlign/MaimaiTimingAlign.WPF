# maimai Timing Align (Windows 桌面端)

## 这是什么

这是 **maimai Timing Align** 的 Windows 桌面版（基于 WPF / .NET 9）。

主要用来解决一个常见痛点：在机厅录了手元录像，又另外录/导出了音质更好的音源（纯音频或带画面的录像），想把两份素材严丝合缝地对齐、调好音量比例并导出成一段成片。

相比网页版，桌面端的特点：
- **纯本地跑**：直接读取本地原文件，不用起后端服务，也不用把大视频上传/复制到后台。
- **开箱即用**：内置 LibVLC 负责音视频播放和混音试听，不需要电脑提前装 VLC。
- **自带草稿和轻度剪辑**：做到一半关掉窗口会自动保存草稿；对齐后还能顺手裁掉开头结尾废片，或者把某一段静音，不用再专门开剪辑软件。

---

## 如何快速使用

### 1. 获取程序
- **普通用户**：直接下载安装版（`.msi`）安装，或解压便携版压缩包后双击 `MaimaiTimingAlign.WPF.exe`（发布包已内置 FFmpeg，无需额外配置）。

### 2. 五步完成对齐与导出
界面左侧是工作区标签页，右侧是预览画面和底部时间线，按顺序往下走即可：

1. **素材**：分别点击「打开录像…」和「打开音源…」（也支持直接把文件拖进对应区域）。音源既可以是 `.mp3`/`.wav`/`.flac` 等纯音频，也可以是视频文件。
2. **选区分析**：
   - 如果录像很长、歌只在其中一段，可以先框选「录像搜索范围」来缩小搜索区间，这样算得更快更准。
   - 如有需要可裁剪「音源选区」（决定最终要拿音源的哪一段去叠加）。
   - 算法一般保持默认的 **综合模式（推荐）**，点 **开始分析**。
3. **试听调整**：
   - 分析完成后，从候选插入点里选一个匹配度最高的（如果不准，也可以切到 **手动模式** 自己定插入点）。
   - 用 `±1 / ±10 / ±100`（毫秒）按钮微调偏移，拉动滑块调整「现场原声」和「音源」的音量或静音。
   - 点 **试听开头 / 试听结尾 / 从当前位置试听**，确认音画是否对齐。
4. **导出（直接出片）**：确认无误后切到 **导出** 页，点 **选择位置并导出 MP4…**。
5. **剪辑（可选）**：如果想在混音基础上裁掉某几段或把某段消音，在试听页点 **将当前混音放入剪辑台**，切到 **剪辑** 页标记「裁掉选段」或「禁音选段」，预览没问题后点 **导出剪辑 MP4…**。

> **小提示**：工作进度会每秒自动保存草稿到 `%LocalAppData%\MaimaiTimingAlign\Drafts`，意外关闭或中途退出时，下次打开会弹窗询问是否继续上次进度。

---

## 如何开发

### 环境要求
- Windows 10 / 11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- **FFmpeg 与 ffprobe**：本地调试时，程序会优先查找编译输出目录旁 `ffmpeg/ffmpeg.exe` 和 `ffmpeg/ffprobe.exe`，找不到再去系统 `PATH` 里找。确保至少有一处可用。

### 源码依赖说明
`src/MaimaiTimingAlign.WPF/MaimaiTimingAlign.WPF.csproj` 通过相对路径引用了核心库：
```xml
<ProjectReference Include="../../../backend/src/MaimaiTimingAlign.Core/MaimaiTimingAlign.Core.csproj" />
```
- **如果你是从主仓库完整克隆的**：目录结构已经对齐，直接编译运行即可。
- **如果你是单独克隆本仓库的**：需要把 `backend` 仓库放在同级目录结构下（即 `../backend/src/MaimaiTimingAlign.Core/`），或者手动修改 `.csproj` 中的引用路径。

### 本地运行与调试
在 `wpf` 目录下执行：
```powershell
dotnet run --project src/MaimaiTimingAlign.WPF
```
或者在主仓库根目录直接用 Visual Studio / JetBrains Rider 打开 `MaimaiTimingAlign.sln`，将 `MaimaiTimingAlign.WPF` 设为启动项目。

### 代码结构速览
源码位于 `src/MaimaiTimingAlign.WPF/`。

- `Views/` 包含主窗口、剪辑台、草稿保存与恢复以及设置页。
- `Controls/` 包含 LibVLC 播放器、区间编辑器和录像时间线。
- `ViewModels/WorkspaceViewModel.cs` 管理工作区状态、混音区间与增益计算。
- `Settings/DesktopSettings.cs` 负责桌面端设置的读写。
- `Utilities/Timing.cs` 负责微秒级时间戳的解析与格式化。
- `Assets/` 存放应用图标及其 SVG 源文件。

### 打包发布与制作安装包

#### 1. 打包便携版（`publish.ps1`）
需要提前准备一份静态编译的 FFmpeg 发行包（目录下需包含 `ffmpeg.exe`、`ffprobe.exe` 和 `LICENSE`，也支持外层目录套 `bin/` 的标准发行包结构）。

```powershell
# 依赖本机已安装 .NET 9 Windows Desktop Runtime
.\publish.ps1 -FfmpegDirectory "C:\tools\ffmpeg-release"

# 携带 .NET 运行时（体积更大，但目标电脑免装环境）
.\publish.ps1 -FfmpegDirectory "C:\tools\ffmpeg-release" -SelfContained
```
产物默认输出到 `bin/publish/win-x64/`，同时会打好一个同名的 `.zip` 压缩包，并自动生成 FFmpeg 版本来源说明 `ffmpeg/SOURCE.txt`。

#### 2. 构建 MSI 安装包（`build-installer.ps1`）
安装包工程位于 `installer/installer.wixproj`（基于 WiX Toolset v7）。运行脚本会在 `bin/installer/` 下生成两个 x64 安装包：

```powershell
.\build-installer.ps1 -FfmpegDirectory "C:\tools\ffmpeg-release"
```

应用和 MSI 默认共用 `Version.props` 中的版本号。发布新版本时，修改该文件中的 `<Version>` 即可。传入 `-Version` 可同时覆盖本次打包的应用和 MSI 版本，格式为 `主版本.次版本.构建号`。

- `maimai-timing-align-<Version>-x64.msi` 是完整版，包含 .NET 运行时、FFmpeg 和 ffprobe。
- `maimai-timing-align-<Version>-x64-lite.msi` 是精简版。目标电脑需要安装 .NET 9 Desktop Runtime（x64），并把 `ffmpeg.exe` 和 `ffprobe.exe` 加入 `PATH`，或在软件设置中指定工具目录。

两个安装包对应同一个应用，可以直接安装同版本的另一种包来切换。
