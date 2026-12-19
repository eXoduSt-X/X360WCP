using System;
using System.ComponentModel;
using System.Windows;
// Alias para usar NotifyIcon/ContextMenuStrip de WinForms sin chocar con los tipos de WPF.
using WinForms = System.Windows.Forms;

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
        private AppSettings _settings;

        // Bandeja vía NotifyIcon de WinForms (WPF no trae icono de bandeja nativo).
        private WinForms.NotifyIcon _trayIcon;
        private WinForms.ContextMenuStrip _trayMenu;
        private bool _allowExit;

        // Tabla global de bindings de Mouse Mode (compartida por los mandos).
        internal static MouseBindings GlobalMouseBindings = MouseBindings.CreateDefaults();

        public MainWindow()
        {
            InitializeComponent();
            InitTray();
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _settings = AppSettings.Load();
                GlobalMouseBindings = MouseBindings.Parse(_settings.MouseBindings);

                for (int i = 0; i < xboxControllers.Length; i++)
                {
                    xboxControllers[i] = new Controller(this);
                    var cs = _settings.Controllers[i];
                    // configureChatpad es OBLIGATORIO: sin layout, el chatpad no mapea teclas.
                    xboxControllers[i].configureChatpad(cs.KeyboardType);
                    xboxControllers[i].configureGamepad(cs.TriggerAsButton);
                    xboxControllers[i].deadzoneL = (int)Math.Round(cs.DeadzoneL * 327.67);
                    xboxControllers[i].deadzoneR = (int)Math.Round(cs.DeadzoneR * 327.67);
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

                // Aplicar el Mouse Mode guardado (después de BindGamepad, que crea el handler).
                for (int i = 0; i < xboxControllers.Length; i++)
                    xboxControllers[i].SetInitialMouseMode(_settings.Controllers[i].MouseMode);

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
            if (!_allowExit)
            {
                // Botón X: minimizar a la bandeja en vez de salir (la app sigue viva).
                e.Cancel = true;
                Hide();
                ShowInTaskbar = false;
                return;
            }

            // Salida real: libera receptor, pads virtuales y bandeja.
            try { xboxReceiver?.killReceiver(); } catch { }
            for (int i = 0; i < virtualPads.Length; i++)
            {
                try { virtualPads[i]?.Dispose(); } catch { }
                virtualPads[i] = null;
            }
            try
            {
                if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
            }
            catch { }
        }

        // =========================================================
        // Bandeja (NotifyIcon de WinForms; WPF no trae icono nativo)
        // =========================================================

        private void InitTray()
        {
            _trayMenu = new WinForms.ContextMenuStrip();

            var showItem = new WinForms.ToolStripMenuItem("Mostrar");
            showItem.Click += (s, e) => RestoreFromTray();

            var remapItem = new WinForms.ToolStripMenuItem("Remapeo modo ratón...");
            remapItem.Click += (s, e) =>
            {
                var win = new MouseRemapWindow(this) { Owner = this };
                win.ShowDialog();
            };

            var exitItem = new WinForms.ToolStripMenuItem("Salir");
            exitItem.Click += (s, e) => { _allowExit = true; Close(); };

            _trayMenu.Items.Add(showItem);
            _trayMenu.Items.Add(remapItem);
            _trayMenu.Items.Add(new WinForms.ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            try
            {
                _trayIcon = new WinForms.NotifyIcon
                {
                    Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath)
                           ?? System.Drawing.SystemIcons.Application,
                    Text = "Xbox 360 Wireless Chatpad (XCONTROL)",
                    Visible = true,
                    ContextMenuStrip = _trayMenu
                };
                _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
            }
            catch
            {
                _trayIcon = null;
            }
        }

        private void RestoreFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = WindowState.Normal;
            Activate();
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

        public void MouseModeChanged(int controllerNumber, bool active)
        {
            Log("C" + controllerNumber + " Mouse Mode " + (active ? "ON" : "OFF") + ".");
            // Persiste la preferencia de Mouse Mode por mando.
            if (_settings != null && controllerNumber >= 1 && controllerNumber <= _settings.Controllers.Length)
            {
                _settings.Controllers[controllerNumber - 1].MouseMode = active;
                _settings.Save();
            }
        }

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

        // =========================================================
        // Entrada de remapeo + aplicar/guardar bindings
        // =========================================================

        private void RemapMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var win = new MouseRemapWindow(this) { Owner = this };
            win.ShowDialog();
        }

        /// <summary>Aplica los bindings a todos los mandos y los persiste en Settings.</summary>
        internal void ApplyAndSaveMouseBindings(MouseBindings bindings)
        {
            GlobalMouseBindings = bindings;
            for (int i = 0; i < xboxControllers.Length; i++)
                xboxControllers[i]?.SetMouseBindings(bindings);
            if (_settings != null)
            {
                _settings.MouseBindings = bindings.Serialize();
                _settings.Save();
            }
            Log("Bindings de Mouse Mode guardados y aplicados.");
        }
    }
}
