using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 切换面板：深色圆角卡片，每行左侧为大尺寸窗口实时缩略图（按窗口真实比例缩放），
    /// 右侧为应用图标、标题与应用名。选中行高亮并带左侧亮条，支持鼠标悬停选择与点击切换。
    /// 所有尺寸按目标显示器 DPI 缩放。
    /// </summary>
    internal sealed class ThumbnailPanel : Form
    {
        private const int BasePadX = 12;
        private const int BasePadY = 12;
        private const int BaseRowH = 168;
        private const int BaseMinRowH = 96;
        private const int BaseRowGap = 10;
        private const int BaseThumbW = 300;   // 基准缩略单元宽（行高未压缩时）
        private const int BaseThumbH = 140;   // 基准缩略单元高
        private const int BasePanelMaxW = 880;

        private static readonly Color CardBack = Color.FromArgb(32, 32, 33);
        private static readonly Color SelBack = Color.FromArgb(38, 80, 128);
        private static readonly Color SelBorder = Color.FromArgb(84, 172, 255);
        private static readonly Color SelBar = Color.FromArgb(110, 190, 255);
        private static readonly Color TextColor = Color.FromArgb(242, 242, 242);
        private static readonly Color SubTextColor = Color.FromArgb(158, 158, 158);
        private static readonly Color ThumbBack = Color.FromArgb(20, 20, 20);
        private static readonly Color ThumbBorder = Color.FromArgb(72, 72, 72);

        private List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel;

        // 悬停装弹：面板弹出瞬间系统会把光标所在行送一次鼠标移动事件，
        // 此时不能让鼠标抢走键盘选择；只有鼠标真正移动超过阈值后才允许悬停改选。
        private bool _hoverArmed;
        private Point _anchorMouse;

        private float _scale = 1f;
        private int _padX = BasePadX, _padY = BasePadY;
        private int _rowH = BaseRowH, _rowGap = BaseRowGap;
        private int _thumbW = BaseThumbW, _thumbH = BaseThumbH;

        private readonly List<IntPtr> _thumbs = new List<IntPtr>();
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
            BackColor = CardBack;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.ResizeRedraw, true);

            _titleFont = new Font(PickFamily(), 12.5f, FontStyle.Regular, GraphicsUnit.Point);
            _subFont = new Font(PickFamily(), 10f, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static string PickFamily()
        {
            foreach (var name in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" })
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
            _padX = S(BasePadX);
            _padY = S(BasePadY);
            _rowGap = S(BaseRowGap);
            _rowH = S(BaseRowH);

            int n = _items.Count;
            int maxH = Math.Max(S(240), work.Height - S(60));
            if (n > 0 && _padY * 2 + n * _rowH > maxH)
                _rowH = Math.Max(S(BaseMinRowH), (maxH - _padY * 2) / n);

            // 缩略单元高度随行高缩放，宽度保持 15:7 的基准单元比例
            _thumbH = Math.Max(S(56), _rowH - S(28));
            _thumbW = (int)Math.Round(_thumbH * (BaseThumbW / (double)BaseThumbH));

            int width = Math.Min(S(BasePanelMaxW),
                work.Width - S(40));
            width = Math.Max(width, _thumbW + S(420));
            int height = _padY * 2 + Math.Max(1, n) * _rowH;
            if (height > maxH) height = maxH;

            IntPtr h = Handle; // 确保句柄已创建

            ClientSize = new Size(width, height);
            ApplyRoundRegion();

            int x = work.Left + (work.Width - width) / 2;
            int y = work.Top + (work.Height - height) / 2;
            Location = new Point(x, y);

            if (_icons.Count > 400)
                ClearIcons();

            ReleaseThumbnails();
            BuildCaptures();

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
            Invalidate();
        }

        public void HidePanel()
        {
            ReleaseThumbnails();
            if (Visible)
                Hide();
        }

        // ==================== 缩略图注册 ====================

        private void ReleaseThumbnails()
        {
            foreach (var t in _thumbs)
            {
                try { Native.DwmUnregisterThumbnail(t); } catch { }
            }
            _thumbs.Clear();

            foreach (var b in _captures.Values)
            {
                try { b.Dispose(); } catch { }
            }
            _captures.Clear();
        }

        private void BuildCaptures()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                Rectangle cell = ThumbCell(i);
                Rectangle tr = FitTarget(it, cell);

                if (it.IsMinimized)
                {
                    var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                    if (bmp != null)
                        _captures[it.Hwnd] = bmp;
                    continue;
                }

                IntPtr thumb;
                int hr = Native.DwmRegisterThumbnail(Handle, it.Hwnd, out thumb);
                if (hr == 0 && thumb != IntPtr.Zero)
                {
                    var props = new Native.DWM_THUMBNAIL_PROPERTIES();
                    props.dwFlags = Native.DWM_TNP_RECTDESTINATION
                                  | Native.DWM_TNP_VISIBLE
                                  | Native.DWM_TNP_OPACITY;
                    props.rcDestination = Native.ToRECT(tr);
                    props.opacity = 255;
                    props.fVisible = true;
                    Native.DwmUpdateThumbnailProperties(thumb, ref props);
                    _thumbs.Add(thumb);
                }
                else
                {
                    var bmp = WindowInfo.CaptureBitmap(it.Hwnd, 1400, 900);
                    if (bmp != null)
                        _captures[it.Hwnd] = bmp;
                }
            }
        }

        private void ApplyRoundRegion()
        {
            try
            {
                using (var path = RoundedRect(new Rectangle(0, 0, Width, Height), S(12)))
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

        // ==================== 布局 ====================

        private Rectangle RowRect(int i)
        {
            return new Rectangle(_padX, _padY + i * _rowH,
                Math.Max(10, ClientSize.Width - _padX * 2), _rowH - _rowGap);
        }

        /// <summary>缩略图所在的单元矩形（背景框）。</summary>
        private Rectangle ThumbCell(int i)
        {
            var row = RowRect(i);
            int th = Math.Min(_thumbH, row.Height - S(14));
            int tw = Math.Min(_thumbW, (int)Math.Round(th * (BaseThumbW / (double)BaseThumbH)));
            return new Rectangle(row.X + S(12), row.Y + (row.Height - th) / 2, tw, th);
        }

        /// <summary>按窗口真实宽高比把画面 contain 进单元，DWM 缩略图用，避免拉伸变形。</summary>
        private Rectangle FitTarget(WindowInfo it, Rectangle cell)
        {
            double sw = 0, sh = 0;
            if (it.Rect.Width > 0 && it.Rect.Height > 0)
            {
                sw = it.Rect.Width;
                sh = it.Rect.Height;
            }
            if (sw <= 0 || sh <= 0)
                return cell;

            double scale = Math.Min(cell.Width / sw, cell.Height / sh);
            int w = Math.Max(1, (int)(sw * scale));
            int h = Math.Max(1, (int)(sh * scale));
            return new Rectangle(cell.X + (cell.Width - w) / 2,
                                 cell.Y + (cell.Height - h) / 2, w, h);
        }

        private int RowIndexAt(Point p)
        {
            int i = (p.Y - _padY) / Math.Max(1, _rowH);
            if (i < 0) i = 0;
            if (i >= _items.Count) i = _items.Count - 1;
            return i;
        }

        // ==================== 绘制 ====================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var b = new SolidBrush(CardBack))
                g.FillRectangle(b, ClientRectangle);

            for (int i = 0; i < _items.Count; i++)
                DrawRow(g, i);

            using (var pen = new Pen(Color.FromArgb(64, 64, 64)))
            using (var path = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), S(12)))
                g.DrawPath(pen, path);
        }

        private void DrawRow(Graphics g, int i)
        {
            var it = _items[i];
            var row = RowRect(i);
            bool sel = (i == _sel);

            if (sel)
            {
                using (var path = RoundedRect(row, S(8)))
                {
                    using (var b = new SolidBrush(SelBack))
                        g.FillPath(b, path);
                    using (var pen = new Pen(SelBorder, Math.Max(1.5f, 1.5f * _scale)))
                        g.DrawPath(pen, path);
                }

                // 左侧亮条
                int barH = row.Height / 2;
                using (var b = new SolidBrush(SelBar))
                using (var path = RoundedRect(
                    new Rectangle(row.X + S(4), row.Y + (row.Height - barH) / 2, S(4), barH), S(2)))
                {
                    g.FillPath(b, path);
                }
            }

            var cell = ThumbCell(i);

            // 缩略图底板
            using (var b = new SolidBrush(ThumbBack))
                g.FillRectangle(b, cell);

            Bitmap cap;
            if (_captures.TryGetValue(it.Hwnd, out cap))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(cap, FitInside(cap.Size, cell));
            }

            using (var pen = new Pen(sel ? SelBorder : ThumbBorder))
                g.DrawRectangle(pen, cell.X, cell.Y, cell.Width - 1, cell.Height - 1);

            // ---- 右侧文字区：图标 + 标题 同一行，副标题在其下，整块垂直居中 ----
            int textX = cell.Right + S(18);
            int textRight = row.Right - S(16);
            int textW = Math.Max(40, textRight - textX);

            int iconSize = S(30);
            int titleH = S(26);
            int subH = S(20);
            int blockH = Math.Max(iconSize, titleH) + S(6) + subH;
            int top = row.Y + (row.Height - blockH) / 2;

            var icon = GetIcon(it.Hwnd);
            int titleX = textX;
            if (icon != null)
            {
                g.DrawImage(icon, new Rectangle(textX, top, iconSize, iconSize));
                titleX = textX + iconSize + S(10);
            }

            int titleW = Math.Max(20, textRight - titleX);
            var titleRect = new Rectangle(titleX, top, titleW, titleH);
            TextRenderer.DrawText(g, it.Title, _titleFont, titleRect,
                sel ? Color.White : TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.SingleLine);

            string sub = it.AppName ?? "";
            if (it.IsMinimized)
                sub = string.IsNullOrEmpty(sub) ? "已最小化" : sub + " · 已最小化";
            if (!string.IsNullOrEmpty(sub))
            {
                var subRect = new Rectangle(titleX, top + Math.Max(iconSize, titleH) + S(6),
                    Math.Max(20, textRight - titleX), subH);
                TextRenderer.DrawText(g, sub, _subFont, subRect,
                    sel ? Color.FromArgb(206, 226, 246) : SubTextColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.SingleLine);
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
                var ico = Native.GetWindowIcon(hwnd);
                if (ico != null)
                    bmp = ico.ToBitmap();
            }
            catch { }
            _icons[hwnd] = bmp;
            return bmp;
        }

        private void ClearIcons()
        {
            foreach (var b in _icons.Values)
            {
                if (b != null) b.Dispose();
            }
            _icons.Clear();
        }

        // ==================== 鼠标 ====================

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_items.Count == 0)
                return;

            // 弹出后等鼠标真正移动超过阈值（约 8px）才装弹，避免弹出瞬间的
            // 合成移动事件把键盘选中项抢走（表现为“第一次 Tab 先往上跳”）
            if (!_hoverArmed)
            {
                Point now = Cursor.Position;
                if (Math.Abs(now.X - _anchorMouse.X) < S(8)
                    && Math.Abs(now.Y - _anchorMouse.Y) < S(8))
                    return;
                _hoverArmed = true;
            }

            int i = RowIndexAt(e.Location);
            if (i != _sel)
            {
                _sel = i;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || _items.Count == 0)
                return;
            int i = RowIndexAt(e.Location);
            var hwnd = _items[i].Hwnd;
            if (RowActivated != null)
                RowActivated(hwnd);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseThumbnails();
                foreach (var b in _icons.Values)
                {
                    if (b != null) b.Dispose();
                }
                _icons.Clear();
                _titleFont.Dispose();
                _subFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
