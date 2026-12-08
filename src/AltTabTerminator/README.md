# AltTabTerminator 实现说明

本目录是「多屏 Alt+Tab 切换器」的**可编译实现**，落地仓库根目录《多屏Alt-Tab切换器UI设计规范.md》（v1.2）中的全部功能。设计规范与效果图仍在仓库根目录，本目录只放代码。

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
| `SwitcherContext.cs` | 程序主体：安装键盘 / 鼠标低级钩子、分发事件、托盘菜单与设置入口、非阻塞激活重试 |
| `MsgWindow.cs` | message-only 隐藏窗口，把钩子事件异步投递到 UI 线程 |
| `PanelHost.cs` | 面板协调器：枚举与 MRU 排序、同应用分组、按模式建 / 复用面板、键盘与鼠标导航、提交切换、打开期间 250ms 重扫实现动态增减 |
| `AltTabPanel.cs` | 面板控件：双主题 16:9 网格卡片、DWM 池化缩略图、选中放大与外发光、悬停关闭按钮、多屏视图按钮、滚动与内容淡入、入场 / 退场动效 |
| `WindowEnumerator.cs` | 枚举顶层窗口并做多重过滤（工具窗、owner 弹窗、UWP 幽灵窗、挂死窗口、启动画面残留），阈值按屏 DPI 归一化 |
| `WindowInfo.cs` | 窗口条目模型；进程友好名按 pid 缓存；最小化窗口的静态截图回退 |
| `Theme.cs` | 亮 / 暗双主题配色与 Acrylic 主题构造 |
| `AppSettings.cs` / `SettingsStore.cs` | 可配置项模型与 JSON 持久化（`%APPDATA%`） |
| `SettingsForm.cs` | 单页设置弹窗（常规 / 外观 / 快捷键 / 多屏），改动即时生效 |
| `HotkeySpec.cs` | 模式切换快捷键的录入、显示与存储 |
| `DisplayInfo.cs` / `DisplayManager.cs` | 显示器枚举、DPI、物理位置排序与屏名（主屏 / 副屏 N / 自定义） |
| `MruTracker.cs` | 最近使用顺序记录（严格 MRU 排序依据） |
| `Native.cs` | 全部 P/Invoke 与常量封装（含虚拟桌面 COM 接口、鼠标钩子、显示器枚举） |
| `app.manifest` | 应用清单（asInvoker、长路径、Win10/11 兼容声明） |

---

## 已实现能力

- **两种模式**：模式一「光标屏聚焦」只列鼠标所在屏的窗口；模式二「全屏全显」每块屏各建一个独立置顶层（占本屏工作区 85%×65%），带屏幕标签，可按物理位置排序并自定义屏名。
- **模式切换**：面板右上角 32×32「多屏视图」按钮（悬停显示 tooltip），或默认 `Alt+``（可在设置中改键）。
- **低级键盘钩子接管 Alt+Tab**：`WH_KEYBOARD_LL` 拦截，`Shift+Alt+Tab` 反向，松开 Alt 提交切换；`Esc` 取消并回到触发前的原窗口。
- **方向键同屏导航**：`Alt+←/→` 前后、`Alt+↑/↓` 上下行，只在本屏卡片序列内移动。
- **16:9 网格卡片**：按窗口数自适应单行 / 两行 / 三行（单卡片基准 240×135 → 200×112 → 160×90 DIP）；超量固定最小尺寸并用滚轮滚动，不做分页；卡片大小三档（紧凑 / 默认 / 宽松）。
- **鼠标跟手**：移入任意卡片即选中；保留弹出瞬间约 8 像素「装弹」阈值，避免首次按 Tab 被合成鼠标移动抢走选中。
- **关闭按钮**：卡片右上角 24×24，悬停卡片淡入，点击关闭对应窗口且面板保持打开。
- **排序与分组**：严格 MRU 排序；同应用超过 6 个或单屏总数超过 20 个时自动折叠为分组（选中项不跳位），也可在设置中强制分组。
- **过滤开关**：是否显示最小化窗口、是否显示其他虚拟桌面窗口（跨桌面卡片带「其他桌面」角标）。
- **动态增减**：面板打开期间每 250ms 重扫，窗口增减时刷新卡片列表并带淡入过渡，选中项按句柄跟随。
- **实时缩略图（池化）**：`DwmRegisterThumbnail` 按窗口句柄池化复用，最小化窗口或注册失败时回退为灰底 + 应用图标占位。
- **动效**：入场 200ms 缩放淡入、退场 150ms 收缩淡出、选中过渡 120ms、悬停反馈 80ms；低配可在设置中关闭。
- **外观**：亮 / 暗 / 跟随系统三态；面板底色不透明 / 半透明 / 亚克力；面板圆角可调。
- **非阻塞激活**：切前台一次不成功时由 UI 线程定时器补拍重试，不做同步 Sleep；目标为高权限窗口且仍失败时，托盘气泡提示一次。
- **提权支持**：托盘菜单提供「以管理员身份重启」，用于切换管理员权限窗口（如进入「显示所有进程」后的任务管理器）。

---

## 与规范的少量落地取舍

- 规范中「悬停只高亮、不改变键盘选中项」一条，本实现按实际使用诉求改为**鼠标悬停即选中**，并保留弹出瞬间的「装弹」例外（规范 v1.2 第 4.2 节已同步补入该例外）。
- 规范第 6 章把高频开关放在托盘菜单，本实现据此把「默认启动模式 / 显示最小化窗口 / 显示其他虚拟桌面窗口 / 打开设置」四项放进托盘，并在托盘额外提供使用说明、提权重启与退出。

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

> 在非 Windows 机器上构建需加 `-p:EnableWindowsTargeting=true`。

发布参数说明：

| 参数 | 作用 |
|------|------|
| `--self-contained true` | 把 .NET 运行时打进 exe，目标机免装运行库，体积较大 |
| `--self-contained false` | 框架依赖，exe 只含应用本体，需目标机预装 .NET 8 桌面运行时 |
| `-p:PublishSingleFile=true` | 合成单个 exe |
| `-p:EnableCompressionInSingleFile=true` | 压缩包内运行时，体积约减半；**仅自包含模式可用**，框架依赖模式下会报 `NETSDK1176` |
| `-p:IncludeNativeLibrariesForSelfExtract=true` | 把原生库一并打进单文件，首次运行解压到临时目录（首启略慢） |

> 完整版与精简版**功能完全一致**，差别只在是否自带运行时。不确定目标机是否装过 .NET 8 时，用完整版。

也可以在 Visual Studio 2022 直接打开 `AltTabTerminator.csproj` 编译运行。

---

## 运行

1. 双击 `AltTabTerminator.exe`（或发布产物），托盘出现图标即已在后台待命。
2. 把鼠标放到目标屏，按住 **Alt 再按 Tab**，弹出的面板只含这块屏的窗口。
3. 松开 **Alt** 切换；`Shift+Alt+Tab` 反向；方向键在本屏内移动；鼠标悬停选中、点击直接切；滚轮滚动；`Esc` 取消。
4. 面板右上角按钮或 `Alt+`` 在「光标屏聚焦 / 全屏全显」间切换。
5. 右键托盘图标：默认启动模式、显示最小化窗口、显示其他虚拟桌面窗口、设置、使用说明、以管理员身份重启、退出。

> 首次运行若被杀毒软件或 SmartScreen 拦截，属未签名程序的正常提示，选择「仍要运行 / 允许」即可。
