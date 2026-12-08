using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 一块显示器上的切换面板：按 16:9 网格排列卡片，缩略图用 DWM 实时缩略图、
    /// 最小化窗口回退静态快照；支持双主题、选中放大与外发光、悬停关闭按钮、
    /// 滚轮滚动、入场 / 退场动效。模式一（光标屏聚焦）与模式二（全屏全显）复用同一控件。
    /// </summary>
    internal sealed class AltTabPanel : Form
    {
        // —— 布局基准（DIP，96 DPI）——
        private const int PadDip = 24;
        private const int GapDip = 16;
        private const int InfoStripDip = 28;
        private const int IconDip = 16;
        private const int RadiusCardDip = 6;
        private const int CloseSizeDip = 24;
        private const int LabelHDip = 36;
        private const int ModeBtnSizeDip = 32;
        private const int ContentFadeTotal = 9;
        private const int MinPanelWDip = 480;
        private const int MinPanelHDip = 320;
        private const int MinCardWDip = 160;

        private readonly DisplayInfo _display;
        private readonly Theme _theme;
        private readonly AppSettings _settings;
        private readonly bool _allMode;
        private readonly bool _showLabel;

        private List<WindowInfo> _items = new List<WindowInfo>();
        private IntPtr _selected = IntPtr.Zero;
        private IntPtr _hovered = IntPtr.Zero;
        private IntPtr _prevSelected = IntPtr.Zero;

        // 布局结果（物理像素）
        private int _pad, _gap, _infoH, _iconSize, _radiusCard, _closeSize, _labelH, _headerH, _btnSize;
        private int _cardW, _cardH, _cols, _rows, _visibleRows;
        private int _panelW, _panelH;
        private bool _scrollNeeded;
        private int _scrollPx, _scrollMax;
        private int _selAnimTicks;     // >0 表示选中过渡进行中
        private int _contentFadeTicks; // >0 表示内容淡入进行中
        private bool _showModeBtn = true;
        private bool _modeBtnHover;

        private Font _titleFont, _subFont, _labelFont;
        private readonly List<Font> _fonts = new List<Font>();

        // 缩略图池
        private readonly Dictionary<IntPtr, IntPtr> _thumbs = new Dictionary<IntPtr, IntPtr>();
        private readonly Dictionary<IntPtr, Bitmap> _captures = new Dictionary<IntPtr, Bitmap>();
        private readonly Dictionary<IntPtr, Bitmap> _icons = new Dictionary<IntPtr, Bitmap>();

        // 动效
        private Timer _animTimer;
        private int _animTotal, _animStep;
        private int _animMode;   // 0 无 1 入场 2 退场
        private Rectangle _finalRect;
        private Action _animDone;

        private Point _anchorPt;         // “装弹”：弹出时的鼠标锚点
        private bool _anchorValid;
        private const int AnchorEpsilon = 8;

        public event Action<IntPtr> ItemHovered;
        public event Action<IntPtr> ItemActivated;
        public event Action<IntPtr> CloseRequested;
        public event Action<int> WheelOver;
        public event Action ModeToggleRequested;

        public IntPtr DisplayHandle { get { return _display.Handle; } }
        public int Columns { get { return _cols; } }

        public AltTabPanel(DisplayInfo display, AppSettings settings, Theme theme, bool allMode, bool showLabel)
        {
            _display = display;
            _settings = settings;
            _theme = theme;
            _allMode = allMode;
            _showLabel = showLabel;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = theme.PanelBack;
            DoubleBuffered = true;
            KeyPreview = false;

            _titleFont = new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
            _subFont = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            _labelFont = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
            _fonts.Add(_titleFont);
            _fonts.Add(_subFont);
            _fonts.Add(_labelFont);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
                if (_settings.BackMode == PanelBackMode.Translucent)
                    cp.ExStyle |= Native.WS_EX_LAYERED;
                return cp;
            }
        }

        /// <summary>创建句柄、定位、应用底色与缩略图，然后播放入场动效并显示。</summary>
        public void ShowForDisplay()
        {
            var h = Handle;                        // 强制创建句柄
            ApplyWindowRect(_finalRect, false);
            ApplyBackdrop();
            // 入场动画期间面板尺寸在变，实时缩略图先不注册（动画结束再一次性注册），
            // 避免动画期间反复重设 DWM 属性造成卡顿。
            if (!_settings.Animations)
                UpdateThumbnails();
            Show();
            PlayEnterAnimation();
        }

        // ==================== 内容与选择 ====================

        public void SetContent(List<WindowInfo> items)
        {
            var next = items != null ? items : new List<WindowInfo>();
            bool changed = !SameSequence(_items, next);
            _items = next;
            if (changed && Visible && _settings.Animations)
            {
                _contentFadeTicks = ContentFadeTotal;
                StartAnimTimer();
            }
            PruneCaches();
            ComputeLayout();
            ApplyWindowRect(_finalRect, false);
            UpdateThumbnails();
            Invalidate();
        }

        public IntPtr SelectedHwnd { get { return _selected; } }
        public List<WindowInfo> Items { get { return _items; } }

        public int IndexOf(IntPtr hwnd)
        {
            for (int i = 0; i < _items.Count; i++)
                if (_items[i].Hwnd == hwnd) return i;
            return -1;
        }

        private static bool SameSequence(List<WindowInfo> a, List<WindowInfo> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Hwnd != b[i].Hwnd) return false;
            return true;
        }

        public void SetSelection(IntPtr hwnd, bool animate)
        {
            if (_selected == hwnd)
                return;
            _prevSelected = _selected;
            _selected = hwnd;
            if (animate && _settings.Animations)
            {
                _selAnimTicks = 6;
                StartAnimTimer();
            }
            EnsureSelectionVisible();
            Invalidate();
        }

        public void ResetHoverAnchor()
        {
            Native.POINT p;
            if (Native.GetCursorPos(out p))
            {
                _anchorPt = new Point(p.X, p.Y);
                _anchorValid = true;
            }
        }

        // ==================== 布局 ====================

        private void ComputeLayout()
        {
            float s = _display.Scale;
            _pad = (int)(PadDip * s);
            _gap = (int)(GapDip * s);
            _infoH = (int)(InfoStripDip * s);
            _iconSize = (int)(IconDip * s);
            _radiusCard = (int)(RadiusCardDip * s);
            _closeSize = (int)(CloseSizeDip * s);
            _labelH = _showLabel ? (int)(LabelHDip * s) : 0;
            _btnSize = (int)(ModeBtnSizeDip * s);
            int btnReserve = (int)((ModeBtnSizeDip + 12) * s);
            _headerH = Math.Max(_labelH, _showModeBtn ? btnReserve : 0);

            Rectangle work = _display.Work;
            int maxPanelW = _allMode ? (int)(work.Width * 0.85) : (int)(work.Width * 0.9);
            int maxPanelH = _allMode ? (int)(work.Height * 0.65) : (int)(work.Height * 0.6);
            if (maxPanelW < 10) maxPanelW = work.Width;
            if (maxPanelH < 10) maxPanelH = work.Height;

            int presetWDip;
            switch (_settings.CardSize)
            {
                case CardSizePreset.Compact: presetWDip = 204; break;
                case CardSizePreset.Roomy: presetWDip = 276; break;
                default: presetWDip = 240; break;
            }

            int n = _items.Count;
            int rows;
            if (n <= 1) rows = 1;
            else if (n <= 6) rows = 1;
            else if (n <= 12) rows = 2;
            else if (n <= 24) rows = 3;
            else rows = 3;

            int cols = n > 0 ? (int)Math.Ceiling(n / (double)rows) : 1;
            if (cols < 1) cols = 1;

            int minCardW = (int)(MinCardWDip * s);
            int availW = maxPanelW - 2 * _pad;
            int cardW = (int)(presetWDip * s);

            // 列太多时先限制列数（增加行数），再收缩卡片宽度
            int maxColsByWidth = (availW + _gap) / (minCardW + _gap);
            if (maxColsByWidth < 1) maxColsByWidth = 1;
            if (cols > maxColsByWidth)
            {
                cols = maxColsByWidth;
                rows = n > 0 ? (int)Math.Ceiling(n / (double)cols) : 1;
            }

            int fitW = (availW - (cols - 1) * _gap) / cols;
            if (fitW < cardW) cardW = fitW;
            if (cardW < minCardW) cardW = minCardW;

            _cols = cols;
            _rows = Math.Max(1, rows);
            _cardW = cardW;
            _cardH = (int)(cardW * 9.0 / 16.0);

            int contentW = _cols * _cardW + (_cols - 1) * _gap;

            // 面板尺寸
            if (_allMode)
            {
                _panelW = maxPanelW;
                _panelH = maxPanelH;
            }
            else
            {
                int minW = Math.Min((int)(MinPanelWDip * s), work.Width);
                int minH = Math.Min((int)(MinPanelHDip * s), work.Height);
                _panelW = Math.Min(maxPanelW, Math.Max(minW, contentW + 2 * _pad));
                int contentH = _rows * _cardH + (_rows - 1) * _gap;
                _panelH = Math.Min(maxPanelH, Math.Max(minH, contentH + 2 * _pad + _headerH));
            }
            if (_panelW < contentW + 2 * _pad) _panelW = Math.Min(maxPanelW, contentW + 2 * _pad);
            if (_panelW > work.Width) _panelW = work.Width;

            int maxContentH = _panelH - 2 * _pad - _headerH;
            if (maxContentH < _cardH) maxContentH = _cardH;
            int maxVisRows = (maxContentH + _gap) / (_cardH + _gap);
            if (maxVisRows < 1) maxVisRows = 1;
            _visibleRows = Math.Min(_rows, maxVisRows);
            _scrollNeeded = _rows > _visibleRows;
            _scrollMax = _scrollNeeded ? (_rows - _visibleRows) * (_cardH + _gap) : 0;
            if (_scrollPx > _scrollMax) _scrollPx = _scrollMax;
            if (_scrollPx < 0) _scrollPx = 0;

            int x = work.Left + (work.Width - _panelW) / 2;
            int y = work.Top + (work.Height - _panelH) / 2;
            _finalRect = new Rectangle(x, y, _panelW, _panelH);
        }

        private Rectangle GridOrigin()
        {
            int gridW = _cols * _cardW + (_cols - 1) * _gap;
            int visH = _visibleRows * _cardH + (_visibleRows - 1) * _gap;

            int x0 = (_panelW - gridW) / 2;
            int areaTop = _headerH;
            int areaH = _panelH - areaTop;
            int y0;
            if (_scrollNeeded)
                y0 = areaTop + _pad - _scrollPx;
            else
                y0 = areaTop + (areaH - visH) / 2;
            if (y0 < areaTop + _pad) y0 = areaTop + _pad - (_scrollNeeded ? _scrollPx : 0);

            return new Rectangle(x0, y0, gridW, visH);
        }

        private Rectangle CardRect(int i)
        {
            var o = GridOrigin();
            int col = i % _cols;
            int row = i / _cols;
            return new Rectangle(
                o.X + col * (_cardW + _gap),
                o.Y + row * (_cardH + _gap),
                _cardW, _cardH);
        }

        private Rectangle ThumbArea(Rectangle card)
        {
            return new Rectangle(card.X, card.Y, card.Width, card.Height - _infoH);
        }

        private Rectangle ClipArea()
        {
            return new Rectangle(0, _labelH, _panelW, _panelH - _labelH);
        }

        // ==================== 窗口矩形与动效 ====================

        private void ApplyWindowRect(Rectangle r, bool show)
        {
            try
            {
                if (!IsHandleCreated)
                    return;
                uint flags = Native.SWP_NOACTIVATE | Native.SWP_NOZORDER;
                if (show) flags |= Native.SWP_SHOWWINDOW;
                Native.SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, flags);
                Bounds = r;
            }
            catch { }
        }

        public void PlayEnterAnimation()
        {
            if (!_settings.Animations || !IsHandleCreated)
            {
                ApplyWindowRect(_finalRect, true);
                return;
            }
            StartAnim(1, 12);
            Native.ShowWindow(Handle, 8); // SW_SHOWNA
            ApplyWindowRect(AnimRect(0), true);
        }

        public void PlayExitAnimation(Action onDone)
        {
            _animDone = onDone;
            if (!_settings.Animations || !IsHandleCreated)
            {
                Hide();
                if (onDone != null) onDone();
                return;
            }
            StartAnim(2, 9);
        }

        private Rectangle AnimRect(double t) // t: 0..1
        {
            if (_animMode == 1)
            {
                double p = 0.96 + 0.04 * t;
                int w = (int)(_finalRect.Width * p);
                int h = (int)(_finalRect.Height * p);
                int x = _finalRect.X + (_finalRect.Width - w) / 2;
                int y = _finalRect.Y + (_finalRect.Height - h) / 2;
                return new Rectangle(x, y, w, h);
            }
            // 退场：向中心收缩
            double q = 1.0 - 0.06 * t;
            int w2 = (int)(_finalRect.Width * q);
            int h2 = (int)(_finalRect.Height * q);
            int x2 = _finalRect.X + (_finalRect.Width - w2) / 2;
            int y2 = _finalRect.Y + (_finalRect.Height - h2) / 2;
            return new Rectangle(x2, y2, w2, h2);
        }

        private void StartAnim(int mode, int total)
        {
            StopAnimTimer();
            _animMode = mode;
            _animTotal = Math.Max(1, total);
            _animStep = 0;
            _animTimer = new Timer();
            _animTimer.Interval = 16;
            _animTimer.Tick += AnimTick;
            _animTimer.Start();
        }

        private void StartAnimTimer()
        {
            if (_animTimer == null)
            {
                _animTimer = new Timer();
                _animTimer.Interval = 16;
                _animTimer.Tick += AnimTick;
            }
            _animTimer.Start();
        }

        private void StopAnimTimer()
        {
            if (_animTimer != null)
            {
                _animTimer.Stop();
                _animTimer.Tick -= AnimTick;
                _animTimer.Dispose();
                _animTimer = null;
            }
        }

        private void AnimTick(object sender, EventArgs e)
        {
            if (_animMode != 0)
            {
                _animStep++;
                double t = Math.Min(1.0, (double)_animStep / _animTotal);
                double eased = 1 - Math.Pow(1 - t, 3); // EaseOutCubic
                ApplyWindowRect(AnimRect(eased), false);
                if (t >= 1.0)
                {
                    int mode = _animMode;
                    _animMode = 0;
                    StopAnimTimer();
                    if (mode == 2)
                    {
                        Hide();
                        if (_animDone != null) { var d = _animDone; _animDone = null; d(); }
                    }
                    else
                    {
                        ApplyWindowRect(_finalRect, false);
                        UpdateThumbnails();   // 入场结束：一次性注册实时缩略图
                        Invalidate();
                    }
                }
                return;
            }

            // 选中过渡 / 内容淡入动画
            bool any = false;
            if (_selAnimTicks > 0)
            {
                _selAnimTicks--;
                any = true;
                if (_selAnimTicks <= 0)
                    _prevSelected = IntPtr.Zero;
            }
            if (_contentFadeTicks > 0)
            {
                _contentFadeTicks--;
                any = true;
            }
            if (any)
                Invalidate();
            if (_selAnimTicks <= 0 && _contentFadeTicks <= 0)
                StopAnimTimer();
        }

        // ==================== 缩略图 ====================

        private void PruneCaches()
        {
            var alive = new HashSet<IntPtr>();
            for (int i = 0; i < _items.Count; i++)
                alive.Add(_items[i].Hwnd);

            var dead = new List<IntPtr>();
            foreach (var kv in _thumbs)
                if (!alive.Contains(kv.Key)) dead.Add(kv.Key);
            for (int i = 0; i < dead.Count; i++)
            {
                try { Native.DwmUnregisterThumbnail(_thumbs[dead[i]]); } catch { }
                _thumbs.Remove(dead[i]);
            }

            var dead2 = new List<IntPtr>();
            foreach (var k in _captures.Keys)
                if (!alive.Contains(k)) dead2.Add(k);
            for (int i = 0; i < dead2.Count; i++)
            {
                var b = _captures[dead2[i]];
                _captures.Remove(dead2[i]);
                if (b != null) b.Dispose();
            }

            var dead3 = new List<IntPtr>();
            foreach (var k in _icons.Keys)
                if (!alive.Contains(k)) dead3.Add(k);
            for (int i = 0; i < dead3.Count; i++)
            {
                var b = _icons[dead3[i]];
                _icons.Remove(dead3[i]);
                if (b != null) b.Dispose();
            }
        }

        private void UpdateThumbnails()
        {
            if (!IsHandleCreated)
                return;

            // 半透明 / 亚克力面板是分层窗口，与 DWM 实时缩略图不兼容（缩略图不会显示，
            // 且分层 + GDI 合成本身很慢）。这两种模式下统一改用静态快照 / 图标占位。
            bool liveThumbAllowed = _settings.BackMode == PanelBackMode.Opaque;

            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                var card = CardRect(i);
                var area = ThumbArea(card);
                var tr = FitTarget(it, area);

                if (it.IsMinimized || !liveThumbAllowed)
                {
                    IntPtr old;
                    if (_thumbs.TryGetValue(it.Hwnd, out old))
                    {
                        try { Native.DwmUnregisterThumbnail(old); } catch { }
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
                    if (Native.DwmRegisterThumbnail(Handle, it.Hwnd, out thumb) == 0 && thumb != IntPtr.Zero)
                    {
                        _thumbs[it.Hwnd] = thumb;
                    }
                    else
                    {
                        // 注册失败：退回静态快照
                        if (!_captures.ContainsKey(it.Hwnd))
                        {
                            var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                            if (bmp != null) _captures[it.Hwnd] = bmp;
                        }
                        continue;
                    }
                }

                var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                props.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_RECTSOURCE
                              | Native.DWM_TNP_OPACITY | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_SOURCECLIENTAREAONLY;
                props.rcDestination = Native.ToRECT(tr);
                props.rcSource = new Native.RECT();
                props.opacity = 255;
                props.fVisible = true;
                props.fSourceClientAreaOnly = false;
                Native.DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        private Rectangle FitTarget(WindowInfo it, Rectangle area)
        {
            int sw = it.Rect.Width;
            int sh = it.Rect.Height;
            if (it.IsMinimized && _captures.ContainsKey(it.Hwnd))
            {
                sw = _captures[it.Hwnd].Width;
                sh = _captures[it.Hwnd].Height;
            }
            if (sw <= 0 || sh <= 0)
                return area;

            double scale = Math.Min((double)area.Width / sw, (double)area.Height / sh);
            int w = Math.Max(1, (int)(sw * scale));
            int h = Math.Max(1, (int)(sh * scale));
            int x = area.X + (area.Width - w) / 2;
            int y = area.Y + (area.Height - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        // ==================== 绘制 ====================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var b = new SolidBrush(_theme.PanelBack))
                g.FillRectangle(b, 0, 0, _panelW, _panelH);

            if (_showLabel && _labelH > 0)
                DrawScreenLabel(g);

            DrawModeButton(g);

            g.SetClip(ClipArea());

            for (int i = 0; i < _items.Count; i++)
                DrawCard(g, i);

            g.ResetClip();

            // 内容淡入（窗口增减时的过渡）
            if (_contentFadeTicks > 0)
            {
                int a = (int)(255 * _contentFadeTicks / (double)ContentFadeTotal);
                if (a < 0) a = 0;
                if (a > 255) a = 255;
                using (var fb = new SolidBrush(Color.FromArgb(a, _theme.PanelBack)))
                    g.FillRectangle(fb, ClipArea());
            }
        }

        private void DrawScreenLabel(Graphics g)
        {
            var lblFont = _labelFont;
            string text = _display.FriendlyName;
            var sz = TextRenderer.MeasureText(text, lblFont);
            int x = _pad;
            int y = (_labelH - sz.Height) / 2;
            TextRenderer.DrawText(g, text, lblFont, new Point(x, y), _theme.Text,
                TextFormatFlags.NoPadding);

            using (var pen = new Pen(_theme.Divider, 1))
                g.DrawLine(pen, 0, _labelH - 1, _panelW, _labelH - 1);
        }

        private void DrawCard(Graphics g, int i)
        {
            var it = _items[i];
            bool sel = it.Hwnd == _selected;
            bool hov = it.Hwnd == _hovered;

            // 选中放大 1.03
            double scaleFactor = 1.0;
            if (sel && _settings.Animations)
            {
                double p = _selAnimTicks > 0 ? (1.0 - _selAnimTicks / 8.0) : 1.0;
                scaleFactor = 1.0 + 0.03 * p;
            }
            else if (sel)
            {
                scaleFactor = 1.03;
            }

            Rectangle card = CardRect(i);
            Rectangle drawCard = ScaleRect(card, scaleFactor);

            // 外发光 / 阴影
            if (sel)
            {
                using (var glow = new SolidBrush(_theme.Glow))
                    FillRounded(g, glow, Inflate(drawCard, (int)(4 * _display.Scale), _radiusCard + 2), _radiusCard + 2);
            }

            using (var b = new SolidBrush(sel ? _theme.SelCardBack : _theme.CardBack))
                FillRounded(g, b, drawCard, _radiusCard);

            // 缩略图区
            var area = ThumbArea(drawCard);
            DrawThumb(g, it, area, drawCard);

            // 卡片描边
            using (var pen = new Pen(sel ? _theme.SelBorder : _theme.CardBorder, sel ? 2f : 1f))
                DrawRounded(g, pen, drawCard, _radiusCard);

            // 信息栏
            DrawInfo(g, it, drawCard, sel);

            // 关闭按钮（悬停卡片淡入）
            if (hov || sel)
                DrawCloseButton(g, drawCard, hov);

            // 跨虚拟桌面窗口角标
            if (_settings.ShowAllVirtualDesktops && !it.OnCurrentDesktop)
                DrawDesktopBadge(g, drawCard);
        }

        private void DrawDesktopBadge(Graphics g, Rectangle card)
        {
            const string text = "其他桌面";
            var f = _subFont;
            var sz = TextRenderer.MeasureText(text, f);
            int w = sz.Width + 10;
            int h = sz.Height + 4;
            var r = new Rectangle(card.Right - w - (int)(6 * _display.Scale),
                                  card.Bottom - _infoH - h - (int)(6 * _display.Scale), w, h);
            using (var b = new SolidBrush(Color.FromArgb(215, 0x00, 0x78, 0xD4)))
                FillRounded(g, b, r, 3);
            TextRenderer.DrawText(g, text, f, new Point(r.X + 5, r.Y + 2), Color.White,
                TextFormatFlags.NoPadding);
        }

        private void DrawThumb(Graphics g, WindowInfo it, Rectangle area, Rectangle card)
        {
            Bitmap bmp = null;
            if (_captures.TryGetValue(it.Hwnd, out bmp) && bmp != null)
            {
                var tr = FitTarget(it, area);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, tr);
                return;
            }

            // 最小化 / 缩略图注册失败：灰底 + 应用图标占位
            if (it.IsMinimized || !_thumbs.ContainsKey(it.Hwnd))
            {
                using (var bg = new SolidBrush(Color.FromArgb(26, _theme.SubText)))
                    FillRounded(g, bg, area, _radiusCard);
                var icon = GetIcon(it.Hwnd);
                if (icon != null)
                {
                    int sz = Math.Min(area.Width, area.Height) / 3;
                    if (sz < 16) sz = 16;
                    var ir = new Rectangle(area.X + (area.Width - sz) / 2,
                                           area.Y + (area.Height - sz) / 2, sz, sz);
                    try { g.DrawImage(icon, ir); } catch { }
                }
            }
        }

        private void DrawInfo(Graphics g, WindowInfo it, Rectangle card, bool sel)
        {
            int stripY = card.Bottom - _infoH;
            int iconX = card.X + (int)(8 * _display.Scale);
            int iconY = stripY + (_infoH - _iconSize) / 2;

            var icon = GetIcon(it.Hwnd);
            if (icon != null)
            {
                try { g.DrawImage(icon, new Rectangle(iconX, iconY, _iconSize, _iconSize)); }
                catch { }
            }

            int textX = iconX + _iconSize + (int)(6 * _display.Scale);
            int textW = card.Width - (textX - card.X) - (int)(10 * _display.Scale);
            if (textW < 10) textW = 10;

            // 标题
            int titleY = stripY + (int)(4 * _display.Scale);
            var col = _theme.Text;
            var sz = TextRenderer.MeasureText(it.Title, _titleFont, new Size(textW, _infoH),
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, it.Title, _titleFont,
                new Rectangle(textX, titleY, textW, sz.Height), col,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // 副标题（应用名，分组时附窗口数）
            int subY = titleY + sz.Height + (int)(1 * _display.Scale);
            if (subY + 12 < card.Bottom)
            {
                string sub = it.GroupCount > 1 ? it.AppName + " · " + it.GroupCount + " 个窗口" : it.AppName;
                TextRenderer.DrawText(g, sub, _subFont,
                    new Rectangle(textX, subY, textW, _infoH), _theme.SubText,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }

        private void DrawCloseButton(Graphics g, Rectangle card, bool hovered)
        {
            int size = _closeSize;
            var r = new Rectangle(card.Right - size - (int)(6 * _display.Scale),
                                  card.Y + (int)(6 * _display.Scale), size, size);
            if (hovered)
            {
                using (var b = new SolidBrush(_theme.CloseBack))
                    g.FillEllipse(b, r);
                using (var pen = new Pen(_theme.CloseGlyph, 2f))
                {
                    int m = size / 4;
                    g.DrawLine(pen, r.X + m, r.Y + m, r.Right - m, r.Bottom - m);
                    g.DrawLine(pen, r.Right - m, r.Y + m, r.X + m, r.Bottom - m);
                }
            }
            else
            {
                using (var b = new SolidBrush(Color.FromArgb(120, _theme.CloseBack)))
                    g.FillEllipse(b, r);
            }
        }

        private Bitmap GetIcon(IntPtr hwnd)
        {
            Bitmap b = null;
            if (_icons.TryGetValue(hwnd, out b) && b != null)
                return b;
            try
            {
                b = Native.GetWindowIconBitmap(hwnd);
                if (b != null)
                {
                    _icons[hwnd] = b;
                    return b;
                }
            }
            catch { }
            return null;
        }

        // ==================== 命中测试 ====================

        public int HitCard(Point pt)
        {
            if (!ClipArea().Contains(pt))
                return -1;
            for (int i = 0; i < _items.Count; i++)
            {
                var r = ScaleRect(CardRect(i), _items[i].Hwnd == _selected ? 1.03 : 1.0);
                if (r.Contains(pt))
                    return i;
            }
            return -1;
        }

        private bool HitClose(Point pt, out int index)
        {
            index = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Hwnd != _hovered && _items[i].Hwnd != _selected)
                    continue;
                var r = CardRect(i);
                var c = new Rectangle(r.Right - _closeSize - (int)(6 * _display.Scale),
                                      r.Y + (int)(6 * _display.Scale), _closeSize, _closeSize);
                if (c.Contains(pt))
                {
                    index = i;
                    return true;
                }
            }
            return false;
        }

        private Rectangle ModeBtnRect()
        {
            int size = _btnSize > 0 ? _btnSize : 32;
            int x = _panelW - _pad - size;
            int y = Math.Max(0, (_headerH - size) / 2);
            return new Rectangle(x, y, size, size);
        }

        private bool HitModeBtn(Point pt)
        {
            return _showModeBtn && _panelW > 0 && ModeBtnRect().Contains(pt);
        }

        private void DrawModeButton(Graphics g)
        {
            if (!_showModeBtn || _panelW <= 0 || _headerH <= 0)
                return;
            var r = ModeBtnRect();

            if (_modeBtnHover)
            {
                using (var br = new SolidBrush(_theme.CardBack))
                    FillRounded(g, br, r, _radiusCard);
                using (var pen = new Pen(_theme.CardBorder, 1f))
                    DrawRounded(g, pen, r, _radiusCard);
            }

            // 双屏图标
            using (var pen = new Pen(_theme.SubText, 1.6f))
            {
                int w = (int)(r.Width * 0.32);
                int h = (int)(r.Height * 0.24);
                if (w < 6) w = 6;
                if (h < 5) h = 5;
                var a = new Rectangle(r.X + (int)(r.Width * 0.20), r.Y + (int)(r.Height * 0.38), w, h);
                var b = new Rectangle(r.X + (int)(r.Width * 0.44), r.Y + (int)(r.Height * 0.32), w, h);
                g.DrawRectangle(pen, a);
                g.DrawRectangle(pen, b);
            }

            if (_modeBtnHover)
                DrawModeTooltip(g, r);
        }

        private void DrawModeTooltip(Graphics g, Rectangle btn)
        {
            string text = _allMode ? "切换到光标屏聚焦视图 (Alt+`)" : "切换到所有屏幕视图 (Alt+`)";
            var f = _subFont;
            var sz = TextRenderer.MeasureText(text, f);
            int w = sz.Width + 16;
            int h = sz.Height + 10;
            int x = btn.Right - w;
            if (x < 4) x = 4;
            int y = btn.Bottom + 6;
            if (y + h > _panelH) y = btn.Y - h - 6;
            var rect = new Rectangle(x, y, w, h);
            using (var br = new SolidBrush(Color.FromArgb(238, 28, 28, 28)))
                FillRounded(g, br, rect, 4);
            TextRenderer.DrawText(g, text, f, new Point(rect.X + 8, rect.Y + 5), Color.White,
                TextFormatFlags.NoPadding);
        }

        // ==================== 鼠标 ====================

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_anchorValid)
            {
                int dx = Math.Abs(e.X - _anchorPt.X);
                int dy = Math.Abs(e.Y - _anchorPt.Y);
                if (dx < AnchorEpsilon && dy < AnchorEpsilon)
                    return;                     // 装弹：忽略系统补发的合成移动
                _anchorValid = false;
            }

            bool mh = HitModeBtn(e.Location);
            if (mh != _modeBtnHover)
            {
                _modeBtnHover = mh;
                Invalidate();
            }
            if (mh)
            {
                SetHovered(IntPtr.Zero);
                return;
            }

            int closeIdx;
            if (HitClose(e.Location, out closeIdx))
            {
                SetHovered(_items[closeIdx].Hwnd);
                return;
            }

            int idx = HitCard(e.Location);
            SetHovered(idx >= 0 ? _items[idx].Hwnd : IntPtr.Zero);
        }

        private void SetHovered(IntPtr hwnd)
        {
            if (_hovered == hwnd)
                return;
            _hovered = hwnd;
            Invalidate();
            if (hwnd != IntPtr.Zero && ItemHovered != null)
                ItemHovered(hwnd);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hovered != IntPtr.Zero || _modeBtnHover)
            {
                _hovered = IntPtr.Zero;
                _modeBtnHover = false;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
                return;
            if (HitModeBtn(e.Location))
            {
                if (ModeToggleRequested != null)
                    ModeToggleRequested();
                return;
            }
            int closeIdx;
            if (HitClose(e.Location, out closeIdx))
            {
                if (CloseRequested != null)
                    CloseRequested(_items[closeIdx].Hwnd);
                return;
            }
            int idx = HitCard(e.Location);
            if (idx >= 0 && ItemActivated != null)
                ItemActivated(_items[idx].Hwnd);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (WheelOver != null)
                WheelOver(e.Delta);
        }

        public void ExternalWheel(int delta)
        {
            if (WheelOver != null)
                WheelOver(delta);
        }

        // ==================== 滚动 ====================

        public void ScrollBy(int cardSteps)
        {
            if (!_scrollNeeded)
                return;
            _scrollPx += cardSteps * (_cardH + _gap);
            if (_scrollPx < 0) _scrollPx = 0;
            if (_scrollPx > _scrollMax) _scrollPx = _scrollMax;
            UpdateThumbnails();
            Invalidate();
        }

        public void EnsureSelectionVisible()
        {
            int idx = IndexOf(_selected);
            if (idx < 0)
                return;
            int row = idx / Math.Max(1, _cols);
            int firstRow = _scrollPx / Math.Max(1, _cardH + _gap);
            if (row < firstRow)
                _scrollPx = row * (_cardH + _gap);
            else if (row >= firstRow + _visibleRows)
                _scrollPx = (row - _visibleRows + 1) * (_cardH + _gap);
            if (_scrollPx < 0) _scrollPx = 0;
            if (_scrollPx > _scrollMax) _scrollPx = _scrollMax;
            Invalidate();
        }

        // ==================== 背景样式 ====================

        public void ApplyBackdrop()
        {
            try
            {
                switch (_settings.BackMode)
                {
                    case PanelBackMode.Translucent:
                        Native.SetLayeredWindowAttributes(Handle, 0, (byte)(_theme.PanelBackTrans.A), Native.LWA_ALPHA);
                        break;
                    case PanelBackMode.Acrylic:
                        {
                            int abgr = (_theme.PanelBackTrans.A << 24)
                                     | (_theme.PanelBackTrans.B << 16)
                                     | (_theme.PanelBackTrans.G << 8)
                                     | _theme.PanelBackTrans.R;
                            Native.EnableAcrylic(Handle, abgr);
                        }
                        break;
                    default:
                        // 不透明：不加任何分层属性，保证 DWM 实时缩略图可正常渲染。
                        break;
                }
            }
            catch { }
        }

        public bool ContainsScreenPoint(Point pt)
        {
            if (!IsHandleCreated || !Visible)
                return false;
            var r = new Rectangle(Location, Size);
            return r.Contains(pt);
        }

        // ==================== 图形辅助 ====================

        private Rectangle ScaleRect(Rectangle r, double f)
        {
            int w = (int)(r.Width * f);
            int h = (int)(r.Height * f);
            int x = r.X + (r.Width - w) / 2;
            int y = r.Y + (r.Height - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        private static Rectangle Inflate(Rectangle r, int d, int radius)
        {
            return new Rectangle(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);
        }

        private static GraphicsPath RoundedPath(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void FillRounded(Graphics g, Brush b, Rectangle r, int radius)
        {
            using (var path = RoundedPath(r, radius))
                g.FillPath(b, path);
        }

        private void DrawRounded(Graphics g, Pen p, Rectangle r, int radius)
        {
            using (var path = RoundedPath(r, radius))
                g.DrawPath(p, path);
        }

        // ==================== 释放 ====================

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopAnimTimer();
                ReleaseAllThumbnails();
                foreach (var b in _captures.Values)
                    if (b != null) b.Dispose();
                _captures.Clear();
                foreach (var b in _icons.Values)
                    if (b != null) b.Dispose();
                _icons.Clear();
                for (int i = 0; i < _fonts.Count; i++)
                    _fonts[i].Dispose();
                _fonts.Clear();
            }
            base.Dispose(disposing);
        }

        public void ReleaseAllThumbnails()
        {
            foreach (var t in _thumbs.Values)
            {
                try { Native.DwmUnregisterThumbnail(t); } catch { }
            }
            _thumbs.Clear();
        }
    }
}
