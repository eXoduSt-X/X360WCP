using System;
using System.Threading;
using System.Windows;

namespace Xbox360WirelessChatpad
{
    public partial class App : Application
    {
        private static Mutex _appMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Instancia única: si ya hay una corriendo, no abrir otra.
            const string mutexName = "XCONTROL_Xbox360WirelessChatpad_SingleInstance";
            bool createdNew;
            _appMutex = new Mutex(true, mutexName, out createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "XCONTROL ya está en ejecución.\n\nCierra la otra instancia antes de abrir esta.",
                    "Instancia duplicada", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }

            var window = new MainWindow();
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (_appMutex != null)
                {
                    _appMutex.ReleaseMutex();
                    _appMutex.Dispose();
                }
            }
            catch { }
            base.OnExit(e);
        }
    }
}
