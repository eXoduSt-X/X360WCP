using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Selector de mandos al estilo x360ce: asigna un receptor wireless o un
    /// dispositivo DirectInput a cada uno de los 4 slots XInput virtuales.
    ///
    /// Los 4 pads virtuales son fijos; este formulario sólo decide qué fuente
    /// física controla cada uno. El mapeo fino de botones/ejes por dispositivo
    /// queda para la Fase 2.
    /// </summary>
    internal sealed class ControllerSelectorForm : Form
    {
        private enum SourceKind
        {
            None,
            Wireless,
            DirectInput
        }

        private sealed class SourceItem
        {
            public SourceKind Kind;
            public Controller Wireless;
            public DIBridge.DeviceInfo Device;

            public override string ToString()
            {
                switch (Kind)
                {
                    case SourceKind.None:
                        return "Ninguno (slot vacío)";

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
            public NumericUpDown Deadzone;
        }

        private readonly Window_Main _owner;
        private readonly DIBridge _bridge;
        private readonly SlotRow[] _rows = new SlotRow[4];

        private Label _status;
        private bool _populating;

        public ControllerSelectorForm(Window_Main owner)
        {
            _owner = owner;
            _bridge = owner != null ? owner.DiBridge : null;

            Text = "XCONTROL - Mandos / XInput";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(760, 370);
            Font = new Font("Segoe UI", 9f);

            BuildUi();

            Shown += (s, e) => Populate();
            FormClosed += (s, e) => DetachBridge();

            if (_bridge != null)
                _bridge.DevicesChanged += OnDevicesChanged;
        }

        // =========================================================
        // UI
        // =========================================================

        private void BuildUi()
        {
            var intro = new Label
            {
                Text = "Elige qué mando físico ocupa cada XInput virtual. " +
                       "El wireless tiene prioridad en modo gamepad. Los DirectInput " +
                       "solo se asignan manualmente aquí; no hay autoasignación.",
                Location = new Point(12, 10),
                Size = new Size(736, 32),
                ForeColor = Color.FromArgb(70, 70, 70)
            };
            Controls.Add(intro);

            var table = new TableLayoutPanel
            {
                Location = new Point(12, 48),
                Size = new Size(736, 190),
                ColumnCount = 4,
                RowCount = 5,
                CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
            };

            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));

            table.Controls.Add(Header("XInput"), 0, 0);
            table.Controls.Add(Header("Fuente física"), 1, 0);
            table.Controls.Add(Header("Preset"), 2, 0);
            table.Controls.Add(Header("Deadzone %"), 3, 0);

            for (int slot = 0; slot < 4; slot++)
            {
                var row = new SlotRow { Slot = slot };
                _rows[slot] = row;

                var label = new Label
                {
                    Text = "XInput " + (slot + 1),
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Font = new Font(Font, FontStyle.Bold)
                };

                row.Source = new ComboBox
                {
                    Dock = DockStyle.Fill,
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    IntegralHeight = false,
                    MaxDropDownItems = 16
                };

                row.Preset = new ComboBox
                {
                    Dock = DockStyle.Fill,
                    DropDownStyle = ComboBoxStyle.DropDownList
                };
                row.Preset.Items.Add("Generic");
                row.Preset.Items.Add("PSX");
                row.Preset.SelectedIndex = 0;

                row.Deadzone = new NumericUpDown
                {
                    Dock = DockStyle.Fill,
                    Minimum = 0,
                    Maximum = 40,
                    Value = 10,
                    TextAlign = HorizontalAlignment.Center
                };

                row.Source.SelectedIndexChanged += (s, e) => OnSourceChanged(row);

                table.Controls.Add(label, 0, slot + 1);
                table.Controls.Add(row.Source, 1, slot + 1);
                table.Controls.Add(row.Preset, 2, slot + 1);
                table.Controls.Add(row.Deadzone, 3, slot + 1);
            }

            Controls.Add(table);

            _status = new Label
            {
                Text = "",
                Location = new Point(15, 252),
                Size = new Size(730, 24),
                ForeColor = Color.FromArgb(90, 90, 90)
            };
            Controls.Add(_status);

            var btnRefresh = new Button
            {
                Text = "Actualizar",
                Location = new Point(440, 320),
                Size = new Size(95, 30)
            };
            btnRefresh.Click += (s, e) =>
            {
                if (_bridge != null) _bridge.Refresh();
                Populate();
                _status.Text = "Buscando mandos...";
            };

            var btnApply = new Button
            {
                Text = "Aplicar",
                Location = new Point(545, 320),
                Size = new Size(95, 30)
            };
            btnApply.Click += (s, e) => ApplyMapping();

            var btnClose = new Button
            {
                Text = "Cerrar",
                Location = new Point(650, 320),
                Size = new Size(95, 30)
            };
            // El selector se muestra con Show() (no modal), así que DialogResult
            // por sí solo no cierra el formulario. Hay que cerrarlo explícitamente.
            btnClose.Click += (s, e) => Close();

            Controls.Add(btnRefresh);
            Controls.Add(btnApply);
            Controls.Add(btnClose);

            AcceptButton = btnApply;
            CancelButton = btnClose;
        }

        private static Label Header(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
        }

        private void UpdateRowEnabled(SlotRow row)
        {
            var item = row.Source.SelectedItem as SourceItem;
            bool isDi = item != null && item.Kind == SourceKind.DirectInput;
            row.Preset.Enabled = isDi;
            row.Deadzone.Enabled = isDi;
        }

        /// <summary>
        /// Al elegir un dispositivo DirectInput, aplicar su preset y deadzone
        /// guardados (o los valores por defecto del dispositivo). Así un pad PSX
        /// recién elegido usa PSX/25% sin tener que ajustarlo a mano.
        /// </summary>
        private void OnSourceChanged(SlotRow row)
        {
            UpdateRowEnabled(row);

            if (_populating) return;

            var item = row.Source.SelectedItem as SourceItem;
            if (item == null || item.Kind != SourceKind.DirectInput || item.Device == null)
                return;

            DIBridge.DeviceMapping map = null;
            if (_bridge != null)
                map = _bridge.GetMappings().FirstOrDefault(x => x.Id == item.Device.Id);

            bool psx = map != null ? IsPsx(map.Preset) : IsPsx(item.Device.Preset);

            row.Preset.SelectedItem = psx ? "PSX" : "Generic";

            int deadzone = map != null
                ? map.Deadzone
                : (psx ? 25 : (item.Device.Deadzone > 0 ? item.Device.Deadzone : 10));

            row.Deadzone.Value = ClampDeadzone(deadzone);
        }

        // =========================================================
        // CARGA DE FUENTES
        // =========================================================

        private void Populate()
        {
            if (IsDisposed) return;

            _populating = true;
            try
            {
                PopulateCore();
            }
            finally
            {
                _populating = false;
            }
        }

        private void PopulateCore()
        {
            if (IsDisposed) return;

            var devices = _bridge != null
                ? _bridge.GetAvailableDevices()
                : new List<DIBridge.DeviceInfo>();

            var mappings = _bridge != null
                ? _bridge.GetMappings()
                : new List<DIBridge.DeviceMapping>();

            var wireless = _owner != null
                ? _owner.Controllers
                : new Controller[0];

            for (int slot = 0; slot < 4; slot++)
            {
                var row = _rows[slot];
                var previous = row.Source.SelectedItem as SourceItem;

                row.Source.BeginUpdate();
                try
                {
                    row.Source.Items.Clear();
                    row.Source.Items.Add(new SourceItem { Kind = SourceKind.None });

                    foreach (var c in wireless)
                        row.Source.Items.Add(new SourceItem { Kind = SourceKind.Wireless, Wireless = c });

                    foreach (var d in devices.OrderBy(d => d.Name))
                        row.Source.Items.Add(new SourceItem { Kind = SourceKind.DirectInput, Device = d });
                }
                finally
                {
                    row.Source.EndUpdate();
                }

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

                bool preserveRowSettings = previous != null && selected != null &&
                                           previous.Kind == selected.Kind;

                if (!preserveRowSettings)
                {
                    if (selected != null && selected.Kind == SourceKind.DirectInput &&
                        selected.Device != null)
                    {
                        var m = mappings.FirstOrDefault(x => x.Id == selected.Device.Id);
                        bool psx = m != null ? IsPsx(m.Preset) : IsPsx(selected.Device.Preset);
                        row.Preset.SelectedItem = psx ? "PSX" : "Generic";
                        row.Deadzone.Value = ClampDeadzone(
                            m != null ? m.Deadzone :
                            (psx ? 25 : (selected.Device.Deadzone > 0 ? selected.Device.Deadzone : 10)));
                    }
                    else
                    {
                        row.Preset.SelectedItem = "Generic";
                        row.Deadzone.Value = 10;
                    }
                }

                UpdateRowEnabled(row);
            }
        }

        private static SourceItem FindMatching(ComboBox combo, SourceItem previous)
        {
            foreach (SourceItem item in combo.Items)
            {
                if (item.Kind != previous.Kind) continue;

                if (item.Kind == SourceKind.Wireless &&
                    ReferenceEquals(item.Wireless, previous.Wireless))
                    return item;

                if (item.Kind == SourceKind.DirectInput &&
                    item.Device != null && previous.Device != null &&
                    item.Device.Id == previous.Device.Id)
                    return item;

                if (item.Kind == SourceKind.None)
                    return item;
            }

            return null;
        }

        private static SourceItem FindWireless(ComboBox combo, Controller controller)
        {
            foreach (SourceItem item in combo.Items)
                if (item.Kind == SourceKind.Wireless &&
                    ReferenceEquals(item.Wireless, controller))
                    return item;

            return null;
        }

        private static SourceItem FindDevice(ComboBox combo, Guid id)
        {
            foreach (SourceItem item in combo.Items)
                if (item.Kind == SourceKind.DirectInput &&
                    item.Device != null && item.Device.Id == id)
                    return item;

            return null;
        }

        // =========================================================
        // APLICAR
        // =========================================================

        private void ApplyMapping()
        {
            if (_owner == null)
            {
                MessageBox.Show(this, "No hay ventana principal.", "XCONTROL",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var wirelessSlots = new int[4];
            for (int i = 0; i < wirelessSlots.Length; i++) wirelessSlots[i] = -1;

            var mappings = new Dictionary<Guid, DIBridge.DeviceMapping>();
            if (_bridge != null)
            {
                foreach (var m in _bridge.GetMappings())
                    mappings[m.Id] = m.Clone();
            }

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
                        MessageBox.Show(this,
                            "El mismo mando inalámbrico no puede estar en dos slots.",
                            "XCONTROL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    wirelessSlots[item.Wireless.ControllerNumber - 1] = row.Slot;
                }
                else if (item.Kind == SourceKind.DirectInput)
                {
                    if (item.Device == null) continue;

                    if (!chosenDevices.Add(item.Device.Id))
                    {
                        MessageBox.Show(this,
                            "El mismo dispositivo DirectInput no puede estar en dos slots.",
                            "XCONTROL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    DIBridge.DeviceMapping m;
                    if (!mappings.TryGetValue(item.Device.Id, out m))
                    {
                        m = new DIBridge.DeviceMapping { Id = item.Device.Id };
                        mappings[item.Device.Id] = m;
                    }

                    m.Slot = row.Slot;
                    m.Preset = string.Equals(row.Preset.SelectedItem as string, "PSX",
                        StringComparison.OrdinalIgnoreCase) ? "psx" : "generic";
                    m.Deadzone = ClampDeadzone((int)row.Deadzone.Value);
                }
            }

            // Los DirectInput presentes que no estén elegidos dejan de tener slot.
            if (_bridge != null)
            {
                foreach (var d in _bridge.GetAvailableDevices())
                {
                    if (chosenDevices.Contains(d.Id)) continue;

                    DIBridge.DeviceMapping m;
                    if (mappings.TryGetValue(d.Id, out m))
                        m.Slot = -1;
                }
            }

            _owner.ApplyControllerMapping(
                wirelessSlots,
                mappings.Values.ToList());

            _status.Text = "Mapeo aplicado y guardado en devices.txt.";
            Populate();
        }

        // =========================================================
        // EVENTOS
        // =========================================================

        public void NotifyControllersChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    foreach (var row in _rows)
                        row.Source.Invalidate();
                }));
            }
            catch { }
        }

        private void OnDevicesChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed)
                        _status.Text = "Cambios de dispositivos detectados. Pulsa Actualizar.";
                }));
            }
            catch { }
        }

        private void DetachBridge()
        {
            if (_bridge != null)
            {
                try { _bridge.DevicesChanged -= OnDevicesChanged; } catch { }
            }
        }

        // =========================================================
        // HELPERS
        // =========================================================

        private static bool IsPsx(string preset)
        {
            return string.Equals((preset ?? "").Trim(), "psx",
                StringComparison.OrdinalIgnoreCase);
        }

        private static int ClampDeadzone(int value)
        {
            if (value < 0) return 0;
            if (value > 40) return 40;
            return value;
        }

        private static string ShortId(Guid id)
        {
            // Incluye el cuarto grupo del GUID: algunos adaptadores PSX
            // comparten los primeros 8 caracteres y sólo cambian ahí.
            string s = id.ToString("D");
            return s.Length > 23 ? s.Substring(0, 23) : s;
        }
    }
}
