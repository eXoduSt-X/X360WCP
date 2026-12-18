using System;
using System.Threading;
using System.Windows.Forms;

namespace Xbox360WirelessChatpad
{
    static class Program
    {
        private static Mutex _appMutex;

        [STAThread]
        static void Main(string[] args)
        {
            // Instancia única: si ya hay una corriendo, no permitir abrir otra
            const string mutexName = "XCONTROL_Xbox360WirelessChatpad_SingleInstance";
            bool createdNew;
            _appMutex = new Mutex(true, mutexName, out createdNew);

            if (!createdNew)
            {
                MessageBox.Show(
                    "XCONTROL ya está en ejecución.\n\nCierra la otra instancia antes de abrir esta.",
                    "Instancia duplicada",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            // Si se invoca con --elevated-action ejecuta solo eso y sale
            if (args != null && args.Length > 0)
            {
                const string prefix = "--elevated-action=";
                foreach (var a in args)
                {
                    if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        MainApplication.RunElevatedAction(a.Substring(prefix.Length));
                        return;
                    }
                }
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                bool openControllers = false;
                if (args != null)
                {
                    foreach (var a in args)
                    {
                        if (string.Equals(a, "--mandos", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(a, "--controllers", StringComparison.OrdinalIgnoreCase))
                        {
                            openControllers = true;
                            break;
                        }
                    }
                }

                var window = new Window_Main();
                window.OpenControllersOnStart = openControllers;
                Application.Run(window);
            }
            finally
            {
                if (_appMutex != null)
                {
                    _appMutex.ReleaseMutex();
                    _appMutex.Dispose();
                }
            }
        }
    }
}