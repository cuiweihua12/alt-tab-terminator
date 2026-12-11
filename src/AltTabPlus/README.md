# AltTabPlus 实现说明

本目录是「多屏 Alt+Tab 切换器」的**可编译实现**（当前稳定版，分支 `code/winforms-v2-stable`）。面板默认只列出鼠标所在屏幕的窗口，也可扩大为所有屏幕；界面为实色底 + 双缓冲自绘。

---

## 技术栈

- 语言 / 框架：C# + .NET 8（`net8.0-windows`）+ Windows Forms
- 目标平台：`win-x64` 与 `win-arm64`，Per-Monitor V2 DPI 感知
- 分发形态：可发布为**单文件 exe**；完整版自带运行时免安装，精简版需目标机已装 .NET 8 桌面运行时
- 权限：`app.manifest` 声明 `asInvoker` 普通权限，需要时可在托盘一键提权重启
- 单实例：以命名互斥体限制，重复启动只提示「已在运行」，避免两个实例互抢 Alt+Tab 与窗口类冲突

---

## 源码文件职责

| 文件 | 职责 |
|------|------|
| `Program.cs` | 程序入口：单实例互斥、设置 DPI 模式、未捕获异常写日志、启动主体 |
| `SwitcherContext.cs` | 程序主体：专用线程安装低级键盘钩子、按范围筛选窗口、调度面板、非阻塞激活重试、托盘菜单 |
| `MsgWindow.cs` | message-only 隐藏窗口，把钩子事件异步投递到 UI 线程 |
| `WindowEnumerator.cs` | 枚举应出现在 Alt+Tab 的顶层窗口，做多重过滤与虚拟桌面过滤 |
| `WindowInfo.cs` | 窗口条目模型；进程友好名按 pid 缓存 |
| `ThumbnailPanel.cs` | 缩略图面板：固定三档卡片、16:9 网格、缩略图池化、选中态绘制、悬停与点击、滚轮滚动 |
| `SettingsForm.cs` | 单页设置窗口（外观 / 切换范围 / 快捷键 / 常规 四段） |
| `HotkeySpec.cs` | 快捷键模型：修饰键位掩码 + 主键虚拟键码，默认值与显示文本 |
| `AppSettings.cs` | 设置的读写与持久化（`%AppData%\AltTabPlus\settings.ini`） |
| `StartupTask.cs` | 开机自启：注册 / 删除「登录时触发 + 最高权限运行」的计划任务，并清理旧版注册表自启项 |
| `AppResources.cs` | 从嵌入资源加载应用 / 托盘图标 |
| `Native.cs` | 全部 P/Invoke 与常量封装（含虚拟桌面判断、DWM 缩略图、提权与激活） |
| `app.manifest` | 应用清单（asInvoker、长路径、Win10/11 兼容声明） |
| `app.ico` | 程序图标，嵌入程序集，运行时从内存加载 |

---

## 已实现能力

### 接管与切换

- **低级键盘钩子接管 Alt+Tab**：`WH_KEYBOARD_LL`，钩子跑在专用线程并自建消息循环，回调只做判断 + 投递消息，避免 UI 忙时被系统摘钩。
- **正 / 反向选择**：Alt+Tab 向后、Shift+Alt+Tab 向前；松开 Alt 提交切换。
- **取消**：Esc 关闭面板，回到触发前的窗口，不切换。
- **非阻塞激活**：窗口切前台单次尝试不成功时，由 UI 线程定时器补拍重试（40ms 两拍 + 强制兜底），不做同步 Sleep；目标为高权限窗口且仍失败时，托盘气泡提示一次「以管理员身份重启」。

### 窗口范围

- **跟随鼠标所在屏（默认）**：按下瞬间以鼠标所在显示器为准，只列该屏窗口；最小化窗口按“还原后应在哪块屏”归位。
- **全部屏**：可在设置中默认开启，或在面板打开时按 Alt+` 临时切换。此时复用同一个面板、仍然只在鼠标所在屏居中弹出，只是把窗口集合扩大到所有屏幕。
- **虚拟桌面**：默认只显示当前虚拟桌面；按 Alt+V 或改设置可临时 / 默认包含其他虚拟桌面窗口（跨桌面窗口在卡片上带桌面标识）。
- **排序**：按 Z 序（近似 MRU，最近使用靠前），同应用窗口逐个展示、不折叠。

### 缩略图

- **DWM 实时缩略图**：普通、最小化、其他虚拟桌面（cloaked）三类窗口统一走 `DwmRegisterThumbnail`，与原生 Alt+Tab 同源；仅当 DWM 注册失败时才退回 `PrintWindow` 静态快照 / 图标占位。
- **池化复用**：缩略图按窗口句柄在面板存活期内复用，每次弹出只增量注册新窗口、清理已消失窗口；布局（列数 / 面板尺寸）变化时整体重建，避免挂错卡片。
- **内存控制**：静态快照只对 DWM 不可用的窗口按需后台抓取（线程池限流，上限 960×640），面板隐藏即释放；普通窗口不抓。

### 面板与交互

- **无边框置顶面板**：`WS_EX_NOACTIVATE` + `WS_EX_TOOLWINDOW`（不加 `WS_EX_LAYERED`），不抢焦点、不进任务栏。
- **深 / 浅两套配色**：跟随系统 / 深色 / 浅色三选一；面板为实色底 + 双缓冲自绘，滚动与切换不闪屏。
- **卡片内容**：缩略区 + 底部信息栏（应用图标 + 窗口标题 + 可选应用名副标题）；可选 1..9 序号角标。
- **选中态**：内发光 + 亮色内描边 + 顶部高亮条，全部画在卡片内部。
- **鼠标**：移入卡片即选中（含弹出瞬间约 8 DIP 的“装弹”保护，防止合成鼠标移动抢走键盘选中），点击直接切换，滚轮滚动。
- **键盘**：Alt+1~9 直选；Alt+方向键按行 / 列移动、PageUp / PageDown 翻页、Home / End 到首 / 尾；面板自动把选中项滚进视野。
- **关闭窗口**：卡片右上角有 × 按钮，点击即关闭该窗口；也可按 Alt+W 关闭当前选中窗口。两种方式都向目标发 WM_CLOSE（等效点它自己的关闭按钮），关掉后卡片即时移除、面板按原基准重排，列表清空即退出面板。
- **快捷键可自定义**：修饰键与各动作键（切换 / 关闭 / 显示范围 / 虚拟桌面范围）都可在设置页录入，默认值保持 Alt+Tab / Alt+W / Alt+` / Alt+V。

### 其它

- **设置页**：外观（卡片大小 / 配色主题 / 序号角标 / 应用名副标题）、切换范围（默认全部屏 / 显示其他虚拟桌面）、快捷键（四个动作的按键录制）、常规（开机自启）四段，含「确定 / 应用 / 取消」，左下角另有「恢复默认」按钮，经确认后一键恢复全部默认值并立即生效。
- **托盘菜单**：设置… / 使用说明 / 以管理员身份重启（或提示已是管理员）/ 退出；双击托盘图标打开设置。
- **开机自启**：注册「用户登录时触发 + 使用最高权限运行」的计划任务（任务名 `AltTabPlus`），开机即由系统以管理员权限静默启动，切任务管理器等高权限窗口无需再手动提权；开启 / 关闭时需要一次管理员授权（弹一次 UAC），之后每次开机不再确认。
- **日志**：未捕获异常与诊断信息写入 `%TEMP%\AltTabPlus.log`。

---

## 构建

```bash
cd src/AltTabPlus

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
| `-p:IncludeNativeLibrariesForSelfExtract=true` | 把原生库一并打进单文件，首次运行解压到临时目录（首启略慢） |

> 完整版与精简版**功能完全一致**，差别只在是否自带运行时。不确定目标机是否装过 .NET 8 时，用完整版。

也可以在 Visual Studio 2022 直接打开 `AltTabPlus.csproj` 编译运行。

---

## 运行

1. 双击 `AltTabPlus.exe`（或发布产物），托盘出现图标即已在后台待命。
2. 把鼠标放到目标屏，按住 **Alt 再按 Tab**，弹出的面板默认只含这块屏的窗口。
3. 松开 **Alt** 切换；`Shift+Alt+Tab` 反向；鼠标悬停选中、点击直接切；滚轮翻页；`Esc` 取消。
4. 面板打开时还可：`Alt+1~9` 直选、`Alt+方向键 / PageUp / PageDown` 移动选择、`Alt+` ` 切换「当前屏 / 全部屏」、`Alt+V` 切换是否包含其他虚拟桌面窗口。
5. 关闭窗口：点卡片右上角 ×，或按 `Alt+W` 关闭当前选中窗口（关的是该窗口自身；有未保存内容则由它弹确认框）。
6. 右键托盘图标：设置… / 使用说明 / 以管理员身份重启 / 退出；双击托盘图标直接打开设置。

> 首次运行若被杀毒软件或 SmartScreen 拦截，属未签名程序的正常提示，选择“仍要运行 / 允许”即可。
