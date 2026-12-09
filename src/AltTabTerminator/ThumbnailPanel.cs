using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>面板配色：深色 / 浅色两套。</summary>
    internal sealed class Palette
    {
        public Color PanelBack;
        public Color PanelBorder;
        public Color HeaderText;
        public Color HeaderHint;
        public Color CardBack;
        public Color CardBorder;
        public Color SelCardBack;
        public Color SelBorder;
        public Color Glow;
        public Color TextColor;
        public Color SubTextColor;
        public Color BadgeBack;
        public Color BadgeText;
        public Color SelBadgeBack;
        public Color ThumbBack;
        public Color ThumbBorder;
        public Color MinimizedTag;

        public static Palette Dark()
        {
            return new Palette
            {
                PanelBack = Color.FromArgb(31, 31, 31),
                PanelBorder = Color.FromArgb(88, 88, 88),
                HeaderText = Color.FromArgb(255, 255, 255),
                HeaderHint = Color.FromArgb(168, 168, 168),
                CardBack = Color.FromArgb(45, 45, 45),
                CardBorder = Color.FromArgb(96, 96, 96),
                SelCardBack = Color.FromArgb(36, 96, 138),
                SelBorder = Color.FromArgb(126, 216, 255),
                Glow = Color.FromArgb(255, 120, 205, 255),
                TextColor = Color.FromArgb(255, 255, 255),
                SubTextColor = Color.FromArgb(178, 178, 178),
                BadgeBack = Color.FromArgb(64, 64, 64),
                BadgeText = Color.FromArgb(224, 224, 224),
                SelBadgeBack = Color.FromArgb(76, 194, 255),
                ThumbBack = Color.FromArgb(20, 20, 20),
                ThumbBorder = Color.FromArgb(72, 72, 72),
                MinimizedTag = Color.FromArgb(190, 190, 190)
            };
        }

        public static Palette Light()
        {
            return new Palette
            {
                PanelBack = Color.FromArgb(243, 244, 246),
                PanelBorder = Color.FromArgb(176, 182, 190),
                HeaderText = Color.FromArgb(32, 34, 38),
                HeaderHint = Color.FromArgb(110, 114, 120),
                CardBack = Color.FromArgb(255, 255, 255),
                CardBorder = Color.FromArgb(178, 184, 192),
                SelCardBack = Color.FromArgb(214, 240, 255),
                SelBorder = Color.FromArgb(0, 120, 215),
                Glow = Color.FromArgb(255, 0, 130, 220),
                TextColor = Color.FromArgb(28, 30, 34),
                SubTextColor = Color.FromArgb(110, 114, 120),
                BadgeBack = Color.FromArgb(226, 229, 234),
                BadgeText = Color.FromArgb(70, 74, 80),
                SelBadgeBack = Color.FromArgb(0, 120, 215),
                ThumbBack = Color.FromArgb(225, 227, 231),
                ThumbBorder = Color.FromArgb(206, 209, 214),
                MinimizedTag = Color.FromArgb(110, 114, 120)
            };
        }
    }

    /// <summary>
    /// 切换面板：圆角卡片，固定尺寸按 16:9 网格排列，窗口多了换行、行吸附滚动；无标题栏。
    /// 卡片底部显示图标+标题(+应用名副标题)，左上角可显示 1..9 序号角标。
    /// 缩略图用 DWM 实时缩略图、最小化窗口用静态快照回退。所有尺寸按目标显示器 DPI 缩放。
    /// 这是 v2 稳定面板的增量美化版：保留缩略图池化、悬停装弹、滚轮滚动等经过验证的机制。
    /// </summary>
    internal sealed class ThumbnailPanel : Form
    {
        // ---- 布局基准（单位 DIP，96 DPI）----
        private const int BasePad = 22;
        private const int BaseGap = 14;
        private const int ScrollBarW = 10;       // 右侧细滚动条宽度(DIP)
        private const int MinCardW = 140;
        private const int BasePanelMaxW = 2000;
        private const int IconSize = 16;
        private const int RadiusPanel = 10;
        private const int RadiusCard = 8;

        // 三档卡片尺寸对应的基准最大宽度
        private static int CardBaseWidth(CardSizePreset p)
        {
            switch (p)
            {
                case CardSizePreset.Compact: return 268;
                case CardSizePreset.Large: return 520;
                default: return 392;
            }
        }

        private Palette _pal = Palette.Dark();
        private AppSettings _cfg;
        private bool _allMonitors;
        private bool _acrylic = true;

        // 亚克力 / 双缓冲的实际应用状态：避免每次弹出都重复 SetStyle + EnableAcrylic + 整窗重绘。
        private bool? _styleGlass;
        private string _appliedBackdrop;

        // 亚克力 tint 基色（不含 Alpha）。Alpha 由设置里的“面板背景不透明度”换算：
        // 越小越透。默认 40%（约 102/255），比旧的 59% 明显更透。
        private static readonly Color AcrylicBaseLight = Color.FromArgb(255, 244, 245, 247);
        private static readonly Color AcrylicBaseDark = Color.FromArgb(255, 32, 32, 34);

        private List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel;

        // 悬停装弹（沿用 v2）：弹出瞬间合成鼠标移动不能抢走键盘选择
        private const int HoverArmDIP = 8;
        private bool _hoverArmed;
        private Point _anchorMouse;

        private float _scale = 1f;
        private int _padX, _padY, _gap;
        private int _cardW, _cardH, _infoStripH, _rowStep;
        private int _cols = 1, _rows = 1;
        private int _panelW, _panelH;
        private int _contentH, _viewH;
        private int _scroll;
        private int _maxScroll;

        // ---- 缩略图层冻结（根治滚动/切换错位）----
        // DWM 实时缩略图是独立合成层：DwmUpdateThumbnailProperties 立即生效，而 GDI 卡片层
        // 重绘是异步的，两者不可能“同帧提交”，滚动时必然出现“卡片框已移、缩略图未移”的错位。
        // 做法：滚动/选择变化期间先隐藏全部实时缩略图，GDI 层用静态快照渲染（单层，天然同步）；
        // 滚动停止 ThumbFreezeMs 后再一次性把实时缩略图定位到位。
        private const int ThumbFreezeMs = 220;
        private System.Windows.Forms.Timer _freezeTimer;
        private bool _thumbFrozen;

        // 静态快照后台预抓（滚动冻结期间顶替实时缩略图）。限流并发，避免弹出瞬间 CPU 飙高。
        private static readonly System.Threading.SemaphoreSlim _prefetchGate
            = new System.Threading.SemaphoreSlim(2, 2);
        private readonly HashSet<IntPtr> _prefetching = new HashSet<IntPtr>();

        private readonly Dictionary<IntPtr, IntPtr> _thumbs = new Dictionary<IntPtr, IntPtr>();
        private readonly Dictionary<IntPtr, Bitmap> _captures = new Dictionary<IntPtr, Bitmap>();
        private readonly Dictionary<IntPtr, Bitmap> _icons = new Dictionary<IntPtr, Bitmap>();

        private readonly Font _titleFont;
        private readonly Font _titleFontBold;
        private readonly Font _subFont;
        private readonly Font _badgeFont;

        public event Action<IntPtr> RowActivated;

        /// <summary>当前网格列数（供键盘按行/按页导航）。</summary>
        public int Cols { get { return _cols < 1 ? 1 : _cols; } }

        /// <summary>视口内可见的完整行数（供键盘按页导航）。</summary>
        public int VisibleRows
        {
            get
            {
                if (_rowStep <= 0) return 1;
                int r = _viewH / _rowStep;
                return r < 1 ? 1 : r;
            }
        }

        public ThumbnailPanel()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.ResizeRedraw, true);

            _titleFont = new Font(PickFamily(), 10.5f, FontStyle.Regular, GraphicsUnit.Point);
            _titleFontBold = new Font(PickFamily(), 10.5f, FontStyle.Bold, GraphicsUnit.Point);
            _subFont = new Font(PickFamily(), 8.25f, FontStyle.Regular, GraphicsUnit.Point);
            _badgeFont = new Font(PickFamily(), 8.5f, FontStyle.Bold, GraphicsUnit.Point);
        }

        private static string PickFamily()
        {
            foreach (var name in new[] { "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI", "Microsoft YaHei UI" })
            {
                try
                {
                    using (var f = new FontFamily(name))
                    {
                        if (f != null) return name;
                    }
                }
                catch { }
            }
            return "Arial";
        }

        private int S(int v) { return (int)Math.Round(v * _scale); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;   // 注意：绝不加 WS_EX_LAYERED，否则实时缩略图消失
                return cp;
            }
        }

        private Color GlassTint()
        {
            Color baseColor = (_cfg != null && _cfg.ResolveDark()) ? AcrylicBaseDark : AcrylicBaseLight;
            int percent = _cfg != null ? _cfg.GlassOpacityPercent : 30;
            if (percent < 0) percent = 0;
            if (percent > 90) percent = 90;
            int alpha = (int)Math.Round(percent * 255.0 / 100.0);
            return Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);
        }

        /// <summary>
        /// 内容网格视口的半透底色（亚克力模式）。取一个较低 alpha 的同色：
        /// 既能在滚动重绘时盖住旧卡片残影，又仍能从缝隙透出模糊桌面，做到“透而不穿”。
        /// </summary>
        private Color GlassContentTint()
        {
            Color baseColor = (_cfg != null && _cfg.ResolveDark()) ? AcrylicBaseDark : AcrylicBaseLight;
            // 固定约 34% 浓度：足以擦残影，又明显比卡片（不透明白）通透。
            const int a = 86;
            return Color.FromArgb(a, baseColor.R, baseColor.G, baseColor.B);
        }

        /// <summary>
        /// 在实色底与亚克力底之间切换。亚克力要求：关闭双缓冲、拦截 WM_ERASEBKGND、
        /// OnPaint 不铺不透明底；窗口保持非分层，DWM 实时缩略图才正常。
        /// </summary>
        private void ApplyBackdropMode()
        {
            bool glass = _acrylic;
            if (_styleGlass != glass)
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, !glass);
                try { UpdateStyles(); } catch { }
                _styleGlass = glass;
            }

            if (!IsHandleCreated) { _appliedBackdrop = null; return; }

            // 状态未变则不重复应用：每次弹出都 EnableAcrylic + 整窗重绘是“弹出变慢”的主因之一。
            string key = glass ? ("A" + GlassTint().ToArgb().ToString()) : "S";
            if (key == _appliedBackdrop) return;

            if (glass)
            {
                if (Native.EnableAcrylic(Handle, GlassTint()))
                {
                    Native.TrySetSystemRoundCorner(Handle);
                }
                else
                {
                    // 系统不支持亚克力：回退实色底，保证面板仍可读
                    _acrylic = false;
                    if (_styleGlass != false)
                    {
                        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
                        try { UpdateStyles(); } catch { }
                        _styleGlass = false;
                    }
                    Native.DisableAcrylic(Handle);
                }
            }
            else
            {
                Native.DisableAcrylic(Handle);
            }
            _appliedBackdrop = _acrylic ? ("A" + GlassTint().ToArgb().ToString()) : "S";
        }

        /// <summary>
        /// 亚克力模式失效整窗（含玻璃脏区）。刻意不用 RDW_UPDATENOW：
        /// 同步整窗重绘会在切换/滚动时闪屏，异步失效交给消息泵合并更稳、也更快。
        /// </summary>
        private void RefreshGlass()
        {
            if (IsHandleCreated && _acrylic)
                Native.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                    Native.RDW_INVALIDATE | Native.RDW_ERASE);
            else
                Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            // 亚克力模式不让系统用 BackColor 抹底（一抹就变成不透明，毛玻璃失效）
            if (_acrylic && m.Msg == Native.WM_ERASEBKGND)
            {
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        // ==================== 对外接口 ====================

        public void Configure(AppSettings cfg, bool allMonitors)
        {
            _cfg = cfg;
            _allMonitors = allMonitors;
            _pal = (cfg != null && cfg.ResolveDark()) ? Palette.Dark() : Palette.Light();
            BackColor = _pal.PanelBack;
            _acrylic = cfg == null || cfg.UseAcrylic;
            ApplyBackdropMode();
        }

        /// <summary>
        /// 显示面板。scopeMonitor=IntPtr.Zero 表示全部屏（以虚拟主屏工作区为定位基准）。
        /// </summary>
        public void ShowList(List<WindowInfo> items, int sel, Rectangle anchorWork, IntPtr scopeMonitor, bool allMonitors)
        {
            _allMonitors = allMonitors;
            _items = new List<WindowInfo>(items);
            _sel = sel;

            _scale = scopeMonitor != IntPtr.Zero
                ? Native.GetMonitorScale(scopeMonitor)
                : GetScaleAtPoint(new Point(anchorWork.Left + anchorWork.Width / 2, anchorWork.Top + anchorWork.Height / 2));
            if (_scale <= 0.01f) _scale = 1f;

            IntPtr h = Handle;

            // 句柄此时已建出：按当前设置应用 / 关闭亚克力（Configure 时句柄可能还没创建）
            ApplyBackdropMode();

            bool layoutChanged = ComputeLayout(anchorWork, _items.Count);
            // 列数 / 是否可滚动 / 面板尺寸变化（如 Alt+V 增减窗口导致换行）时，
            // 旧的 DWM 缩略图句柄不能按新列复用，整体释放后按新布局重建，避免挂错卡片、黑块。
            if (layoutChanged) ResetThumbnailLayout();
            PruneCaches();

            ClientSize = new Size(_panelW, _panelH);
            ApplyRoundRegion();

            int x = anchorWork.Left + (anchorWork.Width - _panelW) / 2;
            int y = anchorWork.Top + (anchorWork.Height - _panelH) / 2;
            Location = new Point(x, y);

            _thumbFrozen = false;
            if (_freezeTimer != null) _freezeTimer.Stop();
            UpdateThumbnails();

            _hoverArmed = false;
            _anchorMouse = Cursor.Position;

            Invalidate();
            if (!Visible) Show();

            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

            // 亚克力在窗口可见后才稳定；状态未变时内部直接返回，不再每次弹出重复应用。
            ApplyBackdropMode();

            // 一次性异步失效整窗，取代原先两次同步整窗重绘（RDW_UPDATENOW），显著缩短弹出耗时。
            RefreshGlass();

            // 后台预抓静态快照：滚动冻结期间用快照顶替实时缩略图，保证滚动单层、不错位、不闪。
            for (int i = 0; i < _items.Count; i++) QueuePrefetch(_items[i].Hwnd);
        }

        private static float GetScaleAtPoint(Point p)
        {
            var pt = new Native.POINT { X = p.X, Y = p.Y };
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            float s = Native.GetMonitorScale(mon);
            return s <= 0.01f ? 1f : s;
        }

        /// <summary>
        /// 只失效单张卡片自身矩形，用于选中变化时局部重绘，避免整窗闪屏。
        /// 关键：亚克力模式下面板缝隙不会被重绘，卡片的所有绘制（填充/描边/发光/角标）
        /// 都必须严格落在 CardRect 内；一旦画到卡片外，那块像素永远擦不掉，
        /// 就表现为“鼠标划过 / Tab 切过后描边一直留在原地”。所以这里绝不外扩。
        /// </summary>
        private void InvalidateCard(int i)
        {
            if (i < 0 || i >= _items.Count) return;
            var r = CardRect(i);
            if (r.IsEmpty) return;
            Invalidate(r);
        }

        /// <summary>
        /// 只失效“内容视口”并异步重绘：卡片绘制已裁剪到视口，视口外不承载任何卡片像素，
        /// 无需重绘整窗；也刻意不走 RDW_UPDATENOW（同步整窗重绘会造成切换/滚动闪屏）。
        /// </summary>
        private void InvalidateView()
        {
            if (!IsHandleCreated || ClientSize.Width <= 0) return;
            Invalidate(new Rectangle(0, ContentTop, ClientSize.Width, Math.Max(1, _viewH)));
        }

        /// <summary>
        /// 冻结实时缩略图层：隐藏全部 DWM 缩略图并起一个一次性计时（ThumbFreezeMs）。
        /// 冻结期间 GDI 卡片层用静态快照渲染，滚动/切换过程中只有一层在动，天然同步、不错位。
        /// </summary>
        private void FreezeThumbnails()
        {
            HideAllThumbnails();
            _thumbFrozen = true;
            if (_freezeTimer == null)
            {
                _freezeTimer = new System.Windows.Forms.Timer();
                _freezeTimer.Interval = ThumbFreezeMs;
                _freezeTimer.Tick += OnFreezeTick;
            }
            _freezeTimer.Stop();
            _freezeTimer.Start();
        }

        private void OnFreezeTick(object sender, EventArgs e)
        {
            if (_freezeTimer != null) _freezeTimer.Stop();
            _thumbFrozen = false;
            if (!Visible || !IsHandleCreated) return;
            // 滚动已停止：把实时缩略图一次性定位到最终位置并显示，接替静态快照。
            UpdateThumbnails();
        }

        private void HideAllThumbnails()
        {
            foreach (var kv in _thumbs)
            {
                try
                {
                    var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                    props.dwFlags = Native.DWM_TNP_VISIBLE;
                    props.fVisible = false;
                    Native.DwmUpdateThumbnailProperties(kv.Value, ref props);
                }
                catch { }
            }
        }

        /// <summary>
        /// 后台预抓某窗口的静态快照（滚动冻结期间顶替实时缩略图）。限流并发、按句柄去重，
        /// 抓完回到 UI 线程缓存并只失效对应那张卡片；抓不到就跳过，绝不阻塞 UI。
        /// </summary>
        private void QueuePrefetch(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            if (_captures.ContainsKey(hwnd)) return;
            if (_prefetching.Contains(hwnd)) return;
            _prefetching.Add(hwnd);

            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                Bitmap bmp = null;
                try
                {
                    _prefetchGate.Wait();
                    try
                    {
                        if (Native.IsWindow(hwnd)) bmp = WindowInfo.CaptureBitmap(hwnd, 960, 640);
                    }
                    finally { _prefetchGate.Release(); }
                }
                catch { bmp = null; }

                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _prefetching.Remove(hwnd);
                        if (bmp == null) return;
                        if (!IsHandleCreated || !Native.IsWindow(hwnd) || _captures.ContainsKey(hwnd))
                        {
                            bmp.Dispose();
                            return;
                        }
                        _captures[hwnd] = bmp;
                        for (int k = 0; k < _items.Count; k++)
                        {
                            if (_items[k].Hwnd == hwnd) { InvalidateCard(k); break; }
                        }
                    }));
                }
                catch { if (bmp != null) bmp.Dispose(); }
            });
        }

        public void SelectIndex(int idx)
        {
            int old = _sel;
            _sel = idx;
            if (EnsureVisible(idx))
            {
                // 滚动发生：冻结实时缩略图层，GDI 层用静态快照滚动，停止后再一次性定位实时缩略图。
                // “两层同帧提交”在 Win32 下不可能实现（DWM 立即、GDI 异步），冻结才是根治。
                FreezeThumbnails();
                InvalidateView();
            }
            else
            {
                // 仅选中变化：只失效新旧两张卡片。不调用 Update()——同步重绘在单缓冲下会闪。
                InvalidateCard(old);
                InvalidateCard(idx);
            }
        }

        public void HidePanel()
        {
            _thumbFrozen = false;
            if (_freezeTimer != null) _freezeTimer.Stop();
            if (Visible) Hide();
        }

        // ==================== 布局 ====================

        // 返回 true 表示影响卡片网格排列的关键结构发生了变化（需要重建缩略图）。
        private bool ComputeLayout(Rectangle work, int n)
        {
            int oldCols = _cols;
            bool oldScrollable = _maxScroll > 0;
            int oldPW = _panelW, oldPH = _panelH;

            n = Math.Max(1, n);
            _padX = S(BasePad);
            _padY = S(BasePad);
            _gap = S(BaseGap);

            var preset = _cfg != null ? _cfg.CardSize : CardSizePreset.Normal;
            int baseCardW = CardBaseWidth(preset);
            // 有副标题时信息栏加高
            bool sub = _cfg == null || _cfg.ShowAppSubtitle;
            int infoDip = sub ? 46 : 30;
            _infoStripH = S(infoDip);

            // 固定卡片尺寸：不再随窗口数量缩小，多了就换行
            _cardW = S(baseCardW);
            _cardH = _cardW * 9 / 16;
            _rowStep = _cardH + _gap;

            // 面板上限
            int maxW = Math.Min(S(BasePanelMaxW), (int)Math.Round(work.Width * 0.94));
            maxW = Math.Max(maxW, S(400));
            int maxH = Math.Max(S(220), (int)Math.Round(work.Height * 0.82));

            // 可用内容宽（先按无滚动条估算，列数定下来后若超出高度再为滚动条让位）
            int availW = Math.Max(S(200), maxW - _padX * 2);
            int availH = Math.Max(S(120), maxH - _padY * 2);

            _cols = Math.Max(1, (availW + _gap) / (_cardW + _gap));
            _rows = (n + _cols - 1) / _cols;
            _contentH = _rows * _cardH + (_rows - 1) * _gap;

            int sbW = S(ScrollBarW);
            if (_contentH > availH)
            {
                // 需要滚动：右侧让出滚动条，重新算列数
                int availW2 = Math.Max(S(200), maxW - _padX * 2 - sbW);
                int cols2 = Math.Max(1, (availW2 + _gap) / (_cardW + _gap));
                if (cols2 != _cols)
                {
                    _cols = cols2;
                    _rows = (n + _cols - 1) / _cols;
                    _contentH = _rows * _cardH + (_rows - 1) * _gap;
                }
            }

            int gridW = _cols * _cardW + (_cols - 1) * _gap;
            _viewH = Math.Min(_contentH, availH);

            _panelW = Math.Min(maxW, Math.Max(S(360), gridW + _padX * 2 + (_contentH > availH ? sbW : 0)));
            _panelH = Math.Min(maxH, Math.Max(S(180), _viewH + _padY * 2));
            _maxScroll = Math.Max(0, _contentH - _viewH);
            _scroll = 0;

            bool scrollable = _maxScroll > 0;
            return _cols != oldCols || scrollable != oldScrollable
                || _panelW != oldPW || _panelH != oldPH;
        }

        /// <summary>
        /// 布局结构变化时调用：释放全部 DWM 实时缩略图（下一帧按新卡片位置重新注册）。
        /// 静态快照与面板布局无关，保留复用，避免 Alt+V 之后滚动时无快照可用。
        /// 图标缓存同理保留。
        /// </summary>
        private void ResetThumbnailLayout()
        {
            ReleaseAllThumbnails();
        }

        private int ContentTop { get { return _padY; } }

        private Rectangle CardRect(int i)
        {
            if (_cardW <= 0 || _cardH <= 0) return Rectangle.Empty;
            int r = i / _cols, c = i % _cols;
            // 所有行共用“完整 _cols 列”的网格宽作为居中基准，最后一行不满列时保持左对齐，
            // 不再按“本行实际张数”单独居中——否则滚到底时最后一行与上面的行错开，
            // 视觉上正是“滚动到底部就乱了”。
            int rowW = _cols * _cardW + (_cols - 1) * _gap;
            int centerW = _maxScroll > 0 ? ClientSize.Width - S(ScrollBarW) : ClientSize.Width;
            int x0 = (centerW - rowW) / 2;
            if (x0 < _padX) x0 = _padX;
            int x = x0 + c * (_cardW + _gap);
            int y = ContentTop + r * (_cardH + _gap) - _scroll;
            return new Rectangle(x, y, _cardW, _cardH);
        }

        private Rectangle CardThumbRect(int i)
        {
            var card = CardRect(i);
            int inset = S(3);
            return new Rectangle(card.X + inset, card.Y + inset,
                Math.Max(1, card.Width - inset * 2),
                Math.Max(1, card.Height - _infoStripH - inset * 2));
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _items.Count; i++)
                if (CardRect(i).Contains(p)) return i;
            return -1;
        }

        private bool EnsureVisible(int idx)
        {
            if (_maxScroll <= 0 || _cardW <= 0 || _rowStep <= 0) return false;
            int r = idx / _cols;
            int old = _scroll;
            int top = r * _rowStep;
            int bottom = top + _cardH;
            if (top < _scroll)
                _scroll = Math.Max(0, top);
            else if (bottom > _scroll + _viewH)
                _scroll = bottom - _viewH;
            // 自由滚动，不做“行吸附取整”：否则当 maxScroll 不是 rowStep 整数倍时
            // 会被取整回退，最后一行的下半截永远滚不出来（表现为“最下边滚动不了”）。
            if (_scroll < 0) _scroll = 0;
            if (_scroll > _maxScroll) _scroll = _maxScroll;
            return _scroll != old;
        }

        private void ApplyRoundRegion()
        {
            if (_acrylic)
            {
                // 亚克力：圆角交给 DWM（Win11），不用 GDI 区域裁掉玻璃边
                var old = Region;
                Region = null;
                if (old != null) old.Dispose();
                Native.TrySetSystemRoundCorner(Handle);
                return;
            }
            try
            {
                using (var path = RoundedRect(new Rectangle(0, 0, Width, Height), S(RadiusPanel)))
                {
                    var old = Region;
                    Region = new System.Drawing.Region(path);
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            if (d <= 0 || r.Width <= 0 || r.Height <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ==================== 缩略图池（沿用 v2） ====================

        private void PruneCaches()
        {
            var alive = new HashSet<IntPtr>();
            for (int i = 0; i < _items.Count; i++) alive.Add(_items[i].Hwnd);

            var dead = new List<IntPtr>();
            foreach (var kv in _thumbs) if (!alive.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var k in dead) { try { Native.DwmUnregisterThumbnail(_thumbs[k]); } catch { } _thumbs.Remove(k); }

            var deadCap = new List<IntPtr>();
            foreach (var k in _captures.Keys) if (!alive.Contains(k)) deadCap.Add(k);
            foreach (var k in deadCap) { var b = _captures[k]; _captures.Remove(k); if (b != null) b.Dispose(); }

            var deadIcon = new List<IntPtr>();
            foreach (var k in _icons.Keys) if (!alive.Contains(k)) deadIcon.Add(k);
            foreach (var k in deadIcon) { var b = _icons[k]; _icons.Remove(k); if (b != null) b.Dispose(); }
        }

        private void UpdateThumbnails()
        {
            // 冻结期间不触碰实时缩略图层：统一由 OnFreezeTick 解冻后一次性定位，避免滚动中反复跳动。
            if (_thumbFrozen) return;
            Rectangle view = new Rectangle(0, ContentTop, ClientSize.Width, _viewH);
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                Rectangle cell = CardThumbRect(i);
                Rectangle tr = FitTarget(it, cell);
                // 只有“完整落在内容视口内”的卡片才显示 DWM 实时缩略图。DWM 缩略图是独立
                // 合成层，不受 GDI 裁剪约束；卡片若只露出一部分，其缩略图会画到视口外的
                // 边距上并永久残留（滚动时“漂浮”）。故部分越界宁可不显示，由 GDI 侧兜底。
                bool inView = view.Contains(cell);
                if (!inView && cell.Height > view.Height) inView = cell.IntersectsWith(view);

                // 最小化窗口、其他虚拟桌面(cloaked)窗口都没有可用的 DWM 实时合成表面：
                // cloaked 窗口的实时缩略图会被渲染成纯黑（表现为“多出两个空白选项框”），
                // 统一注销实时缩略图、改走静态捕获；抓不到时 DrawCard 画文字占位。
                if (it.IsMinimized || it.IsOtherDesktop)
                {
                    IntPtr oldThumb;
                    if (_thumbs.TryGetValue(it.Hwnd, out oldThumb))
                    {
                        try { Native.DwmUnregisterThumbnail(oldThumb); } catch { }
                        _thumbs.Remove(it.Hwnd);
                    }
                    // 不再在 UI 线程同步 PrintWindow（那会拖慢弹出）：交给后台预抓，抓到再局部失效。
                    QueuePrefetch(it.Hwnd);
                    continue;
                }

                IntPtr thumb;
                if (!_thumbs.TryGetValue(it.Hwnd, out thumb))
                {
                    int hr = Native.DwmRegisterThumbnail(Handle, it.Hwnd, out thumb);
                    if (hr == 0 && thumb != IntPtr.Zero)
                    {
                        _thumbs[it.Hwnd] = thumb;
                        Bitmap old;
                        if (_captures.TryGetValue(it.Hwnd, out old)) { _captures.Remove(it.Hwnd); if (old != null) old.Dispose(); }
                    }
                    else
                    {
                        thumb = IntPtr.Zero;
                        QueuePrefetch(it.Hwnd);
                    }
                }

                if (thumb != IntPtr.Zero)
                {
                    var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                    props.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY;
                    props.rcDestination = Native.ToRECT(tr);
                    props.opacity = 255;
                    props.fVisible = inView;   // 滚出视口的实时缩略图必须隐藏，否则停留在旧位置形成黑块
                    Native.DwmUpdateThumbnailProperties(thumb, ref props);
                }
            }
        }

        private void ReleaseAllThumbnails()
        {
            foreach (var kv in _thumbs) { try { Native.DwmUnregisterThumbnail(kv.Value); } catch { } }
            _thumbs.Clear();
        }

        private static Rectangle FitTarget(WindowInfo it, Rectangle cell)
        {
            double sw = it.Rect.Width, sh = it.Rect.Height;
            if (sw <= 0 || sh <= 0) return cell;
            double scale = Math.Min(cell.Width / sw, cell.Height / sh);
            int w = Math.Max(1, (int)(sw * scale));
            int h = Math.Max(1, (int)(sh * scale));
            return new Rectangle(cell.X + (cell.Width - w) / 2, cell.Y + (cell.Height - h) / 2, w, h);
        }

        // ==================== 绘制 ====================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // 内容视口：整块面板里唯一允许承载卡片像素的区域。
            var view = new Rectangle(0, ContentTop, ClientSize.Width, Math.Max(1, _viewH));

            // 非亚克力：铺整块不透明面板底。
            // 亚克力：外边框距保持纯玻璃（透出桌面）；内容视口铺一层半透同色底，
            // 用于覆盖滚动/重绘时视口内的旧卡片像素。卡片本体仍是不透明白底。
            if (!_acrylic)
            {
                using (var b = new SolidBrush(_pal.PanelBack))
                    g.FillRectangle(b, ClientRectangle);
            }
            else if (_items.Count > 0)
            {
                using (var b = new SolidBrush(GlassContentTint()))
                    g.FillRectangle(b, view);
            }

            // 关键：卡片绘制严格裁剪到内容视口。亚克力模式视口外的上下边距不重绘，
            // 一旦卡片越界画到那里就永久残留，表现为“滚到底时上一行糊在面板边缘”。
            var clipState = g.Save();
            g.SetClip(view, CombineMode.Intersect);
            for (int i = 0; i < _items.Count; i++)
                DrawCard(g, i);
            g.Restore(clipState);

            DrawScrollBar(g);

            using (var pen = new Pen(_pal.PanelBorder))
            using (var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), S(RadiusPanel)))
                g.DrawPath(pen, path);
        }

        private void DrawScrollBar(Graphics g)
        {
            if (_maxScroll <= 0) return;
            int trackX = ClientSize.Width - _padX + S(6);
            int trackW = S(ScrollBarW) - S(4);
            if (trackW < S(3)) trackW = S(3);
            var track = new Rectangle(trackX, _padY, trackW, _viewH);

            using (var path = RoundedRect(track, trackW / 2))
            using (var b = new SolidBrush(Color.FromArgb(48, _pal.TextColor)))
                g.FillPath(b, path);

            int total = _contentH;
            int thumbH = Math.Max(S(24), _viewH * _viewH / total);
            int thumbY = _padY + (_viewH - thumbH) * _scroll / Math.Max(1, _maxScroll);
            var thumb = new Rectangle(trackX, thumbY, trackW, thumbH);
            using (var path = RoundedRect(thumb, trackW / 2))
            using (var b = new SolidBrush(Color.FromArgb(120, _pal.TextColor)))
                g.FillPath(b, path);
        }

        private void DrawCard(Graphics g, int i)
        {
            var it = _items[i];
            var card = CardRect(i);
            if (card.Bottom < ContentTop - 10 || card.Top > ClientSize.Height) return;

            bool sel = (i == _sel);

            // 卡片的一切绘制都严格限制在 card 矩形内：亚克力模式下面板缝隙不会被重绘，
            // 任何越界像素都会变成“选中描边贴在原地不消失”的残影。
            using (var path = RoundedRect(card, S(RadiusCard)))
            {
                using (var b = new SolidBrush(sel ? _pal.SelCardBack : _pal.CardBack))
                    g.FillPath(b, path);
            }

            if (sel)
                DrawSelection(g, card);
            else
                DrawCardOutline(g, card, _pal.CardBorder, Math.Max(1.2f, 1.2f * _scale));

            var cell = CardThumbRect(i);
            using (var b = new SolidBrush(_pal.ThumbBack))
                g.FillRectangle(b, cell);

            Bitmap cap;
            if (_captures.TryGetValue(it.Hwnd, out cap) && cap != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(cap, FitInside(cap.Size, cell));
            }
            else if (it.IsOtherDesktop)
            {
                TextRenderer.DrawText(g, "位于其他虚拟桌面", _subFont, cell, _pal.SubTextColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }

            using (var pen = new Pen(_pal.ThumbBorder))
                g.DrawRectangle(pen, cell.X, cell.Y, cell.Width - 1, cell.Height - 1);

            // 序号角标 1..9
            if (_cfg == null || _cfg.ShowNumberBadges)
                DrawBadge(g, card, i, sel);

            // 底部信息栏：图标 + 标题 (+ 应用名副标题)
            int stripTop = card.Bottom - _infoStripH;
            int textX = card.X + S(8);

            var icon = GetIcon(it.Hwnd);
            if (icon != null)
            {
                int isz = S(IconSize);
                int iconTop = stripTop + (_infoStripH - isz) / 2;
                if (_cfg != null && _cfg.ShowAppSubtitle) iconTop = stripTop + S(4);
                g.DrawImage(icon, new Rectangle(textX, iconTop, isz, isz));
                textX += isz + S(7);
            }

            bool sub = _cfg != null && _cfg.ShowAppSubtitle;
            int textRight = card.Right - S(8);
            int titleW = Math.Max(20, textRight - textX);

            if (sub)
            {
                var titleRect = new Rectangle(textX, stripTop + S(2), titleW, S(20));
                TextRenderer.DrawText(g, it.Title, sel ? _titleFontBold : _titleFont, titleRect,
                    _pal.TextColor,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

                string app = string.IsNullOrEmpty(it.AppName) ? "" : it.AppName;
                var subRect = new Rectangle(textX, stripTop + S(22), titleW, S(18));
                TextRenderer.DrawText(g, app, _subFont, subRect, _pal.SubTextColor,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            else
            {
                var titleRect = new Rectangle(textX, stripTop, titleW, _infoStripH);
                TextRenderer.DrawText(g, it.Title, sel ? _titleFontBold : _titleFont, titleRect,
                    _pal.TextColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }

            if (it.IsMinimized)
            {
                string tag = "已最小化";
                var sz = TextRenderer.MeasureText(g, tag, _subFont);
                var tagRect = new Rectangle(card.Right - sz.Width - S(8), stripTop + S(2), sz.Width, S(16));
                TextRenderer.DrawText(g, tag, _subFont, tagRect, _pal.MinimizedTag,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private void DrawBadge(Graphics g, Rectangle card, int i, bool sel)
        {
            if (i >= 9) return;   // 只提供 1..9 直选
            string num = (i + 1).ToString();
            int d = S(18);
            var box = new Rectangle(card.X + S(6), card.Y + S(6), d, d);
            using (var path = RoundedRect(box, S(5)))
            using (var b = new SolidBrush(sel ? _pal.SelBadgeBack : _pal.BadgeBack))
                g.FillPath(b, path);
            TextRenderer.DrawText(g, num, _badgeFont, box,
                sel ? Color.White : _pal.BadgeText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        /// <summary>普通卡片描边：向内收边绘制，线宽完整落在卡片矩形内，不越界留残影。</summary>
        private void DrawCardOutline(Graphics g, Rectangle card, Color color, float width)
        {
            int inset = (int)Math.Ceiling(width / 2f) + 1;
            var r = Rectangle.Inflate(card, -inset, -inset);
            if (r.Width <= 0 || r.Height <= 0) r = card;
            int rad = Math.Max(1, S(RadiusCard) - inset);
            using (var path = RoundedRect(r, rad))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        /// <summary>
        /// 选中态：贴边内发光 + 亮色内描边 + 顶部高亮条。
        /// 全部绘制都在 card 矩形内部完成，局部重绘时能被整块擦掉，不会残留描边。
        /// </summary>
        private void DrawSelection(Graphics g, Rectangle card)
        {
            // 1) 贴边内发光：由外向内数道渐隐描边，营造“发光”观感但不越界
            int glowMax = Math.Max(3, S(7));
            for (int k = glowMax; k >= 1; k--)
            {
                var r = Rectangle.Inflate(card, -k, -k);
                if (r.Width <= 2 || r.Height <= 2) break;
                int a = (int)(150.0 * (1.0 - (double)k / (glowMax + 1)));
                if (a <= 0) continue;
                var c = _pal.Glow;
                using (var path = RoundedRect(r, Math.Max(1, S(RadiusCard) - k)))
                using (var pen = new Pen(Color.FromArgb(a, c.R, c.G, c.B), Math.Max(1f, 1.5f * _scale)))
                    g.DrawPath(pen, path);
            }

            // 2) 亮色内描边
            DrawCardOutline(g, card, _pal.SelBorder, Math.Max(2f, 2f * _scale));

            // 3) 顶部高亮条：一眼可辨的选中标记
            int barH = Math.Max(2, S(3));
            int sideInset = Math.Max(S(RadiusCard), S(12));
            var bar = new Rectangle(card.X + sideInset, card.Y + Math.Max(1, S(2)),
                Math.Max(1, card.Width - sideInset * 2), barH);
            using (var path = RoundedRect(bar, barH / 2))
            using (var b = new SolidBrush(_pal.SelBorder))
                g.FillPath(b, path);
        }

        private static Rectangle FitInside(Size src, Rectangle dest)
        {
            if (src.Width <= 0 || src.Height <= 0) return dest;
            double scale = Math.Min((double)dest.Width / src.Width, (double)dest.Height / src.Height);
            int w = Math.Max(1, (int)(src.Width * scale));
            int h = Math.Max(1, (int)(src.Height * scale));
            return new Rectangle(dest.X + (dest.Width - w) / 2, dest.Y + (dest.Height - h) / 2, w, h);
        }

        private Bitmap GetIcon(IntPtr hwnd)
        {
            Bitmap cached;
            if (_icons.TryGetValue(hwnd, out cached)) return cached;
            Bitmap bmp = null;
            try
            {
                using (var ico = Native.GetWindowIcon(hwnd))
                {
                    if (ico != null) bmp = ico.ToBitmap();
                }
            }
            catch { bmp = null; }
            _icons[hwnd] = bmp;
            return bmp;
        }

        // ==================== 鼠标（沿用 v2） ====================

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_items.Count == 0) return;
            if (!_hoverArmed)
            {
                Point now = Cursor.Position;
                if (Math.Abs(now.X - _anchorMouse.X) < S(HoverArmDIP)
                    && Math.Abs(now.Y - _anchorMouse.Y) < S(HoverArmDIP))
                    return;
                _hoverArmed = true;
            }
            int i = HitTest(e.Location);
            if (i >= 0 && i != _sel)
            {
                int old = _sel;
                _sel = i;
                InvalidateCard(old);
                InvalidateCard(i);
                // 不调用 Update()：单缓冲（亚克力）下同步重绘会造成“切换时闪一下”，改异步交给消息泵。
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_maxScroll <= 0 || _rowStep <= 0) return;
            int old = _scroll;
            // 自由滚动：直接按行步进并夹到 [0, maxScroll]，保证能滚到最后一行。
            _scroll -= Math.Sign(e.Delta) * _rowStep;
            if (_scroll < 0) _scroll = 0;
            if (_scroll > _maxScroll) _scroll = _maxScroll;
            if (_scroll != old)
            {
                // 与 SelectIndex 一致：冻结实时缩略图层，GDI 层用静态快照滚动，停止后再定位实时缩略图。
                FreezeThumbnails();
                InvalidateView();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || _items.Count == 0) return;
            int i = HitTest(e.Location);
            if (i < 0) return;
            if (RowActivated != null) RowActivated(_items[i].Hwnd);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseAllThumbnails();
                foreach (var b in _captures.Values) if (b != null) b.Dispose();
                _captures.Clear();
                foreach (var b in _icons.Values) if (b != null) b.Dispose();
                _icons.Clear();
                if (_freezeTimer != null) { _freezeTimer.Stop(); _freezeTimer.Dispose(); _freezeTimer = null; }
                _titleFont.Dispose();
                _titleFontBold.Dispose();
                _subFont.Dispose();
                _badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
