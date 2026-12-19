using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Selector de mandos al estilo x360ce (WPF): asigna un receptor wireless o un
    /// dispositivo DirectInput a cada uno de los 4 slots XInput virtuales.
    /// </summary>
    public partial class ControllerSelectorWindow : Window
    {
        private enum SourceKind { None, Wireless, DirectInput }

        private sealed class SourceItem
        {
            public SourceKind Kind;
            public Controller Wireless;
            public DIBridge.DeviceInfo Device;

            public override string ToString()
            {
                switch (Kind)
                {
                    case SourceKind.None: return "Ninguno (slot vacío)";
                    case SourceKind.Wireless:
                        if (Wireless == null) return "Inalámbrico";
                        return "Inalámbrico C" + Wireless.ControllerNumber +
                               (Wireless.controllerAttached ? "" : "  (desconectado)");
                    case SourceKind.DirectInput:
                        if (Device == null) return "DirectInput";
                        return "DI: " + Device.Name + "  [" + ShortId(Device.Id) + "]";
                }
                return "";
            }
        }

        private sealed class SlotRow
        {
            public int Slot;
            public ComboBox Source;
            public ComboBox Preset;
            public TextBox Deadzone;
        }

        private readonly MainWindow _owner;
        private readonly DIBridge _bridge;
        private readonly SlotRow[] _rows = new SlotRow[4];
        private bool _populating;

        public ControllerSelectorWindow(MainWindow owner)
        {
            InitializeComponent();
            _owner = owner;
            _bridge = owner != null ? owner.DiBridge : null;

            BuildRows();
            Loaded += (s, e) => Populate();
            Closed += (s, e) => DetachBridge();
            if (_bridge != null)
                _bridge.DevicesChanged += OnDevicesChanged;
        }

        // =========================================================
        // UI
        // =========================================================

        private void BuildRows()
        {
            // Encabezado
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            header.Children.Add(new TextBlock { Text = "XInput", Width = 70, FontWeight = FontWeights.Bold });
            header.Children.Add(new TextBlock { Text = "Fuente física", Width = 360, Margin = new Thickness(4, 0, 4, 0), FontWeight = FontWeights.Bold });
            header.Children.Add(new TextBlock { Text = "Preset", Width = 90, Margin = new Thickness(4, 0, 4, 0), FontWeight = FontWeights.Bold });
            header.Children.Add(new TextBlock { Text = "Deadzone %", Width = 60, Margin = new Thickness(4, 0, 4, 0), FontWeight = FontWeights.Bold });
            slotsPanel.Children.Add(header);

            for (int slot = 0; slot < 4; slot++)
            {
                var row = new SlotRow { Slot = slot };
                _rows[slot] = row;

                var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };

                var label = new TextBlock
                {
                    Text = "XInput " + (slot + 1),
                    Width = 70,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = FontWeights.Bold
                };

                row.Source = new ComboBox { Width = 360, Margin = new Thickness(4, 0, 4, 0) };
                row.Source.SelectionChanged += (s, e) => OnSourceChanged(row);

                row.Preset = new ComboBox { Width = 90, Margin = new Thickness(4, 0, 4, 0) };
                row.Preset.Items.Add("Generic");
                row.Preset.Items.Add("PSX");
                row.Preset.SelectedIndex = 0;

                row.Deadzone = new TextBox
                {
                    Width = 55,
                    Margin = new Thickness(4, 0, 4, 0),
                    Text = "10",
                    TextAlignment = TextAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };

                panel.Children.Add(label);
                panel.Children.Add(row.Source);
                panel.Children.Add(row.Preset);
                panel.Children.Add(row.Deadzone);
                slotsPanel.Children.Add(panel);
            }
        }

        private void UpdateRowEnabled(SlotRow row)
        {
            var item = row.Source.SelectedItem as SourceItem;
            bool isDi = item != null && item.Kind == SourceKind.DirectInput;
            row.Preset.IsEnabled = isDi;
            row.Deadzone.IsEnabled = isDi;
        }

        private void OnSourceChanged(SlotRow row)
        {
            UpdateRowEnabled(row);
            if (_populating) return;

            var item = row.Source.SelectedItem as SourceItem;
            if (item == null || item.Kind != SourceKind.DirectInput || item.Device == null) return;

            DIBridge.DeviceMapping map = _bridge != null
                ? _bridge.GetMappings().FirstOrDefault(x => x.Id == item.Device.Id)
                : null;

            bool psx = map != null ? IsPsx(map.Preset) : IsPsx(item.Device.Preset);
            row.Preset.SelectedItem = psx ? "PSX" : "Generic";

            int deadzone = map != null
                ? map.Deadzone
                : (psx ? 25 : (item.Device.Deadzone > 0 ? item.Device.Deadzone : 10));
            row.Deadzone.Text = ClampDeadzone(deadzone).ToString();
        }

        // =========================================================
        // CARGA DE FUENTES
        // =========================================================

        private void Populate()
        {
            if (!IsLoaded) return;
            _populating = true;
            try { PopulateCore(); }
            finally { _populating = false; }
        }

        private void PopulateCore()
        {
            var devices = _bridge != null
                ? _bridge.GetAvailableDevices()
                : new List<DIBridge.DeviceInfo>();
            var mappings = _bridge != null
                ? _bridge.GetMappings()
                : new List<DIBridge.DeviceMapping>();
            var wireless = _owner != null ? _owner.Controllers : new Controller[0];

            for (int slot = 0; slot < 4; slot++)
            {
                var row = _rows[slot];
                var previous = row.Source.SelectedItem as SourceItem;

                row.Source.Items.Clear();
                row.Source.Items.Add(new SourceItem { Kind = SourceKind.None });
                foreach (var c in wireless)
                    row.Source.Items.Add(new SourceItem { Kind = SourceKind.Wireless, Wireless = c });
                foreach (var d in devices.OrderBy(d => d.Name))
                    row.Source.Items.Add(new SourceItem { Kind = SourceKind.DirectInput, Device = d });

                SourceItem selected = previous != null ? FindMatching(row.Source, previous) : null;

                if (selected == null)
                {
                    var w = wireless.FirstOrDefault(c => c.VirtualSlot == slot);
                    if (w != null) selected = FindWireless(row.Source, w);
                }
                if (selected == null)
                {
                    var d = devices.FirstOrDefault(x => x.AssignedSlot == slot);
                    if (d != null) selected = FindDevice(row.Source, d.Id);
                }
                if (selected == null && row.Source.Items.Count > 0)
                    selected = row.Source.Items[0] as SourceItem;

                row.Source.SelectedItem = selected;

                bool preserveRowSettings = previous != null && selected != null && previous.Kind == selected.Kind;
                if (!preserveRowSettings)
                {
                    if (selected != null && selected.Kind == SourceKind.DirectInput && selected.Device != null)
                    {
                        var m = mappings.FirstOrDefault(x => x.Id == selected.Device.Id);
                        bool psx = m != null ? IsPsx(m.Preset) : IsPsx(selected.Device.Preset);
                        row.Preset.SelectedItem = psx ? "PSX" : "Generic";
                        int deadzone = m != null
                            ? m.Deadzone
                            : (psx ? 25 : (selected.Device.Deadzone > 0 ? selected.Device.Deadzone : 10));
                        row.Deadzone.Text = ClampDeadzone(deadzone).ToString();
                    }
                    else
                    {
                        row.Preset.SelectedItem = "Generic";
                        row.Deadzone.Text = "10";
                    }
                }
                UpdateRowEnabled(row);
            }
        }

        private static SourceItem FindMatching(ComboBox combo, SourceItem previous)
        {
            foreach (var obj in combo.Items)
            {
                var item = obj as SourceItem;
                if (item == null || item.Kind != previous.Kind) continue;
                if (item.Kind == SourceKind.Wireless && ReferenceEquals(item.Wireless, previous.Wireless)) return item;
                if (item.Kind == SourceKind.DirectInput && item.Device != null && previous.Device != null && item.Device.Id == previous.Device.Id) return item;
                if (item.Kind == SourceKind.None) return item;
            }
            return null;
        }

        private static SourceItem FindWireless(ComboBox combo, Controller controller)
        {
            foreach (var obj in combo.Items)
            {
                var item = obj as SourceItem;
                if (item != null && item.Kind == SourceKind.Wireless && ReferenceEquals(item.Wireless, controller)) return item;
            }
            return null;
        }

        private static SourceItem FindDevice(ComboBox combo, Guid id)
        {
            foreach (var obj in combo.Items)
            {
                var item = obj as SourceItem;
                if (item != null && item.Kind == SourceKind.DirectInput && item.Device != null && item.Device.Id == id) return item;
            }
            return null;
        }

        // =========================================================
        // APLICAR
        // =========================================================

        private void ApplyMapping()
        {
            if (_owner == null)
            {
                MessageBox.Show("No hay ventana principal.", "XCONTROL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var wirelessSlots = new int[4];
            for (int i = 0; i < wirelessSlots.Length; i++) wirelessSlots[i] = -1;

            var mappings = new Dictionary<Guid, DIBridge.DeviceMapping>();
            if (_bridge != null)
                foreach (var m in _bridge.GetMappings()) mappings[m.Id] = m.Clone();

            var chosenWireless = new HashSet<Controller>();
            var chosenDevices = new HashSet<Guid>();

            foreach (var row in _rows)
            {
                var item = row.Source.SelectedItem as SourceItem;
                if (item == null) continue;

                if (item.Kind == SourceKind.Wireless)
                {
                    if (item.Wireless == null) continue;
                    if (!chosenWireless.Add(item.Wireless))
                    {
                        MessageBox.Show("El mismo mando inalámbrico no puede estar en dos slots.", "XCONTROL", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    wirelessSlots[item.Wireless.ControllerNumber - 1] = row.Slot;
                }
                else if (item.Kind == SourceKind.DirectInput)
                {
                    if (item.Device == null) continue;
                    if (!chosenDevices.Add(item.Device.Id))
                    {
                        MessageBox.Show("El mismo dispositivo DirectInput no puede estar en dos slots.", "XCONTROL", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    DIBridge.DeviceMapping m;
                    if (!mappings.TryGetValue(item.Device.Id, out m))
                    {
                        m = new DIBridge.DeviceMapping { Id = item.Device.Id };
                        mappings[item.Device.Id] = m;
                    }
                    m.Slot = row.Slot;
                    m.Preset = string.Equals(row.Preset.SelectedItem as string, "PSX", StringComparison.OrdinalIgnoreCase) ? "psx" : "generic";
                    int dz;
                    if (!int.TryParse(row.Deadzone.Text, out dz)) dz = 10;
                    m.Deadzone = ClampDeadzone(dz);
                }
            }

            // Los DirectInput presentes no elegidos dejan de tener slot.
            if (_bridge != null)
                foreach (var d in _bridge.GetAvailableDevices())
                {
                    if (chosenDevices.Contains(d.Id)) continue;
                    DIBridge.DeviceMapping m;
                    if (mappings.TryGetValue(d.Id, out m)) m.Slot = -1;
                }

            _owner.ApplyControllerMapping(wirelessSlots, mappings.Values.ToList());
            statusText.Text = "Mapeo aplicado y guardado en devices.txt.";
            Populate();
        }

        // =========================================================
        // EVENTOS / HELPERS
        // =========================================================

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (_bridge != null) _bridge.Refresh();
            Populate();
            statusText.Text = "Buscando mandos...";
        }

        private void Apply_Click(object sender, RoutedEventArgs e) => ApplyMapping();

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnDevicesChanged()
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    statusText.Text = "Cambios de dispositivos detectados. Pulsa Actualizar.";
                }));
            }
            catch { }
        }

        private void DetachBridge()
        {
            if (_bridge != null)
                try { _bridge.DevicesChanged -= OnDevicesChanged; } catch { }
        }

        private static bool IsPsx(string preset) =>
            string.Equals((preset ?? "").Trim(), "psx", StringComparison.OrdinalIgnoreCase);

        private static int ClampDeadzone(int value)
        {
            if (value < 0) return 0;
            if (value > 40) return 40;
            return value;
        }

        private static string ShortId(Guid id)
        {
            string s = id.ToString("D");
            return s.Length > 23 ? s.Substring(0, 23) : s;
        }
    }
}
