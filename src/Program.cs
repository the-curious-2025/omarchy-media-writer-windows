// Entry point, command line and theme.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Omarchy Media Writer")]
[assembly: AssemblyProduct("Omarchy Media Writer for Windows")]
[assembly: AssemblyCompany("the-curious")]
[assembly: AssemblyCopyright("Windows port by the-curious, https://github.com/the-curious-2025")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace OmarchyMediaWriter
{
    static class Program
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            System.Net.ServicePointManager.DefaultConnectionLimit = 16;
            string first = args.Length > 0 ? args[0] : null;
            if (first == "--helper" && args.Length == 8) return HelperServer.Serve(args);
            if (first != null && !File.Exists(first)) return CommandLine(first);

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Styles.xaml"))
                app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
            Theme.Install(app);
            return app.Run(new MainWindow(first == null ? null : Path.GetFullPath(first)));
        }

        static int CommandLine(string arg)
        {
            AttachConsole(-1);
            switch (arg)
            {
                case "--version":
                    Console.WriteLine("omarchy-media-writer " + AppInfo.Version);
                    return 0;
                case "--list-drives":
                    var drives = Drives.List();
                    if (drives.Count == 0) Console.WriteLine("No USB drives found.");
                    foreach (var d in drives)
                        Console.WriteLine("{0,-8} {1,9}  {2}{3}", "Disk " + d.Number, Util.HumanSize(d.Size), d.Label,
                            d.Removable ? "" : "  [external hard disk, hidden by default]");
                    return 0;
                case "--list-editions":
                    bool live;
                    var list = Editions.Fetch(out live);
                    Console.WriteLine("source: " + (live ? "omarchy.org" : "built-in fallback"));
                    foreach (var e in list)
                        Console.WriteLine("{0,-11} {1,-8} {2,8}  {3}", e.Id, e.Version, e.Size == null ? "?" : Util.HumanSize(e.Size.Value), e.Url);
                    return 0;
                case "--help":
                case "-h":
                    Console.WriteLine("Usage: OmarchyMediaWriter [IMAGE.iso | --list-drives | --list-editions | --version]\n\n" +
                        "With no option, opens the window. Given an image file, opens it ready to write.\n" +
                        "Set OMW_INCLUDE_VHD=1 to also offer mounted virtual disks (for testing without a USB drive).");
                    return 0;
                default:
                    Console.Error.WriteLine("omarchy-media-writer: " + arg + " is not a file (try --help)");
                    return 1;
            }
        }
    }

    /// <summary>
    /// Follows the light or dark setting of Windows. An Omarchy colors.toml in
    /// %APPDATA%\omarchy-media-writer takes over if there is one.
    /// </summary>
    static class Theme
    {
        static string last;
        public static bool Dark { get; private set; }
        public static event Action Changed = delegate { };

        public static void Install(Application app)
        {
            Apply(app);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += delegate { Apply(app); };
            t.Start();
        }

        static void Apply(Application app)
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            bool dark = v is int && (int)v == 0;
            string text = "";
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "omarchy-media-writer", "colors.toml");
                if (File.Exists(f)) text = File.ReadAllText(f);
            }
            catch (IOException) { }
            if (last == dark + text) return;
            last = dark + text;

            var c = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(text, "^\\s*(\\w+)\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.Multiline))
                c[m.Groups[1].Value] = m.Groups[2].Value;
            if (c.ContainsKey("mode")) dark = c["mode"] != "light";
            Dark = dark;

            Func<string, string, Color> get = (key, def) =>
                (Color)ColorConverter.ConvertFromString(c.ContainsKey(key) && Regex.IsMatch(c[key], "^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$") ? c[key] : def);
            Color bg = get("background", dark ? "#121212" : "#FAFAFA"), fg = get("foreground", dark ? "#CFCFCF" : "#2B2B2B");
            Color accent = get(c.ContainsKey("accent") ? "accent" : "blue", dark ? "#E68E0D" : "#B86200");
            Color card = get("lighter_background", dark ? "#1E1E1E" : "#FFFFFF"), red = get("red", dark ? "#E5484D" : "#C62828");
            Set(app, "Bg", bg);
            Set(app, "Fg", fg);
            Set(app, "Dim", Mix(fg, bg, dark ? 0.42 : 0.32));
            Set(app, "Card", card);
            Set(app, "Dialog", Mix(card, fg, dark ? 0.06 : 0));
            Set(app, "Line", Mix(bg, fg, 0.10));
            Set(app, "Track", Mix(bg, fg, 0.22));
            Set(app, "Accent", accent);
            Set(app, "AccentSoft", Mix(card, accent, 0.18));
            Set(app, "OnAccent", get("background", dark ? "#121212" : "#FFFFFF"));
            Set(app, "Red", red);
            Set(app, "Green", get("green", dark ? "#6FDD9B" : "#1E8449"));
            Changed();
        }

        static void Set(Application app, string key, Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            app.Resources[key] = b;
        }

        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
    }
}
