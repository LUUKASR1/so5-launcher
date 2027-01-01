// Interface do launcher do port nativo. A janela vem de Janela.xaml, embutida no executavel.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using So5;
using IOPath = System.IO.Path;

[assembly: AssemblyTitle("Star Ocean 5")]
[assembly: AssemblyVersion("0.9.1.0")]

static class Program
{
    const int LeaveAll = 40;

    static string Arg(string[] a, string n)
    {
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == n && i + 1 < a.Length) return a[i + 1];
            if (a[i].StartsWith(n + "=", StringComparison.Ordinal)) return a[i].Substring(n.Length + 1);
        }
        return null;
    }
    static bool Flag(string[] a, string n) { return Array.IndexOf(a, n) >= 0; }
    static void Out(string line) { try { Console.WriteLine(line); Console.Out.Flush(); } catch (IOException) { } }
    static void Err(string line) { try { Console.Error.WriteLine(line); Console.Error.Flush(); } catch (IOException) { } }

    static int RunPrepare(Paths p, string gameArg)
    {
        if (string.IsNullOrWhiteSpace(gameArg)) { Err("wrong-input game Choose your extracted Star Ocean 5 folder (CUSA03219, version 01.00)."); return 1; }
        try
        {
            Out("progress 0.1 Checking game folder...");
            string dir = File.Exists(gameArg) ? Game.Folder(gameArg) : gameArg;
            var g = Game.Check(dir);
            var missing = Converter.Missing(g.Dir);
            if (missing.Length > 0) throw new UserError("The game folder is incomplete. Missing: " + Converter.Some(missing) + ".");
            Out("progress 0.4 Converting executable...");
            var engine = new Engine(p);
            if (File.Exists(p.Boot)) File.Delete(p.Boot);
            if (File.Exists(p.Content)) File.Delete(p.Content);
            engine.Prepare(g);
            Out("progress 0.9 Saving configuration...");
            var cfg = new LauncherConfig(p) { GameDir = g.Dir };
            cfg.Save();
            Out("progress 1.0 Ready.");
            return 0;
        }
        catch (UserError e)
        {
            Out("wrong-input game " + e.Message.Replace('\r', ' ').Replace('\n', ' '));
            return 1;
        }
        catch (Exception e) when (e is UnauthorizedAccessException || e is IOException)
        {
            Err(e.Message);
            return 1;
        }
    }

    static int RunPlay(Paths p)
    {
        var engine = new Engine(p);
        if (!engine.Installed) { Err("O motor do jogo não foi encontrado em " + p.Engine + "."); return 21; }
        var cfg = new LauncherConfig(p);
        if (string.IsNullOrEmpty(cfg.GameDir) || !engine.Converted)
        {
            Err("O jogo ainda não foi preparado. Execute a configuração inicial primeiro.");
            return 20;
        }
        GameInfo g;
        try { g = Game.Check(cfg.GameDir); }
        catch (UserError e) { Err(e.Message); return 20; }
        try
        {
            engine.RequireStopped();
            var saves = new Saves(p);
            saves.BackupIfChanged();
            foreach (var b in saves.Backups().Where(x => x.Kind == "Automático").Skip(10)) File.Delete(b.File);
            using (RecompAchBridge.Start(p.User, engine.Version, g.Serial, p.Root))
            using (var x = engine.Play(g, false))
            {
                x.Wait(-1);
                int code = x.ExitCode;
                return code == LeaveAll ? 0 : code;
            }
        }
        catch (Exception e) when (e is UserError || e is UnauthorizedAccessException || e is IOException)
        {
            Err(e.Message);
            return 1;
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        // "--pasta" usa outra pasta de dados (ex.: {data} no RecompLauncher); o motor fica ao lado do executavel.
        // "--controle" le os botoes de um arquivo; "--capturas" grava cada tela. Servem para conferir o launcher.
        var install = AppDomain.CurrentDomain.BaseDirectory;
        var rootArg = Arg(args, "--pasta");
        var root = rootArg ?? install;
        var p = new Paths(root, rootArg != null ? install : null);
        if (Flag(args, "--preparar")) return RunPrepare(p, Arg(args, "--jogo"));
        bool first; using (var one = new Mutex(true, "so5-nativo-" + root.ToLowerInvariant().GetHashCode().ToString("X"), out first))
        {
            if (!first) return 0;
            if (Flag(args, "--jogar")) return RunPlay(p);
            var app = new Application();
            try
            {
                Updater.CleanUp(p);
                var ui = new Ui(p, Arg(args, "--controle")); var c = Arg(args, "--capturas"); if (c != null) ui.Capture(c);
                return app.Run(ui.Window);
            }
            catch (Exception e) when (e is UserError || e is UnauthorizedAccessException || e is IOException)
            {
                MessageBox.Show(e.Message, "Star Ocean 5", MessageBoxButton.OK, MessageBoxImage.Error); return 1;
            }
        }
    }
}

/// Controle pelo XInput (Xbox e compativeis), ou um arquivo de texto com os nomes dos botoes.
class Pad
{
    [StructLayout(LayoutKind.Sequential)] struct State { public uint packet; public ushort buttons; public byte lt, rt; public short lx, ly, rx, ry; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int user, out State s);
    readonly string file; int user = -1; double retry;
    public Pad(string file) { this.file = file; }
    static readonly KeyValuePair<int, string>[] Map = { B(1, "cima"), B(2, "baixo"), B(4, "esquerda"), B(8, "direita"), B(0x10, "start"), B(0x100, "lb"), B(0x200, "rb"), B(0x1000, "a"), B(0x2000, "b") };
    static KeyValuePair<int, string> B(int bit, string n) { return new KeyValuePair<int, string>(bit, n); }

    public HashSet<string> Read(double t)
    {
        var r = new HashSet<string>();
        if (file != null) { try { foreach (var b in File.ReadAllText(file).Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) r.Add(b); } catch (IOException) { } return r; }
        State s = new State();
        try
        {
            if (user >= 0 && XInputGetState(user, out s) != 0) user = -1;
            // Procurar um controle ausente e lento: so a cada 2 s.
            if (user < 0) { if (t < retry) return r; retry = t + 2; for (int i = 0; i < 4 && user < 0; i++) if (XInputGetState(i, out s) == 0) user = i; if (user < 0) return r; }
        }
        catch (DllNotFoundException) { retry = double.MaxValue; return r; }
        foreach (var m in Map) if ((s.buttons & m.Key) != 0) r.Add(m.Value);
        const int dead = 16000; if (s.ly > dead) r.Add("cima"); if (s.ly < -dead) r.Add("baixo"); if (s.lx < -dead) r.Add("esquerda"); if (s.lx > dead) r.Add("direita");
        return r;
    }
}

class Ui
{
    static readonly string[] Pages = { "Inicio", "Saves", "Trofeus", "Log", "Atualizar", "Manut" };
    static readonly string[] Titles = { "", "Saves", "Troféus", "Enviar log", "Atualizar", "Manutenção" };
    public readonly Window Window;
    readonly Paths p; readonly LauncherConfig cfg; readonly Engine engine; readonly Saves saves; readonly Cache cache; readonly Logs logs; readonly Pad pad; readonly PadRepeat repeat = new PadRepeat();
    readonly CultureInfo br = CultureInfo.GetCultureInfo("pt-BR"); readonly Stopwatch clock = Stopwatch.StartNew();
    GameInfo game; string gameError, page = "Inicio"; SystemInfo sys; TaskCompletionSource<bool> dlg; bool busy, playing, padMode, wasActive; IInputElement before; int? lastExit;
    readonly DispatcherTimer toast = new DispatcherTimer(), poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };

    T F<T>(string n) where T : class { return (T)Window.FindName(n); }
    Button B(string n) { return F<Button>(n); }
    Brush R(string n) { return (Brush)Window.FindResource(n); }

    public Ui(Paths p, string padFile)
    {
        this.p = p; cfg = new LauncherConfig(p); engine = new Engine(p); saves = new Saves(p); cache = new Cache(p); logs = new Logs(p); pad = new Pad(padFile);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Janela.xaml")) Window = (Window)XamlReader.Load(s);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icone.ico")) Window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        B("Fechar").Click += (o, e) => Window.Close(); B("BtSair").Click += (o, e) => Window.Close(); B("Minimizar").Click += (o, e) => Window.WindowState = WindowState.Minimized; B("Maximizar").Click += (o, e) => Full();
        Window.PreviewKeyDown += (o, e) => { if (e.Key == Key.F11) { Full(); e.Handled = true; } };
        Window.SizeChanged += (o, e) => {
            // Maximizada, uma janela sem borda passa 8 pontos de cada lado da tela.
            double m = Window.WindowState == WindowState.Maximized ? 8 : 0; F<Grid>("Raiz").Margin = new Thickness(m); var k = Math.Max(0.8, Math.Min(2.5, Math.Min((Window.ActualWidth - 2 * m) / 1280, (Window.ActualHeight - 2 * m) / 720))); F<ScaleTransform>("Escala").ScaleX = k; F<ScaleTransform>("Escala").ScaleY = k; };
        foreach (var t in Pages) { var name = t; F<RadioButton>("Aba" + t).Checked += (o, e) => Show(name); }
        toast.Tick += (o, e) => { toast.Stop(); F<Border>("Aviso").Visibility = Visibility.Collapsed; };
        B("DlgSim").Click += (o, e) => Close(true); B("DlgNao").Click += (o, e) => Close(false);
        Window.Closing += (o, e) => { if (busy && !playing && !leaving) { e.Cancel = true; Toast("Aguarde a operação terminar."); } };
        Window.PreviewMouseMove += (o, e) => { var at = e.GetPosition(Window); if ((at - mouse).Length > 3) { mouse = at; PadMode(false); } };

        On("BtJogar", Main); On("BtBackup", Backup); On("BtImportarZip", ImportZip); On("BtImportarPasta", ImportFolder);
        On("BtRelatorio", () => MakeReport(false, lastExit)); On("BtIssue", () => MakeReport(true, lastExit)); On("BtAbrirLogs", () => { OpenDir(p.Logs); return Task.CompletedTask; }); On("BtRepo", SaveRepo); On("BtAtualizar", Update);
        On("BtTrofeusTodos", () => Filter(0)); On("BtTrofeusFaltam", () => Filter(1)); On("BtTrofeusGanhos", () => Filter(2));
        On("BtTrofeusGuia", () => { Process.Start(new ProcessStartInfo(Trophies.Guide) { UseShellExecute = true }); return Task.CompletedTask; });
        FindGame(); LoadGame(); Show("Inicio");
        poll.Tick += (o, e) => PadTick(); poll.Start();
        Window.Loaded += async (o, e) => { Start().Focus(); sys = await Task.Run(() => SystemInfo.Read()); Status(); SystemText(); };
    }
    Point mouse;
    void Full() { Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }

    // ---- Base ----

    /// Liga um botao a uma acao: impede cliques duplos e mostra erros em linguagem clara.
    void On(string n, Func<Task> f) { B(n).Click += async (o, e) => await Do(f); }
    async Task Do(Func<Task> f)
    {
        if (busy) return; busy = true;
        try { await f(); }
        catch (UserError e) { await Ask("Não foi possível concluir", e.Message, "Entendi", false); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)
        { await Ask("Não foi possível concluir", "O Windows recusou a operação: " + e.Message, "Entendi", false); }
        finally { busy = false; }
    }
    Task<bool> Ask(string title, string text, string yes, bool cancel = true)
    {
        F<TextBlock>("DlgTitulo").Text = title; F<TextBlock>("DlgTexto").Text = text; B("DlgSim").Content = yes;
        B("DlgNao").Visibility = cancel ? Visibility.Visible : Visibility.Collapsed; before = Keyboard.FocusedElement;
        F<Grid>("Dialogo").Visibility = Visibility.Visible; Window.UpdateLayout(); B(cancel ? "DlgNao" : "DlgSim").Focus();
        dlg = new TaskCompletionSource<bool>(); return dlg.Task;
    }
    bool Asking { get { return F<Grid>("Dialogo").Visibility == Visibility.Visible; } }
    void Close(bool v) { F<Grid>("Dialogo").Visibility = Visibility.Collapsed; if (before != null) before.Focus(); if (dlg != null) dlg.TrySetResult(v); }
    void Toast(string t) { F<TextBlock>("AvisoTexto").Text = t; F<Border>("Aviso").Visibility = Visibility.Visible; toast.Interval = TimeSpan.FromSeconds(Math.Max(4, t.Length / 14.0)); toast.Stop(); toast.Start(); }

    void Show(string t)
    {
        page = t; foreach (var n in Pages) F<FrameworkElement>("Pag" + n).Visibility = n == t ? Visibility.Visible : Visibility.Collapsed;
        F<Grid>("Corpo").Visibility = t == "Inicio" ? Visibility.Collapsed : Visibility.Visible; F<TextBlock>("Titulo").Text = Titles[Array.IndexOf(Pages, t)];
        try { Status(); if (t == "Inicio") Home(); else if (t == "Saves") SavePage(); else if (t == "Trofeus") TrophyPage(); else if (t == "Log") LogPage(); else if (t == "Atualizar") UpdatePage(); else Maintenance(); }
        catch (Exception e) when (e is UserError || e is IOException || e is UnauthorizedAccessException) { Toast(e.Message); }
    }

    static BitmapImage Img(string f, int width)
    {
        if (f == null) return null;
        try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreImageCache; if (width > 0) b.DecodePixelWidth = width; b.UriSource = new Uri(f); b.EndInit(); b.Freeze(); return b; }
        catch (Exception e) when (e is NotSupportedException || e is IOException || e is ArgumentException || e is COMException) { return null; }
    }
    TextBlock Text(string t, bool soft = false, double size = 15) { return new TextBlock { Text = t, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = R(soft ? "Suave" : "Tinta") }; }

    /// Linha de lista: imagem opcional, dois textos e um controle a direita.
    Border Row(ImageSource img, string title, string note, params UIElement[] right)
    {
        var d = new DockPanel();
        var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
        foreach (var x in right) side.Children.Add(x); DockPanel.SetDock(side, Dock.Right); d.Children.Add(side);
        if (img != null) d.Children.Add(new Image { Source = img, Width = 112, Height = 63, Margin = new Thickness(0, 0, 18, 0), Stretch = Stretch.Uniform });
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; s.Children.Add(Text(title, false, 16));
        if (!string.IsNullOrEmpty(note)) { var n = Text(note, true, 14); n.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(n); }
        d.Children.Add(s);
        return new Border { Child = d, Padding = new Thickness(0, 10, 0, 10), BorderBrush = R("Fio"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }
    Button Small(string t, string label, Func<Task> f) { var b = new Button { Content = t, Margin = new Thickness(8, 0, 0, 0) }; AutomationProperties.SetName(b, label); b.Click += async (o, e) => await Do(f); return b; }
    static void OpenFolder(string file) { Process.Start("explorer.exe", "/select,\"" + file + "\"").Dispose(); }
    static void OpenDir(string dir) { Directory.CreateDirectory(dir); Process.Start("explorer.exe", "\"" + dir + "\"").Dispose(); }

    // ---- Controle ----

    void PadMode(bool on)
    {
        if (padMode == on) return; padMode = on;
        F<Border>("Dicas").Visibility = on ? Visibility.Visible : Visibility.Collapsed; Window.Tag = on ? "pad" : null; // os estilos usam a marca para pintar o item escolhido
    }
    void PadTick()
    {
        double t = clock.Elapsed.TotalSeconds;
        if (!Window.IsActive || playing) { wasActive = false; return; }
        var now = pad.Read(t); if (!wasActive) { wasActive = true; repeat.Ignore(now); }
        foreach (var b in repeat.Step(now, t)) { PadMode(true); Press(b); }
    }
    void Press(string b)
    {
        var f = Keyboard.FocusedElement as UIElement;
        if (f == null || f is Window || !f.IsVisible) { f = Start(); f.Focus(); if (b != "start" && b != "lb" && b != "rb") return; }
        if (b == "a") { Invoke(f); return; }
        if (Asking) { if (b == "b") Close(false); else if (b == "esquerda" || b == "direita") Move(f, b); return; }
        int i = Array.IndexOf(Pages, page);
        if (b == "start") { if (B("BtJogar").IsEnabled) Invoke(B("BtJogar")); }
        else if (b == "lb" || b == "rb") { var r = F<RadioButton>("Aba" + Pages[(i + (b == "rb" ? 1 : Pages.Length - 1)) % Pages.Length]); r.IsChecked = true; r.Focus(); }
        else if (b == "b") { if (InMenu(f)) { if (page != "Inicio") { F<RadioButton>("AbaInicio").IsChecked = true; F<RadioButton>("AbaInicio").Focus(); } } else F<RadioButton>("Aba" + page).Focus(); }
        else Move(f, b);
    }
    UIElement Start() { return Asking ? B("DlgSim") : B("BtJogar").IsEnabled ? (UIElement)B("BtJogar") : F<RadioButton>("Aba" + page); }
    bool InMenu(DependencyObject o) { var m = F<StackPanel>("Menu"); while (o != null && o != m) o = VisualTreeHelper.GetParent(o); return o != null; }
    void Move(UIElement f, string b)
    {
        // Do menu para a pagina vale sempre o primeiro botao dela; dentro da pagina, o vizinho mais proximo.
        if (b == "direita" && InMenu(f)) { Enter(); return; }
        // Se a lista foi rolada e o item escolhido saiu da vista, subir primeiro rola de volta.
        var box = Box(); if (b == "cima" && !Asking && box != null && box.IsAncestorOf(f) && f.TransformToAncestor(box).Transform(new Point(0, 0)).Y < 0) { Scroll(-60); return; }
        f.MoveFocus(new TraversalRequest(b == "cima" ? FocusNavigationDirection.Up : b == "baixo" ? FocusNavigationDirection.Down : b == "esquerda" ? FocusNavigationDirection.Left : FocusNavigationDirection.Right));
        var n = Keyboard.FocusedElement as FrameworkElement;
        if (!Asking && (b == "cima" || b == "baixo") && n != null && InMenu(f) != InMenu(n)) { f.Focus(); n = f as FrameworkElement; }
        // No menu, a tela acompanha o seletor; ao voltar da pagina, ele cai na tela aberta.
        if (!Asking && n != null && InMenu(n)) { if (!InMenu(f)) { n = F<RadioButton>("Aba" + page); n.Focus(); } var r = n as RadioButton; if (r != null) r.IsChecked = true; return; }
        if (n == f && (b == "cima" || b == "baixo") && !InMenu(f)) Scroll(b == "cima" ? -60 : 60); else if (n != null) n.BringIntoView(new Rect(0, -40, n.ActualWidth, n.ActualHeight + 80));
    }
    void Enter() { var c = First(F<FrameworkElement>("Pag" + page)); if (c != null) c.Focus(); }
    static UIElement First(DependencyObject o)
    {
        var e = o as UIElement; if (e != null && (!e.IsVisible || !e.IsEnabled)) return null; if (e is Button || e is TextBox) return e;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var r = First(VisualTreeHelper.GetChild(o, i)); if (r != null) return r; }
        return null;
    }
    ScrollViewer Box() { return F<FrameworkElement>("Pag" + page) as ScrollViewer ?? (page == "Saves" || page == "Trofeus" ? F<Grid>("Pag" + page).Children.OfType<ScrollViewer>().First() : null); }
    void Scroll(double by) { var s = Box(); if (s != null) s.ScrollToVerticalOffset(s.VerticalOffset + by); }
    void Invoke(UIElement f)
    {
        var r = f as RadioButton; if (r != null) { if (r.IsChecked != true) r.IsChecked = true; Window.UpdateLayout(); if (page != "Inicio") Enter(); return; }
        var b = f as Button; if (b != null && b.IsEnabled) ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)).Invoke();
    }

    // ---- Inicio ----

    /// Na primeira vez, usa a pasta do jogo que ja fica ao lado do port.
    void FindGame()
    {
        if (cfg.GameDir != "") return;
        var near = IOPath.Combine(IOPath.GetDirectoryName(p.Root) ?? p.Root, "CUSA03219"); if (!Directory.Exists(near)) return;
        foreach (var d in new[] { near }.Concat(Directory.GetDirectories(near))) try { cfg.GameDir = Game.Check(d).Dir; cfg.Save(); return; } catch (UserError) { }
    }
    void LoadGame()
    {
        game = null; gameError = null;
        if (cfg.GameDir != "") try { game = Game.Check(cfg.GameDir); } catch (Exception e) when (e is UserError || e is IOException || e is UnauthorizedAccessException) { gameError = e.Message; }
        // A arte vem da copia do proprio jogador; o launcher nao distribui imagem do jogo. Uma imagem "fundo" ao lado do launcher vale mais.
        var own = new[] { "fundo.png", "fundo.jpg" }.Select(n => IOPath.Combine(p.Root, n)).FirstOrDefault(File.Exists);
        F<Image>("Fundo").Source = Img(own, 0) ?? (game == null ? null : Img(game.Background, 0)); if (F<Image>("Fundo").Source == null) Stars();
    }
    void Stars()
    {
        var c = F<Canvas>("Estrelas"); if (c.Children.Count > 0) return; var r = new Random(5);
        for (int i = 0; i < 260; i++) { double s = r.NextDouble() < 0.08 ? 2.8 : 1 + r.NextDouble() * 0.9; var e = new Ellipse { Width = s, Height = s, Fill = Brushes.White, Opacity = 0.3 + r.NextDouble() * 0.6 }; Canvas.SetLeft(e, r.NextDouble() * 1700); Canvas.SetTop(e, r.NextDouble() * 760); c.Children.Add(e); }
    }

    /// So aparece o que precisa de atencao.
    void Status()
    {
        var s = F<StackPanel>("Situacao"); s.Children.Clear(); var l = new List<string>(); string stop = engine.Problem;
        bool setup = engine.Installed && (game == null || !engine.Converted);
        if (setup) stop = game == null ? gameError ?? "Para começar, escolha o eboot.bin na pasta do jogo que você extraiu do seu PS4." : "Falta preparar o jogo. Leva alguns segundos.";
        if (stop == null && sys != null && !sys.Avx2) stop = "Este processador não tem AVX2, que o jogo exige.";
        if (stop == null && sys != null && !sys.Vulkan) stop = "Vulkan não encontrado. Atualize o driver da placa de vídeo.";
        if (stop != null) l.Add(stop); else if (!Directory.Exists(p.Translation)) l.Add("Tradução não encontrada: o jogo abre em inglês.");
        foreach (var t in l) { var b = Text(t, false, 13); b.Foreground = R("Escolha"); b.Margin = new Thickness(0, 6, 0, 0); s.Children.Add(b); }
        if (!playing) { B("BtJogar").IsEnabled = stop == null || setup; B("BtJogar").Content = !setup ? "Jogar" : game == null ? "Escolher o jogo" : "Preparar o jogo"; }
        F<TextBlock>("Versao").Text = engine.Version == "" ? "" : "Versão " + engine.Version;
    }
    void Home()
    {
        var l = F<StackPanel>("ListaNovidades"); l.Children.Clear(); var n = NewsFile.Read(p).FirstOrDefault(); F<Border>("Novidades").Visibility = n == null ? Visibility.Collapsed : Visibility.Visible;
        if (n != null) NewsBlock(l, n, "Novidades da versão " + n.Version);
    }
    void NewsBlock(Panel l, News n, string title)
    {
        l.Children.Add(new TextBlock { Text = title, FontFamily = (FontFamily)Window.FindResource("Nobre"), FontSize = 20, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var i in n.Items)
        {
            var d = new DockPanel { Margin = new Thickness(0, 3, 0, 3) }; d.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M4,0 L8,4 L4,8 L0,4 Z"), Fill = R("Ciano"), Margin = new Thickness(0, 7, 12, 0), VerticalAlignment = VerticalAlignment.Top });
            d.Children.Add(Text(i, false, 14)); l.Children.Add(d);
        }
    }

    /// O menu do jogo pediu para ir para a area de trabalho (ExitCode em bbport_so5_menu.cpp).
    const int LeaveAll = 40; bool leaving;

    /// O botao principal: na primeira vez escolhe e prepara o jogo; depois, joga.
    Task Main() { return game == null ? PickGame() : !engine.Converted ? Prepare() : Play(false); }
    async Task Prepare()
    {
        var bt = B("BtJogar"); bt.IsEnabled = false; bt.Content = "Preparando…"; var g = game;
        try { await Task.Run(() => engine.Prepare(g)); } finally { Status(); }
        Show(page); Start().Focus(); Toast("Tudo pronto. Aperte Jogar.");
    }

    async Task Play(bool test)
    {
        game = Game.Check(cfg.GameDir); engine.RequireStopped(); var bt = B("BtJogar");
        if (!test) { await Task.Run(() => saves.BackupIfChanged()); Prune(); }
        int code; Session x = engine.Play(game, test); playing = true; bool full = Window.WindowState == WindowState.Maximized; bt.IsEnabled = false; bt.Content = "Abrindo…"; lastExit = null;
        var ach = test ? null : RecompAchBridge.Start(p.User, engine.Version, game.Serial, p.Root);
        try
        {
            // O antivirus pode segurar a primeira abertura por alguns segundos: o launcher so sai da frente quando o jogo aparece.
            bool done = false; while (!done && !x.HasWindow) done = await Task.Run(() => x.Wait(250));
            if (!done) { bt.Content = "Jogando"; Window.WindowState = WindowState.Minimized; await Task.Run(() => x.Wait(-1)); }
            code = x.ExitCode;
        }
        finally { if (ach != null) ach.Dispose(); x.Dispose(); playing = false; if (Window.WindowState == WindowState.Minimized) Window.WindowState = full ? WindowState.Maximized : WindowState.Normal; Window.Activate(); Show(page); Start().Focus(); }
        if (code == LeaveAll) { leaving = true; Window.Close(); return; }
        lastExit = code; if (code == 0) return;
        var err = await Task.Run(() => Logs.FindError(Logs.ReadTail(x.Log, 4 << 20)));
        if (await Ask("O jogo fechou com um erro", (err ?? "Código de saída " + code) + "\n\nSeu save não foi alterado pelo launcher. Quer enviar o log para ajudar a corrigir?", "Enviar log")) await MakeReport(LauncherConfig.ValidRepo(cfg.Repo), code);
    }
    /// Mantem os 10 backups automaticos mais recentes. Os manuais nunca sao apagados.
    void Prune() { foreach (var b in saves.Backups().Where(x => x.Kind == "Automático").Skip(10)) File.Delete(b.File); }

    // ---- Saves ----

    void SavePage()
    {
        var all = saves.List(); var l = F<StackPanel>("ListaSaves"); l.Children.Clear(); B("BtBackup").IsEnabled = all.Count > 0;
        F<TextBlock>("ResumoSaves").Text = all.Count == 0 ? "Nenhum save ainda." : all.Count + (all.Count == 1 ? " save, " : " saves, ") + Files.Human(all.Sum(s => s.Size));
        if (all.Count == 0) l.Children.Add(Text("Jogue ou importe um save.", true, 14));
        foreach (var s in all) l.Children.Add(Row(Img(s.Icon, 224), s.Subtitle == "" ? s.Title : s.Subtitle, (s.Detail == "" ? "" : s.Detail.Replace("\n", ", ") + "\n") + s.Modified.ToString("dd/MM/yyyy HH:mm", br), Text(Files.Human(s.Size), true, 14)));
        var b = F<StackPanel>("ListaBackups"); b.Children.Clear(); var bs = saves.Backups();
        if (bs.Count == 0) b.Children.Add(Text("Um backup automático é feito antes de jogar, importar ou restaurar.", true, 14));
        foreach (var x in bs)
        {
            var f = x.File; b.Children.Add(Row(null, x.Date.ToString("dd/MM/yyyy HH:mm", br), x.Kind + ", " + Files.Human(x.Size), Small("Restaurar", "Restaurar backup de " + x.Date.ToString("g", br), () => Restore(f, x.Date)), Small("Abrir pasta", "Abrir pasta do backup", () => { OpenFolder(f); return Task.CompletedTask; })));
        }
    }
    async Task Backup() { engine.RequireStopped(); var f = await Task.Run(() => saves.Backup()); SavePage(); Toast(f == null ? "Não há saves para guardar." : "Backup criado: " + IOPath.GetFileName(f)); }
    async Task Restore(string f, DateTime d)
    {
        engine.RequireStopped();
        if (!await Ask("Restaurar este backup?", "Os saves voltam para o estado de " + d.ToString("dd/MM/yyyy HH:mm", br) + ". Os saves atuais são guardados antes, em um backup automático.", "Restaurar")) return;
        await Task.Run(() => saves.Restore(f)); SavePage(); Toast("Saves restaurados.");
    }
    Task ImportZip() { var d = new Microsoft.Win32.OpenFileDialog { Title = "Escolha o backup ou o save em ZIP", Filter = "Saves (*.zip)|*.zip|Todos os arquivos|*.*" }; return d.ShowDialog(Window) == true ? Import(d.FileName) : Task.CompletedTask; }
    Task ImportFolder() { using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Escolha a pasta do save", ShowNewFolderButton = false }) return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? Import(d.SelectedPath) : Task.CompletedTask; }
    async Task Import(string src)
    {
        engine.RequireStopped();
        if (!await Ask("Importar saves?", "Saves com o mesmo nome serão substituídos; um backup deste launcher substitui todos. Os atuais são guardados antes, em um backup automático.", "Importar")) return;
        string safety = null; int n = await Task.Run(() => saves.Import(src, out safety)); SavePage(); Toast(n == 1 ? "1 save importado." : n + " saves importados.");
    }

    // ---- Trofeus ----

    int filter; readonly HashSet<int> shown = new HashSet<int>(); Dictionary<int, BitmapSource> icons; string iconsOf;
    Task Filter(int f) { filter = f; F<Grid>("PagTrofeus").Children.OfType<ScrollViewer>().First().ScrollToTop(); TrophyPage(); return Task.CompletedTask; }
    BitmapSource TrophyIcon(int id)
    {
        var dir = game == null ? "" : game.Dir;
        if (icons == null || iconsOf != dir)
        {
            icons = new Dictionary<int, BitmapSource>(); iconsOf = dir;
            if (dir != "") foreach (var i in Trophies.Icons(dir))
                try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 160; b.StreamSource = new MemoryStream(i.Value); b.EndInit(); b.Freeze(); icons[i.Key] = b; }
                catch (Exception e) when (e is NotSupportedException || e is IOException || e is COMException) { }
        }
        BitmapSource r; return icons.TryGetValue(id, out r) ? r : null;
    }
    void TrophyPage()
    {
        var all = Trophies.List(p); int won = all.Count(t => t.Earned); var l = F<StackPanel>("ListaTrofeus"); l.Children.Clear();
        F<TextBlock>("ResumoTrofeus").Text = won + " de " + all.Count + " conquistados"; F<Border>("BarraTrofeus").Width = all.Count == 0 ? 0 : 200.0 * won / all.Count;
        var names = new[] { "BtTrofeusTodos", "BtTrofeusFaltam", "BtTrofeusGanhos" }; for (int i = 0; i < 3; i++) { B(names[i]).BorderBrush = R(i == filter ? "Ciano" : "Linha"); B(names[i]).Foreground = R(i == filter ? "Escolha" : "Tinta"); }
        if (all.Count == 0) { l.Children.Add(Text("Atualize o jogo para ver os troféus.", true, 14)); return; }
        var list = all.Where(t => filter == 0 || t.Earned == (filter == 2)).ToList();
        if (list.Count == 0) l.Children.Add(Text(filter == 2 ? "Nenhum troféu ainda. O jogo avisa quando você ganhar o primeiro." : "Você conquistou todos.", true, 15));
        for (int i = 0; i < list.Count; i++) l.Children.Add(TrophyRow(list[i], i));
    }
    static readonly Dictionary<char, Color> Grades = new Dictionary<char, Color> { { 'P', Color.FromRgb(190, 222, 255) }, { 'O', Color.FromRgb(240, 196, 70) }, { 'R', Color.FromRgb(196, 204, 214) }, { 'B', Color.FromRgb(200, 128, 76) } };
    Border TrophyRow(TrophyInfo t, int at)
    {
        bool secret = t.Hidden && !t.Earned && !shown.Contains(t.Id); Color c; if (!Grades.TryGetValue(t.Grade, out c)) c = Colors.Gray; var grade = new SolidColorBrush(c);
        var d = new DockPanel(); var icon = secret ? null : TrophyIcon(t.Id); FrameworkElement pic;
        if (icon != null) { pic = new Image { Source = icon, Opacity = t.Earned ? 1 : 0.45 }; RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality); }
        else pic = new Border { Background = R("Campo"), Opacity = 0.7, CornerRadius = new CornerRadius(32), Child = new TextBlock { Text = secret ? "?" : "", FontSize = 30, Foreground = R("Ciano"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        pic.Width = pic.Height = 64; pic.Margin = new Thickness(0, 2, 18, 0); pic.VerticalAlignment = VerticalAlignment.Top; d.Children.Add(pic);

        var side = new StackPanel { Margin = new Thickness(20, 2, 0, 0), MinWidth = 110 }; DockPanel.SetDock(side, Dock.Right); d.Children.Add(side);
        var g = Text(t.GradeName, false, 14); g.Foreground = grade; g.TextAlignment = TextAlignment.Right; side.Children.Add(g);
        var state = t.Earned ? (t.When == null ? "Conquistado" : t.When.Value.ToString("dd/MM/yyyy", br)) : t.Have >= 0 && !secret ? t.Have + " de " + t.Goal : "";
        if (state != "") { var n = Text(state, !t.Earned, 14); n.TextAlignment = TextAlignment.Right; n.Margin = new Thickness(0, 2, 0, 0); side.Children.Add(n); }
        if (secret) { var b = Small("Mostrar", "Mostrar o troféu escondido número " + (t.Id + 1), () => { shown.Add(t.Id); var box = Box(); double y = box.VerticalOffset; TrophyPage(); box.ScrollToVerticalOffset(y); Window.UpdateLayout(); var next = F<StackPanel>("ListaTrofeus").Children.OfType<Border>().Skip(at).Select(First).FirstOrDefault(x => x != null); if (next != null) next.Focus(); else Enter(); return Task.CompletedTask; }); b.Margin = new Thickness(0, 6, 0, 0); b.Padding = new Thickness(12, 4, 12, 4); b.HorizontalAlignment = HorizontalAlignment.Right; side.Children.Add(b); }

        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; s.Children.Add(Text(secret ? "Troféu escondido" : t.Name, false, 17));
        var asks = Text(secret ? "Revela um chefe ou um final da história." : t.Asks, secret, 14); asks.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(asks);
        if (!secret && !t.Earned) { var tip = Text(t.Tip, true, 14); tip.Margin = new Thickness(0, 4, 0, 0); s.Children.Add(tip); }
        if (!secret && !t.Earned && t.Missable) { var w = Text("Atenção: dá para perder nesta partida.", false, 14); w.Foreground = R("Escolha"); w.Margin = new Thickness(0, 4, 0, 0); s.Children.Add(w); }
        d.Children.Add(s);
        return new Border { Child = d, Padding = new Thickness(0, 12, 0, 12), BorderBrush = R("Fio"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    // ---- Enviar log ----

    void LogPage()
    {
        var l = F<StackPanel>("UltimaPartida"); l.Children.Clear(); var f = logs.Latest(); bool repo = LauncherConfig.ValidRepo(cfg.Repo);
        if (f == null) l.Children.Add(Text("Nenhuma partida registrada ainda.", true));
        else
        {
            var err = Logs.FindError(Logs.ReadTail(f.FullName, 1 << 20)); DateTime when; if (!DateTime.TryParseExact(f.Name.Substring(0, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) when = f.LastWriteTime;
            l.Children.Add(Row(null, "Última partida: " + when.ToString("dd/MM/yyyy HH:mm", br), (err == null ? "Nenhuma falha no registro." : "Falha encontrada: " + err) + "\n" + Files.Human(f.Length)));
        }
        B("BtIssue").IsEnabled = repo; F<TextBlock>("NotaRepo").Visibility = repo ? Visibility.Collapsed : Visibility.Visible;
    }
    async Task MakeReport(bool issue, int? code)
    {
        if (sys == null) sys = await Task.Run(() => SystemInfo.Read());
        var r = await Task.Run(() => logs.Build(game, engine.Version, sys, code));
        if (!issue) { OpenFolder(r.Zip); Toast("Arquivo criado: " + IOPath.GetFileName(r.Zip)); return; }
        var url = Logs.IssueUrl(cfg.Repo, r);
        if (!await Ask("Abrir o GitHub?", "O navegador abre a página de " + cfg.Repo + " com o texto preenchido, incluindo o modelo do processador e da placa de vídeo. Revise, anexe o ZIP que vai aparecer na pasta e envie. A página é pública.", "Abrir GitHub")) return;
        OpenFolder(r.Zip); Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    // ---- Atualizar ----

    void UpdatePage()
    {
        bool repo = LauncherConfig.ValidRepo(cfg.Repo); F<TextBlock>("TextoVersao").Text = !engine.Installed ? "O jogo ainda não está instalado." : engine.Version == "" ? "Versão desconhecida" : "Versão instalada: " + engine.Version;
        F<TextBlock>("NotaAtualizar").Text = repo ? "As versões novas vêm de github.com/" + cfg.Repo + ". Saves, tradução e efeitos compilados são mantidos." : "Informe antes o projeto do GitHub em Manutenção.";
        B("BtAtualizar").IsEnabled = repo; B("BtAtualizar").Content = engine.Installed ? "Procurar versão nova" : "Baixar o jogo";
        var l = F<StackPanel>("Historico"); l.Children.Clear();
        foreach (var n in NewsFile.Read(p)) { var s = new StackPanel { Margin = new Thickness(0, 18, 0, 0) }; NewsBlock(s, n, n.Version + (n.Date == "" ? "" : ", " + n.Date)); l.Children.Add(s); }
    }
    async Task Update()
    {
        engine.RequireStopped(); var up = new Updater(p); var r = await up.Latest(cfg.Repo);
        if (engine.Installed && r.Version.TrimStart('v') == engine.Version) { Toast("Você já está na versão mais recente."); return; }
        if (!await Ask("Baixar a versão " + r.Version.TrimStart('v') + "?", "São " + Files.Human(r.Size) + ", de github.com/" + cfg.Repo + ". Saves, tradução e efeitos compilados são mantidos.", "Baixar")) return;
        var bar = F<Grid>("Baixando"); bar.Visibility = Visibility.Visible;
        try { await up.Install(r, new Progress<double>(v => F<Border>("Progresso").Width = 500 * v), CancellationToken.None); }
        finally { bar.Visibility = Visibility.Collapsed; }
        Show(page); Toast("Versão " + engine.Version + " instalada. Feche e abra o launcher para usar o launcher novo.");
    }

    // ---- Manutencao ----

    void Maintenance()
    {
        var m = F<StackPanel>("ListaManut"); m.Children.Clear();
        var test = Small("Abrir com menu de teste", "Abrir o jogo com o menu de teste", () => Play(true)); test.IsEnabled = B("BtJogar").IsEnabled && game != null && engine.Converted;
        m.Children.Add(Row(null, "Menu de teste", "Abre o jogo com uma cópia do save. Dentro do jogo, segure L3 e aperte para baixo.", test));
        m.Children.Add(Row(null, "Pasta do jogo", game == null ? gameError ?? "Nenhuma escolhida." : game.Serial + ", versão " + game.Version + (game.HasPatch ? ", com update" : "") + "\n" + game.Dir, Small(cfg.GameDir == "" ? "Escolher" : "Trocar", "Escolher a pasta do jogo", PickGame)));
        var l = F<StackPanel>("ListaCache"); l.Children.Clear();
        foreach (var c in cache.List())
        {
            var it = c; var b = Small("Limpar", "Limpar " + c.Name, async () =>
            {
                engine.RequireStopped(); if (!await Ask("Limpar " + it.Name.ToLower(br) + "?", it.Warning + " Saves e configurações não são afetados.", "Limpar")) return;
                var n = await Task.Run(() => cache.Clear(it)); Maintenance(); Toast(Files.Human(n) + " liberados.");
            }); b.IsEnabled = c.Size > 0;
            var size = Text(Files.Human(c.Size), true, 14); size.VerticalAlignment = VerticalAlignment.Center; l.Children.Add(Row(null, c.Name, c.Note, size, b));
        }
        F<TextBox>("Repo").Text = cfg.Repo; SystemText();
    }
    async Task PickGame()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Abra a pasta extraída do PS4 e escolha o eboot.bin", Filter = "Jogo extraído (eboot.bin)|eboot.bin|Pacote do PS4 (*.pkg)|*.pkg", CheckFileExists = true };
        if (d.ShowDialog(Window) != true) return;
        var g = Game.Check(Game.Folder(d.FileName)); var missing = await Task.Run(() => Converter.Missing(g.Dir)); if (missing.Length > 0) throw new UserError("A pasta do jogo está incompleta. Falta: " + Converter.Some(missing) + ". Copie ou extraia o jogo de novo.");
        cfg.GameDir = g.Dir; cfg.Save(); LoadGame(); Show(page); if (engine.Installed && !engine.Converted) await Prepare(); else Toast("Jogo configurado: " + g.Serial);
    }
    void SystemText() { F<TextBlock>("TextoSistema").Text = sys == null ? "Lendo…" : sys.Os + "\n" + sys.Cpu + "\n" + sys.Gpu + "\n" + sys.Ram + " de memória"; }
    Task SaveRepo()
    {
        var r = F<TextBox>("Repo").Text.Trim(); if (r != "" && !LauncherConfig.ValidRepo(r)) throw new UserError("Use o formato dono/projeto, como aparece no endereço do GitHub.");
        cfg.Repo = r; cfg.Save(); Maintenance(); Toast(r == "" ? "Projeto removido." : "Projeto salvo."); return Task.CompletedTask;
    }

    // ---- Capturas para conferencia ----

    public void Capture(string dir)
    {
        Directory.CreateDirectory(dir);
        Window.Loaded += async (o, e) =>
        {
            await Task.Delay(2500);
            foreach (var t in Pages) { F<RadioButton>("Aba" + t).IsChecked = true; await Task.Delay(350); Snap(IOPath.Combine(dir, t + ".png")); }
            F<ScrollViewer>("PagManut").ScrollToEnd(); await Task.Delay(300); Snap(IOPath.Combine(dir, "Manut2.png"));
            var a = Ask("Restaurar este backup?", "Os saves voltam para o estado do backup. Os saves atuais são guardados antes, em um backup automático.", "Restaurar"); await Task.Delay(300); Snap(IOPath.Combine(dir, "Dialogo.png")); Close(false); await a; Window.Close();
        };
    }
    void Snap(string f)
    {
        var v = F<Grid>("Raiz"); var b = new RenderTargetBitmap((int)Window.ActualWidth, (int)Window.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(v);
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var s = File.Create(f)) e.Save(s);
    }
}
