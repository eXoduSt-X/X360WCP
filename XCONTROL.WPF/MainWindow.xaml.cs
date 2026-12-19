using System;
using System.ComponentModel;
using System.Windows;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Ventana principal WPF (fase funcional). Implementa <see cref="IChatpadHost"/> y
    /// hace el cableado del núcleo: crea los 4 mandos, los pads virtuales ViGEm, los
    /// asocia y conecta el receptor inalámbrico. La UI visual completa (tema, bandeja,
    /// deadzones, formularios) viene después; por ahora muestra un log de actividad.
    /// </summary>
    public partial class MainWindow : Window, IChatpadHost
    {
        private readonly Controller[] xboxControllers = new Controller[4];
        private readonly GamepadEmitter[] virtualPads = new GamepadEmitter[4];
        private Receiver xboxReceiver;

        // Tabla global de bindings de Mouse Mode (compartida por los mandos).
        internal static MouseBindings GlobalMouseBindings = MouseBindings.CreateDefaults();

        public MainWindow()
        {
            InitializeComponent();
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                for (int i = 0; i < xboxControllers.Length; i++)
                {
                    xboxControllers[i] = new Controller(this);
                    // Defaults equivalentes a WinForms (más adelante vendrán de Settings):
                    //  - configureChatpad es OBLIGATORIO: sin layout, el chatpad no mapea teclas.
                    //  - configureGamepad(true): gatillos como botón (default WinForms).
                    //  - deadzone 30% del rango (30 * 327.67), igual que el default de WinForms.
                    xboxControllers[i].configureChatpad("Q W E R T Y");
                    xboxControllers[i].configureGamepad(true);
                    xboxControllers[i].deadzoneL = (int)Math.Round(30 * 327.67);
                    xboxControllers[i].deadzoneR = (int)Math.Round(30 * 327.67);
                }

                // Crear los 4 pads virtuales una sola vez, en orden estable.
                for (int i = 0; i < virtualPads.Length; i++)
                {
                    try
                    {
                        virtualPads[i] = new GamepadEmitter(i + 1);
                        virtualPads[i].Connect();
                    }
                    catch (Exception ex)
                    {
                        virtualPads[i] = null;
                        Log("WARN: ViGEm XInput " + (i + 1) + " no disponible: " + ex.Message);
                    }
                }

                // Asociar cada mando wireless a su slot virtual (mapeo identidad por ahora).
                for (int i = 0; i < xboxControllers.Length; i++)
                    xboxControllers[i].BindGamepad(virtualPads[i], i + 1, i);

                xboxReceiver = new Receiver(xboxControllers, this);
                xboxReceiver.connectReceiver();
            }
            catch (Exception ex)
            {
                Log("ERROR inicializando: " + ex.Message);
            }
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            try { xboxReceiver?.killReceiver(); } catch { }
            for (int i = 0; i < virtualPads.Length; i++)
            {
                try { virtualPads[i]?.Dispose(); } catch { }
                virtualPads[i] = null;
            }
        }

        // =========================================================
        // IChatpadHost
        // =========================================================

        public void Log(string message)
        {
            void Append()
            {
                logBox.AppendText(message + Environment.NewLine);
                logBox.ScrollToEnd();
            }
            if (Dispatcher.CheckAccess()) Append();
            else Dispatcher.BeginInvoke(new Action(Append));
        }

        public void ControllerConnected(int controllerNumber) => Log("C" + controllerNumber + " conectado.");

        public void ControllerDisconnected(int controllerNumber) => Log("C" + controllerNumber + " desconectado.");

        public void MouseModeChanged(int controllerNumber, bool active) =>
            Log("C" + controllerNumber + " Mouse Mode " + (active ? "ON" : "OFF") + ".");

        // Implementación explícita: MouseBindings es internal y MainWindow es public,
        // así se evita exponer el tipo interno en la superficie pública de la ventana.
        MouseBindings IChatpadHost.Bindings => GlobalMouseBindings;

        public bool RequestElevation()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    var p = new System.Security.Principal.WindowsPrincipal(id);
                    if (p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
                        return false; // ya elevado
                }

                var res = MessageBox.Show(
                    "Se requieren permisos de administrador para acceder al receptor USB. ¿Reiniciar la aplicación con privilegios?",
                    "Permisos necesarios", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (res == MessageBoxResult.Yes)
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = Environment.ProcessPath,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    System.Diagnostics.Process.Start(psi);
                    Application.Current.Shutdown();
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
