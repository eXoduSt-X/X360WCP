using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Selector de remapeo de botones SOLO para Mouse Mode. Global (los 4 mandos).
    /// Cada fila: botón del mando + tipo (Pulsación/Mantener/Desactivado) +
    /// modificador + tecla. LB/RB muestran que conservan la capa fija de velocidad
    /// del cursor (LB acelera, RB frena), que no es remapeable.
    /// </summary>
    internal sealed class MouseRemapForm : Form
    {
        private static readonly MousePadButton[] RemappableButtons =
        {
            MousePadButton.LB, MousePadButton.RB, MousePadButton.LT, MousePadButton.RT,
            MousePadButton.L3, MousePadButton.R3, MousePadButton.Start, MousePadButton.Back,
            MousePadButton.A, MousePadButton.B, MousePadButton.X, MousePadButton.Y,
            MousePadButton.DpadUp, MousePadButton.DpadDown, MousePadButton.DpadLeft, MousePadButton.DpadRight
        };

        private readonly List<RowControls> _rows = new List<RowControls>();
        private readonly FlowLayoutPanel _rowsPanel;
        private readonly Button _addButton;
        private readonly Button _resetButton;
        private readonly Button _saveButton;
        private bool _suppressEvents;

        private sealed class RowControls
        {
            public ComboBox Button;
            public ComboBox Kind;
            public ComboBox Modifier;
            public ComboBox Key;
            public Label Note;
            public Button Delete;
        }

        public MouseRemapForm()
        {
            Text = "Remapeo modo ratón";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(720, 500);

            var intro = new Label
            {
                Text = "Acciones SOLO en Mouse Mode. LB acelera y RB frena el cursor SIEMPRE (capa fija); " +
                       "además pueden llevar una acción aparte. Los combos D-Pad Arriba+Izq/Der = Alt+←/→ son fijos.\r\n" +
                       "El stick derecho (volumen/media) y GUIDE no se remapean.",
                Dock = DockStyle.Top,
                Height = 64,
                Padding = new Padding(8, 6, 8, 0)
            };

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 28,
                ColumnCount = 6,
                Padding = new Padding(8, 0, 8, 0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
            header.Controls.Add(CenterLabel("Botón"), 0, 0);
            header.Controls.Add(CenterLabel("Tipo"), 1, 0);
            header.Controls.Add(CenterLabel("Mod."), 2, 0);
            header.Controls.Add(CenterLabel("Tecla"), 3, 0);
            header.Controls.Add(CenterLabel(""), 4, 0);
            header.Controls.Add(CenterLabel(""), 5, 0);

            _rowsPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(8, 4, 8, 4)
            };

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8, 8, 8, 0) };
            _addButton = new Button { Text = "Añadir binding…", Width = 120 };
            _addButton.Click += AddButton_Click;
            _resetButton = new Button { Text = "Restablecer defaults", Width = 150 };
            _resetButton.Click += ResetButton_Click;
            _saveButton = new Button { Text = "Guardar y aplicar", Width = 140 };
            _saveButton.Click += SaveButton_Click;
            bottom.Controls.Add(_addButton);
            bottom.Controls.Add(_resetButton);
            bottom.Controls.Add(new Label { Text = "   ", Width = 10 });
            bottom.Controls.Add(_saveButton);

            Controls.Add(_rowsPanel);
            Controls.Add(header);
            Controls.Add(intro);
            Controls.Add(bottom);

            Load += (s, e) => RebuildRows(Window_Main.GlobalMouseBindings);
        }

        private static Label CenterLabel(string text)
        {
            return new Label { Text = text, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill };
        }

        // ------------------------------------------------------------
        // CONSTRUCCIÓN DE FILAS
        // ------------------------------------------------------------

        private void RebuildRows(MouseBindings bindings)
        {
            _suppressEvents = true;
            try
            {
                _rowsPanel.SuspendLayout();
                _rowsPanel.Controls.Clear();
                _rows.Clear();

                foreach (var btn in RemappableButtons)
                {
                    var existing = bindings?.Get(btn);
                    AddRow(btn,
                        existing?.Kind ?? MouseBindingKind.Disabled,
                        existing?.Modifier ?? Keys.None,
                        existing?.Key ?? Keys.None);
                }
            }
            finally
            {
                _rowsPanel.ResumeLayout();
                _suppressEvents = false;
            }
        }

        private void AddRow(MousePadButton presetButton, MouseBindingKind kind, Keys modifier, Keys key)
        {
            var panel = new Panel { Width = _rowsPanel.ClientSize.Width - 30, Height = 34, Margin = new Padding(0, 0, 0, 4) };

            var row = new RowControls();

            row.Button = MakeCombo(100);
            foreach (var b in RemappableButtons) row.Button.Items.Add(b);
            row.Button.SelectedItem = presetButton;
            row.Button.SelectedIndexChanged += (s, e) => { if (!_suppressEvents) ValidateRow(row); };

            row.Kind = MakeCombo(106);
            row.Kind.Items.Add("Pulsación");
            row.Kind.Items.Add("Mantener");
            row.Kind.Items.Add("Scroll arriba");
            row.Kind.Items.Add("Scroll abajo");
            row.Kind.Items.Add("Clic izquierdo");
            row.Kind.Items.Add("Clic derecho");
            row.Kind.Items.Add("Desactivado");
            row.Kind.SelectedIndex = KindToIndex(kind);
            row.Kind.SelectedIndexChanged += (s, e) => { if (!_suppressEvents) { UpdateKeyComboEnabled(row); ValidateRow(row); } };

            row.Modifier = MakeCombo(88);
            row.Modifier.Items.Add("Ninguno");
            row.Modifier.Items.Add("Ctrl Izq");
            row.Modifier.Items.Add("Ctrl Der");
            row.Modifier.Items.Add("Alt Izq");
            row.Modifier.Items.Add("Alt Der");
            row.Modifier.Items.Add("Shift Izq");
            row.Modifier.Items.Add("Shift Der");
            row.Modifier.Items.Add("Win Izq");
            row.Modifier.Items.Add("Win Der");
            row.Modifier.SelectedIndex = ModifierToIndex(modifier);

            row.Key = MakeCombo(100);
            row.Key.Items.AddRange(BuildKeyItems());
            row.Key.SelectedItem = KeyToItem(key);
            row.Key.SelectedIndexChanged += (s, e) => { if (!_suppressEvents) ValidateRow(row); };

            row.Note = new Label { AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 9, 0, 0) };
            row.Note.ForeColor = Color.DimGray;

            row.Delete = new Button { Text = "✕", Width = 30, Height = 26 };
            row.Delete.Click += (s, e) => { _rowsPanel.Controls.Remove(panel); _rows.Remove(row); };

            panel.Controls.Add(row.Button);
            panel.Controls.Add(row.Kind);
            panel.Controls.Add(row.Modifier);
            panel.Controls.Add(row.Key);
            panel.Controls.Add(row.Note);
            panel.Controls.Add(row.Delete);

            row.Button.Location = new Point(4, 4);
            row.Kind.Location = new Point(108, 4);
            row.Modifier.Location = new Point(218, 4);
            row.Key.Location = new Point(310, 4);
            row.Delete.Location = new Point(416, 4);
            row.Note.Location = new Point(450, 0);

            _rowsPanel.Controls.Add(panel);
            _rows.Add(row);

            UpdateKeyComboEnabled(row);
            ValidateRow(row);
        }

        private static ComboBox MakeCombo(int width)
        {
            return new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = width,
                FlatStyle = FlatStyle.System
            };
        }

        // ------------------------------------------------------------
        // VALIDACIÓN Y PREVISUALIZACIÓN
        // ------------------------------------------------------------

        private void ValidateRow(RowControls row)
        {
            var button = (MousePadButton)row.Button.SelectedItem;
            var kind = KindFromIndex(row.Kind.SelectedIndex);
            var mod = IndexToModifier(row.Modifier.SelectedIndex);
            var key = ItemToKey(row.Key.SelectedItem);

            bool duplicate = false;
            if (kind != MouseBindingKind.Disabled)
            {
                foreach (var other in _rows)
                {
                    if (other == row) continue;
                    if ((MousePadButton)other.Button.SelectedItem == button &&
                        KindFromIndex(other.Kind.SelectedIndex) != MouseBindingKind.Disabled)
                    {
                        duplicate = true;
                        break;
                    }
                }
            }

            var parts = new List<string>();
            if (button == MousePadButton.LB || button == MousePadButton.RB)
                parts.Add(button == MousePadButton.LB ? "Cursor ACELERA (fijo)" : "Cursor FRENA (fijo)");

            if (duplicate)
            {
                parts.Add("¡Botón duplicado!");
                row.Note.ForeColor = Color.Firebrick;
            }
            else
            {
                row.Note.ForeColor = Color.DimGray;
                if (MouseBinding.IsMouseAction(kind))
                {
                    parts.Add("→ " + MouseBinding.MouseActionName(kind));
                }
                else if (kind != MouseBindingKind.Disabled)
                {
                    string chord = mod == Keys.None ? KeyDisplayName(key) : MouseBinding.ModifierName(mod) + "+" + KeyDisplayName(key);
                    parts.Add("→ " + chord + (kind == MouseBindingKind.Hold ? " (mantener)" : ""));
                }
            }

            row.Note.Text = string.Join(" · ", parts);
        }

        private void UpdateKeyComboEnabled(RowControls row)
        {
            // Modificador y tecla solo aplican a acciones de teclado (Pulsación/Mantener).
            // Las de ratón (scroll/clic) y Desactivado los dejan inhabilitados.
            var kind = KindFromIndex(row.Kind.SelectedIndex);
            bool keyboard = kind == MouseBindingKind.Press || kind == MouseBindingKind.Hold;
            row.Modifier.Enabled = keyboard;
            row.Key.Enabled = keyboard;
        }

        private bool HasDuplicates()
        {
            foreach (var row in _rows)
            {
                var button = (MousePadButton)row.Button.SelectedItem;
                if (KindFromIndex(row.Kind.SelectedIndex) == MouseBindingKind.Disabled) continue;
                foreach (var other in _rows)
                {
                    if (other == row) continue;
                    if ((MousePadButton)other.Button.SelectedItem == button &&
                        KindFromIndex(other.Kind.SelectedIndex) != MouseBindingKind.Disabled)
                        return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------
        // ACCIONES
        // ------------------------------------------------------------

        private void AddButton_Click(object sender, EventArgs e)
        {
            foreach (var b in RemappableButtons)
            {
                bool taken = false;
                foreach (var row in _rows)
                    if ((MousePadButton)row.Button.SelectedItem == b &&
                        KindFromIndex(row.Kind.SelectedIndex) != MouseBindingKind.Disabled)
                    { taken = true; break; }
                if (!taken) { AddRow(b, MouseBindingKind.Press, Keys.None, Keys.Enter); return; }
            }
            MessageBox.Show("Todos los botones ya tienen una acción asignada.", "Sin botones libres",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ResetButton_Click(object sender, EventArgs e)
        {
            RebuildRows(MouseBindings.CreateDefaults());
        }

        private void SaveButton_Click(object sender, EventArgs e)
        {
            if (HasDuplicates())
            {
                MessageBox.Show("Hay botones con acciones duplicadas. Corrige las filas marcadas.",
                    "Bindings duplicados", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            foreach (var row in _rows)
            {
                var kind = KindFromIndex(row.Kind.SelectedIndex);
                if (kind != MouseBindingKind.Disabled &&
                    !MouseBinding.IsMouseAction(kind) &&
                    ItemToKey(row.Key.SelectedItem) == Keys.None)
                {
                    MessageBox.Show("Hay una fila con acción pero sin tecla. Elige una tecla o márcala como Desactivado.",
                        "Falta la tecla", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            var result = new MouseBindings();
            foreach (var row in _rows)
            {
                var kind = KindFromIndex(row.Kind.SelectedIndex);
                bool isMouse = MouseBinding.IsMouseAction(kind);
                var b = new MouseBinding
                {
                    Button = (MousePadButton)row.Button.SelectedItem,
                    Kind = kind,
                    // Las acciones de ratón no usan modificador ni tecla
                    Modifier = isMouse ? Keys.None : IndexToModifier(row.Modifier.SelectedIndex),
                    Key = isMouse ? Keys.None : ItemToKey(row.Key.SelectedItem)
                };
                result.Set(b);
            }

            Window_Main.GlobalMouseBindings = result;
            Window_Main.ApplyMouseBindings(result);
            Window_Main.SaveMouseBindings();
            Close();
        }

        // ------------------------------------------------------------
        // CONVERSIONES UI ↔ MODELO
        // ------------------------------------------------------------

        private static MouseBindingKind KindFromIndex(int i)
        {
            switch (i)
            {
                case 0: return MouseBindingKind.Press;
                case 1: return MouseBindingKind.Hold;
                case 2: return MouseBindingKind.ScrollUp;
                case 3: return MouseBindingKind.ScrollDown;
                case 4: return MouseBindingKind.ClickLeft;
                case 5: return MouseBindingKind.ClickRight;
                default: return MouseBindingKind.Disabled;
            }
        }

        private static int KindToIndex(MouseBindingKind kind)
        {
            switch (kind)
            {
                case MouseBindingKind.Press: return 0;
                case MouseBindingKind.Hold: return 1;
                case MouseBindingKind.ScrollUp: return 2;
                case MouseBindingKind.ScrollDown: return 3;
                case MouseBindingKind.ClickLeft: return 4;
                case MouseBindingKind.ClickRight: return 5;
                default: return 6;
            }
        }

        private static int ModifierToIndex(Keys k)
        {
            // La variante genérica (Control/Alt/Shift) se muestra como "Izq" (compatibilidad)
            if (k == Keys.Control || k == Keys.LControlKey) return 1;
            if (k == Keys.RControlKey) return 2;
            if (k == Keys.Alt || k == Keys.LMenu) return 3;
            if (k == Keys.RMenu) return 4;
            if (k == Keys.Shift || k == Keys.LShiftKey) return 5;
            if (k == Keys.RShiftKey) return 6;
            if (k == Keys.LWin) return 7;
            if (k == Keys.RWin) return 8;
            return 0;
        }

        private static Keys IndexToModifier(int i)
        {
            switch (i)
            {
                case 1: return Keys.LControlKey;
                case 2: return Keys.RControlKey;
                case 3: return Keys.LMenu;
                case 4: return Keys.RMenu;
                case 5: return Keys.LShiftKey;
                case 6: return Keys.RShiftKey;
                case 7: return Keys.LWin;
                case 8: return Keys.RWin;
                default: return Keys.None;
            }
        }

        private static object[] BuildKeyItems()
        {
            var items = new List<string> { "(ninguna)" };
            for (char c = 'A'; c <= 'Z'; c++) items.Add(c.ToString());
            for (int d = 0; d <= 9; d++) items.Add(d.ToString());
            items.AddRange(new[] { "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12" });
            items.AddRange(new[] { "Tab", "Enter", "Esc", "Del", "Space", "Up", "Down", "Left", "Right" });
            // Modificadores también como tecla principal (p.ej. RB = "Mantener Shift Izq")
            items.AddRange(new[] { "Shift Izq", "Shift Der", "Ctrl Izq", "Ctrl Der", "Alt Izq", "Alt Der", "Win Izq", "Win Der" });
            return items.ToArray();
        }

        private static object KeyToItem(Keys k)
        {
            foreach (var item in BuildKeyItems())
            {
                string s = (string)item;
                if (s == "(ninguna)" && k == Keys.None) return item;
                if (s.Equals("Del", StringComparison.OrdinalIgnoreCase) && k == Keys.Delete) return item;
                if (s.Equals("Esc", StringComparison.OrdinalIgnoreCase) && k == Keys.Escape) return item;
                if (s.Equals("Space", StringComparison.OrdinalIgnoreCase) && k == Keys.Space) return item;
                if (s.Equals("Enter", StringComparison.OrdinalIgnoreCase) && k == Keys.Enter) return item;
                if (s.Equals("Tab", StringComparison.OrdinalIgnoreCase) && k == Keys.Tab) return item;
                if (s.Equals("Up", StringComparison.OrdinalIgnoreCase) && k == Keys.Up) return item;
                if (s.Equals("Down", StringComparison.OrdinalIgnoreCase) && k == Keys.Down) return item;
                if (s.Equals("Left", StringComparison.OrdinalIgnoreCase) && k == Keys.Left) return item;
                if (s.Equals("Right", StringComparison.OrdinalIgnoreCase) && k == Keys.Right) return item;
                if (s.Equals("Shift Izq", StringComparison.OrdinalIgnoreCase) && (k == Keys.Shift || k == Keys.LShiftKey)) return item;
                if (s.Equals("Shift Der", StringComparison.OrdinalIgnoreCase) && k == Keys.RShiftKey) return item;
                if (s.Equals("Ctrl Izq", StringComparison.OrdinalIgnoreCase) && (k == Keys.Control || k == Keys.LControlKey)) return item;
                if (s.Equals("Ctrl Der", StringComparison.OrdinalIgnoreCase) && k == Keys.RControlKey) return item;
                if (s.Equals("Alt Izq", StringComparison.OrdinalIgnoreCase) && (k == Keys.Alt || k == Keys.LMenu)) return item;
                if (s.Equals("Alt Der", StringComparison.OrdinalIgnoreCase) && k == Keys.RMenu) return item;
                if (s.Equals("Win Izq", StringComparison.OrdinalIgnoreCase) && k == Keys.LWin) return item;
                if (s.Equals("Win Der", StringComparison.OrdinalIgnoreCase) && k == Keys.RWin) return item;
                if (k >= Keys.F1 && k <= Keys.F12 && s == "F" + (k - Keys.F1 + 1)) return item;
                if (k >= Keys.A && k <= Keys.Z && s == ((char)k).ToString()) return item;
                if (k >= Keys.D0 && k <= Keys.D9 && s == ((char)('0' + (k - Keys.D0))).ToString()) return item;
            }
            return "(ninguna)";
        }

        private static Keys ItemToKey(object item)
        {
            string s = item as string;
            if (string.IsNullOrEmpty(s) || s == "(ninguna)") return Keys.None;
            switch (s.ToLowerInvariant())
            {
                case "del": return Keys.Delete;
                case "esc": return Keys.Escape;
                case "space": return Keys.Space;
                case "enter": return Keys.Enter;
                case "tab": return Keys.Tab;
                case "up": return Keys.Up;
                case "down": return Keys.Down;
                case "left": return Keys.Left;
                case "right": return Keys.Right;
                case "shift izq": return Keys.LShiftKey;
                case "shift der": return Keys.RShiftKey;
                case "ctrl izq": return Keys.LControlKey;
                case "ctrl der": return Keys.RControlKey;
                case "alt izq": return Keys.LMenu;
                case "alt der": return Keys.RMenu;
                case "win izq": return Keys.LWin;
                case "win der": return Keys.RWin;
            }
            if (s.Length == 1 && s[0] >= '0' && s[0] <= '9') return (Keys)((int)Keys.D0 + (s[0] - '0'));
            if (s.Length >= 2 && (s[0] == 'F' || s[0] == 'f') && int.TryParse(s.Substring(1), out int f) && f >= 1 && f <= 12)
                return (Keys)((int)Keys.F1 + (f - 1));
            if (s.Length == 1 && s[0] >= 'A' && s[0] <= 'Z') return (Keys)((int)Keys.A + (s[0] - 'A'));
            return Keys.None;
        }

        /// <summary>Nombre legible de una tecla para la previsualización (p.ej. "Shift Izq" en vez de "LShiftKey").</summary>
        private static string KeyDisplayName(Keys k)
        {
            switch (k)
            {
                case Keys.None: return "";
                case Keys.LShiftKey: return "Shift Izq";
                case Keys.RShiftKey: return "Shift Der";
                case Keys.Shift: return "Shift";
                case Keys.LControlKey: return "Ctrl Izq";
                case Keys.RControlKey: return "Ctrl Der";
                case Keys.Control: return "Ctrl";
                case Keys.LMenu: return "Alt Izq";
                case Keys.RMenu: return "Alt Der";
                case Keys.Alt: return "Alt";
                case Keys.LWin: return "Win Izq";
                case Keys.RWin: return "Win Der";
                case Keys.Delete: return "Del";
                case Keys.Escape: return "Esc";
                case Keys.Space: return "Space";
                case Keys.Enter: return "Enter";
                case Keys.Tab: return "Tab";
                case Keys.Up: return "Up";
                case Keys.Down: return "Down";
                case Keys.Left: return "Left";
                case Keys.Right: return "Right";
            }
            if (k >= Keys.A && k <= Keys.Z) return ((char)k).ToString();
            if (k >= Keys.D0 && k <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
            if (k >= Keys.F1 && k <= Keys.F12) return "F" + (k - Keys.F1 + 1);
            return k.ToString();
        }
    }
}
