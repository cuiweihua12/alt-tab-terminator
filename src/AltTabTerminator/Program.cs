using System;
using System.Windows.Forms;

namespace AltTabTerminator
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SwitcherContext());
        }
    }
}
