using System;
using System.IO;
using System.Text.Json;

namespace Xbox360WirelessChatpad
{
    /// <summary>Ajustes por mando (equivalente a los ctrlN* de Properties.Settings en WinForms).</summary>
    internal sealed class ControllerSettings
    {
        /// <summary>Layout del chatpad: "Q W E R T Y", "Q W E R T Z" o "A Z E R T Y".</summary>
        public string KeyboardType { get; set; } = "Q W E R T Y";

        /// <summary>Deadzone izquierda, escala 0-100 (se convierte a unidades de stick con *327.67).</summary>
        public int DeadzoneL { get; set; } = 30;

        /// <summary>Deadzone derecha, escala 0-100.</summary>
        public int DeadzoneR { get; set; } = 30;

        /// <summary>Gatillos como botón (default WinForms: true).</summary>
        public bool TriggerAsButton { get; set; } = true;

        /// <summary>Mouse Mode activo al arrancar este mando.</summary>
        public bool MouseMode { get; set; } = false;
    }

    /// <summary>
    /// Configuración persistente de la app WPF (JSON en %LocalAppData%\XCONTROL\settings.json).
    /// Sustituye a Properties.Settings de la app WinForms. Modelo puro + carga/guardado.
    /// </summary>
    internal sealed class AppSettings
    {
        public ControllerSettings[] Controllers { get; set; }

        /// <summary>Bindings de Mouse Mode serializados (ver MouseBindings.Serialize/Parse).</summary>
        public string MouseBindings { get; set; } = "";

        public AppSettings()
        {
            Controllers = new[]
            {
                new ControllerSettings(), new ControllerSettings(),
                new ControllerSettings(), new ControllerSettings()
            };
        }

        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "XCONTROL", "settings.json");

        /// <summary>Ruta del fichero de settings (informativo).</summary>
        public static string SettingsFilePath => SettingsPath;

        /// <summary>Carga los settings. Ante cualquier error devuelve los defaults (y lo registra).</summary>
        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                    if (s != null)
                    {
                        if (s.Controllers == null || s.Controllers.Length != 4)
                            s.Controllers = new AppSettings().Controllers;
                        return s;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Write("AppSettings", ex, "No se pudieron cargar los settings; uso defaults");
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(SettingsPath,
                    JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                AppLog.Write("AppSettings", ex, "No se pudieron guardar los settings");
            }
        }
    }
}
