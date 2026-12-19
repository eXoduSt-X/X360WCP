using System.Linq;
using System.Windows.Forms;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xbox360WirelessChatpad;

namespace XCONTROL.Tests
{
    [TestClass]
    public class MouseBindingsTests
    {
        [TestMethod]
        public void Defaults_MatchCurrentBehavior()
        {
            var b = MouseBindings.CreateDefaults();

            // Discretos de teclado
            AssertBinding(b, MousePadButton.RT, MouseBindingKind.Press, Keys.LMenu, Keys.Tab);
            AssertBinding(b, MousePadButton.L3, MouseBindingKind.Press, Keys.LWin, Keys.M);
            AssertBinding(b, MousePadButton.R3, MouseBindingKind.Press, Keys.LMenu, Keys.F4);
            // Mantener tecla
            AssertBinding(b, MousePadButton.Start, MouseBindingKind.Hold, Keys.None, Keys.Enter);
            AssertBinding(b, MousePadButton.Back, MouseBindingKind.Hold, Keys.None, Keys.Delete);
            AssertBinding(b, MousePadButton.RB, MouseBindingKind.Hold, Keys.None, Keys.LShiftKey);
            AssertBinding(b, MousePadButton.LT, MouseBindingKind.Hold, Keys.None, Keys.LControlKey);
            // A/B/X/Y = ratón (comportamiento histórico)
            AssertBinding(b, MousePadButton.A, MouseBindingKind.ScrollDown, Keys.None, Keys.None);
            AssertBinding(b, MousePadButton.Y, MouseBindingKind.ScrollUp, Keys.None, Keys.None);
            AssertBinding(b, MousePadButton.X, MouseBindingKind.ClickLeft, Keys.None, Keys.None);
            AssertBinding(b, MousePadButton.B, MouseBindingKind.ClickRight, Keys.None, Keys.None);
            // D-Pad = flechas
            AssertBinding(b, MousePadButton.DpadUp, MouseBindingKind.Hold, Keys.None, Keys.Up);
            AssertBinding(b, MousePadButton.DpadDown, MouseBindingKind.Hold, Keys.None, Keys.Down);
            AssertBinding(b, MousePadButton.DpadLeft, MouseBindingKind.Hold, Keys.None, Keys.Left);
            AssertBinding(b, MousePadButton.DpadRight, MouseBindingKind.Hold, Keys.None, Keys.Right);
            // LB sin acción por defecto (solo capa fija de velocidad)
            Assert.IsNull(b.Get(MousePadButton.LB));
        }

        [TestMethod]
        public void Serialize_RoundTrip_PreservesAllBindings()
        {
            var b = MouseBindings.CreateDefaults();
            var parsed = MouseBindings.Parse(b.Serialize());

            Assert.AreEqual(b.Serialize(), parsed.Serialize());
            foreach (var item in b.Items)
            {
                var found = parsed.Get(item.Button);
                Assert.IsNotNull(found);
                Assert.AreEqual(item.Kind, found.Kind);
                Assert.AreEqual(item.Modifier, found.Modifier);
                Assert.AreEqual(item.Key, found.Key);
            }
        }

        [TestMethod]
        public void Parse_EmptyOrNull_ReturnsDefaults()
        {
            int expected = MouseBindings.CreateDefaults().Items.Count;
            Assert.AreEqual(expected, MouseBindings.Parse(null).Items.Count);
            Assert.AreEqual(expected, MouseBindings.Parse("").Items.Count);
            Assert.AreEqual(expected, MouseBindings.Parse("   ").Items.Count);
        }

        [TestMethod]
        public void Parse_CorruptedText_FallsBackToDefaults()
        {
            // Campos incompletos, botón inventado, tecla ausente, duplicado
            Assert.AreEqual(MouseBindings.CreateDefaults().Serialize(), MouseBindings.Parse("RT:Press:LMenu").Serialize());
            Assert.AreEqual(MouseBindings.CreateDefaults().Serialize(), MouseBindings.Parse("XX:Press:LMenu:Tab").Serialize());
            Assert.AreEqual(MouseBindings.CreateDefaults().Serialize(), MouseBindings.Parse("RT:Press:LMenu:None").Serialize());
            Assert.AreEqual(MouseBindings.CreateDefaults().Serialize(), MouseBindings.Parse("RT:Press:LMenu:Tab;RT:Hold:Ctrl:A").Serialize());
        }

        [TestMethod]
        public void MouseAction_SerializesAndParses_WithoutKey()
        {
            var b = new MouseBindings();
            b.Set(new MouseBinding { Button = MousePadButton.A, Kind = MouseBindingKind.ScrollDown, Modifier = Keys.None, Key = Keys.None });

            string s = b.Serialize();
            Assert.IsTrue(s.Contains("A:ScrollDown:None:None"), "La serialización debería contener 'A:ScrollDown:None:None', era: " + s);

            var parsed = MouseBindings.Parse(s);
            var a = parsed.Get(MousePadButton.A);
            Assert.IsNotNull(a);
            Assert.AreEqual(MouseBindingKind.ScrollDown, a.Kind);
            Assert.IsTrue(MouseBinding.IsMouseAction(a.Kind));
        }

        [TestMethod]
        public void RightModifiers_RoundTrip()
        {
            var b = new MouseBindings();
            b.Set(new MouseBinding { Button = MousePadButton.RT, Kind = MouseBindingKind.Press, Modifier = Keys.RShiftKey, Key = Keys.A });
            b.Set(new MouseBinding { Button = MousePadButton.L3, Kind = MouseBindingKind.Press, Modifier = Keys.RControlKey, Key = Keys.B });
            b.Set(new MouseBinding { Button = MousePadButton.R3, Kind = MouseBindingKind.Press, Modifier = Keys.RMenu, Key = Keys.C });
            b.Set(new MouseBinding { Button = MousePadButton.Start, Kind = MouseBindingKind.Press, Modifier = Keys.RWin, Key = Keys.D });

            var parsed = MouseBindings.Parse(b.Serialize());
            Assert.AreEqual(Keys.RShiftKey, parsed.Get(MousePadButton.RT).Modifier);
            Assert.AreEqual(Keys.RControlKey, parsed.Get(MousePadButton.L3).Modifier);
            Assert.AreEqual(Keys.RMenu, parsed.Get(MousePadButton.R3).Modifier);
            Assert.AreEqual(Keys.RWin, parsed.Get(MousePadButton.Start).Modifier);
        }

        [TestMethod]
        public void LegacyGenericModifiers_StillParse()
        {
            // Configuraciones guardadas antes de izq/der usam Keys.Control/Alt/Shift genéricos
            var parsed = MouseBindings.Parse("RT:Press:Alt:Tab;LT:Hold:None:Control");
            Assert.AreEqual(Keys.Alt, parsed.Get(MousePadButton.RT).Modifier);
            Assert.AreEqual(Keys.Control, parsed.Get(MousePadButton.LT).Key);
        }

        [TestMethod]
        public void Set_ReplacesExistingBinding()
        {
            var b = MouseBindings.CreateDefaults();
            b.Set(new MouseBinding { Button = MousePadButton.RT, Kind = MouseBindingKind.Press, Modifier = Keys.LWin, Key = Keys.L });

            var rt = b.Get(MousePadButton.RT);
            Assert.AreEqual(Keys.LWin, rt.Modifier);
            Assert.AreEqual(Keys.L, rt.Key);
            Assert.AreEqual(1, b.Items.Count(w => w.Button == MousePadButton.RT));
        }

        [TestMethod]
        public void Remove_DropsBinding_ButtonStaysAbsent()
        {
            var b = MouseBindings.CreateDefaults();
            b.Remove(MousePadButton.RT);

            Assert.IsNull(b.Get(MousePadButton.RT));
            Assert.IsFalse(b.Contains(MousePadButton.RT));
        }

        [TestMethod]
        public void IsButtonPressed_ReadsCorrectPacketBits()
        {
            var packet = new byte[30];

            // byte7: bit0=LB, bit1=RB, bit4=A, bit5=B, bit6=X, bit7=Y
            packet[7] = 0x01;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.LB));
            Assert.IsFalse(MouseBindings.IsButtonPressed(packet, MousePadButton.RB));

            packet[7] = 0x02;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.RB));

            packet[7] = 0x10;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.A));
            packet[7] = 0x20;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.B));
            packet[7] = 0x40;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.X));
            packet[7] = 0x80;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.Y));

            // byte8/9: gatillos analógicos
            packet[7] = 0; packet[8] = 200;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.LT));
            packet[8] = 10;
            Assert.IsFalse(MouseBindings.IsButtonPressed(packet, MousePadButton.LT));
            packet[9] = 200;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.RT));

            // byte6: bit0=Arriba, bit1=Abajo, bit2=Izq, bit3=Der, bit4=Start, bit5=Back, bit6=L3, bit7=R3
            packet[6] = 0x01;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.DpadUp));
            packet[6] = 0x02;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.DpadDown));
            packet[6] = 0x04;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.DpadLeft));
            packet[6] = 0x08;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.DpadRight));
            packet[6] = 0x10;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.Start));
            packet[6] = 0x20;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.Back));
            packet[6] = 0x40;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.L3));
            packet[6] = 0x80;
            Assert.IsTrue(MouseBindings.IsButtonPressed(packet, MousePadButton.R3));
        }

        [TestMethod]
        public void Clone_IsIndependent()
        {
            var b = MouseBindings.CreateDefaults();
            var copy = b.Clone();
            copy.Set(new MouseBinding { Button = MousePadButton.RT, Kind = MouseBindingKind.Disabled, Modifier = Keys.None, Key = Keys.None });

            Assert.AreEqual(Keys.LMenu, b.Get(MousePadButton.RT).Modifier);
            Assert.AreEqual(MouseBindingKind.Disabled, copy.Get(MousePadButton.RT).Kind);
        }

        private static void AssertBinding(MouseBindings b, MousePadButton button, MouseBindingKind kind, Keys mod, Keys key)
        {
            var found = b.Get(button);
            Assert.IsNotNull(found, "Falta binding para " + button);
            Assert.AreEqual(kind, found.Kind, button.ToString());
            Assert.AreEqual(mod, found.Modifier, button.ToString());
            Assert.AreEqual(key, found.Key, button.ToString());
        }
    }
}
