using System;
using System.Windows.Forms;

namespace AltTabTerminator
{
    /// <summary>
    /// 一个 message-only 隐藏窗口，用来接收键盘钩子异步投递的事件。
    /// 钩子回调只做投递、立刻返回，重活都在 UI 线程处理。
    /// </summary>
    internal sealed class MsgWindow : NativeWindow
    {
        public const int WM_APP_TAB = 0x8001;
        public const int WM_APP_ALTUP = 0x8002;
        public const int WM_APP_ESC = 0x8003;
        public const int WM_APP_PREWARM = 0x8004;

        private readonly Action<int> _onTab;
        private readonly Action _onAltUp;
        private readonly Action _onEsc;
        private readonly Action _onPrewarm;

        public MsgWindow(Action<int> onTab, Action onAltUp, Action onEsc, Action onPrewarm)
        {
            _onTab = onTab;
            _onAltUp = onAltUp;
            _onEsc = onEsc;
            _onPrewarm = onPrewarm;

            var cp = new CreateParams();
            cp.ClassName = "STATIC";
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
            }
            base.WndProc(ref m);
        }

        public void Post(int msg, int wParam, int lParam)
        {
            Native.PostMessage(Handle, (uint)msg, new IntPtr(wParam), new IntPtr(lParam));
        }
    }
}
