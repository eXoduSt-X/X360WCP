using System;
using System.Collections.Generic;
using System.Windows.Forms;

using InputManager;

using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Encapsula toda la lógica del "Mouse Mode" del mando Xbox 360.
    ///
    /// En Mouse Mode, el mando funciona como ratón + teclado en vez de gamepad:
    ///   - Stick izquierdo mueve el cursor (LB acelera / RB frena: capa FIJA)
    ///   - X/B = clic izq/der, A/Y = scroll            (fijos en v1)
    ///   - D-Pad = flechas (con Alt+← / Alt+→)         (fijos en v1)
    ///   - Stick derecho ↑↓ = volumen, ←→ = media      (fijos en v1)
    ///   - RT/L3/R3/START/BACK/LB/RB/LT = acciones REMAPEABLES (MouseBindings)
    ///     Por defecto: RT=Alt+Tab, L3=Win+M, R3=Alt+F4, START=Enter,
    ///     BACK=Delete, RB=Shift, LT=Ctrl. RB y LB conservan además su
    ///     función de velocidad de cursor, que no se puede quitar.
    ///
    /// El handler NO decide cuándo se activa Mouse Mode (eso lo hace Controller
    /// con el botón GUIDE). Solo procesa paquetes cuando ya está activo.
    /// </summary>
    internal sealed class MouseModeHandler
    {
        // =========================================================
        // DEPENDENCIAS
        // =========================================================

        private readonly GamepadEmitter _gamepad;

        // =========================================================
        // ESTADO INTERNO
        // =========================================================

        // Botones del ratón
        private bool _leftButtonDown;
        private bool _rightButtonDown;

        // D-Pad con flechas simples
        private bool _dpadUpSubscribed;
        private bool _dpadDownSubscribed;
        private bool _dpadLeftSubscribed;
        private bool _dpadRightSubscribed;

        // D-Pad con Alt+← / Alt+→
        private bool _dpadAltLeftHeld;
        private bool _dpadAltRightHeld;

        // Bindings remapeables (capa acción). La velocidad del cursor (LB rápido /
        // RB lento) es capa fija y NO depende de esta tabla.
        private readonly object _bindingsLock = new object();
        private MouseBindings _bindings = MouseBindings.CreateDefaults();
        private readonly Dictionary<MousePadButton, MouseBinding> _heldBindings = new Dictionary<MousePadButton, MouseBinding>();
        private readonly Dictionary<MousePadButton, bool> _pressLast = new Dictionary<MousePadButton, bool>();

        // Volumen (stick derecho Y)
        private const int VOLUME_THRESHOLD = 8000;
        private bool _volumeUpArmed = true;
        private bool _volumeDownArmed = true;

        // Media prev/next (stick derecho X)
        private const int MEDIA_THRESHOLD = 30000;
        private bool _mediaNextArmed = true;
        private bool _mediaPrevArmed = true;

        private int _deadzoneL;
        private int _deadzoneR;

        /// <summary>True si algún binding sostenido está reteniendo Shift (lo consulta el chatpad).</summary>
        public bool IsShiftHeld
        {
            get
            {
                lock (_bindingsLock)
                {
                    foreach (var held in _heldBindings.Values)
                        if (held.Modifier == Keys.Shift || held.Key == Keys.Shift || held.Key == Keys.LShiftKey)
                            return true;
                    return false;
                }
            }
        }

        // =========================================================
        // CURSOR — el hilo de Mouse Mode lo lee desde Controller
        // =========================================================

        /// <summary>Velocidad X del cursor (pixeles cada 20ms). Puede ser positiva o negativa.</summary>
        public int CursorVelocityX { get; private set; }

        /// <summary>Velocidad Y del cursor (pixeles cada 20ms). Puede ser positiva o negativa.</summary>
        public int CursorVelocityY { get; private set; }

        // =========================================================
        // CONSTRUCTOR
        // =========================================================
        public MouseModeHandler(GamepadEmitter gamepad)
        {
            _gamepad = gamepad;
        }

        // =========================================================
        // PROCESAMIENTO PRINCIPAL
        // =========================================================

        /// <summary>
        /// Procesa un paquete de gamepad en Mouse Mode.
        /// Asume que ya se validó que mouseModeFlag está activo.
        /// </summary>
        public void Process(byte[] dataPacket)
        {
            ProcessMouseButtons(dataPacket);
            ProcessDpad(dataPacket);
            ProcessCursor(dataPacket);
            ProcessBindings(dataPacket);
            ProcessRightStickMedia(dataPacket);

            // Silenciar el gamepad virtual (no debe emitir nada en Mouse Mode),
            // salvo que un dispositivo DirectInput esté usando este mismo slot.
            if (_gamepad != null && !_gamepad.DiOwned)
                _gamepad.SilenceAll();
        }

        /// <summary>Sustituye la tabla de bindings; libera lo que hubiera retenido la anterior.</summary>
        public void SetBindings(MouseBindings bindings)
        {
            if (bindings == null) return;
            lock (_bindingsLock)
            {
                ReleaseHeldBindingsLocked();
                _bindings = bindings;
                _pressLast.Clear();
            }
        }

        /// <summary>Actualiza los deadzones aplicados al cursor.</summary>
        public void SetDeadzones(int dzL, int dzR)
        {
            _deadzoneL = dzL;
            _deadzoneR = dzR;
        }
        /// <summary>
        /// Ejecuta la acción en el hilo UI si hace falta. SendInput/keybd_event
        /// no llegan a Windows desde el hilo del driver USB sin esto.
        /// </summary>
        private void OnUI(Action action)
        {
            action();   // SendInput funciona desde cualquier hilo; sin depender de la UI
        }
        /// <summary>
        /// Libera teclas modificadoras y resetea todo el estado arm.
        /// Llamar cuando se desactiva Mouse Mode o se pierde la conexión.
        /// </summary>
        public void Reset()
        {
            // Soltar bindings sostenidos por si quedaron pulsados
            lock (_bindingsLock)
            {
                ReleaseHeldBindingsLocked();
                _pressLast.Clear();
            }

            if (_dpadAltLeftHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_LEFT, true)); _dpadAltLeftHeld = false; }
            if (_dpadAltRightHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, true)); _dpadAltRightHeld = false; }

            // Soltar flechas si quedaron suscritas
            if (_dpadUpSubscribed) { Keyboard.KeyUp(Keys.Up); _dpadUpSubscribed = false; }
            if (_dpadDownSubscribed) { Keyboard.KeyUp(Keys.Down); _dpadDownSubscribed = false; }
            if (_dpadLeftSubscribed) { Keyboard.KeyUp(Keys.Left); _dpadLeftSubscribed = false; }
            if (_dpadRightSubscribed) { Keyboard.KeyUp(Keys.Right); _dpadRightSubscribed = false; }

            // Soltar clics si quedaron presionados
            if (_leftButtonDown) { Mouse.ButtonUp(Mouse.MouseKeys.Left); _leftButtonDown = false; }
            if (_rightButtonDown) { Mouse.ButtonUp(Mouse.MouseKeys.Right); _rightButtonDown = false; }

            // Resetear arm flags
            _volumeUpArmed = true;
            _volumeDownArmed = true;
            _mediaNextArmed = true;
            _mediaPrevArmed = true;

            CursorVelocityX = 0;
            CursorVelocityY = 0;
        }

        // =========================================================
        // BINDINGS REMAPEABLES
        // =========================================================

        /// <summary>
        /// Procesa la capa de acciones remapeables (RT/L3/R3/Start/Back/LB/RB/LT).
        /// Press = combo una vez por flanco de pulsación; Hold = mantener modificador
        /// y tecla mientras el botón está pulsado. La velocidad del cursor NO se
        /// toca aquí: sigue leyendo LB/RB físicos en ProcessCursor.
        /// </summary>
        private void ProcessBindings(byte[] dataPacket)
        {
            MouseBindings bindings;
            lock (_bindingsLock) bindings = _bindings;

            foreach (var b in bindings.Items)
            {
                if (b.Kind == MouseBindingKind.Disabled) continue;

                bool pressed = MouseBindings.IsButtonPressed(dataPacket, b.Button);
                bool last;
                lock (_bindingsLock)
                    last = _pressLast.TryGetValue(b.Button, out var v) && v;

                if (b.Kind == MouseBindingKind.Press)
                {
                    if (pressed && !last)
                    {
                        var bCopy = b.Clone();
                        OnUI(() => NativeInput.PressChord(KeysToVk(bCopy.Modifier), KeysToVk(bCopy.Key)));
                    }
                }
                else // Hold
                {
                    if (pressed && !last)
                    {
                        var bCopy = b.Clone();
                        OnUI(() => ApplyHold(bCopy, false));
                        lock (_bindingsLock) _heldBindings[b.Button] = bCopy;
                    }
                    else if (!pressed && last && _heldBindings.ContainsKey(b.Button))
                    {
                        var bCopy = _heldBindings[b.Button];
                        OnUI(() => ApplyHold(bCopy, true));
                        lock (_bindingsLock) _heldBindings.Remove(b.Button);
                    }
                }

                lock (_bindingsLock) _pressLast[b.Button] = pressed;
            }
        }

        /// <summary>Mantiene/suelta modificador + tecla de un binding Hold. Debe llamarse desde OnUI.</summary>
        private void ApplyHold(MouseBinding b, bool release)
        {
            if (b.Modifier == Keys.None)
                NativeInput.SendKey(KeysToVk(b.Key), release);
            else
                NativeInput.HoldChord(KeysToVk(b.Modifier), KeysToVk(b.Key), release);
        }

        /// <summary>Suelta todos los bindings Hold retenidos. Debe llamarse con _bindingsLock tomado.</summary>
        private void ReleaseHeldBindingsLocked()
        {
            foreach (var kv in _heldBindings)
            {
                var b = kv.Value;
                if (b.Modifier == Keys.None) NativeInput.SendKey(KeysToVk(b.Key), true);
                else NativeInput.HoldChord(KeysToVk(b.Modifier), KeysToVk(b.Key), true);
            }
            _heldBindings.Clear();
        }

        private static ushort KeysToVk(Keys k)
        {
            switch (k)
            {
                case Keys.Control: case Keys.LControlKey: return NativeInput.VK_CONTROL;
                case Keys.Shift: case Keys.LShiftKey: return NativeInput.VK_LSHIFT;
                case Keys.Alt: case Keys.LMenu: return NativeInput.VK_MENU;
                case Keys.LWin: return NativeInput.VK_LWIN;
                case Keys.Tab: return 0x09;
                case Keys.Enter: return 0x0D;
                case Keys.Delete: return 0x2E;
                case Keys.Space: return 0x20;
                case Keys.Escape: return 0x1B;
                case Keys.Back: return 0x08;
                case Keys.Left: return 0x25;
                case Keys.Right: return 0x27;
                case Keys.Up: return 0x26;
                case Keys.Down: return 0x28;
                default:
                    if (k >= Keys.A && k <= Keys.Z) return (ushort)k;          // ASCII mayúscula
                    if (k >= Keys.D0 && k <= Keys.D9) return (ushort)k;        // ASCII dígito
                    if (k >= Keys.F1 && k <= Keys.F12) return (ushort)(k - Keys.F1 + 0x70);
                    return (ushort)k;
            }
        }

        // =========================================================
        // SUB-PROCESOS
        // =========================================================

        /// <summary>X = clic izquierdo, B = clic derecho, A/Y = scroll.</summary>
        private void ProcessMouseButtons(byte[] dataPacket)
        {
            // X → clic izquierdo
            if ((dataPacket[7] & 0x40) > 0)
            {
                if (!_leftButtonDown) { Mouse.ButtonDown(Mouse.MouseKeys.Left); _leftButtonDown = true; }
            }
            else if (_leftButtonDown) { Mouse.ButtonUp(Mouse.MouseKeys.Left); _leftButtonDown = false; }

            // B → clic derecho
            if ((dataPacket[7] & 0x20) > 0)
            {
                if (!_rightButtonDown) { Mouse.ButtonDown(Mouse.MouseKeys.Right); _rightButtonDown = true; }
            }
            else if (_rightButtonDown) { Mouse.ButtonUp(Mouse.MouseKeys.Right); _rightButtonDown = false; }

            // A → scroll abajo
            if ((dataPacket[7] & 0x10) > 0)
                Mouse.Scroll(InputManager.Mouse.ScrollDirection.Down);

            // Y → scroll arriba
            if ((dataPacket[7] & 0x80) > 0)
                Mouse.Scroll(InputManager.Mouse.ScrollDirection.Up);
        }

        /// <summary>
        /// D-Pad:
        ///   Arriba+Izquierda = Alt+←
        ///   Arriba+Derecha = Alt+→
        ///   Sueltas = flechas
        ///   Abajo = Down
        /// </summary>
        private void ProcessDpad(byte[] dataPacket)
        {
            bool up = (dataPacket[6] & 0x01) > 0;
            bool down = (dataPacket[6] & 0x02) > 0;
            bool left = (dataPacket[6] & 0x04) > 0;
            bool right = (dataPacket[6] & 0x08) > 0;

            bool altLeftCombo = up && left;
            bool altRightCombo = up && right;

            // --- Combo Alt+← ---
            if (altLeftCombo)
            {
                if (_dpadUpSubscribed) { Keyboard.KeyUp(Keys.Up); _dpadUpSubscribed = false; }
                if (_dpadLeftSubscribed) { Keyboard.KeyUp(Keys.Left); _dpadLeftSubscribed = false; }
                if (_dpadAltRightHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, true)); _dpadAltRightHeld = false; }
                if (!_dpadAltLeftHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_LEFT, false)); _dpadAltLeftHeld = true; }
            }
            else if (_dpadAltLeftHeld)
            {
                OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_LEFT, true));
                _dpadAltLeftHeld = false;
            }

            // --- Combo Alt+→ ---
            if (altRightCombo)
            {
                if (_dpadUpSubscribed) { Keyboard.KeyUp(Keys.Up); _dpadUpSubscribed = false; }
                if (_dpadRightSubscribed) { Keyboard.KeyUp(Keys.Right); _dpadRightSubscribed = false; }
                if (_dpadAltLeftHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_LEFT, true)); _dpadAltLeftHeld = false; }
                if (!_dpadAltRightHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, false)); _dpadAltRightHeld = true; }
            }
            else if (_dpadAltRightHeld)
            {
                OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, true));
                _dpadAltRightHeld = false;
            }

            // --- Flechas simples (solo si no hay combos activos) ---
            if (!altLeftCombo && !altRightCombo)
            {
                if (up && !left && !right)
                {
                    if (!_dpadUpSubscribed) { Keyboard.KeyDown(Keys.Up); _dpadUpSubscribed = true; }
                }
                else if (_dpadUpSubscribed) { Keyboard.KeyUp(Keys.Up); _dpadUpSubscribed = false; }

                if (left && !up)
                {
                    if (!_dpadLeftSubscribed) { Keyboard.KeyDown(Keys.Left); _dpadLeftSubscribed = true; }
                }
                else if (_dpadLeftSubscribed) { Keyboard.KeyUp(Keys.Left); _dpadLeftSubscribed = false; }

                if (right && !up)
                {
                    if (!_dpadRightSubscribed) { Keyboard.KeyDown(Keys.Right); _dpadRightSubscribed = true; }
                }
                else if (_dpadRightSubscribed) { Keyboard.KeyUp(Keys.Right); _dpadRightSubscribed = false; }
            }
            else
            {
                if (_dpadUpSubscribed) { Keyboard.KeyUp(Keys.Up); _dpadUpSubscribed = false; }
                if (_dpadLeftSubscribed) { Keyboard.KeyUp(Keys.Left); _dpadLeftSubscribed = false; }
                if (_dpadRightSubscribed) { Keyboard.KeyUp(Keys.Right); _dpadRightSubscribed = false; }
            }

            // Down (independiente)
            if (down)
            {
                if (!_dpadDownSubscribed) { Keyboard.KeyDown(Keys.Down); _dpadDownSubscribed = true; }
            }
            else if (_dpadDownSubscribed) { Keyboard.KeyUp(Keys.Down); _dpadDownSubscribed = false; }
        }

        /// <summary>Stick izquierdo mueve el cursor. CAPA FIJA: LB acelera, RB frena; no es remapeable.</summary>
        private void ProcessCursor(byte[] dataPacket)
        {
            short leftX = (short)(dataPacket[10] | (dataPacket[11] << 8));
            short leftY = (short)(dataPacket[12] | (dataPacket[13] << 8));

            // Aplicar el deadzone configurado por los sliders
            double distance = Math.Sqrt((double)(leftX * leftX) + (double)(leftY * leftY));
            if (distance < _deadzoneL)
            {
                leftX = 0;
                leftY = 0;
            }
            else
            {
                if (Math.Abs((int)leftX) < _deadzoneL) leftX = 0;
                if (Math.Abs((int)leftY) < _deadzoneL) leftY = 0;
            }

            // Si el stick está dentro del deadzone, el cursor se detiene ya
            if (leftX == 0 && leftY == 0)
            {
                CursorVelocityX = 0;
                CursorVelocityY = 0;
                return;
            }

            int maxVelocity = 10;
            if ((dataPacket[7] & 0x01) > 0) maxVelocity = 16;   // LB → boost
            else if ((dataPacket[7] & 0x02) > 0) maxVelocity = 5; // RB → slow

            CursorVelocityX = maxVelocity * leftX / 32767;
            CursorVelocityY = maxVelocity * leftY / 32767;
        }
        /// <summary>
        /// Stick derecho:
        ///   Y arriba/abajo = volumen
        ///   X izq/der = media prev/next
        /// </summary>
        private void ProcessRightStickMedia(byte[] dataPacket)
        {
            short rightXRaw = (short)(dataPacket[14] | (dataPacket[15] << 8));
            short rightYRaw = (short)(dataPacket[16] | (dataPacket[17] << 8));

            // Volumen (Y)
            if (rightYRaw > VOLUME_THRESHOLD)
            {
                if (_volumeUpArmed)
                {
                    NativeInput.SendAppCommand(NativeInput.AppCommand.VolumeUp);
                    _volumeUpArmed = false;
                }
                _volumeDownArmed = true;
            }
            else if (rightYRaw < -VOLUME_THRESHOLD)
            {
                if (_volumeDownArmed)
                {
                    NativeInput.SendAppCommand(NativeInput.AppCommand.VolumeDown);
                    _volumeDownArmed = false;
                }
                _volumeUpArmed = true;
            }
            else
            {
                _volumeUpArmed = true;
                _volumeDownArmed = true;
            }

            // Media (X)
            if (rightXRaw > MEDIA_THRESHOLD)
            {
                if (_mediaNextArmed)
                {
                    NativeInput.SendAppCommand(NativeInput.AppCommand.MediaNext);
                    _mediaNextArmed = false;
                }
                _mediaPrevArmed = true;
            }
            else if (rightXRaw < -MEDIA_THRESHOLD)
            {
                if (_mediaPrevArmed)
                {
                    NativeInput.SendAppCommand(NativeInput.AppCommand.MediaPrevious);
                    _mediaPrevArmed = false;
                }
                _mediaNextArmed = true;
            }
            else
            {
                _mediaNextArmed = true;
                _mediaPrevArmed = true;
            }
        }

    }
}