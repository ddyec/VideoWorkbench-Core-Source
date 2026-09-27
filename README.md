# Stillward VideoWorkbench — core source

Native Windows 11 video workbench built with .NET 8 and WinUI 3. The source here was **recovered from the application's published assembly** and then updated; it is a maintainable working snapshot, not the lost original source tree.

## Included

- Native WinUI interface, video preview, aspect ratio layout, two-handle trim selection, and navigation crash fix.
- Text overlay editor with a responsive side-by-side preview and settings workspace, draggable positioning, a timeline alongside precise start/end inputs, size and RGB color controls, and a small set of installed font choices shared by preview and FFmpeg. The preview approximates FFmpeg text rendering; the exported video is authoritative for final appearance.
- Merge preview selector listing each input in export order, with click-to-preview video, selection highlight, and available duration and resolution metadata.
- FFmpeg command construction for extraction, replacement, trim, merge, text overlay, and region blur/cover.
- Audio waveform extraction and before/after display for denoising.
- Source for the optional RNNoise integration, but **no AI model, WASM runtime, Node executable, or AI package**.

Release binaries, NuGet output, generated WinRT code, sample media, FFmpeg executables, and AI runtime assets are intentionally excluded to keep this repository small.

## Build

On Windows with the .NET 8 SDK:

```powershell
dotnet restore .\Stillward.VideoWorkbench.csproj -r win-x64 --configfile .\NuGet.config
dotnet publish .\Stillward.VideoWorkbench.csproj -c Release -r win-x64 --self-contained true --no-restore -o .\dist\VideoWorkbench
```

For media operations, put your own licensed `ffmpeg.exe` at `tools\ffmpeg.exe`, next to the built executable, or on `PATH`. FFmpeg is not uploaded here. The app's AI denoising feature also needs its local RNNoise runtime under `tools\rnnoise`; those assets are intentionally not provided in this repository. Without them, the app reports a missing component instead of silently using a different denoiser.

The `--navigation-check` command-line flag runs a focused in-app navigation regression check and writes `navigation-check.log` beside the executable. Set `VIDEOWORKBENCH_NAV_SAMPLE` to a local video path to cover switching away from a loaded trim preview.

Third-party component notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The app processes media locally.
