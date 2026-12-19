using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using SharpDX.DirectInput;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Puente universal DirectInput -> ViGEm.
    ///
    /// Cualquier mando DirectInput se puede asignar manualmente a uno de los 4
    /// slots XInput virtuales que ya crea la aplicación (registerJoystick 1..4).
    ///
    /// El preset "Generic" intenta un mapeo estándar (Xbox-like) para cualquier
    /// pad; el preset "Psx" conserva el mapeo del ESP32/PSX. El mapeo fino por
    /// dispositivo (botón/eje concreto) queda para la Fase 2.
    ///
    /// XInput solo tiene 4 slots: si hay más dispositivos que slots, los que no
    /// estén asignados simplemente no se reenvían.
    /// </summary>
    internal sealed class DIBridge
    {
        public const int MAX_SLOTS = 4;
        private const int RESCAN_MS = 2000;
        private const int LOOP_MS = 4;
        private const int DEFAULT_DEADZONE = 10;
        private const int PSX_DEADZONE = 25;

        public enum Preset
        {
            Generic = 0,
            Psx = 1
        }

        public sealed class DeviceInfo
        {
            public Guid Id;
            public string Name = "";
            public string InstanceName = "";
            public int Axes;
            public int Buttons;
            public int Povs;
            public bool Attached;
            public int AssignedSlot = -1;   // -1 = no asignado
            public string Preset = "generic";
            public int Deadzone = DEFAULT_DEADZONE;
        }

        public sealed class DeviceMapping
        {
            public Guid Id;
            public int Slot = -1;           // -1 = sin asignar
            public string Preset = "generic";
            public int Deadzone = DEFAULT_DEADZONE;

            public DeviceMapping Clone()
            {
                return new DeviceMapping
                {
                    Id = Id,
                    Slot = Slot,
                    Preset = Preset,
                    Deadzone = Deadzone
                };
            }
        }

        private sealed class Snap
        {
            public int Mask;
            public short LX, LY, RX, RY;
            public byte LT, RT;
        }

        private sealed class Pad
        {
            public Joystick Js;
            public Guid Id;
            public string Name;
            public int Slot;
            public Preset Preset;
            public int Deadzone;
            public int Axes;
            public int Buttons;
            public int Povs;
            public bool Owned;
            public Snap Last = new Snap();
        }

        // Botones del pad virtual en el mismo orden que BtnMap.
        private static readonly Xbox360Button[] BtnMap =
        {
            Xbox360Button.A, Xbox360Button.B, Xbox360Button.X, Xbox360Button.Y,
            Xbox360Button.LeftShoulder, Xbox360Button.RightShoulder,
            Xbox360Button.Back, Xbox360Button.Start,
            Xbox360Button.LeftThumb, Xbox360Button.RightThumb,
            Xbox360Button.Up, Xbox360Button.Down, Xbox360Button.Left, Xbox360Button.Right
        };

        // Orden de botones físicos para el preset PSX (ESP32).
        private static readonly int[] PsxButtons = { 0, 1, 3, 4, 6, 7, 10, 11, 13, 14 };

        // Orden de botones físicos para el preset genérico.
        private static readonly int[] GenericButtons = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };

        private readonly IntPtr hwnd;
        private readonly Func<int, bool> slotBusy;
        private readonly Func<int, GamepadEmitter> emitterFor;
        private readonly Action<string> log;

        private readonly Dictionary<Guid, Pad> pads = new Dictionary<Guid, Pad>();
        private readonly Dictionary<Guid, DeviceInfo> devices = new Dictionary<Guid, DeviceInfo>();
        private readonly Dictionary<Guid, DeviceMapping> mappings = new Dictionary<Guid, DeviceMapping>();
        private readonly HashSet<Guid> ignored = new HashSet<Guid>();
        private readonly object devicesLock = new object();
        private readonly object mappingsLock = new object();

        private Thread worker;
        private volatile bool running;
        private volatile bool rescanRequested;
        private string lastSignature = "";

        /// <summary>Se lanza cuando cambia la lista de dispositivos o su asignación.</summary>
        public event Action DevicesChanged;

        /// <summary>Se lanza cuando un dispositivo DirectInput toma un slot virtual.</summary>
        public event Action<int, string> PadAssigned;

        public DIBridge(
            IntPtr windowHandle,
            Func<int, bool> slotIsBusy,
            Func<int, GamepadEmitter> emitterForSlot,
            Action<string> logger)
        {
            hwnd = windowHandle;
            slotBusy = slotIsBusy ?? (slot => false);
            emitterFor = emitterForSlot ?? (slot => null);
            log = logger ?? (m => { });
        }

        public void Start()
        {
            if (running) return;
            running = true;
            worker = new Thread(Run) { IsBackground = true, Name = "DIBridge" };
            worker.Start();
        }

        public void Stop()
        {
            running = false;
            if (worker != null) worker.Join(1500);
        }

        /// <summary>Fuerza un reescaneo en el siguiente ciclo del hilo.</summary>
        public void Refresh()
        {
            rescanRequested = true;
        }

        public void SetMappings(IEnumerable<DeviceMapping> list)
        {
            lock (mappingsLock)
            {
                mappings.Clear();
                if (list != null)
                {
                    foreach (var m in list)
                    {
                        if (m == null) continue;
                        mappings[m.Id] = m.Clone();
                    }
                }
            }

            rescanRequested = true;
        }

        public List<DeviceMapping> GetMappings()
        {
            lock (mappingsLock)
                return mappings.Values.Select(m => m.Clone()).ToList();
        }

        public List<DeviceInfo> GetAvailableDevices()
        {
            lock (devicesLock)
                return devices.Values.Select(CloneInfo).ToList();
        }

        private static DeviceInfo CloneInfo(DeviceInfo i)
        {
            return new DeviceInfo
            {
                Id = i.Id,
                Name = i.Name,
                InstanceName = i.InstanceName,
                Axes = i.Axes,
                Buttons = i.Buttons,
                Povs = i.Povs,
                Attached = i.Attached,
                AssignedSlot = i.AssignedSlot,
                Preset = i.Preset,
                Deadzone = i.Deadzone
            };
        }

        private void Run()
        {
            DirectInput di = null;
            try
            {
                di = new DirectInput();
                var sw = Stopwatch.StartNew();
                long lastScan = -RESCAN_MS;

                while (running)
                {
                    if (rescanRequested || sw.ElapsedMilliseconds - lastScan >= RESCAN_MS)
                    {
                        lastScan = sw.ElapsedMilliseconds;
                        rescanRequested = false;
                        try { Rescan(di); }
                        catch (Exception ex) { log("DI bridge (scan): " + ex.Message); }
                    }

                    foreach (var p in pads.Values.ToArray())
                    {
                        if (!running) break;
                        try { Update(p); }
                        catch (Exception ex)
                        {
                            log("DI bridge (pad " + (p.Slot + 1) + "): " + ex.Message);
                            Drop(p, true);
                        }
                    }

                    Thread.Sleep(LOOP_MS);
                }
            }
            catch (Exception ex)
            {
                log("DI bridge: " + ex.Message);
            }
            finally
            {
                foreach (var p in pads.Values.ToArray()) Drop(p, false);
                if (di != null) di.Dispose();
            }
        }

        private void Rescan(DirectInput di)
        {
            var found = new List<DeviceInfo>();
            var opened = new Dictionary<Guid, Joystick>();

            try
            {
                foreach (var d in di.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly))
                {
                    if (d == null) continue;

                    if (ignored.Contains(d.InstanceGuid)) continue;

                    string name = d.ProductName ?? string.Empty;

                    // Evita leer los mandos virtuales ViGEm (bucle infinito).
                    if (name.IndexOf("XBOX", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        ignored.Add(d.InstanceGuid);
                        continue;
                    }

                    // Si ya está abierto como Pad, reutilizar sus capacidades.
                    // Abrir una segunda instancia del mismo dispositivo puede
                    // fallar con DIERR_ACQUIRED y haría parpadear el pad.
                    Pad existingPad;
                    if (pads.TryGetValue(d.InstanceGuid, out existingPad))
                    {
                        found.Add(new DeviceInfo
                        {
                            Id = d.InstanceGuid,
                            Name = name,
                            InstanceName = d.InstanceName ?? "",
                            Axes = existingPad.Axes,
                            Buttons = existingPad.Buttons,
                            Povs = existingPad.Povs,
                            Attached = true,
                            AssignedSlot = -1,
                            Preset = existingPad.Preset == Preset.Psx ? "psx" : "generic",
                            Deadzone = existingPad.Deadzone
                        });
                        continue;
                    }

                    Joystick js = null;
                    try
                    {
                        js = new Joystick(di, d.InstanceGuid);
                        js.SetCooperativeLevel(hwnd, CooperativeLevel.Background | CooperativeLevel.NonExclusive);

                        var c = js.Capabilities;

                        // Un gamepad debe tener al menos 2 ejes. No exigimos el
                        // descriptor exacto del ESP32: cualquier DirectInput vale.
                        if (c.AxeCount < 2)
                        {
                            js.Dispose();
                            ignored.Add(d.InstanceGuid);
                            continue;
                        }

                        string preset = GuessPreset(name, c);

                        var info = new DeviceInfo
                        {
                            Id = d.InstanceGuid,
                            Name = name,
                            InstanceName = d.InstanceName ?? "",
                            Axes = c.AxeCount,
                            Buttons = c.ButtonCount,
                            Povs = c.PovCount,
                            Attached = true,
                            AssignedSlot = -1,
                            Preset = preset,
                            Deadzone = preset == "psx" ? PSX_DEADZONE : DEFAULT_DEADZONE
                        };

                        found.Add(info);
                        opened[d.InstanceGuid] = js;
                    }
                    catch (Exception)
                    {
                        if (js != null)
                        {
                            try { js.Dispose(); } catch (Exception) { }
                        }
                        // Reintentará en el siguiente escaneo.
                    }
                }

                // Aplicar mapeos y repartir slots.
                var used = new HashSet<int>();
                foreach (var info in found)
                {
                    DeviceMapping map;
                    lock (mappingsLock)
                        mappings.TryGetValue(info.Id, out map);

                    if (map != null)
                    {
                        info.Preset = NormalizePreset(map.Preset);
                        info.Deadzone = ClampDeadzone(map.Deadzone);
                    }

                    int slot = map != null ? map.Slot : -1;

                    if (slot >= 0 && slot < MAX_SLOTS && !used.Contains(slot))
                    {
                        info.AssignedSlot = slot;
                        used.Add(slot);
                    }
                }

                // Crear/actualizar los pads asignados.
                foreach (var info in found)
                {
                    Pad existing;
                    pads.TryGetValue(info.Id, out existing);

                    if (info.AssignedSlot < 0)
                    {
                        if (existing != null) Drop(existing, true);
                        continue;
                    }

                    if (existing != null)
                    {
                        existing.Slot = info.AssignedSlot;
                        existing.Preset = ParsePreset(info.Preset);
                        existing.Deadzone = info.Deadzone;
                        existing.Axes = info.Axes;
                        existing.Buttons = info.Buttons;
                        existing.Povs = info.Povs;
                        continue;
                    }

                    Joystick js;
                    if (!opened.TryGetValue(info.Id, out js)) continue;

                    try
                    {
                        js.Properties.Range = new InputRange(-32768, 32767);
                        js.Acquire();

                        var pad = new Pad
                        {
                            Js = js,
                            Id = info.Id,
                            Name = info.Name,
                            Slot = info.AssignedSlot,
                            Preset = ParsePreset(info.Preset),
                            Deadzone = info.Deadzone,
                            Axes = info.Axes,
                            Buttons = info.Buttons,
                            Povs = info.Povs
                        };

                        pads[info.Id] = pad;
                        opened.Remove(info.Id);

                        log("DI pad detectado → XInput " + (pad.Slot + 1) + " (" + pad.Name + ")");
                        try { PadAssigned?.Invoke(pad.Slot, pad.Name); } catch (Exception) { }
                    }
                    catch (Exception ex)
                    {
                        log("DI pad (open): " + ex.Message);
                        try { js.Dispose(); } catch (Exception) { }
                        opened.Remove(info.Id);
                    }
                }

                // Cerrar los Joystick que no acabaron siendo pads.
                foreach (var kv in opened)
                {
                    try { kv.Value.Dispose(); } catch (Exception) { }
                }

                // Actualizar la lista visible de dispositivos.
                lock (devicesLock)
                {
                    devices.Clear();
                    foreach (var info in found) devices[info.Id] = info;
                }

                // Eliminar pads que ya no estén presentes o hayan perdido su slot.
                foreach (var p in pads.Values.ToArray())
                {
                    var info = found.FirstOrDefault(x => x.Id == p.Id);
                    if (info == null || info.AssignedSlot < 0) Drop(p, true);
                }

                // Notificar sólo si cambió la firma.
                string sig = string.Join("|", found
                    .OrderBy(x => x.Id)
                    .Select(x => x.Id + ":" + x.AssignedSlot + ":" + x.Preset + ":" + x.Deadzone));

                if (!string.Equals(sig, lastSignature, StringComparison.Ordinal))
                {
                    lastSignature = sig;
                    try { DevicesChanged?.Invoke(); } catch (Exception) { }
                }
            }
            finally
            {
                foreach (var kv in opened)
                {
                    try { kv.Value.Dispose(); } catch (Exception) { }
                }
            }
        }

        private void Update(Pad p)
        {
            GamepadEmitter g = emitterFor(p.Slot);
            if (g == null)
            {
                p.Owned = false;
                return;
            }

            // El mando inalámbrico del mismo slot (en modo gamepad) tiene prioridad.
            if (slotBusy(p.Slot))
            {
                if (p.Owned)
                {
                    try { Apply(g, new Snap(), p.Last, true); } catch (Exception) { }
                    p.Owned = false;
                    g.DiOwned = false;
                }
                return;
            }

            JoystickState s;
            try
            {
                p.Js.Poll();
                s = p.Js.GetCurrentState();
            }
            catch (Exception)
            {
                Drop(p, true);
                return;
            }

            bool force = false;
            if (!p.Owned || !g.IsConnected)
            {
                if (!g.Connect()) return;   // reintenta en el siguiente ciclo
                p.Owned = true;
                g.DiOwned = true;
                force = true;
            }

            if (force) g.ResetNeutral();

            Snap snap = Read(s, p);
            Apply(g, snap, p.Last, force);
        }

        private static Snap Read(JoystickState s, Pad p)
        {
            var n = new Snap();

            int[] src = p.Preset == Preset.Psx ? PsxButtons : GenericButtons;
            if (s.Buttons != null)
            {
                for (int i = 0; i < src.Length; i++)
                {
                    int b = src[i];
                    if (b < p.Buttons && b < s.Buttons.Length && s.Buttons[b])
                        n.Mask |= 1 << i;
                }
            }

            if (p.Povs > 0 && s.PointOfViewControllers != null && s.PointOfViewControllers.Length > 0)
                ApplyPov(n, s.PointOfViewControllers[0]);

            if (p.Preset == Preset.Psx)
            {
                n.LX = ApplyDeadzone(Clamp(s.X), p.Deadzone);
                n.LY = ApplyDeadzone(Clamp(-s.Y), p.Deadzone);
                n.RX = ApplyDeadzone(Clamp(s.Z), p.Deadzone);
                n.RY = ApplyDeadzone(Clamp(-s.RotationZ), p.Deadzone);

                n.LT = (byte)(s.Buttons != null && p.Buttons > 8 && s.Buttons.Length > 8 && s.Buttons[8] ? 255 : 0);
                n.RT = (byte)(s.Buttons != null && p.Buttons > 9 && s.Buttons.Length > 9 && s.Buttons[9] ? 255 : 0);
            }
            else
            {
                n.LX = ApplyDeadzone(Clamp(s.X), p.Deadzone);
                n.LY = ApplyDeadzone(Clamp(-s.Y), p.Deadzone);

                short rx, ry;
                if (p.Axes >= 4)
                {
                    rx = Clamp(s.RotationX);
                    ry = Clamp(-s.RotationY);
                }
                else
                {
                    rx = Clamp(s.Z);
                    ry = Clamp(-s.RotationZ);
                }

                n.RX = ApplyDeadzone(rx, p.Deadzone);
                n.RY = ApplyDeadzone(ry, p.Deadzone);

                n.LT = ReadTrigger(s, p, 0, 10);
                n.RT = ReadTrigger(s, p, 1, 11);
            }

            return n;
        }

        private static byte ReadTrigger(JoystickState s, Pad p, int slider, int button)
        {
            if (s.Sliders != null && s.Sliders.Length > slider)
            {
                int v = s.Sliders[slider];
                if (v > 0) return (byte)Math.Min(255, v * 255 / 65535);
            }

            if (s.Buttons != null && button < p.Buttons && button < s.Buttons.Length && s.Buttons[button])
                return 255;

            return 0;
        }

        private static void ApplyPov(Snap n, int pov)
        {
            if (pov < 0 || pov > 36000) return;
            if (pov >= 31500 || pov <= 4500) n.Mask |= 1 << 10;   // Up
            if (pov >= 13500 && pov <= 22500) n.Mask |= 1 << 11;  // Down
            if (pov >= 22500 && pov <= 31500) n.Mask |= 1 << 12;  // Left
            if (pov >= 4500 && pov <= 13500) n.Mask |= 1 << 13;   // Right
        }

        private static void Apply(GamepadEmitter g, Snap n, Snap o, bool force)
        {
            for (int i = 0; i < BtnMap.Length; i++)
            {
                bool now = (n.Mask & (1 << i)) != 0;
                bool was = (o.Mask & (1 << i)) != 0;
                if (force || now != was) g.SetButton(BtnMap[i], now);
            }

            if (force || n.LX != o.LX) g.SetAxis(Xbox360Axis.LeftThumbX, n.LX);
            if (force || n.LY != o.LY) g.SetAxis(Xbox360Axis.LeftThumbY, n.LY);
            if (force || n.RX != o.RX) g.SetAxis(Xbox360Axis.RightThumbX, n.RX);
            if (force || n.RY != o.RY) g.SetAxis(Xbox360Axis.RightThumbY, n.RY);
            if (force || n.LT != o.LT) g.SetSlider(Xbox360Slider.LeftTrigger, n.LT);
            if (force || n.RT != o.RT) g.SetSlider(Xbox360Slider.RightTrigger, n.RT);

            o.Mask = n.Mask;
            o.LX = n.LX; o.LY = n.LY; o.RX = n.RX; o.RY = n.RY;
            o.LT = n.LT; o.RT = n.RT;
        }

        private void Drop(Pad p, bool releaseInputs)
        {
            if (releaseInputs && p.Owned)
            {
                try
                {
                    GamepadEmitter g = emitterFor(p.Slot);
                    if (g != null)
                    {
                        Apply(g, new Snap(), p.Last, true);   // todo en neutro
                        g.DiOwned = false;
                    }
                }
                catch (Exception) { }
            }

            try { p.Js.Unacquire(); } catch (Exception) { }
            try { p.Js.Dispose(); } catch (Exception) { }
            pads.Remove(p.Id);
            p.Owned = false;
        }

        /// <summary>
        /// Heurística conservadora para que los pads PSX/ESP32 sigan funcionando
        /// sin configurar nada. Cualquier otro DirectInput usa el preset Generic;
        /// el usuario puede cambiarlo en el selector.
        /// </summary>
        private static string GuessPreset(string name, Capabilities c)
        {
            if (!string.IsNullOrEmpty(name))
            {
                string n = name.ToUpperInvariant();
                if (n.Contains("PSX") || n.Contains("PLAYSTATION") ||
                    n.Contains("ESP32") || n.Contains("ARDUINO"))
                    return "psx";
            }

            // Descriptor habitual de los adaptadores PSX/PS2 (4 ejes, 16 botones,
            // 1 POV). El preset PSX también es un mapeo PS2-like razonable.
            if (c.AxeCount == 4 && c.ButtonCount == 16 && c.PovCount == 1)
                return "psx";

            return "generic";
        }

        private static string NormalizePreset(string preset)
        {
            if (string.IsNullOrWhiteSpace(preset)) return "generic";
            return string.Equals(preset.Trim(), "psx", StringComparison.OrdinalIgnoreCase)
                ? "psx"
                : "generic";
        }

        private static Preset ParsePreset(string preset)
        {
            return string.Equals(NormalizePreset(preset), "psx", StringComparison.OrdinalIgnoreCase)
                ? Preset.Psx
                : Preset.Generic;
        }

        private static int ClampDeadzone(int value)
        {
            if (value < 0) return 0;
            if (value > 40) return 40;
            return value;
        }

        private static short Clamp(int v)
        {
            if (v > short.MaxValue) return short.MaxValue;
            if (v < short.MinValue) return short.MinValue;
            return (short)v;
        }

        private static short ApplyDeadzone(short v, int percent)
        {
            if (percent <= 0) return v;
            int threshold = (int)(short.MaxValue * (percent / 100.0));
            return Math.Abs((int)v) <= threshold ? (short)0 : v;
        }
    }
}
