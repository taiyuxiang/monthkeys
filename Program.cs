using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

[assembly: AssemblyTitle("日历")]
[assembly: AssemblyProduct("日历")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]

namespace MonthKeys
{
    internal static class Program
    {
        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        internal static void UseDarkCaption(Window window)
        {
            if (Environment.OSVersion.Version.Major < 10)
                return;

            window.SourceInitialized += delegate
            {
                const int UseImmersiveDarkMode = 20;
                var handle = new WindowInteropHelper(window).Handle;
                int enabled = 1;
                DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));

                // Older Windows versions keep the native dark title bar.
                var background = window.Background as SolidColorBrush;
                if (background != null && Environment.OSVersion.Version.Build >= 22000)
                {
                    const int CaptionColor = 35;
                    Color color = background.Color;
                    int colorRef = color.R | (color.G << 8) | (color.B << 16);
                    DwmSetWindowAttribute(handle, CaptionColor, ref colorRef, sizeof(int));
                }
            };
        }

        [STAThread]
        private static int Main(string[] args)
        {
            var culture = CultureInfo.GetCultureInfo("zh-CN");
            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;

            string dataDirectory = Environment.GetEnvironmentVariable("MONTHKEYS_DATA_DIR");
            if (string.IsNullOrWhiteSpace(dataDirectory))
                dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MonthKeys");

            if (args.Length != 0 && (args[0] == "--mcp" || args[0] == "--call"))
                return McpServer.Run(args, dataDirectory);

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            try
            {
                var store = new CalendarStore(dataDirectory);
                using (store.OpenWindow())
                using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("MonthKeys.Shell.xaml"))
                {
                    var window = (Window)XamlReader.Load(xaml);
                    UseDarkCaption(window);
                    Rect available = SystemParameters.WorkArea;
                    window.MinWidth = Math.Min(window.MinWidth, Math.Max(500, available.Width - 24));
                    window.MinHeight = Math.Min(window.MinHeight, Math.Max(380, available.Height - 24));
                    window.Width = Math.Min(window.Width, available.Width - 36);
                    window.Height = Math.Min(window.Height, available.Height - 32);

                    var calendar = new CalendarWindow(window, store, store.Read());
                    return app.Run(calendar.Window);
                }
            }
            catch (Exception error)
            {
                string reason = error is InvalidOperationException && error.InnerException != null
                    ? error.InnerException.Message
                    : error.Message;
                MessageBox.Show("无法打开日历。现有日程不会被清空。\n\n" + reason + "\n\n日程目录：" + dataDirectory,
                    "日历", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
