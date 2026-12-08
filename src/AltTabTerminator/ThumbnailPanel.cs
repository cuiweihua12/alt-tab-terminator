using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 切换面板：深色圆角卡片，按 16:9 网格排列（按窗口数自适应行列），
    /// 缩略图用 DWM 实时缩略图、最小化窗口用静态快照回退，卡片底部一行显示图标与标题。
    /// 所有尺寸按目标显示器 DPI 缩放。
    /// </summary>
    internal sealed class ThumbnailPanel : Form
    {
        // ---- 布局基准（单位 DIP，96 DPI）----
        private const int BasePad = 24;          // 面板内边距（规范 2.1）
        private const int BaseGap = 16;          // 卡片间距（规范 2.1）
        private const int BaseCardW = 240;       // 单卡片最大宽度（规范 2.2：240×135）
        private const int MinCardW = 140;        // 单卡片最小宽度（低于此不再缩，改为滚动）
        private const int BasePanelMaxW = 1600;  // 面板绝对宽度上限（安全阀，规范无硬上限）
        private const int InfoStripH = 28;       // 卡片底部信息栏高度（规范 2.3）
        private const int IconSize = 16;         // 信息栏应用图标尺寸（规范 2.3）
        private const int RadiusPanel = 8;       // 面板圆角（规范 1.2）
        private const int RadiusCard = 6;        // 卡片圆角（规范 1.2）

        private static readonly Color PanelBack = Color.FromArgb(31, 31, 31);
        private static readonly Color CardBack = Color.FromArgb(45, 45, 45);      // #2D2D2D
        private static readonly Color SelCardBack = Color.FromArgb(53, 53, 53);
        private static readonly Color SelBorder = Color.FromArgb(76, 194, 255);   // #4CC2FF
        private static readonly Color GlowColor = Color.FromArgb(51, 76, 194, 255); // 外发光 0.2
        private static readonly Color TextColor = Color.FromArgb(255, 255, 255);
        private static readonly Color SubTextColor = Color.FromArgb(204, 204, 204);
        private static readonly Color ThumbBack = Color.FromArgb(20, 20, 20);
        private static readonly Color ThumbBorder = Color.FromArgb(72, 72, 72);

        private List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel;

        // 悬停装弹：面板弹出瞬间系统会把光标所在卡片送一次合成鼠标移动事件，
        // 此时不能让鼠标抢走键盘选择；只有鼠标真正移动超过阈值后才允许悬停改选。
        // （规范 4.2「鼠标跟手」的例外条款，见设计规范 v1.2 第 4.2 节）
        private const int HoverArmDIP = 8;
        private bool _hoverArmed;
        private Point _anchorMouse;

        private float _scale = 1f;
        private int _padX, _padY, _gap;
        private int _cardW, _cardH;
        private int _cols = 1, _rows = 1;
        private int _panelW, _panelH;
        private int _contentH;
        private int _scroll;
        private int _maxScroll;

        // 缩略图池：按窗口句柄持久登记，跨多次弹出复用（规范 7.2「注册一次」）
        private readonly Dictionary<IntPtr, IntPtr> _thumbs = new Dictionary<IntPtr, IntPtr>();
        private readonly Dictionary<IntPtr, Bitmap> _captures = new Dictionary<IntPtr, Bitmap>();
        private readonly Dictionary<IntPtr, Bitmap> _icons = new Dictionary<IntPtr, Bitmap>();

        private readonly Font _titleFont;
        private readonly Font _subFont;

        public event Action<IntPtr> RowActivated;

        public ThumbnailPanel()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = PanelBack;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.ResizeRedraw, true);

            _titleFont = new Font(PickFamily(), 10.5f, FontStyle.Regular, GraphicsUnit.Point);
            _subFont = new Font(PickFamily(), 9f, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static string PickFamily()
        {
            // 规范 1.2：优先 Segoe UI Variable，中文回退微软雅黑
            foreach (var name in new[] { "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI", "Microsoft YaHei UI" })
            {
                try
                {
                    using (var f = new FontFamily(name))
                    {
                        if (f != null)
                            return name;
                    }
                }
                catch { }
            }
            return "Arial";
        }

        private int S(int v)
        {
            return (int)Math.Round(v * _scale);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_NOACTIVATE;   // 不抢焦点
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;   // 不出现在 Alt+Tab
                return cp;
            }
        }

        // ==================== 对外接口 ====================

        public void ShowList(List<WindowInfo> items, int sel, Rectangle work, IntPtr monitor)
        {
            _items = new List<WindowInfo>(items);
            _sel = sel;

            _scale = Native.GetMonitorScale(monitor);
            if (_scale <= 0.01f) _scale = 1f;

            IntPtr h = Handle; // 确保句柄已创建

            ComputeLayout(work, _items.Count);
            PruneCaches();

            ClientSize = new Size(_panelW, _panelH);
            ApplyRoundRegion();

            int x = work.Left + (work.Width - _panelW) / 2;
            int y = work.Top + (work.Height - _panelH) / 2;
            Location = new Point(x, y);

            UpdateThumbnails();

            // 重置悬停装弹：记录弹出瞬间光标位置，短暂静止期内悬停不接管选择
            _hoverArmed = false;
            _anchorMouse = Cursor.Position;

            Invalidate();
            if (!Visible)
                Show();

            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        public void SelectIndex(int idx)
        {
            _sel = idx;
            EnsureVisible(idx);
            Invalidate();
        }

        public void HidePanel()
        {
            // 缩略图保持登记（池化），仅在退出进程时统一释放；下次弹出直接复用，消除顿挫。
            if (Visible)
                Hide();
        }

        // ==================== 布局 ====================

        private void ComputeLayout(Rectangle work, int n)
        {
            _padX = S(BasePad);
            _padY = S(BasePad);
            _gap = S(BaseGap);

            // 规范 2.1：最大宽度 = 工作区 90%，最大高度 = 工作区 60%
            int maxW = Math.Min(S(BasePanelMaxW), (int)Math.Round(work.Width * 0.90));
            maxW = Math.Max(maxW, S(400));
            int maxH = Math.Max(S(220), (int)Math.Round(work.Height * 0.60));

            int availW = Math.Max(S(200), maxW - _padX * 2);
            int availH = Math.Max(S(120), maxH - _padY * 2);

            int maxCardW = S(BaseCardW);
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
                    bestCardW = cw;
                    bestCols = cols;
                    bestRows = rows;
                }
            }

            if (bestCols == 0)
            {
                // 窗口过多，任何行列都放不下：退到最小卡片尺寸，超出部分用滚轮滚动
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
            _panelH = Math.Min(maxH, Math.Max(S(160), _contentH + _padY * 2));
            _maxScroll = Math.Max(0, _contentH - (_panelH - _padY * 2));
            _scroll = 0;
        }

        private Rectangle CardRect(int i)
        {
            if (_cardW <= 0 || _cardH <= 0)
                return Rectangle.Empty;
            int r = i / _cols, c = i % _cols;
            int inRow = Math.Min(_cols, _items.Count - r * _cols);
            int rowW = inRow * _cardW + (inRow - 1) * _gap;
            int x0 = (ClientSize.Width - rowW) / 2;
            int x = x0 + c * (_cardW + _gap);
            int y = _padY + r * (_cardH + _gap) - _scroll;
            return new Rectangle(x, y, _cardW, _cardH);
        }

        /// <summary>卡片内缩略图区域（卡片上方，留出底部信息栏）。</summary>
        private Rectangle CardThumbRect(int i)
        {
            var card = CardRect(i);
            int inset = S(3);
            int strip = S(InfoStripH);
            return new Rectangle(card.X + inset, card.Y + inset,
                Math.Max(1, card.Width - inset * 2),
                Math.Max(1, card.Height - strip - inset * 2));
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (CardRect(i).Contains(p))
                    return i;
            }
            return -1;
        }

        private void EnsureVisible(int idx)
        {
            if (_maxScroll <= 0 || _cardW <= 0)
                return;
            int r = idx / _cols;
            int top = r * (_cardH + _gap);
            int bottom = top + _cardH;
            int viewTop = _scroll;
            int viewBottom = _scroll + (_panelH - _padY * 2);
            if (top < viewTop)
                _scroll = Math.Max(0, top);
            else if (bottom > viewBottom)
                _scroll = Math.Min(_maxScroll, bottom - (_panelH - _padY * 2));
        }

        private void ApplyRoundRegion()
        {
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
            if (d <= 0 || r.Width <= 0 || r.Height <= 0)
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

        // ==================== 缩略图池 ====================

        /// <summary>清理已消失窗口的缩略图 / 截图 / 图标缓存。</summary>
        private void PruneCaches()
        {
            var alive = new HashSet<IntPtr>();
            for (int i = 0; i < _items.Count; i++)
                alive.Add(_items[i].Hwnd);

            var dead = new List<IntPtr>();
            foreach (var kv in _thumbs)
                if (!alive.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var k in dead)
            {
                try { Native.DwmUnregisterThumbnail(_thumbs[k]); } catch { }
                _thumbs.Remove(k);
            }

            var deadCap = new List<IntPtr>();
            foreach (var k in _captures.Keys)
                if (!alive.Contains(k)) deadCap.Add(k);
            foreach (var k in deadCap)
            {
                var b = _captures[k];
                _captures.Remove(k);
                if (b != null) b.Dispose();
            }

            var deadIcon = new List<IntPtr>();
            foreach (var k in _icons.Keys)
                if (!alive.Contains(k)) deadIcon.Add(k);
            foreach (var k in deadIcon)
            {
                var b = _icons[k];
                _icons.Remove(k);
                if (b != null) b.Dispose();
            }
        }

        /// <summary>
        /// 登记 / 更新所有卡片的缩略图：新窗口增量注册，已登记的只更新目标矩形，
        /// 最小化或注册失败的窗口退回静态快照。
        /// </summary>
        private void UpdateThumbnails()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                Rectangle cell = CardThumbRect(i);
                Rectangle tr = FitTarget(it, cell);

                if (it.IsMinimized)
                {
                    // 最小化窗口 DWM 缩略图不可用 -> 静态快照（每个窗口只抓一次）
                    IntPtr oldThumb;
                    if (_thumbs.TryGetValue(it.Hwnd, out oldThumb))
                    {
                        try { Native.DwmUnregisterThumbnail(oldThumb); } catch { }
                        _thumbs.Remove(it.Hwnd);
                    }
                    if (!_captures.ContainsKey(it.Hwnd))
                    {
                        var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                        if (bmp != null)
                            _captures[it.Hwnd] = bmp;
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
                        if (_captures.TryGetValue(it.Hwnd, out old))
                        {
                            _captures.Remove(it.Hwnd);
                            if (old != null) old.Dispose();
                        }
                    }
                    else
                    {
                        thumb = IntPtr.Zero;
                        if (!_captures.ContainsKey(it.Hwnd))
                        {
                            var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                            if (bmp != null)
                                _captures[it.Hwnd] = bmp;
                        }
                    }
                }

                if (thumb != IntPtr.Zero)
                {
                    var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                    props.dwFlags = Native.DWM_TNP_RECTDESTINATION
                                  | Native.DWM_TNP_VISIBLE
                                  | Native.DWM_TNP_OPACITY;
                    // rcDestination 使用目标窗口客户区坐标（物理像素），与下方绘制坐标一致
                    props.rcDestination = Native.ToRECT(tr);
                    props.opacity = 255;
                    props.fVisible = true;
                    Native.DwmUpdateThumbnailProperties(thumb, ref props);
                }
            }
        }

        private void ReleaseAllThumbnails()
        {
            foreach (var kv in _thumbs)
            {
                try { Native.DwmUnregisterThumbnail(kv.Value); } catch { }
            }
            _thumbs.Clear();
        }

        /// <summary>按窗口真实宽高比把画面 contain 进单元，避免拉伸变形。</summary>
        private static Rectangle FitTarget(WindowInfo it, Rectangle cell)
        {
            double sw = it.Rect.Width, sh = it.Rect.Height;
            if (sw <= 0 || sh <= 0)
                return cell;

            double scale = Math.Min(cell.Width / sw, cell.Height / sh);
            int w = Math.Max(1, (int)(sw * scale));
            int h = Math.Max(1, (int)(sh * scale));
            return new Rectangle(cell.X + (cell.Width - w) / 2,
                                 cell.Y + (cell.Height - h) / 2, w, h);
        }

        // ==================== 绘制 ====================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var b = new SolidBrush(PanelBack))
                g.FillRectangle(b, ClientRectangle);

            for (int i = 0; i < _items.Count; i++)
                DrawCard(g, i);

            using (var pen = new Pen(Color.FromArgb(60, 60, 60)))
            using (var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), S(RadiusPanel)))
                g.DrawPath(pen, path);
        }

        private void DrawCard(Graphics g, int i)
        {
            var it = _items[i];
            var card = CardRect(i);
            if (card.Bottom < 0 || card.Top > ClientSize.Height)
                return;

            bool sel = (i == _sel);

            if (sel)
                DrawGlow(g, card);

            using (var path = RoundedRect(card, S(RadiusCard)))
            {
                using (var b = new SolidBrush(sel ? SelCardBack : CardBack))
                    g.FillPath(b, path);
                using (var pen = new Pen(sel ? SelBorder : Color.FromArgb(60, 60, 60),
                                         sel ? Math.Max(1.5f, 1.5f * _scale) : Math.Max(1f, 1f * _scale)))
                    g.DrawPath(pen, path);
            }

            var cell = CardThumbRect(i);

            // 缩略图底板（实时缩略图由 DWM 绘制在其上；最小化窗口画静态快照）
            using (var b = new SolidBrush(ThumbBack))
                g.FillRectangle(b, cell);

            Bitmap cap;
            if (_captures.TryGetValue(it.Hwnd, out cap))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(cap, FitInside(cap.Size, cell));
            }

            using (var pen = new Pen(ThumbBorder))
                g.DrawRectangle(pen, cell.X, cell.Y, cell.Width - 1, cell.Height - 1);

            // ---- 底部信息栏：图标 + 单行标题 ----
            int stripY = card.Bottom - S(InfoStripH);
            int textX = card.X + S(8);
            int textRight = card.Right - S(8);

            var icon = GetIcon(it.Hwnd);
            if (icon != null)
            {
                int isz = S(IconSize);
                g.DrawImage(icon, new Rectangle(textX, stripY + (S(InfoStripH) - isz) / 2, isz, isz));
                textX += isz + S(8);
            }

            int titleW = Math.Max(20, textRight - textX);
            var titleRect = new Rectangle(textX, stripY, titleW, S(InfoStripH));
            TextRenderer.DrawText(g, it.Title, _titleFont, titleRect,
                sel ? TextColor : Color.FromArgb(230, 230, 230),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.SingleLine);

            if (it.IsMinimized)
            {
                string tag = "已最小化";
                var sz = TextRenderer.MeasureText(g, tag, _subFont);
                var tagRect = new Rectangle(card.Right - sz.Width - S(10), stripY + S(2), sz.Width, S(InfoStripH) - S(4));
                TextRenderer.DrawText(g, tag, _subFont, tagRect, SubTextColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private void DrawGlow(Graphics g, Rectangle card)
        {
            int spread = S(4);
            for (int k = spread; k >= 1; k--)
            {
                var r = new Rectangle(card.X - k, card.Y - k, card.Width + k * 2, card.Height + k * 2);
                using (var path = RoundedRect(r, S(RadiusCard) + k))
                using (var pen = new Pen(GlowColor, Math.Max(1f, 1f * _scale)))
                    g.DrawPath(pen, path);
            }
        }

        private static Rectangle FitInside(Size src, Rectangle dest)
        {
            if (src.Width <= 0 || src.Height <= 0)
                return dest;
            double scale = Math.Min((double)dest.Width / src.Width, (double)dest.Height / src.Height);
            int w = Math.Max(1, (int)(src.Width * scale));
            int h = Math.Max(1, (int)(src.Height * scale));
            return new Rectangle(dest.X + (dest.Width - w) / 2, dest.Y + (dest.Height - h) / 2, w, h);
        }

        private Bitmap GetIcon(IntPtr hwnd)
        {
            Bitmap cached;
            if (_icons.TryGetValue(hwnd, out cached))
                return cached;
            Bitmap bmp = null;
            try
            {
                // Icon.FromHandle 包装的是系统图标句柄，用后必须释放包装对象，
                // 否则长时间运行会累积 GDI 句柄。
                using (var ico = Native.GetWindowIcon(hwnd))
                {
                    if (ico != null)
                        bmp = ico.ToBitmap();
                }
            }
            catch { bmp = null; }
            _icons[hwnd] = bmp;
            return bmp;
        }

        // ==================== 鼠标 ====================

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_items.Count == 0)
                return;

            // 弹出后等鼠标真正移动超过阈值（约 8 DIP）才装弹，避免弹出瞬间的
            // 合成移动事件把键盘选中项抢走（表现为“第一次 Tab 先往上跳”）。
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
                _sel = i;
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_maxScroll <= 0)
                return;
            _scroll -= Math.Sign(e.Delta) * S(24);
            if (_scroll < 0) _scroll = 0;
            if (_scroll > _maxScroll) _scroll = _maxScroll;
            // 滚动后重排缩略图目标矩形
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
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || _items.Count == 0)
                return;
            int i = HitTest(e.Location);
            if (i < 0)
                return;
            var hwnd = _items[i].Hwnd;
            if (RowActivated != null)
                RowActivated(hwnd);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseAllThumbnails();
                foreach (var b in _captures.Values)
                    if (b != null) b.Dispose();
                _captures.Clear();
                foreach (var b in _icons.Values)
                    if (b != null) b.Dispose();
                _icons.Clear();
                _titleFont.Dispose();
                _subFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
