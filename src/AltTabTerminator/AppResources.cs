using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace AltTabTerminator
{
    /// <summary>
    /// 从嵌入资源 app.ico 加载应用图标，进程内单例共享（托盘 / 设置窗口共用）。
    /// 资源字节常驻内存，避免用外部文件路径，也避免流被提前释放后多尺寸图标读取失败。
    /// </summary>
    internal static class AppResources
    {
        private const string ResourceName = "AltTabTerminator.app.ico";

        private static Icon _icon;
        private static readonly object _gate = new object();

        public static Icon AppIcon
        {
            get
            {
                if (_icon == null)
                {
                    lock (_gate)
                    {
                        if (_icon == null)
                        {
                            try
                            {
                                var asm = Assembly.GetExecutingAssembly();
                                using (var src = asm.GetManifestResourceStream(ResourceName))
                                {
                                    if (src != null)
                                    {
                                        // 复制到常驻 MemoryStream：Icon 可能按需读取其它尺寸，
                                        // 原始程序集流不可长期持有。
                                        var ms = new MemoryStream();
                                        src.CopyTo(ms);
                                        ms.Position = 0;
                                        _icon = new Icon(ms);
                                    }
                                }
                            }
                            catch
                            {
                                _icon = SystemIcons.Application;
                            }
                        }
                    }
                }
                return _icon;
            }
        }
    }
}
