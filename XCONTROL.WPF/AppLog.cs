using System;
using System.Diagnostics;
using System.IO;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Logger mínimo y thread-safe a fichero (%LocalAppData%\XCONTROL\XCONTROL.log).
    /// Sustituye a los catch vacíos en rutas no calientes: nunca lanza,
    /// para que registrar un error jamás rompa el hilo que lo captura.
    /// </summary>
    internal static class AppLog
    {
        private static readonly object _lock = new object();
        private static readonly string _logFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "XCONTROL", "XCONTROL.log");

        public static void Write(string context, Exception ex = null, string message = null)
        {
            try
            {
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}{3}",
                    DateTime.Now,
                    context ?? "?",
                    message ?? "",
                    ex != null ? " -> " + ex.GetType().Name + ": " + ex.Message : "");
                Debug.WriteLine(line);
                lock (_lock)
                {
                    string dir = Path.GetDirectoryName(_logFile);
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(_logFile, line + Environment.NewLine);
                }
            }
            catch
            {
                // Ni el logger debe propagar excepciones.
            }
        }
    }
}
