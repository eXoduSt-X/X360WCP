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
    ///   - Stick derecho ↑↓ = volumen, ←→ = media       (fijo)
    ///   - D-Pad Arriba+Izq/Der = Alt+←/→ (atrás/adelante)  (combo FIJO)
    ///   - RT/L3/R3/START/BACK/LB/RB/LT/A/B/X/Y/D-Pad = acciones REMAPEABLES (MouseBindings)
    ///     Por defecto: RT=Alt+Tab, L3=Win+M, R3=Alt+F4, START=Enter, BACK=Delete,
    ///     RB=Shift, LT=Ctrl, X/B=clic izq/der, A/Y=scroll, D-Pad=flechas.
    ///     RB y LB conservan además su función de velocidad de cursor (no se puede quitar).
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

        // D-Pad con Alt+← / Alt+→ (combos FIJOS, no remapeables)
        private bool _dpadAltLeftHeld;
        private bool _dpadAltRightHeld;

        // Supresión de direcciones individuales del D-Pad mientras un combo Alt+←/→ está activo.
        // Lo fija ProcessDpad y lo consulta ProcessBindings (mismo hilo, mismo frame).
        private bool _suppressDpadUp;
        private bool _suppressDpadLeft;
        private bool _suppressDpadRight;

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
                        if (IsShiftKey(held.Modifier) || IsShiftKey(held.Key))
                            return true;
                    return false;
                }
            }
        }

        private static bool IsShiftKey(Keys k)
        {
            return k == Keys.Shift || k == Keys.LShiftKey || k == Keys.RShiftKey;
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
            // Soltar bindings sostenidos (teclas Hold y clics de ratón) por si quedaron pulsados
            lock (_bindingsLock)
            {
                ReleaseHeldBindingsLocked();
                _pressLast.Clear();
            }

            // Soltar combos Alt+← / Alt+→ del D-Pad
            if (_dpadAltLeftHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_LEFT, true)); _dpadAltLeftHeld = false; }
            if (_dpadAltRightHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, true)); _dpadAltRightHeld = false; }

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
        /// Procesa la capa de acciones remapeables: teclado (Press/Hold) y ratón
        /// (ScrollUp/ScrollDown/ClickLeft/ClickRight). La velocidad del cursor NO se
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
                // Los combos Alt+←/→ del D-Pad tienen prioridad: suprimen las direcciones
                // individuales implicadas mientras el combo está activo.
                if (IsDpadDirectionSuppressed(b.Button)) pressed = false;

                bool last;
                lock (_bindingsLock) _pressLast.TryGetValue(b.Button, out last);

                bool pressEdge = pressed && !last;
                bool releaseEdge = !pressed && last;

                switch (b.Kind)
                {
                    case MouseBindingKind.Press:
                        if (pressEdge)
                        {
                            var bc = b.Clone();
                            OnUI(() => NativeInput.PressChord(KeysToVk(bc.Modifier), KeysToVk(bc.Key)));
                        }
                        break;

                    case MouseBindingKind.Hold:
                        if (pressEdge)
                        {
                            var bc = b.Clone();
                            OnUI(() => ApplyHold(bc, false));
                            lock (_bindingsLock) _heldBindings[b.Button] = bc;
                        }
                        else if (releaseEdge)
                        {
                            MouseBinding held;
                            lock (_bindingsLock) _heldBindings.TryGetValue(b.Button, out held);
                            if (held != null)
                            {
                                var hc = held;
                                OnUI(() => ApplyHold(hc, true));
                                lock (_bindingsLock) _heldBindings.Remove(b.Button);
                            }
                        }
                        break;

                    case MouseBindingKind.ClickLeft:
                    case MouseBindingKind.ClickRight:
                        {
                            var mouseKey = b.Kind == MouseBindingKind.ClickLeft
                                ? Mouse.MouseKeys.Left : Mouse.MouseKeys.Right;
                            if (pressEdge)
                            {
                                var bc = b.Clone();
                                OnUI(() => Mouse.ButtonDown(mouseKey));
                                lock (_bindingsLock) _heldBindings[b.Button] = bc;
                            }
                            else if (releaseEdge)
                            {
                                lock (_bindingsLock) _heldBindings.Remove(b.Button);
                                OnUI(() => Mouse.ButtonUp(mouseKey));
                            }
                        }
                        break;

                    case MouseBindingKind.ScrollUp:
                        if (pressed) { var d = InputManager.Mouse.ScrollDirection.Up; OnUI(() => Mouse.Scroll(d)); }
                        break;

                    case MouseBindingKind.ScrollDown:
                        if (pressed) { var d = InputManager.Mouse.ScrollDirection.Down; OnUI(() => Mouse.Scroll(d)); }
                        break;
                }

                lock (_bindingsLock) _pressLast[b.Button] = pressed;
            }
        }

        /// <summary>True si esta dirección del D-Pad está suprimida por un combo Alt+←/→ activo.</summary>
        private bool IsDpadDirectionSuppressed(MousePadButton button)
        {
            switch (button)
            {
                case MousePadButton.DpadUp: return _suppressDpadUp;
                case MousePadButton.DpadLeft: return _suppressDpadLeft;
                case MousePadButton.DpadRight: return _suppressDpadRight;
                default: return false;   // DpadDown y el resto nunca se suprimen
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

        /// <summary>Suelta todos los bindings retenidos (teclas Hold y clics). Debe llamarse con _bindingsLock tomado.</summary>
        private void ReleaseHeldBindingsLocked()
        {
            foreach (var kv in _heldBindings)
            {
                var b = kv.Value;
                switch (b.Kind)
                {
                    case MouseBindingKind.Hold:
                        if (b.Modifier == Keys.None) NativeInput.SendKey(KeysToVk(b.Key), true);
                        else NativeInput.HoldChord(KeysToVk(b.Modifier), KeysToVk(b.Key), true);
                        break;
                    case MouseBindingKind.ClickLeft:
                        Mouse.ButtonUp(Mouse.MouseKeys.Left);
                        break;
                    case MouseBindingKind.ClickRight:
                        Mouse.ButtonUp(Mouse.MouseKeys.Right);
                        break;
                }
            }
            _heldBindings.Clear();
        }

        private static ushort KeysToVk(Keys k)
        {
            switch (k)
            {
                // Izquierda: se conservan los VK originales (comportamiento ya probado).
                case Keys.Control: case Keys.LControlKey: return NativeInput.VK_CONTROL;
                case Keys.RControlKey: return NativeInput.VK_RCONTROL;
                case Keys.Shift: case Keys.LShiftKey: return NativeInput.VK_LSHIFT;
                case Keys.RShiftKey: return NativeInput.VK_RSHIFT;
                case Keys.Alt: case Keys.LMenu: return NativeInput.VK_MENU;
                case Keys.RMenu: return NativeInput.VK_RMENU;
                case Keys.LWin: return NativeInput.VK_LWIN;
                case Keys.RWin: return NativeInput.VK_RWIN;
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

        /// <summary>
        /// D-Pad — SOLO los combos fijos: Arriba+Izquierda = Alt+← (atrás),
        /// Arriba+Derecha = Alt+→ (adelante). Las cuatro direcciones individuales
        /// las gestiona ProcessBindings (remapeables). Mientras un combo está activo
        /// marca las direcciones implicadas como suprimidas para que no se disparen a la vez.
        /// </summary>
        private void ProcessDpad(byte[] dataPacket)
        {
            bool up = (dataPacket[6] & 0x01) > 0;
            bool left = (dataPacket[6] & 0x04) > 0;
            bool right = (dataPacket[6] & 0x08) > 0;

            bool altLeftCombo = up && left;
            bool altRightCombo = up && right;

            // Supresión de direcciones individuales mientras el combo está activo
            _suppressDpadUp = altLeftCombo || altRightCombo;
            _suppressDpadLeft = altLeftCombo;
            _suppressDpadRight = altRightCombo;

            // --- Combo Alt+← ---
            if (altLeftCombo)
            {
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
                if (_dpadAltLeftHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_LEFT, true)); _dpadAltLeftHeld = false; }
                if (!_dpadAltRightHeld) { OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, false)); _dpadAltRightHeld = true; }
            }
            else if (_dpadAltRightHeld)
            {
                OnUI(() => NativeInput.HoldChord(NativeInput.VK_MENU, NativeInput.VK_RIGHT, true));
                _dpadAltRightHeld = false;
            }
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