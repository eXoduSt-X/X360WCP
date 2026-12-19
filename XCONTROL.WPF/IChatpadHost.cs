using System;

namespace Xbox360WirelessChatpad
{
    /// <summary>
    /// Servicios que el núcleo (Controller / Receiver) necesita de la UI/hospedador,
    /// sin acoplarse a una ventana concreta. En la app WinForms original esto lo hacía
    /// Window_Main directamente; aquí el núcleo depende de esta interfaz y la implementación
    /// (la ventana/servicio WPF) se encarga del marshaje al hilo de UI vía Dispatcher.
    /// </summary>
    internal interface IChatpadHost
    {
        /// <summary>Registro en la UI. La implementación decide el marshaje al hilo de UI.</summary>
        void Log(string message);

        /// <summary>Un mando físico se conectó (número 1-4).</summary>
        void ControllerConnected(int controllerNumber);

        /// <summary>Un mando físico se desconectó (número 1-4).</summary>
        void ControllerDisconnected(int controllerNumber);

        /// <summary>Actualiza la etiqueta Gamepad/Mouse Mode de un mando.</summary>
        void MouseModeChanged(int controllerNumber, bool active);

        /// <summary>Tabla global de bindings de Mouse Mode (compartida por los mandos).</summary>
        MouseBindings Bindings { get; }

        /// <summary>
        /// Si no hay privilegios de administrador, pide reiniciar elevado.
        /// Devuelve true si relanzó elevado (el llamador debe detenerse).
        /// </summary>
        bool RequestElevation();
    }
}
