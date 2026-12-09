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
                PanelBorder = Color.FromArgb(60, 60, 60),
                HeaderText = Color.FromArgb(255, 255, 255),
                HeaderHint = Color.FromArgb(168, 168, 168),
                CardBack = Color.FromArgb(45, 45, 45),
                CardBorder = Color.FromArgb(60, 60, 60),
                SelCardBack = Color.FromArgb(53, 53, 53),
                SelBorder = Color.FromArgb(76, 194, 255),
                Glow = Color.FromArgb(51, 76, 194, 255),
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
                PanelBorder = Color.FromArgb(206, 209, 214),
                HeaderText = Color.FromArgb(32, 34, 38),
                HeaderHint = Color.FromArgb(110, 114, 120),
                CardBack = Color.FromArgb(255, 255, 255),
                CardBorder = Color.FromArgb(214, 217, 222),
                SelCardBack = Color.FromArgb(232, 246, 255),
                SelBorder = Color.FromArgb(0, 120, 215),
                Glow = Color.FromArgb(46, 0, 120, 215),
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
    /// 切换面板：圆角卡片，按 16:9 网格自适应排列；顶部有标题栏（作用域/计数/按键提示），
    /// 卡片底部显示图标+标题(+应用名副标题)，左上角可显示 1..9 序号角标。
    /// 缩略图用 DWM 实时缩略图、最小化窗口用静态快照回退。所有尺寸按目标显示器 DPI 缩放。
    /// 这是 v2 稳定面板的增量美化版：保留缩略图池化、悬停装弹、滚轮滚动等经过验证的机制。
    /// </summary>
    internal sealed class ThumbnailPanel : Form
    {
        // ---- 布局基准（单位 DIP，96 DPI）----
        private const int BasePad = 22;
        private const int BaseGap = 14;
        private const int HeaderH = 40;          // 顶部标题栏高度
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
                case CardSizePreset.Compact: return 208;
                case CardSizePreset.Large: return 392;
                default: return 268;
            }
        }

        private Palette _pal = Palette.Dark();
        private AppSettings _cfg;
        private bool _allMonitors;
        private bool _acrylic = true;

        // 亚克力 tint：带 Alpha，浅色/深色各一档（约 59% 不透明：透而不穿）
        private static readonly Color AcrylicTintLight = Color.FromArgb(150, 244, 245, 247);
        private static readonly Color AcrylicTintDark = Color.FromArgb(150, 32, 32, 34);

        private List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel;

        // 悬停装弹（沿用 v2）：弹出瞬间合成鼠标移动不能抢走键盘选择
        private const int HoverArmDIP = 8;
        private bool _hoverArmed;
        private Point _anchorMouse;

        private float _scale = 1f;
        private int _padX, _padY, _gap, _headerH;
        private int _cardW, _cardH, _infoStripH;
        private int _cols = 1, _rows = 1;
        private int _panelW, _panelH;
        private int _contentH;
        private int _scroll;
        private int _maxScroll;

        private readonly Dictionary<IntPtr, IntPtr> _thumbs = new Dictionary<IntPtr, IntPtr>();
        private readonly Dictionary<IntPtr, Bitmap> _captures = new Dictionary<IntPtr, Bitmap>();
        private readonly Dictionary<IntPtr, Bitmap> _icons = new Dictionary<IntPtr, Bitmap>();

        private readonly Font _titleFont;
        private readonly Font _subFont;
        private readonly Font _headerFont;
        private readonly Font _hintFont;
        private readonly Font _badgeFont;

        public event Action<IntPtr> RowActivated;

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
            _subFont = new Font(PickFamily(), 8.25f, FontStyle.Regular, GraphicsUnit.Point);
            _headerFont = new Font(PickFamily(), 11f, FontStyle.Bold, GraphicsUnit.Point);
            _hintFont = new Font(PickFamily(), 8.25f, FontStyle.Regular, GraphicsUnit.Point);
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
            return (_cfg != null && _cfg.ResolveDark()) ? AcrylicTintDark : AcrylicTintLight;
        }

        /// <summary>
        /// 在实色底与亚克力底之间切换。亚克力要求：关闭双缓冲、拦截 WM_ERASEBKGND、
        /// OnPaint 不铺不透明底；窗口保持非分层，DWM 实时缩略图才正常。
        /// </summary>
        private void ApplyBackdropMode()
        {
            bool glass = _acrylic;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, !glass);
            try { UpdateStyles(); } catch { }

            if (!IsHandleCreated) return;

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
                    SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
                    try { UpdateStyles(); } catch { }
                    Native.DisableAcrylic(Handle);
                }
            }
            else
            {
                Native.DisableAcrylic(Handle);
            }
        }

        /// <summary>亚克力模式整窗重绘并清玻璃层脏区，杜绝滚动/选中残影。</summary>
        private void RefreshGlass()
        {
            if (IsHandleCreated && _acrylic)
                Native.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                    Native.RDW_INVALIDATE | Native.RDW_ERASE | Native.RDW_UPDATENOW);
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

            ComputeLayout(anchorWork, _items.Count);
            PruneCaches();

            ClientSize = new Size(_panelW, _panelH);
            ApplyRoundRegion();

            int x = anchorWork.Left + (anchorWork.Width - _panelW) / 2;
            int y = anchorWork.Top + (anchorWork.Height - _panelH) / 2;
            Location = new Point(x, y);

            UpdateThumbnails();

            _hoverArmed = false;
            _anchorMouse = Cursor.Position;

            RefreshGlass();
            if (!Visible) Show();

            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

            if (_acrylic)
            {
                // 部分系统要求窗口可见后亚克力 tint 才稳定，这里补一次
                Native.EnableAcrylic(Handle, GlassTint());
                Native.TrySetSystemRoundCorner(Handle);
            }
            RefreshGlass();
        }

        private static float GetScaleAtPoint(Point p)
        {
            var pt = new Native.POINT { X = p.X, Y = p.Y };
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            float s = Native.GetMonitorScale(mon);
            return s <= 0.01f ? 1f : s;
        }

        public void SelectIndex(int idx)
        {
            _sel = idx;
            EnsureVisible(idx);
            RefreshGlass();
        }

        public void HidePanel()
        {
            if (Visible) Hide();
        }

        // ==================== 布局 ====================

        private void ComputeLayout(Rectangle work, int n)
        {
            _padX = S(BasePad);
            _padY = S(BasePad);
            _gap = S(BaseGap);
            _headerH = S(HeaderH);

            var preset = _cfg != null ? _cfg.CardSize : CardSizePreset.Normal;
            int baseCardW = CardBaseWidth(preset);
            // 有副标题时信息栏加高
            bool sub = _cfg == null || _cfg.ShowAppSubtitle;
            int infoDip = sub ? 46 : 30;
            _infoStripH = S(infoDip);

            int maxW = Math.Min(S(BasePanelMaxW), (int)Math.Round(work.Width * 0.90));
            maxW = Math.Max(maxW, S(400));
            int maxH = Math.Max(S(220), (int)Math.Round(work.Height * 0.66));

            // 内容区在标题栏下方
            int availW = Math.Max(S(200), maxW - _padX * 2);
            int availH = Math.Max(S(120), maxH - _padY * 2 - _headerH);

            int maxCardW = S(baseCardW);
            int minCardW = S(MinCardW);

            int bestCols = 0, bestRows = 0, bestCardW = 0;
            for (int rows = 1; rows <= n; rows++)
            {
                int cols = (n + rows - 1) / rows;
                int cw = (availW - (cols - 1) * _gap) / cols;
                if (cw > maxCardW) cw = maxCardW;
                if (cw < 1) cw = 1;
                int ch = cw * 9 / 16;
                int needH = rows * ch + (rows - 1) * _gap;
                int needW = cols * cw + (cols - 1) * _gap;
                if (needW <= availW && needH <= availH && cw > bestCardW)
                {
                    bestCardW = cw; bestCols = cols; bestRows = rows;
                }
            }

            if (bestCols == 0)
            {
                bestCardW = minCardW;
                bestCols = Math.Max(1, availW / (bestCardW + _gap));
                bestRows = (n + bestCols - 1) / bestCols;
            }

            _cardW = bestCardW;
            _cardH = _cardW * 9 / 16;
            _cols = bestCols;
            _rows = bestRows;

            int gridW = _cols * _cardW + (_cols - 1) * _gap;
            _contentH = _rows * _cardH + (_rows - 1) * _gap;

            _panelW = Math.Min(maxW, Math.Max(S(360), gridW + _padX * 2));
            _panelH = Math.Min(maxH, Math.Max(S(180), _contentH + _headerH + _padY * 2));
            _maxScroll = Math.Max(0, _contentH - (_panelH - _padY * 2 - _headerH));
            _scroll = 0;
        }

        private int ContentTop { get { return _padY + _headerH; } }

        private Rectangle CardRect(int i)
        {
            if (_cardW <= 0 || _cardH <= 0) return Rectangle.Empty;
            int r = i / _cols, c = i % _cols;
            int inRow = Math.Min(_cols, _items.Count - r * _cols);
            int rowW = inRow * _cardW + (inRow - 1) * _gap;
            int x0 = (ClientSize.Width - rowW) / 2;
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

        private void EnsureVisible(int idx)
        {
            if (_maxScroll <= 0 || _cardW <= 0) return;
            int r = idx / _cols;
            int top = r * (_cardH + _gap);
            int bottom = top + _cardH;
            int viewTop = _scroll;
            int viewH = _panelH - _padY * 2 - _headerH;
            int viewBottom = _scroll + viewH;
            if (top < viewTop) _scroll = Math.Max(0, top);
            else if (bottom > viewBottom) _scroll = Math.Min(_maxScroll, bottom - viewH);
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
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                Rectangle cell = CardThumbRect(i);
                Rectangle tr = FitTarget(it, cell);

                if (it.IsMinimized)
                {
                    IntPtr oldThumb;
                    if (_thumbs.TryGetValue(it.Hwnd, out oldThumb))
                    {
                        try { Native.DwmUnregisterThumbnail(oldThumb); } catch { }
                        _thumbs.Remove(it.Hwnd);
                    }
                    if (!_captures.ContainsKey(it.Hwnd))
                    {
                        var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                        if (bmp != null) _captures[it.Hwnd] = bmp;
                    }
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
                        if (!_captures.ContainsKey(it.Hwnd))
                        {
                            var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                            if (bmp != null) _captures[it.Hwnd] = bmp;
                        }
                    }
                }

                if (thumb != IntPtr.Zero)
                {
                    var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                    props.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY;
                    props.rcDestination = Native.ToRECT(tr);
                    props.opacity = 255;
                    props.fVisible = true;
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

            // 亚克力模式不铺不透明底色，毛玻璃才能从边距/标题栏/卡片缝隙透出来；
            // 卡片本体仍画不透明白底，托住 DWM 实时缩略图。
            if (!_acrylic)
            {
                using (var b = new SolidBrush(_pal.PanelBack))
                    g.FillRectangle(b, ClientRectangle);
            }

            DrawHeader(g);

            // 标题栏分隔线
            using (var pen = new Pen(_pal.PanelBorder))
                g.DrawLine(pen, _padX, ContentTop - S(6), ClientSize.Width - _padX, ContentTop - S(6));

            for (int i = 0; i < _items.Count; i++)
                DrawCard(g, i);

            using (var pen = new Pen(_pal.PanelBorder))
            using (var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), S(RadiusPanel)))
                g.DrawPath(pen, path);
        }

        private void DrawHeader(Graphics g)
        {
            string scope = _allMonitors ? "所有屏幕" : "当前屏幕";
            string title = string.Format("{0}的窗口  ·  {1} 个", scope, _items.Count);
            var titleRect = new Rectangle(_padX, _padY, ClientSize.Width - _padX * 2, S(22));
            TextRenderer.DrawText(g, title, _headerFont, titleRect, _pal.HeaderText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            string hint = "Tab 切换 · 数字直选 · ` 改范围 · 松开 Alt 切换 · Esc 取消";
            var hintRect = new Rectangle(_padX, _padY + S(20), ClientSize.Width - _padX * 2, S(18));
            TextRenderer.DrawText(g, hint, _hintFont, hintRect, _pal.HeaderHint,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private void DrawCard(Graphics g, int i)
        {
            var it = _items[i];
            var card = CardRect(i);
            if (card.Bottom < ContentTop - 10 || card.Top > ClientSize.Height) return;

            bool sel = (i == _sel);
            if (sel) DrawGlow(g, card);

            using (var path = RoundedRect(card, S(RadiusCard)))
            {
                using (var b = new SolidBrush(sel ? _pal.SelCardBack : _pal.CardBack))
                    g.FillPath(b, path);
                using (var pen = new Pen(sel ? _pal.SelBorder : _pal.CardBorder,
                                         sel ? Math.Max(1.5f, 1.5f * _scale) : Math.Max(1f, 1f * _scale)))
                    g.DrawPath(pen, path);
            }

            var cell = CardThumbRect(i);
            using (var b = new SolidBrush(_pal.ThumbBack))
                g.FillRectangle(b, cell);

            Bitmap cap;
            if (_captures.TryGetValue(it.Hwnd, out cap))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(cap, FitInside(cap.Size, cell));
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
                TextRenderer.DrawText(g, it.Title, _titleFont, titleRect,
                    sel ? _pal.TextColor : _pal.TextColor,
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
                TextRenderer.DrawText(g, it.Title, _titleFont, titleRect,
                    sel ? _pal.TextColor : _pal.TextColor,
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

        private void DrawGlow(Graphics g, Rectangle card)
        {
            int spread = S(4);
            for (int k = spread; k >= 1; k--)
            {
                var r = new Rectangle(card.X - k, card.Y - k, card.Width + k * 2, card.Height + k * 2);
                using (var path = RoundedRect(r, S(RadiusCard) + k))
                using (var pen = new Pen(_pal.Glow, Math.Max(1f, 1f * _scale)))
                    g.DrawPath(pen, path);
            }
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
            if (i >= 0 && i != _sel) { _sel = i; RefreshGlass(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_maxScroll <= 0) return;
            _scroll -= Math.Sign(e.Delta) * S(24);
            if (_scroll < 0) _scroll = 0;
            if (_scroll > _maxScroll) _scroll = _maxScroll;
            for (int i = 0; i < _items.Count; i++)
            {
                IntPtr thumb;
                if (!_items[i].IsMinimized && _thumbs.TryGetValue(_items[i].Hwnd, out thumb))
                {
                    var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                    props.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY;
                    props.rcDestination = Native.ToRECT(FitTarget(_items[i], CardThumbRect(i)));
                    props.opacity = 255;
                    props.fVisible = true;
                    Native.DwmUpdateThumbnailProperties(thumb, ref props);
                }
            }
            RefreshGlass();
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
                _titleFont.Dispose();
                _subFont.Dispose();
                _headerFont.Dispose();
                _hintFont.Dispose();
                _badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
