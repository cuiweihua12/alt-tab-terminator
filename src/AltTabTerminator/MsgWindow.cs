using System;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// message-only 隐藏窗口：接收键盘钩子异步投递的事件。
    /// 钩子回调只做投递、立刻返回，重活都在 UI 线程处理。
    /// </summary>
    internal sealed class MsgWindow : NativeWindow
    {
        public const int WM_APP_TAB = 0x8001;
        public const int WM_APP_ALTUP = 0x8002;
        public const int WM_APP_ESC = 0x8003;
        public const int WM_APP_PREWARM = 0x8004;
        public const int WM_APP_SCOPE = 0x8005;   // Alt+`：切换 当前屏/全部屏
        public const int WM_APP_DIGIT = 0x8006;   // Alt+1..9：直选，wParam 为 1..9
        public const int WM_APP_VD = 0x8007;      // Alt+V：切换 是否包含其他虚拟桌面
        public const int WM_APP_NAV = 0x8008;     // 方向键/翻页：移动选择并滚动，wParam 为动作码(1..8)
        public const int WM_APP_CLOSE = 0x8009;   // 关闭当前选中窗口

        private readonly Action<int> _onTab;
        private readonly Action _onAltUp;
        private readonly Action _onEsc;
        private readonly Action _onPrewarm;
        private readonly Action _onScope;
        private readonly Action _onVd;
        private readonly Action<int> _onDigit;
        private readonly Action<int> _onNav;
        private readonly Action _onClose;

        public MsgWindow(Action<int> onTab, Action onAltUp, Action onEsc, Action onPrewarm,
            Action onScope, Action onVd, Action<int> onDigit, Action<int> onNav, Action onClose)
        {
            _onTab = onTab;
            _onAltUp = onAltUp;
            _onEsc = onEsc;
            _onPrewarm = onPrewarm;
            _onScope = onScope;
            _onVd = onVd;
            _onDigit = onDigit;
            _onNav = onNav;
            _onClose = onClose;

            var cp = new CreateParams();
            // 不指定 ClassName：交给 WinForms 用自己的窗口类命名规则注册。
            // 原来手工传系统类名 "STATIC"，会与 WinForms 内部给控件（Label 等）
            // 使用的系统类名撞车；同进程窗口类名必须唯一，重复注册即抛 Win32 1410「类已存在」。
            cp.Caption = "AltTabTerminatorMsgWnd";
            cp.Parent = Native.HWND_MESSAGE;
            cp.Style = 0;
            cp.ExStyle = 0;
            CreateHandle(cp);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_APP_TAB:
                    if (_onTab != null) _onTab(m.WParam.ToInt32());
                    break;
                case WM_APP_ALTUP:
                    if (_onAltUp != null) _onAltUp();
                    break;
                case WM_APP_ESC:
                    if (_onEsc != null) _onEsc();
                    break;
                case WM_APP_PREWARM:
                    if (_onPrewarm != null) _onPrewarm();
                    break;
                case WM_APP_SCOPE:
                    if (_onScope != null) _onScope();
                    break;
                case WM_APP_DIGIT:
                    if (_onDigit != null) _onDigit(m.WParam.ToInt32());
                    break;
                case WM_APP_VD:
                    if (_onVd != null) _onVd();
                    break;
                case WM_APP_NAV:
                    if (_onNav != null) _onNav(m.WParam.ToInt32());
                    break;
                case WM_APP_CLOSE:
                    if (_onClose != null) _onClose();
                    break;
            }
            base.WndProc(ref m);
        }

        public void Post(int msg, int wParam, int lParam)
        {
            Native.PostMessage(Handle, (uint)msg, new IntPtr(wParam), new IntPtr(lParam));
        }
    }
}
