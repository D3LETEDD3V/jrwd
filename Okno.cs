using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MinecraftJvm
{
    public class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Changed(string name) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(name)); }
    }

    public class GameItem : Observable
    {
        public McProcess P { get; private set; }
        public string Name { get { return P.DisplayName; } }
        public bool Red { get { return P.Count(2) > 0; } }
        public string Sub
        {
            get
            {
                if (Red) return "⚠ Podejrzane argumenty: " + P.Count(2);
                if (!P.Readable) return "Potrzebne uprawnienia";
                return "Start " + P.Started.ToString("HH:mm") + ", PID " + P.Pid;
            }
        }
        public GameItem(McProcess p) { P = p; }
        public void Update(McProcess p) { P = p; Changed("Name"); Changed("Sub"); Changed("Red"); }
    }

    public class ArgItem : Observable
    {
        readonly JvmArg a;
        bool expanded;
        string copyLabel = "Kopiuj";
        public ArgItem(JvmArg a) { this.a = a; }
        public int Level { get { return a.Level; } }
        public string Desc { get { string d = Describe.Text(a); return d == "" ? Describe.Category(a) : d; } }
        public string Text { get { return expanded ? a.Text + "\n" + a.Value.Replace(";", "\n") : Describe.Short(a); } }
        public string Quoted { get { return a.Quoted; } }
        public bool CanExpand { get { return Describe.Short(a) != a.Full; } }
        public string MoreLabel { get { return expanded ? "Zwiń" : "Pokaż pliki"; } }
        public string CopyLabel { get { return copyLabel; } set { copyLabel = value; Changed("CopyLabel"); } }
        public void Toggle() { expanded = !expanded; Changed("Text"); Changed("MoreLabel"); }
        public bool Matches(string q) { return (a.Full + " " + Desc).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; }
    }

    public class MainWindow : Window
    {
        public const string SponsorUrl = "https://niestabilnylauncher.pl";

        readonly FrameworkElement root;
        readonly ObservableCollection<GameItem> games = new ObservableCollection<GameItem>();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        readonly ListBox list;
        readonly CheckBox all;
        readonly TextBox search;
        readonly ScrollViewer scroll;
        readonly ItemsControl args;
        readonly Button copyAll;
        readonly Grid details;
        string shownId, shownKey;
        bool scanning, scanned, updating;

        T Get<T>(string name) where T : class { return (T)root.FindName(name); }
        void SetText(string name, string text) { Get<TextBlock>(name).Text = text; }

        public MainWindow()
        {
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Okno.xaml")) root = (FrameworkElement)XamlReader.Load(s);
            Content = root;
            Title = "Minecraft JVM";
            Width = 1180; Height = 780; MinWidth = 960; MinHeight = 560;
            Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2C, 0x31));
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            list = Get<ListBox>("Games"); all = Get<CheckBox>("All"); search = Get<TextBox>("Search");
            scroll = Get<ScrollViewer>("Scroll"); args = Get<ItemsControl>("Args"); copyAll = Get<Button>("CopyAll"); details = Get<Grid>("Details");
            list.ItemsSource = games;

            list.SelectionChanged += delegate { if (!updating) ShowSelected(); };
            all.Click += delegate { Rescan(); };
            search.TextChanged += delegate
            {
                Get<TextBlock>("Hint").Visibility = search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
                FillArgs();
            };
            args.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(ArgClick));
            copyAll.Click += delegate
            {
                McProcess p = Selected;
                if (p == null) return;
                bool ok = Copy(string.Join(" ", p.Cmd.Jvm.Select(a => a.Quoted)));
                copyAll.Content = ok ? "Skopiowano" : "Schowek zajęty";
                Later(delegate { copyAll.Content = "Kopiuj wszystkie"; });
            };
            Get<Button>("Sponsor").Click += delegate { OpenSponsor(); };
            Get<Button>("Admin").Click += delegate { RestartAsAdmin(); };
            scroll.PreviewMouseWheel += SmoothWheel;

            SourceInitialized += delegate { Native.DarkTitle(new WindowInteropHelper(this).Handle); };
            Loaded += delegate { Rescan(); timer.Start(); };
            Closed += delegate { timer.Stop(); CompositionTarget.Rendering -= ScrollFrame; };
            timer.Tick += delegate { Rescan(); };
        }

        McProcess Selected { get { var g = list.SelectedItem as GameItem; return g == null ? null : g.P; } }

        static void OpenSponsor()
        {
            try { Process.Start(new ProcessStartInfo(SponsorUrl) { UseShellExecute = true }); }
            catch (Exception) { MessageBox.Show("Nie udało się otworzyć przeglądarki. Wejdź ręcznie na " + SponsorUrl, "Minecraft JVM"); }
        }

        void RestartAsAdmin()
        {
            try
            {
                Process.Start(new ProcessStartInfo(typeof(MainWindow).Assembly.Location) { UseShellExecute = true, Verb = "runas" });
                Close();
            }
            catch (Win32Exception) { /* użytkownik kliknął "Nie" */ }
        }

        static bool Copy(string text)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch (ExternalException) { return false; }
        }

        static void Later(Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += delegate { t.Stop(); a(); };
            t.Start();
        }

        void ArgClick(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button;
            var item = b == null ? null : b.DataContext as ArgItem;
            if (item == null) return;
            if ((string)b.Tag == "more") { item.Toggle(); return; }
            item.CopyLabel = Copy(item.Quoted) ? "Skopiowano" : "Schowek zajęty";
            Later(delegate { item.CopyLabel = "Kopiuj"; });
        }

        // ---- płynne przewijanie kółkiem ----
        double target;
        bool rolling;
        TimeSpan lastFrame;

        void SmoothWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            e.Handled = true;
            if (!SystemParameters.ClientAreaAnimation) { scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta); return; }
            target = Math.Max(0, Math.Min(scroll.ScrollableHeight, (rolling ? target : scroll.VerticalOffset) - e.Delta));
            if (rolling) return;
            rolling = true; lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += ScrollFrame;
        }

        void StopRolling() { rolling = false; CompositionTarget.Rendering -= ScrollFrame; }

        void ScrollFrame(object sender, EventArgs e)
        {
            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
            double dt = lastFrame == TimeSpan.Zero ? 0.016 : (now - lastFrame).TotalSeconds;
            lastFrame = now;
            double left = target - scroll.VerticalOffset;
            bool dragging = System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed;
            if (dragging || Math.Abs(left) < 0.5) { if (!dragging) scroll.ScrollToVerticalOffset(target); StopRolling(); return; }
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + left * (1 - Math.Exp(-14 * dt)));
        }

        // ---- dane ----
        void Rescan()
        {
            if (scanning) return;
            scanning = true;
            bool a = all.IsChecked == true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<McProcess> r = null; string err = null;
                try { r = Scanner.Scan(a); } catch (Exception ex) { err = ex.Message; }
                Dispatcher.BeginInvoke((Action)delegate
                {
                    scanning = false;
                    if (err != null) SetText("Status", "Błąd odczytu: " + err); else UpdateList(r);
                    if (a != (all.IsChecked == true)) Rescan();
                });
            });
        }

        void UpdateList(List<McProcess> procs)
        {
            scanned = true;
            McProcess cur = Selected;
            updating = true;
            if (procs.Select(p => p.Id).SequenceEqual(games.Select(g => g.P.Id)))
                for (int i = 0; i < procs.Count; i++) games[i].Update(procs[i]);
            else
            {
                games.Clear();
                foreach (McProcess p in procs) games.Add(new GameItem(p));
                int i = cur == null ? -1 : procs.FindIndex(p => p.Id == cur.Id);
                list.SelectedIndex = procs.Count == 0 ? -1 : Math.Max(i, 0);
            }
            updating = false;
            SetText("Status", "Odświeżono " + DateTime.Now.ToString("HH:mm:ss"));
            ShowSelected();
        }

        void ShowSelected()
        {
            McProcess p = Selected;
            bool ok = p != null && p.Readable;
            details.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("Empty").Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            if (!ok)
            {
                shownId = shownKey = null;
                if (!scanned) return;
                SetText("EmptyTitle", p == null ? "Włącz Minecrafta" : "Windows blokuje odczyt tej gry");
                SetText("EmptyText", p == null ? "Gra pojawi się tu sama po kilku sekundach." : "Gra działa z wyższymi uprawnieniami niż ten program.");
                Get<Button>("Admin").Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
                return;
            }
            SetText("TMax", Memory(p.Cmd.Option("-Xmx")));
            SetText("TRam", p.Ram >= 1073741824 ? (p.Ram / 1073741824.0).ToString("0.0") + " GB" : p.Ram / 1048576 + " MB");
            SetText("TJava", p.JavaVersion == "" ? "?" : p.JavaVersion);
            SetText("TLauncher", p.Launcher);
            Get<Border>("JavaTile").ToolTip = p.ExePath;
            Get<Border>("LauncherTile").ToolTip = p.Launcher;

            string key = p.Id + "|" + string.Join("|", p.Extra.Select(a => a.Full));
            if (key == shownKey) return;
            bool other = shownId != p.Id;
            shownKey = key; shownId = p.Id;
            ShowVerdict(p);
            FillArgs();
            if (!other) return;
            StopRolling();
            scroll.ScrollToTop();
            if (!SystemParameters.ClientAreaAnimation) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(220);
            details.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
            details.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, time) { EasingFunction = ease });
        }

        static string Memory(string v)
        {
            if (v == null) return "Domyślny";
            Match m = Regex.Match(v, @"^(\d+)([kKmMgG]?)$");
            if (!m.Success) return v;
            double mb = double.Parse(m.Groups[1].Value);
            switch (m.Groups[2].Value.ToLowerInvariant())
            {
                case "g": mb *= 1024; break;
                case "k": mb /= 1024; break;
                case "": mb /= 1048576; break;
            }
            return mb >= 1024 ? (mb / 1024).ToString("0.##") + " GB" : mb.ToString("0") + " MB";
        }

        void ShowVerdict(McProcess p)
        {
            int red = p.Count(2), orange = p.Count(1);
            JvmArg first = p.Rows.FirstOrDefault();
            Get<Border>("Verdict").Background = new SolidColorBrush(red > 0 ? Color.FromRgb(0xC4, 0x2B, 0x2B) : orange > 0 ? Color.FromRgb(0x9A, 0x62, 0x0A) : Color.FromRgb(0x3F, 0x7A, 0x2B));
            Get<System.Windows.Shapes.Path>("VerdictIcon").Data = Geometry.Parse(red + orange > 0 ? "M20,4 L20,26 M20,33 L20,38" : "M4,21 L15,33 L37,8");
            SetText("VerdictTitle", red > 0 ? "Podejrzane argumenty: " + red : orange > 0 ? "Do sprawdzenia: " + orange : "Nic podejrzanego w argumentach");
            SetText("VerdictText", red + orange > 0 ? first.Alert : "To nie wyklucza cheatów ukrytych w modach.");
        }

        void FillArgs()
        {
            McProcess p = Selected;
            if (p == null) return;
            string q = search.Text.Trim();
            var items = p.Rows.Select(a => new ArgItem(a)).Where(a => q == "" || a.Matches(q)).ToList();
            args.ItemsSource = items;
            SetText("ArgsTitle", q == "" ? "Argumenty JVM: " + p.Cmd.Jvm.Count : items.Count == 0 ? "Brak wyników" : "Znaleziono: " + items.Count);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main() { new Application().Run(new MainWindow()); }
    }
}
