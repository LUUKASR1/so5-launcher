// Interface do launcher. A janela vem de Janela.xaml, embutida no executavel.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using So5;
using IOPath = System.IO.Path;

[assembly: AssemblyTitle("Star Ocean 5 Launcher")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        bool first; using (var one = new Mutex(true, "so5-launcher-" + root.ToLowerInvariant().GetHashCode().ToString("X"), out first))
        {
            if (!first) return 0;
            var app = new Application();
            try
            {
                var ui = new Ui(new Paths(root));
                // "--capturas PASTA" grava uma imagem de cada tela e sai; usado para conferir o visual.
                int c = Array.IndexOf(args, "--capturas"); if (c >= 0 && c + 1 < args.Length) ui.Capture(args[c + 1]);
                return app.Run(ui.Window);
            }
            catch (Exception e) when (e is UserError || e is UnauthorizedAccessException || e is IOException)
            {
                MessageBox.Show(e.Message, "Star Ocean 5", MessageBoxButton.OK, MessageBoxImage.Error); return 1;
            }
        }
    }
}

class Ui
{
    public readonly Window Window;
    readonly Paths p; readonly LauncherConfig cfg; readonly Engine engine; readonly Saves saves; readonly Trophies trophies; readonly Cache cache; readonly Logs logs; readonly Dlc dlc;
    readonly CultureInfo br = CultureInfo.GetCultureInfo("pt-BR");
    GameInfo game; string gameError; SystemInfo sys; TaskCompletionSource<bool> dlg; bool busy, playing; IInputElement before;
    readonly DispatcherTimer toast = new DispatcherTimer();

    T F<T>(string n) where T : class { return (T)Window.FindName(n); }
    Button B(string n) { return F<Button>(n); }
    Brush R(string n) { return (Brush)Window.FindResource(n); }

    public Ui(Paths p)
    {
        this.p = p; cfg = new LauncherConfig(p); engine = new Engine(p); saves = new Saves(p); trophies = new Trophies(p); cache = new Cache(p); logs = new Logs(p); dlc = new Dlc(p);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Janela.xaml")) Window = (Window)XamlReader.Load(s);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icone.ico")) Window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

        B("Fechar").Click += (o, e) => Window.Close(); B("Minimizar").Click += (o, e) => Window.WindowState = WindowState.Minimized;
        foreach (var t in new[] { "Jogar", "Config", "Trofeus", "Saves", "Manut" }) { var name = t; F<RadioButton>("Aba" + t).Checked += (o, e) => Show(name); }
        toast.Tick += (o, e) => { toast.Stop(); F<Border>("Aviso").Visibility = Visibility.Collapsed; };
        B("DlgSim").Click += (o, e) => Close(true); B("DlgNao").Click += (o, e) => Close(false);
        Window.Closing += (o, e) => { if (busy && !playing) { e.Cancel = true; Toast("Aguarde a operação terminar."); } };

        On("BtJogar", Play); On("BtPasta", PickGame); On("BtBackup", Backup); On("BtImportarZip", ImportZip); On("BtImportarPasta", ImportFolder);
        On("BtResetTrofeus", ResetTrophies); On("BtRelatorio", () => MakeReport(false, null)); On("BtIssue", () => MakeReport(true, null)); On("BtRepo", SaveRepo); On("BtAtualizar", Update);
        Stars(); LoadGame(); Home();
        Window.Loaded += async (o, e) => { sys = await Task.Run(() => SystemInfo.Read()); Home(); SystemText(); };
    }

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
        B("DlgNao").Visibility = cancel ? Visibility.Visible : Visibility.Collapsed; before = System.Windows.Input.Keyboard.FocusedElement;
        F<Grid>("Dialogo").Visibility = Visibility.Visible; B(cancel ? "DlgNao" : "DlgSim").Focus();
        dlg = new TaskCompletionSource<bool>(); return dlg.Task;
    }
    void Close(bool v) { F<Grid>("Dialogo").Visibility = Visibility.Collapsed; if (before != null) before.Focus(); if (dlg != null) dlg.TrySetResult(v); }
    void Toast(string t) { F<TextBlock>("AvisoTexto").Text = t; F<Border>("Aviso").Visibility = Visibility.Visible; toast.Interval = TimeSpan.FromSeconds(Math.Max(4, t.Length / 14.0)); toast.Stop(); toast.Start(); }

    void Show(string t)
    {
        foreach (var n in new[] { "Jogar", "Config", "Trofeus", "Saves", "Manut" }) F<FrameworkElement>("Pag" + n).Visibility = n == t ? Visibility.Visible : Visibility.Collapsed;
        F<Rectangle>("Corpo").Visibility = t == "Jogar" ? Visibility.Collapsed : Visibility.Visible;
        try { if (t == "Jogar") Home(); else if (t == "Config") Settings(); else if (t == "Trofeus") TrophyPage(); else if (t == "Saves") SavePage(); else Maintenance(); }
        catch (Exception e) when (e is UserError || e is IOException || e is UnauthorizedAccessException) { Toast(e.Message); }
    }

    void Stars()
    {
        var c = F<Canvas>("Estrelas"); var r = new Random(5);
        for (int i = 0; i < 230; i++)
        {
            double y = Math.Pow(r.NextDouble(), 1.4) * 460, s = r.NextDouble() < 0.08 ? 2.8 : 1 + r.NextDouble() * 0.9;
            var e = new Ellipse { Width = s, Height = s, Fill = Brushes.White, Opacity = (0.35 + r.NextDouble() * 0.6) * (1 - y / 620) };
            Canvas.SetLeft(e, r.NextDouble() * 2200); Canvas.SetTop(e, y); c.Children.Add(e);
        }
    }

    static BitmapImage Img(string f, int width)
    {
        if (f == null) return null;
        try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreImageCache; b.DecodePixelWidth = width; b.UriSource = new Uri(f); b.EndInit(); b.Freeze(); return b; }
        catch (Exception e) when (e is NotSupportedException || e is IOException || e is ArgumentException || e is System.Runtime.InteropServices.COMException) { return null; }
    }
    TextBlock Text(string t, bool soft = false, double size = 15) { return new TextBlock { Text = t, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = R(soft ? "Suave" : "Tinta") }; }

    /// Linha de lista: imagem opcional, dois textos e um controle a direita.
    Border Row(ImageSource img, string title, string note, params UIElement[] right)
    {
        var d = new DockPanel();
        var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
        foreach (var x in right) side.Children.Add(x); DockPanel.SetDock(side, Dock.Right); d.Children.Add(side);
        if (img != null) d.Children.Add(new Image { Source = img, Width = 64, Height = 64, Margin = new Thickness(0, 0, 18, 0), Stretch = Stretch.Uniform });
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; var h = Text(title, false, 16); s.Children.Add(h);
        if (!string.IsNullOrEmpty(note)) { var n = Text(note, true, 14); n.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(n); }
        d.Children.Add(s);
        return new Border { Child = d, Padding = new Thickness(0, 11, 0, 11), BorderBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x40, 0x5F)), BorderThickness = new Thickness(0, 0, 0, 1) };
    }
    Button Small(string t, string label, Func<Task> f) { var b = new Button { Content = t, Margin = new Thickness(8, 0, 0, 0) }; AutomationProperties.SetName(b, label); b.Click += async (o, e) => await Do(f); return b; }
    static void OpenFolder(string file) { Process.Start("explorer.exe", "/select,\"" + file + "\"").Dispose(); }

    // ---- Jogar ----

    void LoadGame()
    {
        game = null; gameError = null;
        if (cfg.GameDir != "") try { game = Game.Check(cfg.GameDir); } catch (Exception e) when (e is UserError || e is IOException || e is UnauthorizedAccessException) { gameError = e.Message; }
        // Icone e fundo vem da copia do proprio jogador; o launcher nao distribui arte do jogo.
        var icon = game == null ? null : Img(game.Icon, 192); var back = game == null ? null : Img(game.Background, 1920);
        F<Image>("Icone").Source = icon; F<Image>("Icone").Visibility = icon == null ? Visibility.Collapsed : Visibility.Visible;
        F<Image>("Fundo").Source = back; F<Image>("Fundo").Visibility = back == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Home()
    {
        var s = F<StackPanel>("Situacao"); s.Children.Clear();
        Action<bool, string> line = (good, t) =>
        {
            var d = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
            d.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(good ? "M1,7 L6,12 L15,2" : "M8,1 L8,9 M8,12.5 L8,14"), Stroke = R(good ? "Mar" : "Aurora"), StrokeThickness = 2.4, Width = 16, Height = 16, Margin = new Thickness(0, 3, 12, 0), VerticalAlignment = VerticalAlignment.Top });
            d.Children.Add(Text(t)); s.Children.Add(d);
        };
        line(engine.Installed, engine.Installed ? "Motor instalado" + (cfg.EngineVersion == "" ? "" : " (" + cfg.EngineVersion + ")") : "O motor ainda não está instalado");
        line(game != null, game != null ? game.Serial + ", versão " + game.Version + (game.HasPatch ? ", com update" : "") : gameError ?? "Escolha a pasta CUSA03219 extraída do seu PS4");
        if (game != null)
        {
            if (dlc.Custom != "" && !Directory.Exists(dlc.Custom)) line(false, "A pasta de DLC não foi encontrada. O jogo abre sem ela");
            else { int n = dlc.List(game.Serial).Count(x => x.Problem == null); if (n > 0) line(true, n == 1 ? "1 DLC pronta" : n + " DLCs prontas"); }
        }
        if (sys != null && !sys.Avx2) line(false, "Este processador não tem AVX2, que o motor exige");
        if (sys != null && !sys.Vulkan) line(false, "Vulkan não encontrado. Atualize o driver da placa de vídeo");
        B("BtJogar").IsEnabled = engine.Installed && game != null && (sys == null || sys.Avx2 && sys.Vulkan);
        B("BtPasta").Content = cfg.GameDir == "" ? "Escolher pasta do jogo" : "Trocar pasta do jogo";
    }

    Task PickGame()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Abra a pasta extraída do PS4 e escolha o eboot.bin", Filter = "eboot.bin|eboot.bin", CheckFileExists = true };
        if (d.ShowDialog(Window) != true) return Task.CompletedTask;
        var g = Game.Check(IOPath.GetDirectoryName(d.FileName)); cfg.GameDir = g.Dir; cfg.Save(); LoadGame(); Home(); Toast("Jogo configurado: " + g.Serial);
        return Task.CompletedTask;
    }

    async Task Play()
    {
        game = Game.Check(cfg.GameDir);
        await Task.Run(() => saves.Backup(true)); Prune();
        int code; var start = DateTime.UtcNow; var x = engine.Play(game);
        using (x) { Window.WindowState = WindowState.Minimized; B("BtJogar").Content = "Jogando"; playing = true; try { await Task.Run(() => x.WaitForExit()); } finally { playing = false; } code = x.ExitCode; }
        B("BtJogar").Content = "Jogar"; Window.WindowState = WindowState.Normal; Window.Activate();
        // So vale o log desta execucao.
        var latest = logs.Latest(); if (latest != null && latest.LastWriteTimeUtc < start) latest = null;
        var log = latest == null ? "" : await Task.Run(() => Logs.ReadTail(latest.FullName, 4 << 20)); var err = Logs.FindError(log);
        if (code != 0 || Logs.EndsInError(log))
            if (await Ask("O jogo fechou com um erro", (err ?? "Código de saída 0x" + code.ToString("X8")) + "\n\nQuer criar um relatório para enviar?", "Criar relatório")) await MakeReport(LauncherConfig.ValidRepo(cfg.Repo), code);
    }
    /// Mantem os 10 backups automaticos mais recentes. Os manuais nunca sao apagados.
    void Prune() { foreach (var b in saves.Backups().Where(x => x.Kind == "Automático").Skip(10)) File.Delete(b.File); }

    // ---- Configuracoes ----

    static readonly KeyValuePair<string, object>[] Languages = { K("Inglês", 1), K("Japonês", 0), K("Francês", 2), K("Espanhol", 3), K("Alemão", 4), K("Italiano", 5), K("Português (Brasil)", 17), K("Português (Portugal)", 7) };
    static KeyValuePair<string, object> K(string n, object v) { return new KeyValuePair<string, object>(n, v); }

    void Settings()
    {
        var l = F<StackPanel>("ListaConfig"); l.Children.Clear();
        Action<string> sec = t => l.Children.Add(new TextBlock { Text = t, Style = (Style)Window.FindResource("Secao") });
        sec("Vídeo");
        Choice(l, "Modo de tela", null, "GPU", "full_screen_mode", "Windowed", v => { var c = new EngineConfig(p); c.Set("GPU", "full_screen_mode", v); c.Set("GPU", "full_screen", (string)v != "Windowed"); return c; }, K("Janela", "Windowed"), K("Tela cheia", "Fullscreen"), K("Tela cheia sem bordas", "Fullscreen (Borderless)"));
        var e0 = new EngineConfig(p); int w = e0.Get("GPU", "window_width", 1280), h = e0.Get("GPU", "window_height", 720);
        var sizes = new[] { "1280x720", "1600x900", "1920x1080", "2560x1440", "3840x2160" }.Union(new[] { w + "x" + h }).Select(x => K(x.Replace("x", " × "), x)).ToArray();
        Add(l, "Tamanho da janela", "Não muda a resolução interna do jogo.", Combo("Tamanho da janela", sizes, w + "x" + h, v => { var a = ((string)v).Split('x'); var c = new EngineConfig(p); c.Set("GPU", "window_width", int.Parse(a[0])); c.Set("GPU", "window_height", int.Parse(a[1])); return c; }));
        Choice(l, "Sincronização", "G-Sync e FreeSync são ligados no painel da placa de vídeo.", "GPU", "present_mode", "Mailbox", null, K("Baixa latência", "Mailbox"), K("V-Sync", "Fifo"), K("Desligada", "Immediate"));
        Switch(l, "FSR 1", "Amplia a imagem quando a janela é maior que a do jogo.", "GPU", "fsr_enabled", false);
        Switch(l, "Nitidez do FSR", null, "GPU", "rcas_enabled", true);
        Switch(l, "HDR", "Só funciona se o jogo e o monitor aceitarem.", "GPU", "hdr_allowed", false);
        Switch(l, "Guardar shaders em disco", "Pode reduzir engasgos ao repetir cenas. Ainda não medido neste jogo.", "Vulkan", "pipeline_cache_enabled", false);
        sec("Áudio"); Volume(l);
        Choice(l, "Saída de som", null, "Audio", "audio_backend", 0, null, K("Padrão (SDL)", 0), K("OpenAL", 1));
        sec("Controle, teclado e mouse");
        Switch(l, "Sensor de movimento", null, "Input", "motion_controls_enabled", true);
        Switch(l, "Controle ativo com a janela em segundo plano", null, "Input", "background_controller_input", false);
        Choice(l, "Ponteiro do mouse", null, "Input", "cursor_state", 1, null, K("Sempre visível", 0), K("Some quando parado", 1), K("Sempre oculto", 2));
        var ini = IOPath.Combine(p.User, "input_config", "default.ini");
        var map = Small("Abrir mapeamento", "Abrir arquivo de mapeamento de teclas", () => { if (!File.Exists(ini)) throw new UserError("O arquivo de teclas é criado na primeira vez que o jogo abre."); Process.Start("notepad.exe", "\"" + ini + "\"").Dispose(); return Task.CompletedTask; });
        Add(l, "Teclas e botões", "Arquivo de texto usado pelo motor.", map);
        DlcRows(l, sec);
        sec("Sistema");
        Choice(l, "Idioma do sistema", "O jogo só usa os idiomas que ele traz.", "General", "console_language", 1, null, Languages);
        Switch(l, "Mostrar FPS", null, "General", "show_fps_counter", false);
        Switch(l, "Avisos de troféu", null, "General", "notification_popup_disabled", false, true);
        Switch(l, "Gravar o log na hora", "Registra melhor os travamentos, mas pode custar desempenho.", "Log", "sync", true);
    }
    void DlcRows(Panel l, Action<string> sec)
    {
        sec("Conteúdo extra"); string dir = dlc.Custom; var pick = Small(dir == "" ? "Escolher pasta" : "Trocar pasta", "Escolher pasta de DLC", PickDlc);
        var note = game == null ? "Escolha antes a pasta do jogo, na aba Jogar." : dir == "" ? "Opcional. Escolha a pasta com as DLCs extraídas do seu PS4." : Directory.Exists(dir) ? dir : dir + "\nEsta pasta não foi encontrada.";
        pick.IsEnabled = game != null;
        if (dir == "") Add(l, "Pasta de DLC", note, pick);
        else l.Children.Add(Row(null, "Pasta de DLC", note, pick, Small("Não usar", "Não usar pasta de DLC", () => { engine.RequireStopped(); dlc.Clear(); Settings(); Toast("DLC desligada. Nenhum arquivo foi apagado."); return Task.CompletedTask; })));
        if (game != null) foreach (var x in dlc.List(game.Serial)) l.Children.Add(Row(Img(x.Icon, 128), x.Title, x.Problem ?? "Pronta para o jogo"));
    }
    Task PickDlc()
    {
        engine.RequireStopped();
        using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Escolha a pasta que contém " + game.Serial + " com as DLCs extraídas", ShowNewFolderButton = false, SelectedPath = dlc.Custom })
        {
            if (d.ShowDialog() != System.Windows.Forms.DialogResult.OK) return Task.CompletedTask;
            var r = dlc.Choose(d.SelectedPath, game.Serial); int bad = r.Count(x => x.Problem != null), good = r.Count - bad; Settings();
            Toast((good == 1 ? "1 DLC pronta." : good + " DLCs prontas.") + (bad == 0 ? "" : " Veja na lista as que precisam de atenção."));
        }
        return Task.CompletedTask;
    }
    void Add(Panel l, string title, string note, UIElement c) { l.Children.Add(Row(null, title, note, c)); }
    void Apply(Func<EngineConfig> f) { try { engine.RequireStopped(); f().Save(); } catch (Exception e) when (e is UserError || e is IOException || e is UnauthorizedAccessException) { Toast(e.Message); Settings(); } }

    void Switch(Panel l, string title, string note, string g, string k, bool def, bool invert = false)
    {
        var c = new CheckBox { IsChecked = new EngineConfig(p).Get(g, k, def) != invert }; AutomationProperties.SetName(c, title);
        // Checked/Unchecked, e nao Click: leitores de tela mudam a chave sem gerar clique.
        RoutedEventHandler save = (o, e) => { bool v = c.IsChecked == true; Apply(() => { var x = new EngineConfig(p); x.Set(g, k, v != invert); return x; }); };
        c.Checked += save; c.Unchecked += save; Add(l, title, note, c);
    }
    void Choice<T>(Panel l, string title, string note, string g, string k, T def, Func<object, EngineConfig> save, params KeyValuePair<string, object>[] items)
    {
        object cur = new EngineConfig(p).Get(g, k, def); if (!items.Any(i => i.Value.Equals(cur))) items = items.Concat(new[] { K("Outro (" + cur + ")", cur) }).ToArray();
        Add(l, title, note, Combo(title, items, cur, save ?? (v => { var x = new EngineConfig(p); x.Set(g, k, v); return x; })));
    }
    ComboBox Combo(string name, KeyValuePair<string, object>[] items, object cur, Func<object, EngineConfig> save)
    {
        var c = new ComboBox(); AutomationProperties.SetName(c, name); foreach (var i in items) c.Items.Add(new ComboBoxItem { Content = i.Key, Tag = i.Value });
        c.SelectedIndex = Array.FindIndex(items, i => i.Value.Equals(cur)); c.SelectionChanged += (o, e) => { var it = c.SelectedItem as ComboBoxItem; if (it != null) Apply(() => save(it.Tag)); };
        c.PreviewMouseWheel += (o, e) => { if (!c.IsDropDownOpen) { e.Handled = true; F<ScrollViewer>("PagConfig").ScrollToVerticalOffset(F<ScrollViewer>("PagConfig").VerticalOffset - e.Delta); } };
        return c;
    }
    void Volume(Panel l)
    {
        int v = new EngineConfig(p).Get("General", "volume_slider", 100); var t = new TextBlock { Text = v + "%", Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var s = new Slider { Minimum = 0, Maximum = Math.Max(100, v), Value = v, SmallChange = 5, LargeChange = 10 }; AutomationProperties.SetName(s, "Volume");
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; wait.Tick += (o, e) => { wait.Stop(); int n = (int)Math.Round(s.Value); Apply(() => { var c = new EngineConfig(p); c.Set("General", "volume_slider", n); return c; }); };
        s.ValueChanged += (o, e) => { t.Text = Math.Round(s.Value) + "%"; wait.Stop(); wait.Start(); };
        l.Children.Add(Row(null, "Volume", null, s, t));
    }

    // ---- Trofeus ----

    void TrophyPage()
    {
        var l = F<StackPanel>("ListaTrofeus"); l.Children.Clear(); var all = trophies.List(new EngineConfig(p).Get("General", "console_language", 1)); int got = all.Count(t => t.Unlocked);
        F<TextBlock>("ResumoTrofeus").Text = all.Count == 0 ? "Os troféus aparecem aqui depois que o jogo abrir pela primeira vez. O motor precisa da chave de troféus do seu PS4 para lê-los." : got + " de " + all.Count + " conquistados";
        F<Grid>("BarraTrofeus").Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible; F<Border>("FeitoTrofeus").Width = all.Count == 0 ? 0 : 420.0 * got / all.Count; B("BtResetTrofeus").IsEnabled = got > 0;
        var grade = new Dictionary<string, string> { { "P", "Platina" }, { "G", "Ouro" }, { "S", "Prata" }, { "B", "Bronze" } };
        var color = new Dictionary<string, Color> { { "P", Color.FromRgb(0xCF, 0xE6, 0xF5) }, { "G", Color.FromRgb(0xF4, 0xC5, 0x4F) }, { "S", Color.FromRgb(0xC3, 0xCB, 0xD3) }, { "B", Color.FromRgb(0xD8, 0x94, 0x63) } };
        foreach (var t in all.OrderByDescending(t => t.Unlocked).ThenBy(t => t.Id))
        {
            bool secret = t.Hidden && !t.Unlocked; string g; grade.TryGetValue(t.Grade, out g); Color c; if (!color.TryGetValue(t.Grade, out c)) c = Colors.Gray;
            var tag = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Width = 190 }; tag.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(c), Margin = new Thickness(0, 1, 9, 0) });
            tag.Children.Add(Text((g ?? "Troféu") + (t.Unlocked ? (t.When == null ? "" : ", " + t.When.Value.ToString("dd/MM/yyyy", br)) : ""), true, 14));
            var r = Row(Img(secret ? null : t.Icon, 128), secret ? "Troféu oculto" : t.Name, secret ? "Continue jogando para descobrir." : t.Detail, tag); if (!t.Unlocked) r.Opacity = 0.62; l.Children.Add(r);
        }
    }
    async Task ResetTrophies()
    {
        engine.RequireStopped();
        if (!await Ask("Resetar todos os troféus?", "O progresso volta a zero. Uma cópia do progresso atual fica na pasta de backups.", "Resetar")) return;
        var z = await Task.Run(() => trophies.Reset()); TrophyPage(); Toast(z == null ? "Não havia progresso para resetar." : "Troféus resetados. Cópia guardada em " + IOPath.GetFileName(z));
    }

    // ---- Saves ----

    void SavePage()
    {
        var all = saves.List(); var l = F<StackPanel>("ListaSaves"); l.Children.Clear(); B("BtBackup").IsEnabled = all.Count > 0;
        F<TextBlock>("ResumoSaves").Text = all.Count == 0 ? "Nenhum save ainda. Jogue ou importe um save descriptografado." : all.Count + (all.Count == 1 ? " save, " : " saves, ") + Files.Human(all.Sum(s => s.Size));
        foreach (var s in all) l.Children.Add(Row(Img(s.Icon, 128), s.Title + (s.Subtitle == "" ? "" : ", " + s.Subtitle), (s.Detail == "" ? "" : s.Detail + "\n") + s.Name + ", " + s.Modified.ToString("dd/MM/yyyy HH:mm", br), Text(Files.Human(s.Size), true, 14)));
        var b = F<StackPanel>("ListaBackups"); b.Children.Clear(); var bs = saves.Backups();
        if (bs.Count == 0) b.Children.Add(Text("Um backup automático é feito antes de jogar, importar ou restaurar.", true, 14));
        foreach (var x in bs)
        {
            var f = x.File; b.Children.Add(Row(null, x.Date.ToString("dd/MM/yyyy HH:mm", br), x.Kind + ", " + Files.Human(x.Size), Small("Abrir pasta", "Abrir pasta do backup", () => { OpenFolder(f); return Task.CompletedTask; }), Small("Restaurar", "Restaurar backup de " + x.Date.ToString("g", br), () => Restore(f, x.Date))));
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
    Task ImportFolder() { using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Escolha a pasta do save descriptografado", ShowNewFolderButton = false }) return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? Import(d.SelectedPath) : Task.CompletedTask; }
    async Task Import(string src)
    {
        engine.RequireStopped();
        if (!await Ask("Importar saves?", "Saves com o mesmo nome serão substituídos; um backup do launcher substitui todos. Os atuais são guardados antes, em um backup automático.", "Importar")) return;
        string safety = null; int n = await Task.Run(() => saves.Import(src, out safety)); SavePage(); Toast(n == 1 ? "1 save importado." : n + " saves importados.");
    }

    // ---- Manutencao ----

    void Maintenance()
    {
        var l = F<StackPanel>("ListaCache"); l.Children.Clear();
        foreach (var c in cache.List())
        {
            var it = c; var b = Small("Limpar", "Limpar " + c.Name, async () =>
            {
                engine.RequireStopped(); if (!await Ask("Limpar " + it.Name.ToLower(br) + "?", it.Note + " Saves, troféus e configurações não são afetados.", "Limpar")) return;
                var n = await Task.Run(() => cache.Clear(it)); Maintenance(); Toast(Files.Human(n) + " liberados.");
            }); b.IsEnabled = c.Size > 0;
            var size = Text(Files.Human(c.Size), true, 14); size.VerticalAlignment = VerticalAlignment.Center; l.Children.Add(Row(null, c.Name, c.Note, size, b));
        }
        F<TextBlock>("TextoMotor").Text = engine.Installed ? "Instalado" + (cfg.EngineVersion == "" ? "." : ": " + cfg.EngineVersion + ".") : "Não instalado.";
        F<TextBox>("Repo").Text = cfg.Repo; bool repo = LauncherConfig.ValidRepo(cfg.Repo); B("BtAtualizar").IsEnabled = repo; B("BtIssue").IsEnabled = repo; F<TextBlock>("NotaRepo").Visibility = repo ? Visibility.Collapsed : Visibility.Visible; B("BtAtualizar").Content = engine.Installed ? "Atualizar motor" : "Baixar motor"; SystemText();
    }
    void SystemText() { F<TextBlock>("TextoSistema").Text = sys == null ? "Lendo…" : sys.Os + "\n" + sys.Cpu + "\n" + sys.Gpu + "\n" + sys.Ram + " de memória"; }
    Task SaveRepo()
    {
        var r = F<TextBox>("Repo").Text.Trim(); if (r != "" && !LauncherConfig.ValidRepo(r)) throw new UserError("Use o formato dono/projeto, como aparece no endereço do GitHub.");
        cfg.Repo = r; cfg.Save(); Maintenance(); Toast(r == "" ? "Projeto removido." : "Projeto salvo."); return Task.CompletedTask;
    }
    async Task MakeReport(bool issue, int? code)
    {
        if (sys == null) sys = await Task.Run(() => SystemInfo.Read());
        var r = await Task.Run(() => logs.Build(game, cfg.EngineVersion, sys, code));
        if (!issue) { OpenFolder(r.Zip); Toast("Relatório criado: " + IOPath.GetFileName(r.Zip)); return; }
        var url = Logs.IssueUrl(cfg.Repo, r);
        if (!await Ask("Abrir o GitHub?", "O navegador abre a página de " + cfg.Repo + " com o texto preenchido, incluindo o modelo do processador e da placa de vídeo. Revise, anexe o ZIP que vai aparecer na pasta e envie. A página é pública.", "Abrir GitHub")) return;
        OpenFolder(r.Zip); Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
    async Task Update()
    {
        engine.RequireStopped(); var up = new Updater(p); var r = await up.Latest(cfg.Repo);
        if (engine.Installed && r.Version == cfg.EngineVersion) { Toast("O motor já está na versão mais recente."); return; }
        if (!await Ask("Baixar o motor " + r.Version + "?", "São " + Files.Human(r.Size) + ", de github.com/" + cfg.Repo + ". Saves e configurações são mantidos.", "Baixar")) return;
        F<RadioButton>("AbaJogar").IsChecked = true; var bar = F<Grid>("Baixando"); bar.Visibility = Visibility.Visible;
        try { await up.Install(r, new Progress<double>(v => F<Border>("Progresso").Width = 500 * v), CancellationToken.None); cfg.EngineVersion = r.Version; cfg.Save(); }
        finally { bar.Visibility = Visibility.Collapsed; }
        Home(); Toast("Motor " + r.Version + " instalado.");
    }

    // ---- Capturas para conferencia ----

    public void Capture(string dir)
    {
        Directory.CreateDirectory(dir);
        Window.Loaded += async (o, e) =>
        {
            await Task.Delay(2500);
            foreach (var t in new[] { "Jogar", "Config", "Trofeus", "Saves", "Manut" }) { F<RadioButton>("Aba" + t).IsChecked = true; await Task.Delay(350); Snap(IOPath.Combine(dir, t + ".png")); }
            F<ScrollViewer>("PagConfig").ScrollToEnd(); F<RadioButton>("AbaConfig").IsChecked = true; await Task.Delay(300); F<ScrollViewer>("PagConfig").ScrollToEnd(); await Task.Delay(300); Snap(IOPath.Combine(dir, "Config2.png"));
            var a = Ask("Restaurar este backup?", "Os saves voltam para o estado do backup. Os saves atuais são guardados antes, em um backup automático.", "Restaurar"); await Task.Delay(300); Snap(IOPath.Combine(dir, "Dialogo.png")); Close(false); await a; Window.Close();
        };
    }
    void Snap(string f)
    {
        var v = F<Grid>("Raiz"); var b = new RenderTargetBitmap((int)v.ActualWidth, (int)v.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(v);
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var s = File.Create(f)) e.Save(s);
    }
}
