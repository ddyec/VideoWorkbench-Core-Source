# Stillward VideoWorkbench

基于 **.NET 8** 与 **WinUI 3** 构建的 Windows 11 原生轻量视频处理工作台。

提供直观的原生图形界面，将日常高频的 FFmpeg 音视频剪辑、合并、字幕/文字叠加、局部打码与音频降噪操作整合到一个干净的桌面工具中，所有媒体处理均在本地完成。

---

## 主要功能

- **视频预览与精准裁剪**：
  - 原生 WinUI 播放器预览，自适应视频画面比例，支持双滑块时间轴快速截取片段。
- **可视化文字叠加（Text Overlay）**：
  - 左右分栏实时预览与参数调节：支持直接在画面上拖拽调整文字位置、设置精确起止时间、调节字号与 RGB 颜色，并提供与 FFmpeg 导出一致的常用字体选择。
- **多视频顺序合并**：
  - 直观的合并列表，支持点击预览单个视频片段、查看时长与分辨率信息，并按列表顺序一键合并导出。
- **常用音视频处理工具**：
  - 一键提取音频、替换视频音轨、片段裁剪、画面局部模糊/遮挡（Blur / Cover）。
- **音频波形可视化与本地降噪**：
  - 自动提取并绘制处理前后的音频波形对比图，内置本地 RNNoise 降噪模块接口。

---

## 编译与运行

环境要求：Windows 10/11 x64，安装 **.NET 8 SDK**。

```powershell
dotnet restore .\Stillward.VideoWorkbench.csproj -r win-x64 --configfile .\NuGet.config
dotnet publish .\Stillward.VideoWorkbench.csproj -c Release -r win-x64 --self-contained true --no-restore -o .\dist\VideoWorkbench
```

### 外部工具配置
为了保持代码仓库轻量，二进制媒体工具未直接打包在源码库中，运行前请按需放置：
1. **FFmpeg（必需）**：将 `ffmpeg.exe` 放在程序同级目录、`tools\ffmpeg.exe` 或加入系统环境变量 `PATH`。
2. **RNNoise 降噪运行时（可选）**：如需使用 AI 语音降噪功能，请将对应组件放置在 `tools\rnnoise` 目录下。

---

## 许可证与第三方声明

项目依赖与第三方组件说明详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
