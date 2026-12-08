using System;
using System.Collections.Generic;

namespace AltTabTerminator
{
    /// <summary>
    /// 记录窗口的最近使用顺序（MRU）。刚切换过的窗口排在最前（规范 1.3）。
    /// 未被记录的窗口用其次序排在已记录窗口之后。
    /// </summary>
    internal sealed class MruTracker
    {
        private readonly List<IntPtr> _order = new List<IntPtr>();
        private const int Capacity = 256;

        public void Track(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            lock (_order)
            {
                for (int i = 0; i < _order.Count; i++)
                {
                    if (_order[i] == hwnd)
                    {
                        _order.RemoveAt(i);
                        break;
                    }
                }
                _order.Insert(0, hwnd);
                while (_order.Count > Capacity)
                    _order.RemoveAt(_order.Count - 1);
            }
        }

        public int Rank(IntPtr hwnd)
        {
            lock (_order)
            {
                for (int i = 0; i < _order.Count; i++)
                    if (_order[i] == hwnd)
                        return i;
            }
            return int.MaxValue;
        }

        public void Forget(IntPtr hwnd)
        {
            lock (_order)
            {
                for (int i = 0; i < _order.Count; i++)
                {
                    if (_order[i] == hwnd)
                    {
                        _order.RemoveAt(i);
                        return;
                    }
                }
            }
        }
    }
}
