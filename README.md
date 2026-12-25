# GlassNote

**Apple-grade Liquid Glass sticky notes for Windows** — built with .NET 8, Avalonia 12, SkiaSharp, and a custom GPU-accelerated Liquid Glass optical shader.

> Windows 液态玻璃桌面便签：支持跨应用实时 HDR 光学折射、Apple G² 连续圆角、VSync 锁帧零延迟拖拽、Markdown 智能待办/贴图与 0.4 秒极速启动。

---

## Highlights / 核心特性

- **True Cross-App Liquid Glass Refraction（全跨应用实时光学折射）**
  - Uses `DXGI 1.5` (`IDXGIOutput5::DuplicateOutput1`) supporting both **SDR (BGRA8)** and **Windows HDR (FP16 scRGB)** via a 64 KB per-monitor `SDRWhiteLevel`-calibrated LUT — zero HDR yellow/white clipping, real-time refraction over CLion, browsers, videos, and desktop wallpapers.
  - Paired with `WDA_EXCLUDEFROMCAPTURE` to prevent self-capture loops, plus a one-click **「允许截屏软件拍到」** frozen-frame screenshot compatibility mode for WeChat / Snipping Tool / OBS.
- **Zero-Lag VSync-Locked Drag & 8-Way Resize（VSync 锁帧零延迟拖拽与八向缩放）**
  - Custom pointer-captured direct drag synchronized to display VSync (`GetCursorPos` + `RequestAnimationFrame` + `SetWindowPos`) with VRAM-resident GPU texture slicing (`~0.2 ms/frame`) — eliminates Win32 modal move parallax lag.
  - Golden-ratio portrait default (`340 × 550`), magnetic 14 px screen-edge snap, double-click header collapse to floating pill, and silent-idle auto-hiding chrome.
- **Smart Block Editor（智能块编辑器）**
  - Markdown-style triggers: `[] ` / `[ ] ` → Todo checkbox, `- ` → Bullet, `# ` → Heading, `` ``` `` → Monospace code tag.
  - Rich formatting toolbar (`Ctrl+B` / `Ctrl+I` / `Ctrl+U` / `Ctrl+Shift+X` / `Ctrl+Shift+T`), `Ctrl+V` direct screenshot paste (PNG / `CF_DIB` / `CF_DIBV5`), drag-and-drop images with Liquid Glass lightbox viewer.
  - Local atomic JSON persistence (`%LocalAppData%\GlassNote\notes.json`, or sibling `GlassNoteData\` for portable mode).
- **Sub-Second Startup & Ultra-Low Footprint（亚秒级启动与极低开销）**
  - **0.41 s** to window visible, **0.81 s** to first full Liquid Glass frame (Trimmed + ReadyToRun x64 4-file portable build, **58.8 MB** total, zero `%TEMP%` extraction).
  - Event-driven DXGI dirty-rect capture with window-intersection culling: **0.0% CPU** on static desktop.

---

## Keyboard Shortcuts / 快捷键

| Shortcut | Action |
|---|---|
| `Alt + N` | Summon all sticky notes / drawer（唤出全部便签） |
| `Alt + Shift + N` | Create a new Liquid Glass note（快速新建便签） |
| `Ctrl + B / I / U` | Bold / Italic / Underline |
| `Ctrl + Shift + X` | Strikethrough（删除线） |
| `Ctrl + Shift + T` | Toggle Todo block（切换待办） |
| `Ctrl + V` | Paste text or clipboard screenshot（粘贴文本或截图） |
| Double-click header | Collapse / expand floating pill（折叠/展开悬浮药丸） |

---

## Build & Package / 编译与打包

### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Run from source
```powershell
dotnet run -c Release --project GlassNote/GlassNote.csproj
```

### Build the 4-file Portable Release (~58.8 MB, no runtime required)
```powershell
.\publish.ps1
```
Output is written to `release/GlassNote/` containing only 4 files (`GlassNote.exe`, `libSkiaSharp.dll`, `av_libglesv2.dll`, `libHarfBuzzSharp.dll`) — double-click `GlassNote.exe` directly on any Windows x64 PC.

---

## Credits & License

- Liquid Glass optical rendering is built on a locally optimized version of [LiquidGlassAvaloniaUI](https://github.com/KaranocaVe/LiquidGlassAvaloniaUI) (see `libs/LiquidGlassAvaloniaUI/LICENSE`), enhanced with per-shader lazy compilation, O(1) analytical contour phase & bevel gradient, and zero-cost hidden surface skipping.
