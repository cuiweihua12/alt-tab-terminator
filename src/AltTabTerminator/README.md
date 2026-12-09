# AltTabTerminator 实现说明

本目录是「多屏 Alt+Tab 切换器」的**可编译实现**，落地仓库根目录《多屏Alt-Tab切换器UI设计规范.md》中的「光标屏聚焦模式」主线功能。设计规范与效果图仍在仓库根目录，本目录只放代码。

---

## 技术栈

- 语言 / 框架：C# + .NET 8（`net8.0-windows`）+ Windows Forms
- 目标平台：`win-x64` 与 `win-arm64`，Per-Monitor V2 DPI 感知
- 分发形态：可发布为**单文件自包含 exe**，免安装、无需额外运行库
- 权限：`app.manifest` 声明 `asInvoker` 默认普通权限，需要时可在托盘一键提权重启

---

## 源码文件职责

| 文件 | 职责 |
|------|------|
| `Program.cs` | 程序入口，设置 DPI 模式并启动主体 |
| `SwitcherContext.cs` | 程序主体：安装低级键盘钩子、按光标屏筛选窗口、调度面板、非阻塞激活重试 |
| `MsgWindow.cs` | message-only 隐藏窗口，把钩子事件异步投递到 UI 线程 |
| `WindowEnumerator.cs` | 枚举光标所在显示器上、应出现在 Alt+Tab 的顶层窗口，做多重过滤与虚拟桌面过滤 |
| `WindowInfo.cs` | 窗口条目模型；进程友好名按 pid 缓存；最小化窗口的静态截图回退 |
| `ThumbnailPanel.cs` | 缩略图面板：16:9 网格卡片、池化实时缩略图、选中高亮、悬停与点击、滚轮滚动 |
| `Native.cs` | 全部 P/Invoke 与常量封装（含虚拟桌面 COM 接口） |
| `app.manifest` | 应用清单（asInvoker、长路径、Win10/11 兼容声明） |

---

## 已实现能力

- **按光标屏过滤**：按下瞬间以鼠标所在显示器为准，只列该屏窗口；最小化窗口按“还原后应在哪块屏”归位。
- **低级键盘钩子接管 Alt+Tab**：`WH_KEYBOARD_LL` 拦截，Shift+Alt+Tab 反向，Esc 取消，松开 Alt 提交切换。
- **16:9 网格卡片**：按窗口数与工作区自适应行列，卡片最大 240×135 DIP；窗口过多时固定最小可辨认尺寸并用滚轮滚动。
- **窗口筛选**：排除工具窗、owner 弹窗、UWP 幽灵窗（DWM cloaked）、挂死窗口，以及 Electron 应用的启动画面残留（含类名 `splash` 兜底）；过滤阈值按窗口所在屏 DPI 归一化，视为 DIP 常量。
- **虚拟桌面过滤**：默认只显示当前虚拟桌面的窗口，跨桌面窗口不再混入。
- **非阻塞激活**：窗口切前台单次尝试不成功时，由 UI 线程定时器补拍重试，不做同步 Sleep；目标为高权限窗口且仍失败时，托盘气泡提示一次。
- **实时缩略图（池化）**：`DwmRegisterThumbnail` 按窗口句柄持久登记、跨多次弹出复用，缩略图按窗口真实宽高比缩放；仅最小化 / 其他虚拟桌面窗口退回 `PrintWindow` 静态快照（普通窗口不抓，省内存）。
- **性能优化**：Alt 单独按下时**预热**窗口列表（有效期 2500ms），按 Tab 时直接复用；静态快照后台线程池限流预抓（上限 960×640）、面板隐藏即释放缓存；进程名按 pid 缓存。
- **提权支持**：托盘菜单提供“以管理员身份重启”，用于切换管理员权限窗口（如进入“显示所有进程”后的任务管理器）。

---

## 与设计规范相比尚未实现的部分

以下为规范中已设计、当前实现**尚未落地**的内容，均为功能缺口，不属于“不合理项”：

- 卡片右上角**关闭按钮**、选中态 **1.03 缩放 + 亮度提升**（现为边框 + 外发光 + 底色微亮）。
- **亮 / 暗双主题**（面板为实色底；早期试做的毛玻璃/亚克力背景与实时缩略图渲染相冲突，已整体移除）。
- **全屏全显模式**（Alt+反引号切换、每屏独立面板、屏幕标签、跨屏导航）。
- **方向键 / Enter / Ctrl+Alt+Tab 固定 / 模糊搜索**等扩展按键。
- 入场 / 退场 / 模式切换**动效**。
- **设置页**与完整托盘菜单项。
- 严格 MRU 排序（现为 Z 序近似）。

> 规范中「悬停只高亮、不改变键盘选中项」一条，本实现按实际使用诉求改为**鼠标悬停即选中**，并保留弹出瞬间的“装弹”例外（规范 v1.2 第 4.2 节已同步补入该例外）。

---

## 构建

```bash
cd src/AltTabTerminator

# ① 完整版（推荐）：自包含 + 单文件 + 压缩 + 内嵌原生库，目标机免装运行库
#    x64 产物约 66 MB，输出在 bin/Release/net8.0-windows/win-x64/publish/
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true

# ② 精简版：框架依赖 + 单文件，产物约 190 KB，需目标机已装 .NET 8 桌面运行时（x64）
dotnet publish -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true \
  -p:PublishTrimmed=false

# ③ ARM64 完整版：参数与 ① 相同，仅把 RID 换成 win-arm64
dotnet publish -c Release -r win-arm64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true
```

发布参数说明：

| 参数 | 作用 |
|------|------|
| `--self-contained true` | 把 .NET 运行时打进 exe，目标机免装运行库，体积较大 |
| `--self-contained false` | 框架依赖，exe 只含应用本体，需目标机预装 .NET 8 桌面运行时 |
| `-p:PublishSingleFile=true` | 合成单个 exe |
| `-p:EnableCompressionInSingleFile=true` | 压缩包内运行时，体积约减半；**仅自包含模式可用**，框架依赖模式下会报 `NETSDK1176` |
| `-p:IncludeNativeLibrariesForSelfExtract=true` | 把 `D3DCompiler`、`PenImc`、WPF 等原生库一并打进单文件，首次运行解压到临时目录（首启略慢） |

> 完整版与精简版**功能完全一致**，差别只在是否自带运行时。不确定目标机是否装过 .NET 8 时，用完整版。

也可以在 Visual Studio 2022 直接打开 `AltTabTerminator.csproj` 编译运行。

---

## 运行

1. 双击 `AltTabTerminator.exe`（或发布产物），托盘出现图标即已在后台待命。
2. 把鼠标放到目标屏，按住 **Alt 再按 Tab**，弹出的面板只含这块屏的窗口。
3. 松开 **Alt** 切换；`Shift+Alt+Tab` 反向；鼠标悬停选中、点击直接切；滚轮翻页；`Esc` 取消。
4. 右键托盘图标：查看使用说明 / 以管理员身份重启 / 退出。

> 首次运行若被杀毒软件或 SmartScreen 拦截，属未签名程序的正常提示，选择“仍要运行 / 允许”即可。
