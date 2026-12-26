# GlassNote

一款基于 .NET 8 + Avalonia 12 + SkiaSharp 开发的 Windows 液态玻璃（Liquid Glass）桌面便签。

## 功能特性

- **无冲突跨应用实时液态玻璃折射**：采用 Windows Magnification 窗口级排除与 DXGI 脏区雷达双引擎协同，实时透射并折射桌面与任意其他应用画面（兼容 SDR 与 Windows HDR），同时对微信 / 系统截图 / Snipaste / OBS 100% 原生可见，无需切换任何截屏模式。支持 Apple G² 连续圆角与 6 套预设玻璃材质（水滴透镜 / 轻雾晶透 / 深海冰蓝 / 暖琥珀 / 奶油霜雾 / 极夜黑曜）。
- **零延迟拖拽与窗口交互**：VSync 锁帧直拖、八向无边框自由缩放、14 px 屏幕边缘磁吸、双击顶部折叠为悬浮药丸、一键置顶、鼠标移开自动隐藏所有按钮保持桌面纯净。
- **智能块编辑器**：支持行首 Markdown 快捷语法（`[] ` 待办、`- ` 列表、`# ` 标题、`` ``` `` 代码标签），支持加粗/斜体/下划线/删除线、直接 `Ctrl+V` 粘贴截图或拖入图片、点击图片灯箱放大预览。
- **多便签管理与本地持久化**：托盘常驻、全部便签搜索管理抽屉、自动防抖保存至本地 JSON（支持同级 `GlassNoteData` 便携目录）与开机自启动。

## 快捷键

- `Alt + N`：唤出全部便签 / 管理面板
- `Alt + Shift + N`：快速新建便签
- `Ctrl + B / I / U`：加粗 / 斜体 / 下划线
- `Ctrl + Shift + X`：删除线
- `Ctrl + Shift + T`：切换待办复选框
- `Ctrl + V`：粘贴文字或剪贴板截图
- 双击顶部栏：折叠 / 展开悬浮药丸

## 运行与构建

环境要求：Windows 10/11 (x64)、.NET 8.0 SDK

```powershell
# 直接运行
dotnet run -c Release --project GlassNote/GlassNote.csproj

# 打包免运行时 4 文件便携版（输出到 release/GlassNote）
.\publish.ps1
```

## TODO List

- [ ] 后续使用 Visual Studio (MSVC) 开启 `.NET 8 NativeAOT` 编译，进一步减小体积并提升启动速度
- [ ] 支持行内局部富文本（同一行内对选中词语单独加粗/高亮）
- [ ] 补齐不影响透明圆角边缘的柔和外投影
- [ ] 支持一键复制当前便签高清玻璃截图到剪贴板
- [ ] 支持置顶鼠标穿透模式（Click-Through）
- [ ] 优化多显示器异构 DPI / HDR 混用下的跨屏拖拽适配
- [ ] 支持编辑撤销/重做（Undo / Redo）、便签归档与 Markdown 导出
