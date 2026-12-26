// The window: pick an edition (or a file), pick a drive, write, verify. A port of ui.rs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace OmarchyMediaWriter
{
    class MainWindow : Window
    {
        class PageInfo { public FrameworkElement View; public string Title; public bool CanPop = true; }

        readonly Grid host = new Grid();
        readonly Grid overlay = new Grid { Visibility = Visibility.Collapsed };
        readonly Border toast;
        readonly TextBlock toastText, title;
        readonly Button back, about, maxBtn;
        readonly List<PageInfo> stack = new List<PageInfo>();
        readonly DispatcherTimer toastTimer = new DispatcherTimer(), driveTimer;

        // Home
        readonly StackPanel editionRows = new StackPanel();
        readonly TextBlock listStatus;
        // Write
        readonly PageInfo writePage, macPage, restorePage, progressPage;
        readonly TextBlock imageTitle, imageHint, version, arch, size, source, versionLabel, sourceLabel;
        readonly FrameworkElement archRow;
        readonly CheckBox deleteAfter;
        readonly Button writeBtn, restoreBtn;
        // Mac
        readonly TextBlock macVersion, macSize;
        // Drives, shown on both the write and the restore page
        readonly StackPanel[] driveLists = { new StackPanel(), new StackPanel() };
        List<Drive> drives = new List<Drive>();
        bool drivesLoaded, refreshing, refreshAgain, showHardDisks;
        string selected;
        // Progress
        readonly StackPanel runningView, resultView, steps, resultButtons;
        readonly TextBlock stageText, percent, detail, note, resultIcon, resultTitle, resultBody;
        readonly ColumnDefinition barDone, barRest;
        readonly Border barFill;
        readonly Button cancelBtn;
        readonly List<Tuple<Stage[], TextBlock, TextBlock, StackPanel>> stepRows = new List<Tuple<Stage[], TextBlock, TextBlock, StackPanel>>();

        Edition edition;
        string file;
        Job lastJob;
        Reporter reporter;
        bool running, closing;
        Action overlayCancel;

        // ---------------------------------------------------------------- helpers

        static T Res<T>(T e, DependencyProperty p, string key) where T : FrameworkElement
        {
            e.SetResourceReference(p, key);
            return e;
        }

        static TextBlock Text(string s, double fontSize, string color, bool bold = false)
        {
            var t = new TextBlock { Text = s, FontSize = fontSize, TextWrapping = TextWrapping.Wrap };
            if (bold) t.FontWeight = FontWeights.Bold;
            return Res(t, TextBlock.ForegroundProperty, color);
        }

        static TextBlock Glyph(string g, double fontSize, string color)
        {
            var t = Text(g, fontSize, color);
            t.FontFamily = new FontFamily("Segoe MDL2 Assets");
            t.VerticalAlignment = VerticalAlignment.Center;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            return t;
        }

        static T Centered<T>(T e) where T : FrameworkElement
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            var t = e as TextBlock;
            if (t != null) t.TextAlignment = TextAlignment.Center;
            return e;
        }

        static StackPanel Stack(params UIElement[] children)
        {
            var s = new StackPanel();
            foreach (var c in children) s.Children.Add(c);
            return s;
        }

        static StackPanel Buttons(params UIElement[] children)
        {
            var s = Centered(Stack(children));
            s.Orientation = Orientation.Horizontal;
            s.Margin = new Thickness(0, 24, 0, 6);
            return s;
        }

        Button Pill(string label, string color, Action click)
        {
            var b = new Button { Content = label };
            Res(b, StyleProperty, "Pill");
            if (color != null)
            {
                Res(b, BackgroundProperty, color);
                if (color == "Accent") Res(b, ForegroundProperty, "OnAccent");
                else b.Foreground = Brushes.White;
            }
            b.Click += delegate { click(); };
            return b;
        }

        Button IconButton(string glyph, string name, Action click)
        {
            var b = new Button { Content = glyph, ToolTip = name, VerticalAlignment = VerticalAlignment.Center };
            Res(b, StyleProperty, "Icon");
            AutomationProperties.SetName(b, name);
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            b.Click += delegate { click(); };
            return b;
        }

        static UIElement Badge(string glyph)
        {
            var b = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 13, 0), Child = Glyph(glyph, 20, "Accent") };
            return Res(b, Border.BackgroundProperty, "AccentSoft");
        }

        static DockPanel RowContent(UIElement prefix, string head, string sub, string meta, string suffix)
        {
            var d = new DockPanel();
            if (prefix != null) { DockPanel.SetDock(prefix, Dock.Left); d.Children.Add(prefix); }
            if (suffix != null)
            {
                var g = Glyph(suffix, 13, "Fg");
                g.Margin = new Thickness(10, 0, 2, 0);
                DockPanel.SetDock(g, Dock.Right);
                d.Children.Add(g);
            }
            if (meta != null)
            {
                var m = Text(meta, 14, "Dim");
                m.VerticalAlignment = VerticalAlignment.Center;
                m.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(m, Dock.Right);
                d.Children.Add(m);
            }
            var s = Stack(Text(head, 14.5, "Fg"), Text(sub, 12.5, "Dim"));
            s.VerticalAlignment = VerticalAlignment.Center;
            d.Children.Add(s);
            return d;
        }

        Button Row(UIElement prefix, string head, string sub, string meta, string suffix, Action click)
        {
            var b = new Button { Content = RowContent(prefix, head, sub, meta, suffix) };
            Res(b, StyleProperty, "Row");
            AutomationProperties.SetName(b, head + ", " + sub);
            b.Click += delegate { click(); };
            return b;
        }

        static FrameworkElement Property(string label, out TextBlock labelText, out TextBlock value)
        {
            labelText = Text(label, 12.5, "Dim");
            value = Text("", 14.5, "Fg");
            var s = Stack(labelText, value);
            s.Margin = new Thickness(14, 9, 14, 9);
            return s;
        }

        static FrameworkElement Property(string label, out TextBlock value)
        {
            TextBlock l;
            return Property(label, out l, out value);
        }

        /// <summary>Rounded card with a line between its rows.</summary>
        static Border Card(params UIElement[] rows)
        {
            var s = new StackPanel();
            foreach (var r in rows) AddRow(s, r);
            return CardAround(s);
        }

        static void AddRow(StackPanel s, UIElement r)
        {
            var b = new Border { Child = r, BorderThickness = new Thickness(0, s.Children.Count == 0 ? 0 : 1, 0, 0) };
            // The line belongs to the row, so it goes away with it.
            b.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = r });
            s.Children.Add(Res(b, Border.BorderBrushProperty, "Bg"));
        }

        static Border CardAround(UIElement child)
        {
            var c = new Border { CornerRadius = new CornerRadius(12), Child = child };
            c.SizeChanged += delegate { child.Clip = new RectangleGeometry(new Rect(0, 0, c.ActualWidth, c.ActualHeight), 12, 12); };
            return Res(c, Border.BackgroundProperty, "Card");
        }

        static TextBlock Heading(string s, double top)
        {
            var t = Text(s, 14.5, "Fg", true);
            t.Margin = new Thickness(2, top, 0, 10);
            return t;
        }

        static FrameworkElement Scroll(FrameworkElement content, double width, bool center)
        {
            content.MaxWidth = width;
            content.Margin = new Thickness(24, 12, 24, 24);
            if (center) content.VerticalAlignment = VerticalAlignment.Center;
            return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        }

        static UIElement HeroIcon()
        {
            var line = Res(new Border { Height = 4, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 4, 4) }, Border.BackgroundProperty, "Accent");
            var inner = Res(new Border { CornerRadius = new CornerRadius(4), Child = line }, Border.BackgroundProperty, "Bg");
            var b = new Border { Width = 66, Height = 58, CornerRadius = new CornerRadius(12), Padding = new Thickness(9, 9, 9, 13), Child = inner, Margin = new Thickness(0, 10, 0, 12) };
            return Centered(Res(b, Border.BackgroundProperty, "Accent"));
        }

        // ---------------------------------------------------------------- build

        public MainWindow(string openFile)
        {
            Title = "Omarchy Media Writer";
            Width = 640;
            Height = Math.Min(800, SystemParameters.WorkArea.Height - 20);
            MinWidth = 420;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            UseLayoutRounding = true;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 46, GlassFrameThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0), ResizeBorderThickness = new Thickness(6) });
            Res(this, BackgroundProperty, "Bg");
            try
            {
                using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                    Icon = System.Windows.Media.Imaging.BitmapFrame.Create(s, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            }
            catch (Exception) { }

            // Header
            back = IconButton("\uE72B", "Back", Pop);
            about = IconButton("\uE946", "About", About);
            maxBtn = IconButton("\uE922", "Maximize", delegate { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; });
            title = Centered(Text("", 14, "Fg", true));
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextWrapping = TextWrapping.NoWrap;
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.Margin = new Thickness(8, 0, 0, 0);
            about.FontSize = 16;
            foreach (var b in new[] { maxBtn }) b.FontSize = 10;
            var min = IconButton("\uE921", "Minimize", delegate { WindowState = WindowState.Minimized; });
            var close = IconButton("\uE8BB", "Close", Close);
            min.FontSize = close.FontSize = 10;
            var right = Stack(about, min, maxBtn, close);
            right.Orientation = Orientation.Horizontal;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.Margin = new Thickness(0, 0, 8, 0);
            var header = new Grid { Height = 48 };
            header.Children.Add(title);
            header.Children.Add(back);
            header.Children.Add(right);

            toastText = Text("", 13.5, "Fg");
            toast = new Border { Child = toastText, CornerRadius = new CornerRadius(18), Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(1) };
            Res(Res(toast, Border.BackgroundProperty, "Dialog"), Border.BorderBrushProperty, "Track");
            toastTimer.Tick += delegate { toastTimer.Stop(); toast.Visibility = Visibility.Collapsed; };

            var body = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            body.Children.Add(header);
            body.Children.Add(host);
            var root = new Grid();
            root.Children.Add(body);
            root.Children.Add(toast);
            root.Children.Add(overlay);
            KeyboardNavigation.SetTabNavigation(overlay, KeyboardNavigationMode.Cycle);
            Content = root;
            StateChanged += delegate
            {
                bool max = WindowState == WindowState.Maximized;
                root.Margin = new Thickness(max ? 7 : 0);
                maxBtn.Content = max ? "\uE923" : "\uE922";
            };

            // Home
            var sub = Centered(Text("Pick your hardware, plug in a USB drive and write. The image is downloaded, checked and verified for you.", 14, "Dim"));
            listStatus = Centered(Text("Checking omarchy.org for the latest release…", 12, "Dim"));
            listStatus.Margin = new Thickness(0, 18, 0, 0);
            var home = Stack(
                HeroIcon(),
                Centered(Text("Make an Omarchy USB drive", 25, "Fg", true)),
                sub,
                Heading("Choose your hardware", 24),
                CardAround(editionRows),
                Heading("Other options", 24),
                Card(Row(Badge("\uE838"), "Use an image file", "Write an .iso or .img you already have", null, "\uE76C", PickFile),
                     Row(Badge("\uE777"), "Restore a drive", "Turn a written drive back into plain storage", null, "\uE76C", delegate { Push(restorePage); })),
                listStatus);
            Push(new PageInfo { Title = "Omarchy Media Writer", View = Scroll(home, 520, false) });

            // Write
            imageTitle = Heading("Image", 4);
            imageTitle.Margin = new Thickness(2, 4, 0, 2);
            imageHint = Text("", 12.5, "Dim");
            imageHint.Margin = new Thickness(2, 0, 0, 0);
            var erase = Text("Everything on the drive will be erased.", 12.5, "Dim");
            erase.Margin = new Thickness(2, 0, 0, 10);
            var target = Heading("Target", 24);
            target.Margin = new Thickness(2, 24, 0, 2);
            deleteAfter = new CheckBox { Content = RowContent(null, "Delete the download afterwards", "It is kept in " + Util.DownloadDir() + " otherwise", null, null) };
            Res(deleteAfter, StyleProperty, "Switch");
            AutomationProperties.SetName(deleteAfter, "Delete the download afterwards");
            writeBtn = Pill("Write to Drive", "Accent", ConfirmWrite);
            ToolTipService.SetShowOnDisabled(writeBtn, true);
            var imageCard = Card(Property("Version", out versionLabel, out version), archRow = Property("Architecture", out arch),
                Property("Size", out size), Property("Downloads from", out sourceLabel, out source));
            imageCard.Margin = new Thickness(0, 10, 0, 0);
            writePage = new PageInfo { View = Scroll(Stack(imageTitle, imageHint, imageCard, target, erase, Card(driveLists[0], deleteAfter), Buttons(writeBtn)), 520, false) };

            // Mac
            var link = new Hyperlink(new Run("Read more on omarchy.org"));
            Hyperlinked(link, AppInfo.InstallPage);
            macPage = new PageInfo
            {
                Title = "Apple Silicon",
                View = Status("\uE896", "Omarchy on Apple Silicon",
                    "Apple Silicon Macs don't boot from a USB drive. Instead, the native installer runs on macOS and puts Omarchy right next to it.\n\nWorks on M1, M2, M3 and Neo Macs. Download it here, copy it to your Mac and open it.",
                    Card(Property("Installer version", out macVersion), Property("Size", out macSize)),
                    Buttons(Pill("Download Installer", "Accent", delegate { Start(new Job { Edition = edition }); })),
                    Centered(new TextBlock(link)))
            };

            // Restore
            restoreBtn = Pill("Restore Drive", "Red", ConfirmRestore);
            restorePage = new PageInfo
            {
                Title = "Restore",
                View = Status("\uE777", "Restore a Drive",
                    "A drive with an Omarchy image on it looks small and odd to other computers. Restoring wipes it and gives it one exFAT partition that Linux, macOS and Windows can all use.",
                    Card(driveLists[1]), Buttons(restoreBtn))
            };

            // Progress
            stageText = Centered(Text("", 20, "Fg", true));
            percent = Centered(Text("", 52, "Accent", true));
            detail = Centered(Text("", 13.5, "Dim"));
            note = Centered(Text("", 12.5, "Fg"));
            detail.Margin = note.Margin = new Thickness(0, 10, 0, 0);
            barDone = new ColumnDefinition();
            barRest = new ColumnDefinition();
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(barDone);
            barGrid.ColumnDefinitions.Add(barRest);
            barFill = Res(new Border { CornerRadius = new CornerRadius(5) }, Border.BackgroundProperty, "Accent");
            barGrid.Children.Add(barFill);
            var bar = Res(new Border { Height = 10, CornerRadius = new CornerRadius(5), Child = barGrid, Margin = new Thickness(0, 10, 0, 0) }, Border.BackgroundProperty, "Track");
            steps = Centered(new StackPanel { Margin = new Thickness(0, 28, 0, 0) });
            cancelBtn = Pill("Cancel", null, delegate
            {
                if (reporter == null) return;
                cancelBtn.IsEnabled = false;
                cancelBtn.Content = "Cancelling…";
                var r = reporter;
                Task.Run(() => r.Cancel());
            });
            runningView = Stack(stageText, percent, bar, detail, note, steps, Buttons(cancelBtn));
            resultIcon = Glyph("", 72, "Green");
            resultTitle = Centered(Text("", 25, "Fg", true));
            resultTitle.Margin = new Thickness(0, 18, 0, 8);
            resultBody = Centered(Text("", 14, "Fg"));
            resultButtons = Buttons();
            resultView = Stack(resultIcon, resultTitle, resultBody, resultButtons);
            progressPage = new PageInfo { View = Scroll(Stack(runningView, resultView), 440, true) };

            FillEditions(Editions.Fallback());
            driveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            driveTimer.Tick += delegate { driveTimer.Stop(); RefreshDrives(); };
            ShowDrives();
            SourceInitialized += delegate
            {
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(Hook);
                Paint();
                Theme.Changed += Paint;
            };
            Loaded += delegate
            {
                RefreshDrives();
                Task.Run(delegate
                {
                    bool live;
                    var list = Editions.Fetch(out live);
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        FillEditions(list);
                        listStatus.Text = live ? "Release list from omarchy.org" : "Couldn't reach omarchy.org; showing the release this app shipped with";
                    });
                });
                if (openFile != null) OpenFile(openFile);
            };
            Closing += OnClosingWindow;
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                if (overlay.Visibility == Visibility.Visible) overlayCancel(); else Pop();
                e.Handled = true;
            };
        }

        static FrameworkElement Status(string glyph, string head, string text, params UIElement[] rest)
        {
            var h = Centered(Text(head, 25, "Fg", true));
            h.Margin = new Thickness(0, 14, 0, 8);
            var t = Centered(Text(text, 14, "Fg"));
            t.Margin = new Thickness(0, 0, 0, 24);
            var s = Stack(Glyph(glyph, 64, "Accent"), h, t);
            foreach (var r in rest) s.Children.Add(r);
            return Scroll(s, 440, true);
        }

        static void Hyperlinked(Hyperlink l, string url)
        {
            l.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            l.Click += delegate { try { Process.Start(url); } catch (Exception) { } };
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

        void Paint()
        {
            int on = Theme.Dark ? 1 : 0;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, 4);
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            // WM_DEVICECHANGE comes in bursts; look once it goes quiet.
            if (msg == 0x219) { driveTimer.Stop(); driveTimer.Start(); }
            return IntPtr.Zero;
        }

        // ---------------------------------------------------------------- navigation

        void Push(PageInfo p)
        {
            if (stack.Count > 0 && stack[stack.Count - 1] == p) { ShowTop(false); return; }
            stack.Add(p);
            ShowTop(true);
        }

        void Pop()
        {
            if (stack.Count < 2 || !stack[stack.Count - 1].CanPop) return;
            stack.RemoveAt(stack.Count - 1);
            ShowTop(true);
        }

        void Home()
        {
            stack.RemoveRange(1, stack.Count - 1);
            ShowTop(true);
        }

        void ShowTop(bool animate)
        {
            var p = stack[stack.Count - 1];
            title.Text = p.Title;
            back.Visibility = stack.Count > 1 && p.CanPop ? Visibility.Visible : Visibility.Collapsed;
            about.Visibility = stack.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (!animate) return;
            host.Children.Clear();
            host.Children.Add(p.View);
            p.View.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        void Toast(string s, int secs)
        {
            toastText.Text = s;
            toast.Visibility = Visibility.Visible;
            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromSeconds(secs);
            toastTimer.Start();
        }

        // ---------------------------------------------------------------- image

        void FillEditions(List<Edition> list)
        {
            editionRows.Children.Clear();
            foreach (var x in list)
            {
                var e = x;
                AddRow(editionRows, Row(Badge(e.Glyph), e.Name, e.Summary, e.Size == null ? e.Version : e.Version + " · " + Util.HumanSize(e.Size.Value), "\uE76C", delegate { OpenEdition(e); }));
            }
        }

        static string SizeText(long? s) { return s == null ? "Unknown" : Util.HumanSize(s.Value); }

        void OpenEdition(Edition e)
        {
            edition = e;
            file = null;
            if (e.MacInstaller)
            {
                macVersion.Text = e.Version;
                macSize.Text = SizeText(e.Size);
                Push(macPage);
                return;
            }
            writePage.Title = "Omarchy for " + e.Name;
            imageTitle.Text = "Omarchy " + e.Version;
            imageHint.Text = e.Hardware;
            imageHint.Visibility = archRow.Visibility = deleteAfter.Visibility = Visibility.Visible;
            versionLabel.Text = "Version";
            version.Text = e.Version;
            arch.Text = e.Arch;
            size.Text = SizeText(e.Size);
            string cached = Path.Combine(Util.DownloadDir(), e.FileName);
            bool have = File.Exists(cached);
            sourceLabel.Text = have ? "Already downloaded" : "Downloads from";
            source.Text = have ? cached : e.Url;
            UpdateButtons();
            Push(writePage);
        }

        void OpenFile(string path)
        {
            edition = null;
            file = path;
            writePage.Title = "Write an Image File";
            imageTitle.Text = "Image";
            imageHint.Visibility = archRow.Visibility = deleteAfter.Visibility = Visibility.Collapsed;
            versionLabel.Text = "File";
            version.Text = Path.GetFileName(path);
            size.Text = SizeText(ImageSize());
            sourceLabel.Text = "Location";
            source.Text = Path.GetDirectoryName(path);
            UpdateButtons();
            Push(writePage);
        }

        long? ImageSize()
        {
            if (edition != null) return edition.Size;
            try { return new FileInfo(file).Length; } catch (Exception) { return null; }
        }

        void PickFile()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose an Image", Filter = "Disk images (.iso, .img, .raw)|*.iso;*.img;*.raw", InitialDirectory = Util.DownloadDir() };
            if (d.ShowDialog(this) == true) OpenFile(d.FileName);
        }

        // ---------------------------------------------------------------- drives

        void RefreshDrives()
        {
            if (refreshing) { refreshAgain = true; return; }
            refreshing = true;
            Task.Run(delegate
            {
                List<Drive> list = null;
                string error = null;
                try { list = Drives.List(); } catch (Exception x) { error = x.Message; }
                Dispatcher.BeginInvoke((Action)delegate
                {
                    refreshing = false;
                    if (list != null) GotDrives(list);
                    else Toast("Couldn't list drives: " + error, 6);
                    if (refreshAgain) { refreshAgain = false; RefreshDrives(); }
                });
            });
        }

        void GotDrives(List<Drive> list)
        {
            var added = list.FirstOrDefault(d => d.Removable && !drives.Any(o => o.Key == d.Key));
            drives = list;
            if (added != null && drivesLoaded && !running) Toast(added.Title + " plugged in", 3);
            drivesLoaded = true;
            ShowDrives();
        }

        Drive SelectedDrive { get { return drives.FirstOrDefault(d => d.Key == selected && (d.Removable || showHardDisks)); } }

        void ShowDrives()
        {
            var shown = drives.Where(d => d.Removable || showHardDisks).ToList();
            // Choose for the user only when there is nothing to mix up.
            if (SelectedDrive == null) selected = shown.Count == 1 && shown[0].Removable ? shown[0].Key : null;
            int hidden = drives.Count(d => !d.Removable);
            foreach (var panel in driveLists)
            {
                panel.Children.Clear();
                foreach (var x in shown)
                {
                    var d = x;
                    bool on = d.Key == selected;
                    var g = Glyph(on ? "\uECCB" : "\uECCA", 18, on ? "Accent" : "Dim");
                    g.Margin = new Thickness(2, 0, 14, 0);
                    var row = Row(g, d.Title, d.Where + (d.Removable ? "" : "  ·  External hard disk"), null, null, delegate { selected = d.Key; ShowDrives(); });
                    AutomationProperties.SetItemStatus(row, on ? "Selected" : "Not selected");
                    AddRow(panel, row);
                }
                if (shown.Count == 0)
                {
                    var g = Glyph("\uE88E", 20, "Dim");
                    g.Margin = new Thickness(2, 0, 14, 0);
                    var c = RowContent(g, "No USB drive found", "Plug one in; it shows up here on its own.", null, null);
                    c.Margin = new Thickness(14, 10, 14, 10);
                    AddRow(panel, c);
                }
                if (hidden > 0)
                {
                    var c = new CheckBox { IsChecked = showHardDisks, Content = RowContent(null, "Show external hard disks", hidden + (hidden == 1 ? " is" : " are") + " connected. Hidden so a backup disk isn't erased by mistake.", null, null) };
                    Res(c, StyleProperty, "Switch");
                    AutomationProperties.SetName(c, "Show external hard disks");
                    c.Click += delegate { showHardDisks = c.IsChecked == true; ShowDrives(); };
                    AddRow(panel, c);
                }
            }
            UpdateButtons();
        }

        void UpdateButtons()
        {
            var d = SelectedDrive;
            long? s = edition == null && file == null ? null : ImageSize();
            bool fits = d != null && (s == null || s.Value <= d.Size);
            writeBtn.IsEnabled = fits;
            writeBtn.ToolTip = fits ? null : d != null ? "The image doesn't fit on this drive" : drives.Any(x => x.Removable || showHardDisks) ? "Choose a drive first" : "Plug in a USB drive first";
            restoreBtn.IsEnabled = d != null;
        }

        // ---------------------------------------------------------------- dialogs

        void Dialog(string head, UIElement body, string no, string yes, string color, Action then)
        {
            Action close = delegate { overlay.Visibility = Visibility.Collapsed; overlay.Children.Clear(); };
            overlayCancel = close;
            var h = Centered(Text(head, 19, "Fg", true));
            h.Margin = new Thickness(0, 0, 0, 10);
            var cancel = Pill(no, null, close);
            Res(cancel, BackgroundProperty, "Track");
            var buttons = Buttons(cancel);
            if (yes != null) buttons.Children.Add(Pill(yes, color, delegate { close(); then(); }));
            var box = Res(new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(26, 24, 26, 18), MaxWidth = 430, Margin = new Thickness(24), Child = Stack(h, body, buttons), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }, Border.BackgroundProperty, "Dialog");
            overlay.Children.Clear();
            overlay.Children.Add(new Border { Background = Brushes.Black, Opacity = 0.55 });
            overlay.Children.Add(box);
            overlay.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke((Action)delegate { cancel.Focus(); }, DispatcherPriority.Input);
        }

        void About()
        {
            var t = Centered(Text("", 13.5, "Fg"));
            t.Inlines.Clear();
            t.Inlines.Add("Version " + AppInfo.Version + "\n\nWrite Omarchy to a USB drive. An unofficial Windows port of Omarchy Media Writer by TheLinuxITGuy, under the MIT license.\n\nWindows port by ");
            var me = new Hyperlink(new Run("the-curious"));
            Hyperlinked(me, AppInfo.Author);
            t.Inlines.Add(me);
            t.Inlines.Add("\n\n");
            var a = new Hyperlink(new Run("Original project"));
            var b = new Hyperlink(new Run("Omarchy"));
            Hyperlinked(a, AppInfo.Upstream);
            Hyperlinked(b, AppInfo.Site);
            t.Inlines.Add(a);
            t.Inlines.Add("     ");
            t.Inlines.Add(b);
            Dialog("Omarchy Media Writer", t, "Close", null, null, null);
        }

        void ConfirmWrite()
        {
            var d = SelectedDrive;
            if (d == null) return;
            var job = new Job { Edition = edition, File = file, Target = d, DeleteAfter = edition != null && deleteAfter.IsChecked == true };
            if (d.Holds(file ?? Util.DownloadDir()))
            {
                Dialog("Choose another drive", Centered(Text("The image is stored on this drive, so it can't be erased first.", 14, "Fg")), "OK", null, null, null);
                return;
            }
            Confirm("Erase this drive?", "Everything on " + d.Title + ", " + d.Where + ", will be erased and replaced with the image. This can't be undone.", d, "Erase and Write", job);
        }

        void ConfirmRestore()
        {
            var d = SelectedDrive;
            if (d == null) return;
            Confirm("Restore this drive?", "Everything on " + d.Title + ", " + d.Where + ", will be erased. This can't be undone.", d, "Erase and Restore", new Job { Restore = true, Target = d });
        }

        void Confirm(string head, string text, Drive d, string yes, Job job)
        {
            var body = Stack(Centered(Text(text, 14, "Fg")));
            if (!d.Removable)
            {
                var w = Centered(Text("This is an external hard disk, not a USB stick. Make sure it holds nothing you need.", 14, "Red", true));
                w.Margin = new Thickness(0, 12, 0, 0);
                body.Children.Add(w);
            }
            Dialog(head, body, "Cancel", yes, "Red", delegate { Start(job); });
        }

        void OnClosingWindow(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!running || closing) return;
            e.Cancel = true;
            bool drive = lastJob.Target != null;
            Dialog("Stop and quit?", Centered(Text(drive
                ? "If a drive is being written, quitting now leaves it unusable until it is written again or restored."
                : "The download can be resumed later.", 14, "Fg")), "Keep Going", "Stop and Quit", "Red", delegate
            {
                closing = true;
                var r = reporter;
                // The helper also stops when the pipe closes with this process.
                if (r != null) Task.Run(() => r.Cancel());
                Close();
            });
        }

        // ---------------------------------------------------------------- running a job

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);

        void SetSteps(Job j)
        {
            var list = new List<Tuple<string, Stage[]>>();
            if (j.Restore) list.Add(Tuple.Create("Restore the drive", new[] { Stage.Restore }));
            else
            {
                if (j.Edition != null) list.Add(Tuple.Create("Download", new[] { Stage.Download }));
                if (j.Target != null)
                {
                    if (j.Edition != null) list.Add(Tuple.Create("Check the download", new[] { Stage.CheckDownload }));
                    list.Add(Tuple.Create("Write to the drive", new[] { Stage.Prepare, Stage.Write }));
                    list.Add(Tuple.Create("Verify the drive", new[] { Stage.Verify }));
                }
            }
            steps.Children.Clear();
            stepRows.Clear();
            foreach (var s in list)
            {
                var icon = Glyph("\uEA3A", 14, "Fg");
                icon.Width = 26;
                var label = Text(s.Item1, 14.5, "Fg");
                var row = Stack(icon, label);
                row.Orientation = Orientation.Horizontal;
                row.Margin = new Thickness(0, 4, 0, 4);
                row.Opacity = 0.45;
                steps.Children.Add(row);
                stepRows.Add(Tuple.Create(s.Item2, icon, label, row));
            }
        }

        void Bar(double f)
        {
            barFill.BeginAnimation(OpacityProperty, null);
            f = Math.Max(0, Math.Min(1, f));
            barDone.Width = new GridLength(f, GridUnitType.Star);
            barRest.Width = new GridLength(1 - f, GridUnitType.Star);
        }

        void Pulse()
        {
            if (barRest.Width.Value == 0 && barFill.HasAnimatedProperties) return;
            Bar(1);
            barFill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 0.8, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }

        void Start(Job job)
        {
            lastJob = job;
            running = true;
            SetSteps(job);
            runningView.Visibility = Visibility.Visible;
            resultView.Visibility = Visibility.Collapsed;
            stageText.Text = "Starting…";
            percent.Text = "0%";
            Bar(0);
            detail.Text = note.Text = "";
            cancelBtn.Content = "Cancel";
            cancelBtn.IsEnabled = true;
            cancelBtn.Visibility = job.Restore ? Visibility.Collapsed : Visibility.Visible;
            progressPage.Title = job.Restore ? "Restoring" : job.Target == null ? "Downloading" : "Writing";
            progressPage.CanPop = false;
            Push(progressPage);

            var rep = reporter = new Reporter();
            rep.OnStage = s => Dispatcher.BeginInvoke((Action)delegate { OnStage(s); });
            rep.OnNote = s => Dispatcher.BeginInvoke((Action)delegate { note.Text = s; });
            rep.OnProgress = (d, t, r) => Dispatcher.BeginInvoke((Action)delegate { OnProgress(d, t, r); });
            // Keep the computer awake until the job ends.
            SetThreadExecutionState(0x80000001);
            Task.Run(delegate
            {
                string path = null, error = null;
                bool cancelled = false;
                try { path = job.Run(rep); }
                catch (OperationCanceledException) { cancelled = true; }
                catch (Exception x) { error = x.Message; }
                Dispatcher.BeginInvoke((Action)delegate { Finish(job, path, cancelled, error); });
            });
        }

        void OnStage(Stage s)
        {
            bool wait = s == Stage.Prepare || s == Stage.Restore;
            stageText.Text = s == Stage.Download ? "Downloading" : s == Stage.CheckDownload ? "Checking the download" : s == Stage.Prepare ? "Preparing the drive"
                : s == Stage.Write ? "Writing" : s == Stage.Verify ? "Verifying the drive" : "Restoring the drive";
            percent.Text = wait ? "…" : "0%";
            detail.Text = "";
            note.Text = "";
            if (wait) Pulse(); else Bar(0);
            int active = stepRows.FindIndex(r => r.Item1.Contains(s));
            for (int i = 0; active >= 0 && i < stepRows.Count; i++)
            {
                var r = stepRows[i];
                r.Item2.Text = i < active ? "\uE73E" : i == active ? "\uE76C" : "\uEA3A";
                Res(r.Item2, TextBlock.ForegroundProperty, i < active ? "Green" : "Fg");
                r.Item3.FontWeight = i == active ? FontWeights.Bold : FontWeights.Normal;
                r.Item4.Opacity = i > active ? 0.45 : 1;
            }
        }

        void OnProgress(long done, long total, double rate)
        {
            if (total <= 0) { Pulse(); percent.Text = "…"; detail.Text = Util.HumanSize(done); return; }
            double f = (double)done / total;
            Bar(f);
            percent.Text = Math.Floor(f * 100) + "%";
            string d = Util.HumanSize(done) + " of " + Util.HumanSize(total);
            if (rate > 1)
            {
                d += "  ·  " + Util.HumanSize((long)rate) + "/s";
                if (done < total) d += "  ·  " + Util.HumanDuration((total - done) / rate) + " left";
            }
            detail.Text = d;
        }

        void Finish(Job job, string path, bool cancelled, string error)
        {
            running = false;
            reporter = null;
            SetThreadExecutionState(0x80000000);
            Bar(0);
            progressPage.CanPop = true;
            RefreshDrives();
            if (cancelled)
            {
                Pop();
                Toast(job.Target != null ? "Cancelled. If writing had started, the drive is incomplete; write or restore it again."
                    : "Cancelled. Start again to resume the download.", 6);
                return;
            }
            resultButtons.Children.Clear();
            string glyph = "\uE73E", head, text;
            if (error != null)
            {
                glyph = "\uE7BA";
                head = "That didn't work";
                text = error;
                resultButtons.Children.Add(Pill("Back", null, Pop));
                resultButtons.Children.Add(Pill("Try Again", "Accent", delegate { Start(job); }));
            }
            else if (job.Restore)
            {
                head = "Drive restored";
                text = job.Target.Title + " is empty again, with one partition named OMARCHY.";
                resultButtons.Children.Add(Pill("Done", "Accent", Home));
            }
            else if (job.Target == null)
            {
                glyph = "\uE896";
                head = "Installer downloaded";
                text = "Saved to " + path + ".\nCopy it to your Mac, open it and follow the steps.";
                resultButtons.Children.Add(Pill("Show in Folder", null, delegate { Process.Start("explorer.exe", "/select,\"" + path + "\""); }));
                resultButtons.Children.Add(Pill("Done", "Accent", Home));
            }
            else
            {
                head = job.Edition != null ? "Your Omarchy drive is ready" : "Your drive is ready";
                text = job.Target.Title + " was written and verified. Remove it, plug it into the computer you want " + (job.Edition != null ? "Omarchy" : "it")
                    + " on and boot from USB.\n\nIf Windows offers to format the drive, choose Cancel: it just can't read what is on it.";
                resultButtons.Children.Add(Pill("Write Another", null, Home));
                resultButtons.Children.Add(Pill("Quit", "Accent", Close));
            }
            progressPage.Title = error == null ? "Done" : "Error";
            resultIcon.Text = glyph;
            Res(resultIcon, TextBlock.ForegroundProperty, error == null ? "Green" : "Red");
            resultTitle.Text = head;
            resultBody.Text = text;
            runningView.Visibility = Visibility.Collapsed;
            resultView.Visibility = Visibility.Visible;
            ShowTop(false);
        }
    }
}
