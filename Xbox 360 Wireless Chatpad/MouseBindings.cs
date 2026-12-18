using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace Xbox360WirelessChatpad
{
    /// <summary>Botones físicos remapeables en Mouse Mode (v1). GUIDE queda fuera: alterna el modo.</summary>
    internal enum MousePadButton
    {
        LB, RB, LT, RT, L3, R3, Start, Back
    }

    internal enum MouseBindingKind
    {
        Disabled, Press, Hold
    }

    /// <summary>Una acción remapeable: botón físico + tipo + modificador + tecla.</summary>
    internal sealed class MouseBinding
    {
        public MousePadButton Button { get; set; }
        public MouseBindingKind Kind { get; set; }
        /// <summary>Keys.None, Control, Alt, Shift o LWin.</summary>
        public Keys Modifier { get; set; }
        public Keys Key { get; set; }

        public MouseBinding Clone()
        {
            return new MouseBinding { Button = Button, Kind = Kind, Modifier = Modifier, Key = Key };
        }

        public override string ToString()
        {
            if (Kind == MouseBindingKind.Disabled) return Button + " → (sin acción)";
            string chord = Modifier == Keys.None ? Key.ToString() : ModifierName(Modifier) + "+" + Key;
            return Button + " → " + (Kind == MouseBindingKind.Press ? chord : chord + " (mantener)");
        }

        internal static string ModifierName(Keys m)
        {
            switch (m)
            {
                case Keys.Control: return "Ctrl";
                case Keys.Alt: return "Alt";
                case Keys.Shift: return "Shift";
                case Keys.LWin: return "Win";
                default: return m.ToString();
            }
        }
    }

    /// <summary>
    /// Tabla global botón→acción para Mouse Mode. Modelo puro (sin enviar input):
    /// parse/serializa a un string guardable en Settings.
    /// La velocidad del cursor NO vive aquí: LB rápido / RB lento son capa fija
    /// del MouseModeHandler y no se pueden quitar ni reasignar.
    /// </summary>
    internal sealed class MouseBindings
    {
        private readonly List<MouseBinding> _items = new List<MouseBinding>();

        public IReadOnlyList<MouseBinding> Items { get { return _items; } }

        public MouseBindings() { }

        public static MouseBindings CreateDefaults()
        {
            var b = new MouseBindings();
            b._items.Add(new MouseBinding { Button = MousePadButton.RT, Kind = MouseBindingKind.Press, Modifier = Keys.Alt, Key = Keys.Tab });
            b._items.Add(new MouseBinding { Button = MousePadButton.L3, Kind = MouseBindingKind.Press, Modifier = Keys.LWin, Key = Keys.M });
            b._items.Add(new MouseBinding { Button = MousePadButton.R3, Kind = MouseBindingKind.Press, Modifier = Keys.Alt, Key = Keys.F4 });
            b._items.Add(new MouseBinding { Button = MousePadButton.Start, Kind = MouseBindingKind.Hold, Modifier = Keys.None, Key = Keys.Enter });
            b._items.Add(new MouseBinding { Button = MousePadButton.Back, Kind = MouseBindingKind.Hold, Modifier = Keys.None, Key = Keys.Delete });
            b._items.Add(new MouseBinding { Button = MousePadButton.RB, Kind = MouseBindingKind.Hold, Modifier = Keys.None, Key = Keys.Shift });
            b._items.Add(new MouseBinding { Button = MousePadButton.LT, Kind = MouseBindingKind.Hold, Modifier = Keys.None, Key = Keys.Control });
            // LB no tiene acción por defecto (solo la capa fija de velocidad);
            // el usuario puede añadirle una desde MouseRemapForm.
            return b;
        }

        public MouseBindings Clone()
        {
            var b = new MouseBindings();
            foreach (var i in _items) b._items.Add(i.Clone());
            return b;
        }

        public MouseBinding Get(MousePadButton button)
        {
            foreach (var i in _items)
                if (i.Button == button) return i;
            return null;
        }

        /// <summary>True si el botón ya tiene una fila (la UI lo usa para evitar duplicados).</summary>
        public bool Contains(MousePadButton button) { return Get(button) != null; }

        public void Set(MouseBinding binding)
        {
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            var existing = Get(binding.Button);
            if (existing != null) _items.Remove(existing);
            _items.Add(binding.Clone());
        }

        public void Remove(MousePadButton button)
        {
            var existing = Get(button);
            if (existing != null) _items.Remove(existing);
        }

        /// <summary>¿Está pulsado físicamente este botón en el paquete del mando?</summary>
        public static bool IsButtonPressed(byte[] dataPacket, MousePadButton button)
        {
            switch (button)
            {
                case MousePadButton.LB: return (dataPacket[7] & 0x01) > 0;
                case MousePadButton.RB: return (dataPacket[7] & 0x02) > 0;
                case MousePadButton.LT: return dataPacket[8] >= 50;
                case MousePadButton.RT: return dataPacket[9] >= 50;
                case MousePadButton.Start: return (dataPacket[6] & 0x10) > 0;
                case MousePadButton.Back: return (dataPacket[6] & 0x20) > 0;
                case MousePadButton.L3: return (dataPacket[6] & 0x40) > 0;
                case MousePadButton.R3: return (dataPacket[6] & 0x80) > 0;
                default: return false;
            }
        }

        // Formato: "RT:Press:Alt:Tab;L3:Press:LWin:M;..." (vacío = solo capa velocidad)

        public string Serialize()
        {
            var parts = new List<string>();
            foreach (var i in _items)
            {
                if (i.Kind == MouseBindingKind.Disabled) continue;
                parts.Add(string.Format("{0}:{1}:{2}:{3}", i.Button, i.Kind,
                    i.Modifier == Keys.None ? "None" : i.Modifier.ToString(), i.Key));
            }
            return string.Join(";", parts);
        }

        /// <summary>Ante cualquier error de formato devuelve los defaults (y lo registra).</summary>
        public static MouseBindings Parse(string saved)
        {
            if (string.IsNullOrWhiteSpace(saved)) return CreateDefaults();
            try
            {
                var b = new MouseBindings();
                foreach (var part in saved.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(part)) continue;
                    var f = part.Split(':');
                    if (f.Length != 4) throw new FormatException("Binding incompleto: " + part);

                    var binding = new MouseBinding
                    {
                        Button = (MousePadButton)Enum.Parse(typeof(MousePadButton), f[0], true),
                        Kind = (MouseBindingKind)Enum.Parse(typeof(MouseBindingKind), f[1], true),
                        Modifier = f[2] == "None" ? Keys.None : (Keys)Enum.Parse(typeof(Keys), f[2], true),
                        Key = (Keys)Enum.Parse(typeof(Keys), f[3], true)
                    };
                    if (binding.Kind != MouseBindingKind.Disabled && binding.Key == Keys.None)
                        throw new FormatException("Binding sin tecla: " + part);
                    if (b.Contains(binding.Button))
                        throw new FormatException("Botón duplicado: " + binding.Button);
                    b._items.Add(binding);
                }
                return b;
            }
            catch (Exception ex)
            {
                AppLog.Write("MouseBindings", ex, "Configuración guardada inválida; se usan los valores por defecto");
                return CreateDefaults();
            }
        }
    }
}
