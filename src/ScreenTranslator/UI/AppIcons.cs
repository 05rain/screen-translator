using System.Drawing;
using System.Windows.Forms;

namespace ScreenTranslator
{
    internal static class AppIcons
    {
        public static Icon App { get; } = Load("app.ico", SystemInformation.IconSize);
        public static Icon Tray { get; } = Load("app.ico", SystemInformation.SmallIconSize);
        public static Icon TrayActive { get; } = Load("app-active.ico", SystemInformation.SmallIconSize);

        private static Icon Load(string name, Size size)
        {
            using (var stream = typeof(AppIcons).Assembly.GetManifestResourceStream("ScreenTranslator.Assets." + name))
                return stream == null ? SystemIcons.Application : new Icon(stream, size);
        }
    }
}
