using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using TinyMacro.Core;

namespace TinyMacro
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool createdNew;
            // Single instance: two copies would fight over the same global hotkeys.
            using (var mutex = new Mutex(true, @"Local\TinyMacro.SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("TinyMacro is already running (check the system tray).", "TinyMacro", MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                MainController controller = null;
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;

                // Whatever goes wrong: make sure playback is halted, input is released and hooks are removed.
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Log.Error("AppDomain", e.ExceptionObject as Exception);
                    if (controller != null) controller.EmergencyShutdown();
                };
                app.DispatcherUnhandledException += (s, e) =>
                {
                    Log.Error("Dispatcher", e.Exception);
                    if (controller != null) controller.EmergencyShutdown();
                    MessageBox.Show("Something went wrong and playback was stopped for safety.\r\n\r\n" + e.Exception.Message +
                        "\r\n\r\nDetails: " + Path.Combine(RecordingStore.AppDataFolder, "error.log"), "TinyMacro", MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Handled = true;
                };

                Window win;
                using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("TinyMacro.MainWindow.xaml"))
                    win = (Window)XamlReader.Load(xaml);

                controller = new MainController(win);
                return app.Run(win);
            }
        }
    }
}
