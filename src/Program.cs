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
[assembly: AssemblyVersion("0.2.1.0")]
[assembly: AssemblyFileVersion("0.2.1.0")]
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
    /// Omarchy's own themes. The choice is kept in %APPDATA%\omarchy-media-writer\theme.txt,
    /// and a colors.toml in the same folder shows up as one more theme.
    /// </summary>
    static class Theme
    {
        public const string Custom = "colors.toml", Default = "tokyo-night";
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "omarchy-media-writer");
        static readonly Dictionary<string, Dictionary<string, string>> builtIn = Load();
        static Application app;
        static string applied;
        public static string Current { get; private set; }
        public static bool Dark { get; private set; }
        public static event Action Changed = delegate { };

        static Dictionary<string, Dictionary<string, string>> Load()
        {
            var all = new Dictionary<string, Dictionary<string, string>>();
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Themes.txt"))
            using (var r = new StreamReader(s))
            {
                string[] keys = { "mode", "accent", "background", "foreground", "red", "green" };
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line == "" || line[0] == '#') continue;
                    var p = line.Split(' ');
                    all[p[0]] = keys.Select((k, i) => new { k, v = p[i + 1] }).ToDictionary(x => x.k, x => x.v);
                }
            }
            return all;
        }

        static string CustomText()
        {
            try { return File.ReadAllText(Path.Combine(Dir, Custom)); } catch (Exception) { return null; }
        }

        public static List<string> Names()
        {
            var n = builtIn.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (CustomText() != null) n.Insert(0, Custom);
            return n;
        }

        public static string Title(string name)
        {
            return name == Custom ? "Your colors.toml" : string.Join(" ", name.Split('-').Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        }

        public static Color[] Swatch(string name)
        {
            var c = Colors(name);
            return new[] { "background", "foreground", "accent", "green", "red" }.Select(k => Parse(c[k])).ToArray();
        }

        public static void Install(Application a)
        {
            app = a;
            string name = null;
            try { name = File.ReadAllText(Path.Combine(Dir, "theme.txt")).Trim(); } catch (Exception) { }
            if (name == null || !Names().Contains(name)) name = CustomText() != null ? Custom : Default;
            Apply(name);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += delegate { if (Current == Custom) Apply(Custom); };
            t.Start();
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(Path.Combine(Dir, "theme.txt"), Current);
            }
            catch (Exception) { }
        }

        static Color Parse(string s) { return (Color)ColorConverter.ConvertFromString(s); }

        /// <summary>The colors of a theme. What a colors.toml leaves out comes from the default theme.</summary>
        static Dictionary<string, string> Colors(string name)
        {
            if (name != Custom) return builtIn[name];
            var c = new Dictionary<string, string>(builtIn[Default]);
            bool accent = false;
            foreach (Match m in Regex.Matches(CustomText() ?? "", "^\\s*(\\w+)\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.Multiline))
            {
                string k = m.Groups[1].Value, v = m.Groups[2].Value;
                if (k != "mode" && !Regex.IsMatch(v, "^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")) continue;
                if (k == "accent") accent = true;
                if (k == "blue" && !accent) c["accent"] = v;
                c[k] = v;
            }
            return c;
        }

        public static void Apply(string name)
        {
            var c = Colors(name);
            string state = string.Join(" ", c.Values);
            Current = name;
            if (state == applied) return;
            applied = state;
            Dark = c["mode"] != "light";
            Color bg = Parse(c["background"]), fg = Parse(c["foreground"]);
            Set("Bg", bg);
            Set("Fg", fg);
            Set("Dim", Mix(fg, bg, 0.3));
            Set("Card", Mix(bg, fg, 0.04));
            Set("Track", Mix(bg, fg, 0.25));
            Set("Accent", Parse(c["accent"]));
            Set("Red", Parse(c["red"]));
            Set("Green", Parse(c["green"]));
            Changed();
        }

        static void Set(string key, Color c)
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
