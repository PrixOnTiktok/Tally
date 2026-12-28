// The app: tray icon and one window. Everything about counting is in Log.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Tally")]
[assembly: System.Reflection.AssemblyProduct("Tally")]
[assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]    // without it, paths of 260 characters and more are skipped silently

static class App {
    public static string Home, User;
    public static Engine Log;
    public static Sync Sync;                                                        // null in a build without google-client.txt
    static Application app; static Screen screen;

    [STAThread] static int Main(string[] a) {
        CultureInfo.DefaultThreadCurrentCulture = Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");
        if (a.Contains("--check")) return Check.Run();
        User = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Home = Environment.GetEnvironmentVariable("TALLY_HOME") ?? Path.Combine(User, ".tally");
        string name = "Tally-" + Home.ToLowerInvariant().Replace('\\', '/'); bool first;
        using (new Mutex(true, name, out first)) using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show")) {
            bool once = a.Contains("--once");
            if (!first && !once) { show.Set(); return 0; }                           // already running: that one opens its window
            Log = new Engine(Home, User, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Tally\usage-cache"));
            if (once) {
                if (first) Log.Once(); else Console.WriteLine("Tally is running and logs by itself. These are its saved numbers.");    // never two writers
                var p = Process.GetCurrentProcess();
                Console.WriteLine("{0:N0} answers, {1:N0} tokens, {2:N0} unreadable, processor {3:0.00} s, time {4:0.00} s, peak memory {5} MB",
                    Log.Shown.Sum(d => d.Answers), Log.Shown.Sum(d => d.Tokens), Log.Unreadable, p.TotalProcessorTime.TotalSeconds, (DateTime.Now - p.StartTime).TotalSeconds, p.PeakWorkingSet64 >> 20);
                return 0;
            }
            Sync = Sync.Create(Resource("google-client.txt"), Home, User, () => Log.Complete);
            app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;               // a still page needs no graphics card; saves memory in the tray
            ThreadPool.RegisterWaitForSingleObject(show, (s, t) => app.Dispatcher.BeginInvoke(new Action(Open)), null, -1, false);
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-quit"))          // set by TallySetup before it replaces the program
            using (var icon = Resource("tally.ico")) using (var tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize), Text = "Tally", Visible = true }) {
                tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) Open(); };
                tray.ContextMenu = new Forms.ContextMenu(new[] { new Forms.MenuItem("Open Tally", (s, e) => Open()) { DefaultItem = true }, new Forms.MenuItem("Quit", (s, e) => app.Shutdown()) });
                ThreadPool.RegisterWaitForSingleObject(quit, (s, t) => app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown())), null, -1, true);
                if (!a.Contains("--tray")) Open();
                new Thread(Log.Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
                if (Sync != null) Sync.Start();
                if (a.Contains("--tray")) Later(20, Trim);
                app.Run();
                Log.Quit.Set(); tray.Visible = false;
            }
        }
        return 0;
    }
    public static Stream Resource(string name) { return typeof(App).Assembly.GetManifestResourceStream(name); }

    static void Open() {
        if (screen == null) { screen = new Screen(); screen.Win.Closed += (s, e) => { screen = null; Later(2, Trim); }; screen.Win.Show(); }
        if (screen.Win.WindowState == WindowState.Minimized) screen.Win.WindowState = WindowState.Normal;
        screen.Win.Activate();
    }
    static void Later(int seconds, Action what) { var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) }; t.Tick += (s, e) => { t.Stop(); what(); }; t.Start(); }
    [DllImport("kernel32")] static extern bool SetProcessWorkingSetSize(IntPtr p, IntPtr min, IntPtr max);
    static void Trim() {
        if (screen != null) return;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
    }

    // The per-user start entry of Windows. Written only by the switch; with TALLY_HOME (tests) a harmless key is used instead.
    static string RunKey { get { return Environment.GetEnvironmentVariable("TALLY_HOME") == null ? @"Software\Microsoft\Windows\CurrentVersion\Run" : @"Software\TallyTest"; } }
    static string RunLine { get { return "\"" + typeof(App).Assembly.Location + "\" --tray"; } }
    public static bool AutoStart {
        get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && RunLine.Equals(k.GetValue("Tally") as string, StringComparison.OrdinalIgnoreCase); }
        set { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) if (value) k.SetValue("Tally", RunLine); else k.DeleteValue("Tally", false); }
    }
}

class Screen {
    public readonly Window Win;
    readonly Chart chart = new Chart();
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
    bool dark, themed;
    string pick = "all", picks = "";                                                // which PCs the page adds up

    T Get<T>(string name) where T : class { return (T)Win.FindName(name); }

    public Screen() {
        using (var s = App.Resource("Tally.xaml")) Win = (Window)XamlReader.Load(s);
        using (var s = App.Resource("tally.ico")) Win.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Win.Height = Math.Min(Win.Height, SystemParameters.WorkArea.Height);
        Get<ContentControl>("ChartBox").Content = chart;
        foreach (var n in new[] { "Today", "Week", "Month", "All" }) Get<RadioButton>(n).Checked += (s, e) => Draw();

        var auto = Get<CheckBox>("AutoStart"); auto.IsChecked = App.AutoStart; RoutedEventHandler flip = (s, e) => { App.AutoStart = auto.IsChecked == true; Draw(); }; auto.Checked += flip; auto.Unchecked += flip;
        Action changed = () => Win.Dispatcher.BeginInvoke(new Action(Draw));
        App.Log.Changed += changed;
        timer.Tick += (s, e) => Draw(); timer.Start();                              // new day, new theme
        var sync = App.Sync;
        if (sync != null) {
            sync.Changed += changed;
            Get<Button>("SyncButton").Click += (s, e) => { if (sync.State == "in") sync.AskSignOut(); else if (sync.State == "browser") sync.Cancel(); else sync.AskSignIn(); };
        }
        Win.Closed += (s, e) => { App.Log.Changed -= changed; if (sync != null) sync.Changed -= changed; timer.Stop(); };
        Win.SourceInitialized += (s, e) => TitleBar();
        Draw();
    }

    // ---- colors ----

    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr w, int what, ref int v, int size);
    void TitleBar() { int v = dark ? 1 : 0; var h = new WindowInteropHelper(Win).Handle; if (h != IntPtr.Zero) DwmSetWindowAttribute(h, 20, ref v, 4); }
    void Theme() {
        bool d; using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) d = k != null && (k.GetValue("AppsUseLightTheme") as int?) == 0;
        string force = Environment.GetEnvironmentVariable("TALLY_THEME"); if (force != null) d = force == "dark";     // for test pictures
        if (themed && d == dark) return;
        dark = d; themed = true;
        var c = dark ? "Bg#14171b Card#1c2026 Line#2c333b Ink#eef1f4 Dim#a3adb8 Accent#5b9bdc Track#2a3038 Off#6b7682 Warn#e8955f"
                     : "Bg#f4f6f8 Card#ffffff Line#dfe4e9 Ink#1a1f24 Dim#56616c Accent#2f6fb3 Track#e4e8ed Off#87919c Warn#b9541c";
        foreach (var p in c.Split(' ').Select(x => x.Split('#'))) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + p[1])); b.Freeze(); Win.Resources[p[0]] = b; }
        TitleBar(); chart.InvalidateVisual();
    }

    // ---- words ----

    static string[] Parts(double n) {                                                // 32,763,926,242 -> "32.8" "billion"
        string[] unit = { "", "thousand", "million", "billion", "trillion" }; int i = 0;
        while (n >= 999.5 && i < 4) { n /= 1000; i++; }
        return new[] { n.ToString(i == 0 || n >= 99.95 ? "0" : n >= 9.995 ? "0.0" : "0.00"), unit[i] };
    }
    public static string Big(double n) { return string.Join(" ", Parts(n)).Trim(); }
    static string Usd(double n) { return n > 0 && n < .005 ? "<$0.01" : "$" + n.ToString(n >= 100 ? "N0" : "N2"); }
    public static string Nice(string day, string format) { return DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString(format); }
    public static string ModelName(string m) {                                       // claude-opus-5-5 -> "Claude Opus 5.5", gpt-6-sol -> "ChatGPT 6 Sol"
        if (m.StartsWith("codex")) m = "ChatGPT " + m;
        m = Regex.Replace(Regex.Replace(m, @"-20\d{6}$", ""), @"(\d)-(?=\d)", "$1.").Replace("-", " ").Replace("gpt", "ChatGPT");
        return Regex.Replace(m, @"\b[a-z]", x => x.Value.ToUpper());
    }
    static string FolderName(string g) { return g == "~" || g.Equals(string.Join("\\", App.User.Split('\\').Take(3)), StringComparison.OrdinalIgnoreCase) ? "Home folder" : g.Split('\\').Last(); }

    // ---- drawing ----

    TextBlock Label(string text, string style = null, double size = 0) {
        var t = new TextBlock { Text = text }; if (style != null) t.Style = (Style)Win.FindResource(style); if (size > 0) t.FontSize = size; return t;
    }
    // one line of a list: name, share as a bar and in percent, tokens, worth. The same column widths in every line, so they line up.
    FrameworkElement Line(FrameworkElement name, FrameworkElement bar, string share, string tokens, string worth, string style, string tip) {
        var g = new Grid { Margin = new Thickness(0, 9, 0, 0), ToolTip = tip, Background = Brushes.Transparent };
        foreach (var w in new[] { new GridLength(2.5, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(48), new GridLength(104), new GridLength(84) }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        g.ColumnDefinitions[0].MaxWidth = 380;                                       // on a wide window the bars grow, not the gap after the names
        var cells = new[] { name, bar, Label(share, "Small"), Label(tokens, style), Label(worth, style) };
        for (int i = 0; i < cells.Length; i++) {
            if (cells[i] == null) continue;
            if (i > 1) { cells[i].HorizontalAlignment = HorizontalAlignment.Right; cells[i].VerticalAlignment = VerticalAlignment.Center; }
            Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]);
        }
        return g;
    }
    FrameworkElement Bar(double share, string color) {
        var bar = new Grid { Height = 8, Margin = new Thickness(16, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) }); bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
        var back = new Border { CornerRadius = new CornerRadius(4) }; back.SetResourceReference(Border.BackgroundProperty, "Track"); Grid.SetColumnSpan(back, 2);
        var fill = new Border { CornerRadius = new CornerRadius(4) }; fill.SetResourceReference(Border.BackgroundProperty, color);
        bar.Children.Add(back); bar.Children.Add(fill); return bar;
    }

    void DrawSync() {
        var sync = App.Sync; if (sync == null) return;
        Get<UIElement>("SyncBox").Visibility = Visibility.Visible;
        string state = sync.State, note = sync.Note; bool signedIn = state == "in"; var others = sync.Others;
        Get<Button>("SyncButton").Content = signedIn ? "Sign out" : state == "browser" ? "Cancel" : state == "again" ? "Sign in again" : "Sign in with Google to add up all your PCs";
        Get<TextBlock>("SyncText").Text = sync.Leaving ? "Signing out\u2026" : state == "browser" ? "Finish signing in in your browser."
            : signedIn ? (note != "" ? note + "\n" : "") + (sync.Last == default(DateTime) ? "Signed in. Not synced yet." : "Last synced " + When(sync.Last) + ".")
            : note != "" ? note : "Uploads daily totals (day, model, folder, tokens, answers, cost) and this PC's name to a hidden app folder in your Google Drive, never prompts or answers.";
        if (!signedIn) pick = "all"; else if (pick != "all" && pick != "this" && !others.Any(d => d.Id == pick)) pick = "all";
        Get<UIElement>("PickerBox").Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        var choices = new[] { new[] { "all", "All PCs", "" }, new[] { "this", "This PC", "" } }.Concat(others.Select(d => new[] { d.Id, d.Name, "synced " + When(d.Updated) })).ToList();
        string drawn = string.Join("\n", choices.Select(c => string.Join("|", c)));
        if (drawn == picks) return;                                                  // keeps keyboard focus
        picks = drawn; var panel = Get<Panel>("Picker"); panel.Children.Clear();
        foreach (var c in choices) {
            var id = c[0]; var text = new TextBlock(); text.Inlines.Add(c[1]);
            if (c[2] != "") text.Inlines.Add(new System.Windows.Documents.Run("   " + c[2]) { FontSize = 12 });
            var b = new RadioButton { Style = (Style)Win.FindResource("Range"), GroupName = "Pc", Content = text, IsChecked = pick == id };
            AutomationProperties.SetName(b, c[1] + " " + c[2]);
            b.Checked += (s, e) => { pick = id; Draw(); }; panel.Children.Add(b);
        }
    }
    static string When(DateTime t) { return t.ToString(t.Date == DateTime.Today ? "h:mm tt" : "MMM d, h:mm tt"); }

    void Draw() {
        Theme(); DrawSync();
        var all = App.Sync == null ? App.Log.Shown : App.Sync.Days(App.Log.Shown, pick); DateTime today = DateTime.Today;
        Func<DateTime, string> key = d => d.ToString("yyyy-MM-dd");
        Func<string, List<DayTotal>> since = day => all.Where(d => string.CompareOrdinal(d.Day, day) >= 0).ToList();

        var numbers = Get<Panel>("Numbers"); numbers.Children.Clear();
        int back = ((int)today.DayOfWeek - (int)CultureInfo.InstalledUICulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var ranges = new[] { new { Id = "Today", Name = "Today", From = key(today) }, new { Id = "Week", Name = "This week", From = key(today.AddDays(-back)) },
            new { Id = "Month", Name = "This month", From = key(today.AddDays(1 - today.Day)) }, new { Id = "All", Name = "All time", From = "" } };
        foreach (var n in ranges) {
            var rows = since(n.From); var p = Parts(rows.Sum(d => d.Tokens)); var s = new StackPanel();
            s.Children.Add(Label(n.Name, "Small", 15));
            var line = new TextBlock { FontSize = 46, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Margin = new Thickness(0, -2, 0, 0) };
            line.Inlines.Add(p[0]); line.Inlines.Add(new System.Windows.Documents.Run(" " + (p[1] == "" ? "tokens" : p[1])) { FontSize = 19, FontWeight = FontWeights.Normal }); s.Children.Add(line);
            s.Children.Add(Label("worth about " + Usd(rows.Sum(d => d.Cost)) + "\nin API credits", "Small")); numbers.Children.Add(s);
        }

        var picked = ranges.First(r => Get<RadioButton>(r.Id).IsChecked == true);
        bool everything = picked.Id == "All"; string first = all.Length == 0 ? key(today) : all.Min(d => d.Day), from = everything ? first : key(today.AddDays(-29));
        long unpriced = all.Where(d => !Price.Known(d.Model)).Sum(d => d.Tokens);
        Get<TextBlock>("PriceNote").Text = "Tokens are the pieces of text the AI reads and writes. The dollar amounts are estimates at public API prices; you are not billed for them. All time starts " + Nice(first, "MMMM d, yyyy") + ", and deleted sessions stay counted."
            + (unpriced > 0 ? " " + Big(unpriced) + " tokens have no known price and are not in the dollar amounts." : "");
        var byDay = since(from).GroupBy(d => d.Day).ToDictionary(g => g.Key, g => g.ToArray());
        var days = new List<Chart.Bar>();
        for (var d = DateTime.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture); d <= today; d = d.AddDays(1)) {
            DayTotal[] g; byDay.TryGetValue(key(d), out g); long tokens = g == null ? 0 : g.Sum(x => x.Tokens);
            days.Add(new Chart.Bar { Day = d, Tokens = tokens, Text = d.ToString("dddd, MMMM d") + "\n" + (tokens == 0 ? "nothing used" : Big(tokens) + " tokens\nabout " + Usd(g.Sum(x => x.Cost))) });
        }
        chart.Show(days);
        Get<TextBlock>("ChartTitle").Text = everything ? "Tokens by day, all time" : "Tokens by day, last 30 days";
        AutomationProperties.SetName(chart, "Tokens by day" + (days.All(d => d.Tokens == 0) ? "" : ", highest " + days.OrderByDescending(d => d.Tokens).First().Text.Replace("\n", ", ")));
        var inRange = since(picked.From);
        List("Models", "Models", inRange, d => d.Model, false); List("Projects", "Project folders", inRange, d => d.Group, true);

        Get<TextBlock>("Status").Text = App.Log.Progress != "" ? App.Log.Progress : App.Log.Updated == default(DateTime) ? "Checking for new usage…" : "Up to date, " + App.Log.Updated.ToString("h:mm tt");
        string problem = App.Log.Problem != "" ? App.Log.Problem : App.Log.Failed > 0 ? "Codex sessions that could not be unpacked: " + App.Log.Failed + ". Their usage is missing here. Tally tries again every hour." : "";
        Get<TextBlock>("Problem").Text = problem; Get<UIElement>("ProblemBox").Visibility = problem == "" ? Visibility.Collapsed : Visibility.Visible;
        Get<TextBlock>("AutoStartNote").Text = App.AutoStart ? "On: Tally waits next to the clock and logs all day, so sessions you delete later are counted."
            : "Off: Tally logs from when you open it until you quit it next to the clock. New sessions deleted while it is not running are missed.";
    }

    void List(string where, string heading, List<DayTotal> rows, Func<DayTotal, string> by, bool folder) {
        var panel = Get<Panel>(where); panel.Children.Clear();
        panel.Children.Add(Line(Label(heading, "H"), null, "Share", "Tokens", "API credits", "Small", null));
        double total = Math.Max(1, rows.Sum(d => (double)d.Tokens));
        var groups = rows.GroupBy(by, StringComparer.OrdinalIgnoreCase).Select(g => new { g.Key, Tokens = g.Sum(d => (double)d.Tokens), Cost = g.Sum(d => d.Cost) }).OrderByDescending(g => g.Tokens).ToList();
        if (groups.Count == 0) { var none = Label("Nothing used in this time.", "Small"); none.Margin = new Thickness(0, 12, 0, 0); panel.Children.Add(none); return; }
        Func<double, string> percent = t => t / total < .01 ? "<1%" : (t / total).ToString("0%");
        foreach (var g in groups.Take(8)) {
            var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis }; name.Inlines.Add(folder ? FolderName(g.Key) : ModelName(g.Key));
            if (folder) { var place = new System.Windows.Documents.Run("   " + (Path.GetDirectoryName(g.Key) ?? "")) { FontSize = 13 }; place.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Dim"); name.Inlines.Add(place); }
            bool priced = folder || Price.Known(g.Key);
            panel.Children.Add(Line(name, Bar(g.Tokens / total, "Accent"), percent(g.Tokens), Big(g.Tokens), priced ? Usd(g.Cost) : "no price", null,
                (folder ? g.Key : ModelName(g.Key)) + "\n" + g.Tokens.ToString("N0") + " tokens\n" + (priced ? "worth about " + Usd(g.Cost) + " in API credits" : "no public price known")));
        }
        var rest = groups.Skip(8).ToList();
        if (rest.Count > 0) { double t = rest.Sum(g => g.Tokens); panel.Children.Add(Line(Label("Everything else (" + rest.Count + ")", "Small", 15), Bar(t / total, "Off"), percent(t), Big(t), Usd(rest.Sum(g => g.Cost)), null, null)); }
    }
}

// Bars by day, drawn directly: no element per bar.
class Chart : FrameworkElement {
    public class Bar { public DateTime Day; public long Tokens; public string Text; }
    List<Bar> bars = new List<Bar>(); int hover = -1;
    const double Left = 58, Bottom = 26, Top = 8;
    public void Show(List<Bar> b) { bars = b; hover = -1; InvalidateVisual(); }
    double Step { get { return Math.Max(1, (ActualWidth - Left) / Math.Max(1, bars.Count)); } }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) {
        double x = e.GetPosition(this).X; int i = x < Left ? -1 : (int)((x - Left) / Step); if (i >= bars.Count) i = -1;
        if (i != hover) { hover = i; InvalidateVisual(); }
    }
    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { hover = -1; InvalidateVisual(); }

    FormattedText Words(string s, double size, string color) {
        return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, (Brush)FindResource(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
    protected override void OnRender(DrawingContext g) {
        double w = ActualWidth, h = ActualHeight - Bottom; g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
        double max = bars.Count == 0 ? 0 : bars.Max(b => b.Tokens); if (max == 0) return;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(max / 3))); unit = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * unit).First(u => u * 3 >= max * .999 || u * 4 >= max);
        double top = Math.Ceiling(max / unit) * unit; Func<double, double> y = v => h - v / top * (h - Top);
        var line = new Pen((Brush)FindResource("Line"), 1);
        for (double v = 0; v <= top * 1.001; v += unit) {
            double at = Math.Round(y(v)) + .5; g.DrawLine(line, new Point(Left, at), new Point(w, at));
            var t = Words(v == 0 ? "0" : v >= 1e9 ? v / 1e9 + "B" : v >= 1e6 ? v / 1e6 + "M" : v.ToString("N0"), 13, "Dim"); g.DrawText(t, new Point(Left - 12 - t.Width, at - t.Height / 2));
        }
        var accent = (Brush)FindResource("Accent"); double gap = Step > 6 ? 2 : Step > 3 ? 1 : 0, thick = Math.Min(24, Step - gap), before = double.MinValue;
        for (int i = 0; i < bars.Count; i++) {
            var b = bars[i]; double x = Left + i * Step + (Step - thick) / 2;
            if (b.Tokens > 0) {
                double high = Math.Max(2, h - y(b.Tokens)), round = Math.Min(4, Math.Min(high, thick / 2)); g.PushOpacity(hover < 0 || hover == i ? 1 : .45);
                g.PushClip(new RectangleGeometry(new Rect(x, h - high, thick, high))); g.DrawRoundedRectangle(accent, null, new Rect(x, h - high, thick, high + round), round, round); g.Pop(); g.Pop();
            }
            bool label = bars.Count <= 45 ? (bars.Count - 1 - i) % 7 == 0 : b.Day.Day == 1;
            if (label) {
                var t = Words(b.Day.ToString(bars.Count <= 45 ? "MMM d" : b.Day.Month == 1 ? "MMM yyyy" : "MMM"), 13, "Dim"); double tx = Math.Max(Left, Math.Min(w - t.Width, x + thick / 2 - t.Width / 2));
                if (tx > before + 10) { g.DrawText(t, new Point(tx, h + 7)); before = tx + t.Width; }
            }
        }
        if (hover >= 0 && hover < bars.Count) {
            var t = Words(bars[hover].Text, 14, "Ink"); double bw = t.Width + 24, bh = t.Height + 16, x = Left + (hover + .5) * Step; x = x + 14 + bw > w ? x - 14 - bw : x + 14;
            g.DrawRoundedRectangle((Brush)FindResource("Card"), new Pen((Brush)FindResource("Off"), 1), new Rect(x, 4, bw, bh), 8, 8); g.DrawText(t, new Point(x + 12, 12));
        }
    }
}
