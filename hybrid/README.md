# GlassNote Hybrid v3.5

[v3.5 浅色界面细节与颜色检查](results/v3.5/README.md)

[v3.4 Edge 高速移动、急停与编辑工具栏玻璃](results/v3.4/README.md)

[v3.3 拖动代理和置顶时的窗口移动](results/v3.3/README.md)

[v3.2 桌面拖动修复与真实应用压力测试](results/v3.2/README.md)

[v3.1 跨应用回归与发布检查](results/v3.1/README.md) · [v3 画面和性能对照](results/v3/README.md) · [v2 历史数据](results/v2/README.md)

这个工程与原 Avalonia 版并存。Windows x64 程序入口是 .NET 8 NativeAOT。MSVC v143 将 C++20 引擎编译成静态库，NativeAOT 在发布时链接该库。运行时仅分发 GlassNote.Hybrid.exe，使用系统 RichEdit 及 Windows 图形组件。

## 构建

在 Visual Studio 2022 安装 C++ 桌面开发、Windows 11 SDK 和 .NET 8 SDK。解决方案为 GlassNote.Hybrid.sln。请在仓库根目录执行以下命令生成可运行版本。常规 dotnet build 产物不含静态链接的引擎。

```powershell
.\hybrid\build.ps1
```

如果本机 MSBuild 将工作区检出的源码识别为二进制，可改用 `pwsh -File .\hybrid\build-snapshot.ps1`。它通过临时 Git 索引归档当前源码，在独立临时目录编译，并保留目录供排错。无需提交，原有 Git 暂存区保持不变。本机已验证 PowerShell 7；Windows PowerShell 5.1 单独解压时遇到 CS2015，因此脚本会在已安装时优先使用 PowerShell 7。

Engine/Shaders.ps1 在构建时读取原工程的 LiquidGlassSingle.sksl 并转换为 HLSL。请保留 libs 目录。修改上游着色器后应检查矩阵顺序、坐标、色散、透明边缘和模糊尺度。

两个构建入口都在复制到发布目录前自动运行 test-release.ps1。需要可交互的 Windows 桌面，保持解锁，并让测试窗口无遮挡。报告写入临时目录 GlassNote-gate-<GUID>，路径和候选程序的 SHA-256 会显示在构建输出里。构建或测试失败会停止复制。添加 -CompileOnly 只编译到暂存目录，不写入发布目录。

本版沿用 v3 的数据目录、程序互斥锁和托盘标识。试用时请先从托盘正常退出旧版程序，避免旧程序继续抓取或占用快捷键。v2 的数据保持独立。

## 使用

- 拖动顶栏移动便签，双击折叠或展开。右击顶栏选择材质、置顶或按编号打开已保存的便签。边缘可缩放。
- Alt+N 唤出便签，Alt+Shift+N 或 Ctrl+N 新建。顶部列表按钮打开管理面板，可搜索、删除、恢复便签，或者进入数据目录。右击托盘图标也能进入管理和退出。
- Ctrl+B、I、U 设置文字格式，Ctrl+Shift+X 删除线，Ctrl+Shift+T 切换待办，Ctrl+Z、Y 撤销或重做。行首输入 []、-、* 或 # 再加空格可转换段落。底部工具条提供列表、标题、代码和插图。Ctrl+V 支持系统位图，图片也可从文件拖入。左击预览，Esc 关闭，右击可打开原图或移除。
- 编辑后约 700 毫秒自动保存，Alt+F4 保存并关闭当前便签。关闭最后一张后程序留在托盘。使用管理面板的退出按钮会记录当前打开的便签。开机启动选项使用独立的 GlassNoteHybridV3 注册表项。
- 默认目录为 %LOCALAPPDATA%\GlassNote.HybridV3。若 EXE 旁已有 GlassNoteHybridData 文件夹则使用它。每张便签的 JSON 保存 RTF 和窗口状态，图片保存在 images 子目录。备份时请复制整个目录。

v2 与 v3 的文件结构兼容，默认目录、单实例检测和开机启动项相互独立。若要沿用 v2 数据，可以退出 v2 后将其数据目录完整复制为新 EXE 旁的 GlassNoteHybridData，再启动 v3。两版运行时请避免共用可写便携目录。Alt+N 等全局热键只能由一个实例注册。

在管理面板可输入搜索词，Ctrl+A 全选搜索词，Ctrl+V 粘贴，Enter 打开匹配的第一张便签。正文的 Enter 拆分段落或续写列表，空列表再按 Enter 退出，段首退格取消特殊格式或合并到上段。Shift+Enter 软换行。

### 导入原版数据

只支持单向导入。先退出其他 v3 实例，把 EXE 放进新文件夹，创建空的 GlassNoteHybridData 目录，再用以下命令指定原版 JSON 的副本。若有插图，需要把原版 images 目录也复制到该 JSON 旁。程序检查目标目录为空，源文件保持不变。原版和 v3 不会同步编辑。开机启动设置需在 v3 中独立开启。

~~~powershell
.\GlassNote.Hybrid.exe --import "D:\Backup\GlassNote\notes.json"
~~~

## 核心路径

- Engine/Engine.cpp 管理 STA 消息循环、窗口、布局及 C ABI。Managed/Program.cs 管理快捷键、格式指令、材质、便签文件与基准记录。像素不经过 C#。
- Engine/Editor.h 实现 ITextHost2，调用系统 ITextServices2 将富文本画在交换链上。
- Engine/Capture.h 通过 WGC 分别抓取下方窗口并按交叠区域裁剪。按便签所在显示器选择格式，普通 SDR 使用 BGRA8，开启高级颜色时使用 FP16 和白电平换算。每个帧池保留两帧，复制局部纹理后关闭原帧。外部顶层窗口位置变化触发合并后的布局检查，保留 100 毫秒定时检查作为后备。图像更新由捕获事件触发。每张便签最多取六个来源，完整覆盖时提前结束。无法捕获的区域可能保留旧画面或显示浅色底。
- Engine/Renderer.h 共用 D3D11 设备，按 Z 序合成便签。GPU 比较量化后的背景像素，通过完成事件通知 UI。持续运动时短暂跳过比较。背景不变仍可能有 WGC 帧和 GPU 比较开销。
- Engine/Drag.h 与 Engine/Renderer.h 在拖动中复用 WGC 帧池，按目标位置复制带 64 像素余量的区域。约每 48 毫秒检查遮挡关系。DXGI 起始快照填充新来源首帧未到的区域。缺少可用来源时仍可能短暂保留旧画面。DirectComposition 将像素与位置一起提交，松手时保留完整覆盖目标区域的有效裁剪，避免静止窗口没有新帧时丢失背景。
- Engine/DesktopJob.h 在工作线程调用 PrintWindow 获取系统桌面，为便签及周边区域预留裁剪余量，拖动时提前扩展，接近边界时异步更新。GPU 按当前屏幕坐标取出桌面背景，再合成应用窗口。静置时每 5 秒刷新一次桌面图标和壁纸。

置顶时收到 WGC 事件会核对已跟踪窗口的坐标，窗口快速移动期间额外保留横向 128、纵向 96 像素的纹理余量，允许翻转队列用较新的帧替换旧帧。

底部富文本工具栏在正文、图像绘制后从交换链截取局部区域，用同一套 lens 着色器再次折射，再绘制按钮和图标。隐藏、折叠或打开管理页时跳过该步骤。

## 验证

关闭其他预览实例，确保桌面未锁屏，测试窗口无遮挡。每次使用新的日志文件名，依次运行。

```powershell
$exe = (Resolve-Path .\release\GlassNote-Hybrid-v3.5\GlassNote.Hybrid.exe).Path
# 浅灰短线、单像素分隔线和浅色阶
.\hybrid\test-detail.ps1 -Exe $exe
# 置顶时让真实应用高速移动、连续反向、急停
.\hybrid\test-real-apps.ps1 -Exe $exe -App Edge -Cycles 1 -Fast
# 验证底部编辑工具栏二次折射以及工具栏显示时的拖动提交数
.\hybrid\test-toolbar.ps1 -Exe $exe
.\hybrid\test-toolbar.ps1 -Exe $exe -Drag
# 默认发布检查同时验证拖动代理与松手后的主窗口
.\hybrid\test-proxy.ps1 -Exe $exe
# 508 × 824 像素高便签，需至少 1400 × 1200 可见区域
.\hybrid\test-proxy.ps1 -Exe $exe -Tall
# 追加 -MovePointer 会移动系统指针约 5 秒，并向测试窗口发送按下、移动与松手消息
# 真实桌面回归
.\hybrid\test-desktop.ps1 -Exe $exe
# 真实应用会打开独立窗口，运行时请保留测试区域
.\hybrid\test-real-apps.ps1 -Exe $exe -App Explorer -Cycles 4
.\hybrid\test-real-apps.ps1 -Exe $exe -App Edge -Cycles 4 -Unpinned
.\hybrid\test-real-apps.ps1 -Exe $exe -App Code -Cycles 4
# 完整检查可加 -RealApps，另传 -ClionPath 指定 clion64.exe 时增加 CLion
# 可控窗口回归
.\hybrid\test-interaction.ps1 -Exe $exe
# 完整发布检查，跨应用场景重复三轮
.\hybrid\test-release.ps1 -Exe $exe -Rounds 3
# 无需打开窗口，回放历史失败和模拟异常
.\hybrid\tests\Test-InteractionPolicy.ps1
.\hybrid\test-edit.ps1 -Exe $exe
.\hybrid\test-drag-live.ps1 -Exe $exe
.\hybrid\test-drag-live.ps1 -Exe $exe -Ink
.\hybrid\compare.ps1 -AllStyles
.\hybrid\test-actions.ps1 -Exe $exe
.\hybrid\test-actions.ps1 -Exe $exe -Tray
.\hybrid\test-storage.ps1 -Exe $exe
.\hybrid\test-motion.ps1 -Exe $exe
.\hybrid\test-motion.ps1 -Exe $exe -Partial
Start-Process $exe -ArgumentList '--bench single.csv 92' -Wait
Start-Process $exe -ArgumentList '--bench-drag drag.csv 98' -Wait
Start-Process $exe -ArgumentList '--bench-multi multi.csv 10' -Wait
```

基准程序使用内存中的测试文档，不接触用户便签。CSV 包含工作集字节数、私有提交、累计 CPU 毫秒、绘制次数、接受的背景更新、WGC 帧、中文及粗体的 RTF/JSON 回读结果、拖动提交次数、窗口总数及叠加绘制次数。多窗口模式的背景与绘制计数只记录第一张，叠加绘制和内存记录整个进程。显示器呈现帧率不能通过这些计数推导。基准窗口为 340 × 300 DIP，普通启动为 340 × 550 DIP。

## 上一阶段的预览版验证

实测程序 SHA-256 为 `CA6E2D9A7B98854D9381670BD325C742DFB57A93858187A7C3129ACFD144CBE5`，大小 3,085,824 字节。进程工作集包含共享页面，不包含全部 GPU 显存。数据来自一次顺序测试，中位数取排序后的低中位数，P95 取最近秩。

| 运行条件 | 采样区间 | 中位数 MiB | P95 MiB | 最大值 MiB |
| --- | --- | ---: | ---: | ---: |
| 基准单张，340 × 300 DIP | 第 33～92 秒 | 64.3 | 64.5 | 64.5 |
| 约第 6 秒结束拖动，340 × 300 DIP | 第 39～98 秒 | 65.5 | 65.6 | 88.9 |
| 普通启动，340 × 550 DIP | 第 31～65 秒 | 63.9 | 63.9 | 63.9 |

[基准逐秒记录](results/preview.csv) 包含动态背景和双窗口记录。[普通启动逐秒记录](results/normal.csv) 由外部进程采样，使用空的临时便携数据目录。原 Avalonia NativeAOT 窗口的历史中位数为 341.8 MiB，见[旧版记录](../tests/GlassNote.Perf/README.md)。这是不同功能范围的历史对照，不能将全部差值归因于语言切换。

- 单张 92 秒内收到 5,518 个 WGC 帧，完成 20 次绘制。GPU 检测像素变化仍有成本。
- 4 秒计时器回放触发 255 次代理提交，结束后 WGC 恢复。该计时器与真实鼠标输入不同。
- 两张便签测试检测到 5 次叠加绘制。未对所有遮挡关系做逐像素比对。
- 完整覆盖与部分覆盖场景均连续 9 次测得红通道 11、255 交替。完整覆盖测试在白底文字区域检测到 461 个深色像素。
- 测试文档中文与粗体经 RTF 和 JSON 序列化后回读通过。独立便携模式下，发送 WM_CHAR 后自动保存成功，关闭再启动后仍能读回测试文字。

## 当前限制

管理面板、搜索与回收站、全局热键和托盘、旧版图片与待办块、自适应文字颜色以及原数据库导入已接入。系统 RichEdit 的换行、撤销、段落选取、列表删除和代码背景与原版独立文本块有差异。图片使用最长边 1200 像素的缓存，预览按显示尺寸解码，使用半透明遮罩和圆角，预览外框没有实时玻璃折射，可通过右键查看保存的 PNG。旧版 ID、创建时间及自动启动状态没有逐项迁移。大量图片、多张便签、透明窗口遮挡、跨屏 DPI、HDR、设备丢失恢复及 144 Hz 拖动均未完成等效性验证。
