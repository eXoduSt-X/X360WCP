using System.Windows.Forms;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xbox360WirelessChatpad;

namespace XCONTROL.Tests
{
    [TestClass]
    public class ChatpadMapperTests
    {
        private static ChatpadMapper Mapper(string layout)
        {
            var mapper = new ChatpadMapper();
            mapper.ConfigureLayout(layout);
            return mapper;
        }

        [TestMethod]
        public void Qwerty_MapsLettersAndModifiers()
        {
            var m = Mapper("Q W E R T Y");
            Assert.AreEqual(Keys.Q, m.GetKey(39));
            Assert.AreEqual("!", m.GetGreenKey(39));
            Assert.AreEqual("¡", m.GetOrangeKey(39));
            Assert.AreEqual(Keys.Z, m.GetKey(70));
            Assert.AreEqual(Keys.Space, m.GetKey(84));
            Assert.AreEqual(Keys.Enter, m.GetKey(99));
        }

        [TestMethod]
        public void Qwertz_SwapsYAndZ()
        {
            var m = Mapper("Q W E R T Z");
            Assert.AreEqual(Keys.Q, m.GetKey(39));
            Assert.AreEqual(Keys.Z, m.GetKey(34));
            Assert.AreEqual(Keys.Y, m.GetKey(70));
        }

        [TestMethod]
        public void Azerty_RemapsHomeRow()
        {
            var m = Mapper("A Z E R T Y");
            Assert.AreEqual(Keys.A, m.GetKey(39));
            Assert.AreEqual(Keys.Q, m.GetKey(55));
            Assert.AreEqual(Keys.M, m.GetKey(98));
            Assert.AreEqual(Keys.W, m.GetKey(70));
        }

        [TestMethod]
        public void UnknownLayout_FallsBackToQwerty()
        {
            var m = Mapper("layout-inexistente");
            Assert.AreEqual(Keys.A, m.GetKey(55));
            Assert.AreEqual(Keys.Q, m.GetKey(39));
        }

        [TestMethod]
        public void UnmappedCode_ReturnsNoneAndEmpty()
        {
            var m = Mapper("Q W E R T Y");
            Assert.AreEqual(Keys.None, m.GetKey(999));
            Assert.AreEqual(string.Empty, m.GetGreenKey(999));
            Assert.AreEqual(string.Empty, m.GetOrangeKey(999));
        }

        [TestMethod]
        public void Reconfiguring_ReplacesPreviousLayout()
        {
            var m = Mapper("A Z E R T Y");
            Assert.AreEqual(Keys.A, m.GetKey(39));
            m.ConfigureLayout("Q W E R T Y");
            Assert.AreEqual(Keys.Q, m.GetKey(39));
            Assert.AreEqual(Keys.A, m.GetKey(55));
        }
    }
}
