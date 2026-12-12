# SimpleVirtualDrive（极简虚拟光驱 & 音乐 CD 制盘工具）

专为 Windows 10 / 11 设计的极简轻量级虚拟光驱与光盘镜像制作工具。  
纯 C# 编写，调用 Windows 原生底层接口，**无需安装内核驱动、无需安装额外运行库**，编译后的单个 `.exe` 仅约 **60 KB**，双击即用。

---

## 核心功能

### 1. 虚拟光驱（挂载 ISO）
- 基于 Windows 原生 `VirtDisk.dll` API，免驱动、免签名。
- 支持拖拽 `.iso` 文件到窗口立即挂载（也支持把 `.iso` 拖到 `SimpleVirtualDrive.exe` 图标上直接挂载）。
- 自动列出当前系统已挂载的虚拟光驱，支持双击打开盘符、单个卸载、全部卸载。

### 2. 制作数据 ISO（最大 4GB）
- 基于 Windows 原生 `IMAPIv2`（`MsftFileSystemImage`）引擎。
- 生成标准 **ISO 9660 + Joliet** 镜像，支持中文长文件名，可被 ImgBurn、Nero、Windows 自带刻录机直接识别。
- 异步后台写入，带实时进度条与取消支持。

### 3. 制作音乐 CD（EAC / ImgBurn 刻录镜像）
- 适合无实体光驱的笔记本随时离线编排音乐 CD，导出镜像后拷贝到台式机直接刻录。
- 支持拖入音频文件或专辑文件夹，自由上下调整曲序、双击修改曲名、填写专辑与艺术家（写入标准 CD-Text）。
- 支持 **2 秒标准曲间停顿** 与 **0 秒无缝衔接**，实时对照 **80:00（700MB CD-R）** 容量上限提醒。
- 标准 CD 规格 `.wav`（44.1kHz / 16-bit / 双声道）原比特无损直通；其他格式（`.flac` / `.dsf` / `.dff` / `.mp3` / `.m4a` / `.ape` 等）自动调用本机 `ffmpeg` 转换为标准 CD-DA 音频流，并严格按 **2352 字节/帧** 扇区对齐。针对 **DSD（`.dsf` / `.dff`）** 音轨会自动启用 22kHz 超声低通滤波与三角抖动（triangular dither）高质量重采样。
- 支持导出 **整轨 WAV + CUE（推荐）** 或 **BIN + CUE**。

---

## 快速使用

- 直接前往本仓库的 **Releases** 页面下载 `SimpleVirtualDrive.exe`，双击即可运行。
- **台式机使用 EAC 刻录音乐 CD**：将生成的 `.cue` 与 `.wav`/`.bin` 放到同一目录，在 EAC 中选择 `Tools -> Write CD-R... -> File -> Load CUE Sheet` 加载 `.cue` 文件即可刻录。

---

## 从源码编译

无需安装 Visual Studio 或 .NET SDK，直接使用 Windows 10 / 11 自带的 `.NET Framework` 编译器即可编译：

双击运行项目目录中的 `build.bat`，即可在同目录生成单文件 `SimpleVirtualDrive.exe`。
