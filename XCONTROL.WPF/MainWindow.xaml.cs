using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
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

        // Puente DirectInput -> XInput (mandos no-Xbox) y mapeo de dispositivos.
        private DIBridge diBridge;
        private int[] _wirelessSlots = { 0, 1, 2, 3 };
        private List<DIBridge.DeviceMapping> _diMappings = new List<DIBridge.DeviceMapping>();

        // UI: filas de estado/ajustes por mando.
        private readonly ControllerRow[] _controllerRows = new ControllerRow[4];
        private bool _populatingUi;

        private sealed class ControllerRow
        {
            public int Index;
            public TextBlock Status;
            public TextBlock Mode;
            public ComboBox Keyboard;
            public CheckBox Trigger;
            public Slider DeadzoneL;
            public TextBlock DeadzoneLValue;
            public Slider DeadzoneR;
            public TextBlock DeadzoneRValue;
        }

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

                // Cargar el mapeo de dispositivos (slots wireless + DirectInput) desde devices.txt.
                LoadDeviceConfig();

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

                // Asociar cada mando wireless a su slot virtual asignado.
                for (int i = 0; i < xboxControllers.Length; i++)
                {
                    int slot = (i < _wirelessSlots.Length) ? _wirelessSlots[i] : i;
                    GamepadEmitter g = (slot >= 0 && slot < virtualPads.Length) ? virtualPads[slot] : null;
                    xboxControllers[i].BindGamepad(g, i + 1, slot);
                }

                // Aplicar el Mouse Mode guardado (después de BindGamepad, que crea el handler).
                for (int i = 0; i < xboxControllers.Length; i++)
                    xboxControllers[i].SetInitialMouseMode(_settings.Controllers[i].MouseMode);

                // Construir la UI por mando y reflejar el estado/ajustes actuales.
                BuildControllerRows();
                ReflectStateInUi();

                xboxReceiver = new Receiver(xboxControllers, this);
                xboxReceiver.connectReceiver();

                // Puente DirectInput -> XInput (mandos no-Xbox). Usa el handle de la
                // ventana WPF para los mensajes de DispositivoDirectInput.
                try
                {
                    var helper = new WindowInteropHelper(this);
                    helper.EnsureHandle();
                    diBridge = new DIBridge(helper.Handle, IsVirtualSlotBusy, EmitterForVirtualSlot, Log);
                    diBridge.SetMappings(_diMappings);
                    diBridge.Start();
                }
                catch (Exception ex)
                {
                    diBridge = null;
                    Log("WARN: DIBridge no disponible: " + ex.Message);
                }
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
                SaveSettings();   // persiste deadzone/ajustes antes de achicar a la bandeja
                Hide();
                ShowInTaskbar = false;
                return;
            }

            // Salida real: libera DIBridge, receptor, pads virtuales y bandeja.
            SaveSettings();
            try { diBridge?.Stop(); } catch { }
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

            var selectorItem = new WinForms.ToolStripMenuItem("Mandos / XInput...");
            selectorItem.Click += (s, e) => ShowControllerSelector();

            var remapItem = new WinForms.ToolStripMenuItem("Remapeo modo ratón...");
            remapItem.Click += (s, e) =>
            {
                var win = new MouseRemapWindow(this) { Owner = this };
                win.ShowDialog();
            };

            var exitItem = new WinForms.ToolStripMenuItem("Salir");
            exitItem.Click += (s, e) => { _allowExit = true; Close(); };

            _trayMenu.Items.Add(showItem);
            _trayMenu.Items.Add(selectorItem);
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

        public void ControllerConnected(int controllerNumber)
        {
            Log("C" + controllerNumber + " conectado.");
            UpdateControllerStatus(controllerNumber - 1, true);
        }

        public void ControllerDisconnected(int controllerNumber)
        {
            Log("C" + controllerNumber + " desconectado.");
            UpdateControllerStatus(controllerNumber - 1, false);
        }

        public void MouseModeChanged(int controllerNumber, bool active)
        {
            Log("C" + controllerNumber + " Mouse Mode " + (active ? "ON" : "OFF") + ".");
            UpdateControllerMode(controllerNumber - 1, active);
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

        private void ControllerSelectorMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ShowControllerSelector();
        }

        /// <summary>Abre el selector de mandos / XInput (lo usa también la bandeja).</summary>
        internal void ShowControllerSelector()
        {
            var win = new ControllerSelectorWindow(this) { Owner = this };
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

        // =========================================================
        // UI: filas de estado/ajustes por mando
        // =========================================================

        private static readonly string[] KeyboardLayouts = { "Q W E R T Y", "Q W E R T Z", "A Z E R T Y" };

        private void BuildControllerRows()
        {
            controllersPanel.Children.Clear();

            for (int i = 0; i < 4; i++)
            {
                var row = new ControllerRow { Index = i };
                _controllerRows[i] = row;

                var card = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x30)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x3C, 0x40, 0x43)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition());

                // Cabecera: título + estado + modo
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                header.Children.Add(new TextBlock { Text = "Mando " + (i + 1), FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
                row.Status = new TextBlock { Text = "Desconectado", Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x9D, 0x9D, 0x9D)) };
                row.Mode = new TextBlock { Text = "Gamepad", Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0xC9, 0xB0)) };
                header.Children.Add(row.Status);
                header.Children.Add(row.Mode);
                Grid.SetRow(header, 0);
                grid.Children.Add(header);

                // Teclado + gatillos
                var opts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                opts.Children.Add(new TextBlock { Text = "Teclado:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                row.Keyboard = new ComboBox { Width = 120 };
                foreach (var k in KeyboardLayouts) row.Keyboard.Items.Add(k);
                row.Keyboard.SelectionChanged += (s, e) => OnKeyboardChanged(row);
                opts.Children.Add(row.Keyboard);
                row.Trigger = new CheckBox { Content = "Gatillos como botón", Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0xE3, 0xE3, 0xE3)) };
                row.Trigger.Checked += (s, e) => OnTriggerChanged(row);
                row.Trigger.Unchecked += (s, e) => OnTriggerChanged(row);
                opts.Children.Add(row.Trigger);
                Grid.SetRow(opts, 1);
                grid.Children.Add(opts);

                // Deadzones
                var dz = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                dz.Children.Add(new TextBlock { Text = "Deadzone IZQ:", VerticalAlignment = VerticalAlignment.Center, Width = 100 });
                row.DeadzoneL = new Slider { Width = 150, Minimum = 0, Maximum = 100, Value = 30, VerticalAlignment = VerticalAlignment.Center };
                row.DeadzoneL.ValueChanged += (s, e) => OnDeadzoneChanged(row, true);
                dz.Children.Add(row.DeadzoneL);
                row.DeadzoneLValue = new TextBlock { Text = "30", Width = 28, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                dz.Children.Add(row.DeadzoneLValue);
                dz.Children.Add(new TextBlock { Text = "DER:", VerticalAlignment = VerticalAlignment.Center, Width = 34, Margin = new Thickness(14, 0, 0, 0) });
                row.DeadzoneR = new Slider { Width = 150, Minimum = 0, Maximum = 100, Value = 30, VerticalAlignment = VerticalAlignment.Center };
                row.DeadzoneR.ValueChanged += (s, e) => OnDeadzoneChanged(row, false);
                dz.Children.Add(row.DeadzoneR);
                row.DeadzoneRValue = new TextBlock { Text = "30", Width = 28, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                dz.Children.Add(row.DeadzoneRValue);
                Grid.SetRow(dz, 2);
                grid.Children.Add(dz);

                card.Child = grid;
                controllersPanel.Children.Add(card);
            }
        }

        /// <summary>Refleja en la UI los settings/estado actuales (sin disparar los manejadores de cambio).</summary>
        private void ReflectStateInUi()
        {
            _populatingUi = true;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    var row = _controllerRows[i];
                    if (row == null) continue;
                    var cs = (_settings != null && i < _settings.Controllers.Length) ? _settings.Controllers[i] : new ControllerSettings();

                    int kbIdx = Array.IndexOf(KeyboardLayouts, cs.KeyboardType);
                    row.Keyboard.SelectedIndex = kbIdx >= 0 ? kbIdx : 0;
                    row.Trigger.IsChecked = cs.TriggerAsButton;
                    row.DeadzoneL.Value = ClampDeadzonePct(cs.DeadzoneL);
                    row.DeadzoneR.Value = ClampDeadzonePct(cs.DeadzoneR);
                    row.DeadzoneLValue.Text = ((int)Math.Round(row.DeadzoneL.Value)).ToString();
                    row.DeadzoneRValue.Text = ((int)Math.Round(row.DeadzoneR.Value)).ToString();

                    var ctrl = xboxControllers[i];
                    UpdateControllerStatus(i, ctrl != null && ctrl.controllerAttached);
                    UpdateControllerMode(i, ctrl != null && ctrl.mouseModeFlag);
                }
            }
            finally { _populatingUi = false; }
        }

        private static int ClampDeadzonePct(int v) { if (v < 0) return 0; if (v > 100) return 100; return v; }

        private void OnKeyboardChanged(ControllerRow row)
        {
            if (_populatingUi) return;
            var kb = row.Keyboard.SelectedItem as string;
            xboxControllers[row.Index]?.configureChatpad(kb);
            if (_settings != null && row.Index < _settings.Controllers.Length)
                _settings.Controllers[row.Index].KeyboardType = kb;
            SaveSettings();
        }

        private void OnTriggerChanged(ControllerRow row)
        {
            if (_populatingUi) return;
            bool trig = row.Trigger.IsChecked == true;
            xboxControllers[row.Index]?.configureGamepad(trig);
            if (_settings != null && row.Index < _settings.Controllers.Length)
                _settings.Controllers[row.Index].TriggerAsButton = trig;
            SaveSettings();
        }

        private void OnDeadzoneChanged(ControllerRow row, bool isL)
        {
            if (_populatingUi) return;
            int value = (int)Math.Round(isL ? row.DeadzoneL.Value : row.DeadzoneR.Value);
            if (isL) row.DeadzoneLValue.Text = value.ToString();
            else row.DeadzoneRValue.Text = value.ToString();

            var ctrl = xboxControllers[row.Index];
            if (ctrl != null)
            {
                if (isL) ctrl.deadzoneL = (int)Math.Round(value * 327.67);
                else ctrl.deadzoneR = (int)Math.Round(value * 327.67);
            }
            if (_settings != null && row.Index < _settings.Controllers.Length)
            {
                if (isL) _settings.Controllers[row.Index].DeadzoneL = value;
                else _settings.Controllers[row.Index].DeadzoneR = value;
            }
            // El deadzone se persiste al cerrar/achicar (evita guardar en cada tick del slider).
        }

        private void SaveSettings()
        {
            try { _settings?.Save(); }
            catch (Exception ex) { AppLog.Write("MainWindow", ex, "No se pudieron guardar los settings"); }
        }

        private void UpdateControllerStatus(int index, bool connected)
        {
            if (index < 0 || index >= _controllerRows.Length) return;
            void Apply()
            {
                var row = _controllerRows[index];
                if (row == null || row.Status == null) return;
                row.Status.Text = connected ? "Conectado" : "Desconectado";
                row.Status.Foreground = new SolidColorBrush(connected
                    ? Color.FromRgb(0x98, 0xC9, 0x7F)
                    : Color.FromRgb(0x9D, 0x9D, 0x9D));
            }
            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(new Action(Apply));
        }

        private void UpdateControllerMode(int index, bool mouseMode)
        {
            if (index < 0 || index >= _controllerRows.Length) return;
            void Apply()
            {
                var row = _controllerRows[index];
                if (row == null || row.Mode == null) return;
                row.Mode.Text = mouseMode ? "Mouse Mode" : "Gamepad";
                row.Mode.Foreground = new SolidColorBrush(mouseMode
                    ? Color.FromRgb(0xE5, 0xC0, 0x7B)
                    : Color.FromRgb(0x4E, 0xC9, 0xB0));
            }
            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(new Action(Apply));
        }

        // =========================================================
        // DIBridge: mapeo de dispositivos (wireless slots + DirectInput)
        // =========================================================

        /// <summary>Copia de los slots virtuales asignados a cada receptor wireless (-1 = sin asignar).</summary>
        internal int[] WirelessSlots { get { return (int[])_wirelessSlots.Clone(); } }

        /// <summary>Mandos wireless (los usa el selector de mandos).</summary>
        internal Controller[] Controllers => xboxControllers;

        /// <summary>Puente DirectInput (lo usa el selector de mandos).</summary>
        internal DIBridge DiBridge => diBridge;

        private string DeviceConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "devices.txt"); }
        }

        private bool IsVirtualSlotBusy(int slot)
        {
            var c = xboxControllers.FirstOrDefault(x => x != null && x.VirtualSlot == slot);
            return c != null && c.controllerAttached && !c.mouseModeFlag;
        }

        private GamepadEmitter EmitterForVirtualSlot(int slot)
        {
            if (slot < 0 || slot >= virtualPads.Length) return null;
            return virtualPads[slot];
        }

        private void LoadDeviceConfig()
        {
            _wirelessSlots = new[] { 0, 1, 2, 3 };
            var maps = new Dictionary<Guid, DIBridge.DeviceMapping>();
            try
            {
                string path = DeviceConfigPath;
                if (File.Exists(path))
                {
                    foreach (string raw in File.ReadAllLines(path))
                    {
                        string line = (raw ?? "").Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        string val = line.Substring(eq + 1).Trim();

                        if (string.Equals(key, "auto", StringComparison.OrdinalIgnoreCase)) continue;

                        if (key.StartsWith("wireless.", StringComparison.OrdinalIgnoreCase) &&
                            key.EndsWith(".slot", StringComparison.OrdinalIgnoreCase))
                        {
                            const string prefix = "wireless.";
                            const string suffix = ".slot";
                            int numLen = key.Length - prefix.Length - suffix.Length;
                            if (numLen <= 0) continue;
                            int n;
                            if (!int.TryParse(key.Substring(prefix.Length, numLen), out n) || n < 1 || n > 4) continue;
                            int s;
                            if (!int.TryParse(val, out s)) continue;
                            _wirelessSlots[n - 1] = (s >= 0 && s < 4) ? s : -1;
                            continue;
                        }

                        if (key.StartsWith("di.", StringComparison.OrdinalIgnoreCase))
                        {
                            int lastDot = key.LastIndexOf('.');
                            if (lastDot <= 3) continue;
                            string guidPart = key.Substring(3, lastDot - 3);
                            string prop = key.Substring(lastDot + 1);
                            Guid id;
                            if (!Guid.TryParse(guidPart, out id)) continue;
                            DIBridge.DeviceMapping m;
                            if (!maps.TryGetValue(id, out m))
                            {
                                m = new DIBridge.DeviceMapping { Id = id };
                                maps[id] = m;
                            }
                            if (string.Equals(prop, "slot", StringComparison.OrdinalIgnoreCase))
                            {
                                int s;
                                if (int.TryParse(val, out s)) m.Slot = (s >= 0 && s < 4) ? s : -1;
                            }
                            else if (string.Equals(prop, "preset", StringComparison.OrdinalIgnoreCase))
                                m.Preset = val;
                            else if (string.Equals(prop, "deadzone", StringComparison.OrdinalIgnoreCase))
                            {
                                int d;
                                if (int.TryParse(val, out d)) m.Deadzone = Math.Max(0, Math.Min(40, d));
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("WARN: no se pudo leer devices.txt: " + ex.Message);
            }

            // Evitar dos receptores wireless en el mismo slot virtual.
            var used = new HashSet<int>();
            for (int i = 0; i < 4; i++)
            {
                int s = _wirelessSlots[i];
                if (s >= 0 && !used.Add(s)) _wirelessSlots[i] = -1;
            }
            _diMappings = maps.Values.ToList();
        }

        private void SaveDeviceConfig()
        {
            try
            {
                var lines = new List<string>
                {
                    "# XCONTROL - mapeo de mandos",
                    "# slot 0..3 = XInput 1..4; -1 = sin asignar",
                    "auto=0"
                };
                for (int i = 0; i < 4; i++)
                    lines.Add("wireless." + (i + 1) + ".slot=" + _wirelessSlots[i]);
                if (diBridge != null)
                {
                    foreach (var m in diBridge.GetMappings().OrderBy(x => x.Id.ToString()))
                    {
                        string id = m.Id.ToString("D");
                        string preset = string.IsNullOrWhiteSpace(m.Preset) ? "generic" : m.Preset.Trim();
                        lines.Add("di." + id + ".slot=" + m.Slot);
                        lines.Add("di." + id + ".preset=" + preset);
                        lines.Add("di." + id + ".deadzone=" + m.Deadzone);
                    }
                }
                File.WriteAllLines(DeviceConfigPath, lines);
                Log("Configuración de mandos guardada en devices.txt.");
            }
            catch (Exception ex)
            {
                Log("WARN: no se pudo guardar devices.txt: " + ex.Message);
            }
        }

        /// <summary>
        /// Aplica el mapeo elegido en el selector. wirelessSlots[i] es el slot virtual
        /// (0-3) del receptor inalámbrico i+1 (-1 = sin asignar). Lo llamará el selector.
        /// </summary>
        internal void ApplyControllerMapping(int[] wirelessSlots, List<DIBridge.DeviceMapping> mappings)
        {
            if (wirelessSlots == null || wirelessSlots.Length < 4) return;

            var sanitized = new int[4];
            var used = new HashSet<int>();
            for (int i = 0; i < 4; i++)
            {
                int s = wirelessSlots[i];
                if (s < 0 || s >= 4 || !used.Add(s)) sanitized[i] = -1;
                else sanitized[i] = s;
            }
            _wirelessSlots = sanitized;

            for (int i = 0; i < xboxControllers.Length; i++)
            {
                int slot = _wirelessSlots[i];
                GamepadEmitter g = (slot >= 0 && slot < virtualPads.Length) ? virtualPads[slot] : null;
                xboxControllers[i].BindGamepad(g, i + 1, slot);
            }

            if (diBridge != null)
                diBridge.SetMappings(mappings ?? new List<DIBridge.DeviceMapping>());

            SaveDeviceConfig();
            Log("Mapeo de mandos aplicado.");
        }
    }
}
