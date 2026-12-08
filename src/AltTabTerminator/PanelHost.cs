using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 面板协调器：枚举与排序窗口、按模式创建 / 复用面板、处理键盘与鼠标导航、
    /// 提交切换、点击关闭窗口，以及在「光标屏聚焦」与「全屏全显」两种模式间切换。
    /// </summary>
    internal sealed class PanelHost
    {
        private readonly AppSettings _settings;
        private readonly MruTracker _mru;

        private Theme _theme;
        private List<DisplayInfo> _displays = new List<DisplayInfo>();
        private readonly List<WindowInfo> _items = new List<WindowInfo>();
        private int _sel = -1;
        private bool _open;
        private bool _allMode;

        private readonly List<AltTabPanel> _panels = new List<AltTabPanel>();
        private bool _panelsAllMode;

        private IntPtr _cursorMonitor;
        private readonly IntPtr[] _noExclude = new IntPtr[0];

        private Timer _liveTimer;

        public event Action<IntPtr> ActivateRequested;

        public PanelHost(AppSettings settings, MruTracker mru)
        {
            _settings = settings;
            _mru = mru;
            _theme = Theme.Create(settings.Theme);
            ReloadDisplays();
        }

        public bool IsOpen { get { return _open; } }
        public bool AllMode { get { return _allMode; } }

        public IntPtr SelectedHwnd
        {
            get { return _sel >= 0 && _sel < _items.Count ? _items[_sel].Hwnd : IntPtr.Zero; }
        }

        public void Rebuild()
        {
            _theme = Theme.Create(_settings.Theme);
            ReloadDisplays();
            DisposeAllPanels();
        }

        private void ReloadDisplays()
        {
            _displays = DisplayManager.Enumerate(_settings.SortByPhysicalPosition, _settings.ScreenNames);
        }

        // ==================== 打开 / 关闭 ====================

        public void Open(bool dirNext, bool allMode)
        {
            _allMode = allMode;
            ReloadDisplays();

            Native.POINT cp;
            Native.GetCursorPos(out cp);
            _cursorMonitor = Native.MonitorFromPoint(cp, Native.MONITOR_DEFAULTTONEAREST);

            BuildItems();

            _sel = ForegroundIndex();
            MoveBy(dirNext ? 1 : -1, true);

            BuildAndShowPanels();
            _open = true;
            StartLive();
        }

        public void ToggleAllMode()
        {
            if (!_open)
                return;
            _allMode = !_allMode;

            IntPtr prev = SelectedHwnd;
            DisposeAllPanels();
            BuildItems();
            int i = prev != IntPtr.Zero ? IndexOfGlobal(prev) : -1;
            _sel = i >= 0 ? i : (_items.Count > 0 ? 0 : -1);

            BuildAndShowPanels();
            StartLive();
        }

        public void Cancel()
        {
            HidePanels();
        }

        public void Commit()
        {
            IntPtr h = SelectedHwnd;
            if (h == IntPtr.Zero)
            {
                Cancel();
                return;
            }
            HidePanels();
            if (ActivateRequested != null)
                ActivateRequested(h);
        }

        public void ActivateHwnd(IntPtr hwnd)
        {
            int i = IndexOfGlobal(hwnd);
            if (i >= 0)
                _sel = i;
            Commit();
        }

        private void HidePanels()
        {
            _open = false;
            StopLive();
            for (int i = 0; i < _panels.Count; i++)
            {
                if (_panels[i].Visible)
                    _panels[i].PlayExitAnimation(null);
            }
            _sel = -1;
        }

        // ==================== 导航 ====================

        public void Next(int dir)
        {
            if (!_open) return;
            MoveBy(dir, true);
        }

        public void MoveArrow(int vk)
        {
            if (!_open) return;
            int step;
            if (!_allMode && (vk == Native.VK_UP || vk == Native.VK_DOWN))
            {
                int cols = Math.Max(1, ActiveCols());
                step = (vk == Native.VK_UP) ? -cols : cols;
            }
            else
            {
                step = (vk == Native.VK_LEFT || vk == Native.VK_UP) ? -1 : 1;
            }
            MoveBy(step, false);
        }

        private int ActiveCols()
        {
            IntPtr mon = MonitorOfSel();
            for (int i = 0; i < _panels.Count; i++)
                if (_panels[i].DisplayHandle == mon)
                    return _panels[i].Columns;
            return 1;
        }

        private void MoveBy(int step, bool wrap)
        {
            IntPtr mon = MonitorOfSel();
            var idxs = IndicesOfMonitor(mon);
            if (idxs.Count == 0)
                return;
            int k = idxs.IndexOf(_sel);
            if (k < 0) k = 0;
            int nk = k + step;
            if (wrap)
                nk = ((nk % idxs.Count) + idxs.Count) % idxs.Count;
            else
            {
                if (nk < 0) nk = 0;
                if (nk >= idxs.Count) nk = idxs.Count - 1;
            }
            SetSel(idxs[nk]);
        }

        private void SetSel(int i)
        {
            _sel = i;
            SyncPanels(true);
        }

        private void SelectByHwnd(IntPtr hwnd)
        {
            int i = IndexOfGlobal(hwnd);
            if (i >= 0)
                SetSel(i);
        }

        public void HandleWheel(System.Drawing.Point pt, int delta)
        {
            if (!_open)
                return;
            IntPtr mon = PanelMonitorAt(pt);
            if (mon == IntPtr.Zero)
                mon = MonitorOfSel();
            var idxs = IndicesOfMonitor(mon);
            if (idxs.Count == 0)
                return;
            if (MonitorOfSel() != mon)
            {
                SetSel(idxs[0]);
            }
            MoveBy(delta > 0 ? -1 : 1, true);
        }

        /// <summary>点击面板之外时关闭面板。返回 true 表示已关闭。</summary>
        public bool HandleOutsideClick(System.Drawing.Point pt)
        {
            if (!_open)
                return false;
            for (int i = 0; i < _panels.Count; i++)
            {
                if (_panels[i].Visible && _panels[i].ContainsScreenPoint(pt))
                    return false;
            }
            Cancel();
            return true;
        }

        // ==================== 关闭窗口（面板保持打开）====================

        public void CloseWindow(IntPtr hwnd)
        {
            Native.PostMessage(hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            _mru.Forget(hwnd);

            int gi = IndexOfGlobal(hwnd);
            if (gi < 0)
                return;
            _items.RemoveAt(gi);
            if (gi < _sel) _sel--;
            if (_sel >= _items.Count) _sel = _items.Count - 1;
            if (_sel < 0 && _items.Count > 0) _sel = 0;

            RefreshPanelContent();
        }

        // ==================== 枚举与排序 ====================

        private void BuildItems()
        {
            var list = new List<WindowInfo>();
            WindowEnumerator.CollectAll(list, _noExclude,
                _settings.ShowMinimized, _settings.ShowAllVirtualDesktops);

            SortList(list);
            ApplyGroupingTo(list);

            if (!_allMode)
                list.RemoveAll(IsNotOnCursorScreen);

            _items.Clear();
            _items.AddRange(list);
        }

        /// <summary>后台线程预热一次枚举：让进程名 / 友好名缓存变热，降低首次弹出顿挫。
        /// 结果丢弃，只求把跨进程查询的缓存填好。</summary>
        public void Prewarm()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var tmp = new List<WindowInfo>();
                    WindowEnumerator.CollectAll(tmp, _noExclude, _settings.ShowMinimized, true);
                }
                catch { }
            });
        }

        // —— 面板打开期间定期重扫，窗口增减时刷新卡片列表（规范 4.3）——

        private void StartLive()
        {
            if (_liveTimer == null)
            {
                _liveTimer = new Timer();
                _liveTimer.Interval = 1200;   // 面板打开期间的重扫间隔；越短越吃 UI 线程，1.2s 已足够“窗口增减即时刷新”
                _liveTimer.Tick += LiveTick;
            }
            _liveTimer.Start();
        }

        private void StopLive()
        {
            if (_liveTimer != null)
                _liveTimer.Stop();
        }

        private void LiveTick(object sender, EventArgs e)
        {
            if (!_open)
            {
                StopLive();
                return;
            }
            RefreshItems();
        }

        private void RefreshItems()
        {
            var fresh = new List<WindowInfo>();
            WindowEnumerator.CollectAll(fresh, _noExclude,
                _settings.ShowMinimized, _settings.ShowAllVirtualDesktops);
            SortList(fresh);
            ApplyGroupingTo(fresh);
            if (!_allMode)
                fresh.RemoveAll(IsNotOnCursorScreen);

            if (fresh.Count == _items.Count)
            {
                bool same = true;
                for (int i = 0; i < fresh.Count; i++)
                    if (fresh[i].Hwnd != _items[i].Hwnd) { same = false; break; }
                if (same)
                    return;
            }

            IntPtr prev = SelectedHwnd;
            _items.Clear();
            _items.AddRange(fresh);
            int i2 = prev != IntPtr.Zero ? IndexOfGlobal(prev) : -1;
            _sel = i2 >= 0 ? i2 : (_items.Count > 0 ? 0 : -1);
            RefreshPanelContent();
        }

        private bool IsNotOnCursorScreen(WindowInfo it)
        {
            return it.Monitor != _cursorMonitor;
        }

        private void SortList(List<WindowInfo> list)
        {
            int n = list.Count;
            if (n <= 1) return;
            var ranks = new int[n];
            int[] order = new int[n];
            for (int i = 0; i < n; i++)
            {
                ranks[i] = _mru.Rank(list[i].Hwnd);
                order[i] = i;
            }
            Array.Sort(order, delegate (int a, int b)
            {
                if (ranks[a] != ranks[b]) return ranks[a].CompareTo(ranks[b]);
                return a.CompareTo(b);
            });
            var copy = new List<WindowInfo>(n);
            for (int i = 0; i < n; i++)
                copy.Add(list[order[i]]);
            list.Clear();
            list.AddRange(copy);
        }

        private void ApplyGroupingTo(List<WindowInfo> list)
        {
            var perGroup = new Dictionary<string, int>();
            var perScreen = new Dictionary<IntPtr, int>();
            for (int i = 0; i < list.Count; i++)
            {
                string gk = GroupKey(list[i]);
                perGroup[gk] = (perGroup.ContainsKey(gk) ? perGroup[gk] : 0) + 1;
                perScreen[list[i].Monitor] = (perScreen.ContainsKey(list[i].Monitor) ? perScreen[list[i].Monitor] : 0) + 1;
            }

            var collapseScreen = new HashSet<IntPtr>();
            foreach (var kv in perScreen)
                if (kv.Value > 20)
                    collapseScreen.Add(kv.Key);
            var collapseGroup = new HashSet<string>();
            foreach (var kv in perGroup)
                if (kv.Value > 6)
                    collapseGroup.Add(kv.Key);

            bool any = _settings.GroupSameApp || collapseScreen.Count > 0 || collapseGroup.Count > 0;
            if (!any)
                return;

            var result = new List<WindowInfo>(list.Count);
            var emitted = new HashSet<string>();
            for (int i = 0; i < list.Count; i++)
            {
                var it = list[i];
                string gk = GroupKey(it);
                bool collapse = _settings.GroupSameApp || collapseScreen.Contains(it.Monitor) || collapseGroup.Contains(gk);
                if (!collapse)
                {
                    result.Add(it);
                    continue;
                }
                if (emitted.Contains(gk))
                    continue;
                emitted.Add(gk);
                it.GroupCount = perGroup[gk];
                result.Add(it);
            }
            list.Clear();
            list.AddRange(result);
        }

        private static string GroupKey(WindowInfo it)
        {
            return it.Monitor.ToInt64().ToString() + "|" + it.ProcessName;
        }

        // ==================== 面板构建 ====================

        private void BuildAndShowPanels()
        {
            bool showLabel = _allMode && _settings.ShowScreenLabels;

            var neededDisplays = new List<DisplayInfo>();
            var neededSubsets = new List<List<WindowInfo>>();
            if (!_allMode)
            {
                var disp = DisplayManager.FindByHandle(_displays, _cursorMonitor);
                if (disp == null && _displays.Count > 0) disp = _displays[0];
                if (disp != null)
                {
                    neededDisplays.Add(disp);
                    neededSubsets.Add(new List<WindowInfo>(_items));
                }
            }
            else
            {
                for (int i = 0; i < _displays.Count; i++)
                {
                    var sub = new List<WindowInfo>();
                    for (int j = 0; j < _items.Count; j++)
                        if (_items[j].Monitor == _displays[i].Handle)
                            sub.Add(_items[j]);
                    neededDisplays.Add(_displays[i]);
                    neededSubsets.Add(sub);
                }
            }

            bool reuse = _panels.Count == neededDisplays.Count && _panelsAllMode == _allMode && _panels.Count > 0;
            if (reuse)
            {
                for (int i = 0; i < _panels.Count; i++)
                    if (_panels[i].DisplayHandle != neededDisplays[i].Handle)
                    { reuse = false; break; }
            }

            if (!reuse)
            {
                DisposeAllPanels();
                for (int i = 0; i < neededDisplays.Count; i++)
                {
                    var p = new AltTabPanel(neededDisplays[i], _settings, _theme, _allMode, showLabel);
                    WirePanel(p);
                    _panels.Add(p);
                }
                _panelsAllMode = _allMode;
            }

            for (int i = 0; i < _panels.Count; i++)
            {
                _panels[i].SetContent(neededSubsets[i]);
                IntPtr selH = SelectedHwnd;
                bool inSub = _panels[i].IndexOf(selH) >= 0;
                _panels[i].SetSelection(inSub ? selH : IntPtr.Zero, false);
                if (!_panels[i].Visible)
                    _panels[i].ShowForDisplay();
                else
                    _panels[i].Invalidate();
            }
        }

        private void RefreshPanelContent()
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                List<WindowInfo> sub;
                if (!_allMode)
                {
                    sub = new List<WindowInfo>(_items);
                }
                else
                {
                    sub = new List<WindowInfo>();
                    for (int j = 0; j < _items.Count; j++)
                        if (_items[j].Monitor == _panels[i].DisplayHandle)
                            sub.Add(_items[j]);
                }
                _panels[i].SetContent(sub);
                IntPtr selH = SelectedHwnd;
                bool inSub = _panels[i].IndexOf(selH) >= 0;
                _panels[i].SetSelection(inSub ? selH : IntPtr.Zero, false);
                _panels[i].Invalidate();
            }
        }

        private void WirePanel(AltTabPanel p)
        {
            p.ItemHovered += SelectByHwnd;
            p.ItemActivated += ActivateHwnd;
            p.CloseRequested += CloseWindow;
            p.ModeToggleRequested += delegate { ToggleAllMode(); };
            p.WheelOver += delegate (int d)
            {
                Native.POINT cp;
                if (Native.GetCursorPos(out cp))
                    HandleWheel(new System.Drawing.Point(cp.X, cp.Y), d);
            };
        }

        private void SyncPanels(bool animate)
        {
            IntPtr selH = SelectedHwnd;
            for (int i = 0; i < _panels.Count; i++)
            {
                bool inSub = _panels[i].IndexOf(selH) >= 0;
                _panels[i].SetSelection(inSub ? selH : IntPtr.Zero, animate);
                if (inSub)
                    _panels[i].EnsureSelectionVisible();
            }
        }

        public void Dispose()
        {
            StopLive();
            if (_liveTimer != null)
            {
                _liveTimer.Tick -= LiveTick;
                _liveTimer.Dispose();
                _liveTimer = null;
            }
            DisposeAllPanels();
        }

        private void DisposeAllPanels()
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                try { _panels[i].ReleaseAllThumbnails(); } catch { }
                _panels[i].Dispose();
            }
            _panels.Clear();
        }

        // ==================== 查询辅助 ====================

        private int IndexOfGlobal(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return -1;
            for (int i = 0; i < _items.Count; i++)
                if (_items[i].Hwnd == hwnd)
                    return i;
            return -1;
        }

        private int ForegroundIndex()
        {
            return IndexOfGlobal(Native.GetForegroundWindow());
        }

        private IntPtr MonitorOfSel()
        {
            if (_sel >= 0 && _sel < _items.Count)
                return _items[_sel].Monitor;
            return _cursorMonitor;
        }

        private List<int> IndicesOfMonitor(IntPtr mon)
        {
            var l = new List<int>();
            for (int i = 0; i < _items.Count; i++)
                if (_items[i].Monitor == mon)
                    l.Add(i);
            return l;
        }

        private IntPtr PanelMonitorAt(System.Drawing.Point pt)
        {
            for (int i = 0; i < _panels.Count; i++)
                if (_panels[i].Visible && _panels[i].ContainsScreenPoint(pt))
                    return _panels[i].DisplayHandle;
            return IntPtr.Zero;
        }
    }
}
