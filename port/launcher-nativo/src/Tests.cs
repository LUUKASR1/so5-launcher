// Testes da logica com arquivos de exemplo gerados aqui. Nenhum dado do jogo e usado.
// Uso: testes.exe <pasta-temporaria> <motor-falso.exe> <nativo\rodar.sh>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using So5;

static class Tests
{
    static int ok, bad; static string tmp, fake, rodar;

    static void Is(bool c, string what) { if (c) ok++; else { bad++; Console.WriteLine("  FALHOU: " + what); } }
    static void Fails(Action a, string contains, string what)
    {
        try { a(); Is(false, what + " (não deu erro)"); }
        catch (UserError e) { Is(e.Message.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0, what + " -> " + e.Message); }
    }
    static void Run(string name, Action a)
    {
        int b = bad;
        try { a(); } catch (Exception e) { bad++; Console.WriteLine("  EXCEÇÃO em " + name + ": " + e); }
        Console.WriteLine((b == bad ? "ok      " : "FALHOU  ") + name);
    }
    static Paths New() { return new Paths(Path.Combine(tmp, Guid.NewGuid().ToString("N").Substring(0, 8))); }
    static void W(string f, string t) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, t); }

    public static byte[] Sfo(params string[] kv)
    {
        int n = kv.Length / 2; var keys = new MemoryStream(); var data = new MemoryStream(); var idx = new MemoryStream(); var bi = new BinaryWriter(idx);
        for (int i = 0; i < n; i++)
        {
            byte[] k = Encoding.UTF8.GetBytes(kv[2 * i] + "\0"), v = Encoding.UTF8.GetBytes(kv[2 * i + 1] + "\0");
            bi.Write((ushort)keys.Length); bi.Write((byte)4); bi.Write((byte)2); bi.Write(v.Length); bi.Write(v.Length); bi.Write((int)data.Length);
            keys.Write(k, 0, k.Length); data.Write(v, 0, v.Length);
        }
        var o = new MemoryStream(); var w = new BinaryWriter(o);
        w.Write(new byte[] { 0, (byte)'P', (byte)'S', (byte)'F' }); w.Write(0x101); w.Write(20 + n * 16); w.Write(20 + n * 16 + (int)keys.Length); w.Write(n);
        w.Write(idx.ToArray()); w.Write(keys.ToArray()); w.Write(data.ToArray());
        return o.ToArray();
    }
    /// Save no formato deste port: NOME e NOME.sce_sys.
    static string Save(string dir, string content)
    {
        W(Path.Combine(dir, "DATA.BIN"), content); Directory.CreateDirectory(dir + ".sce_sys");
        File.WriteAllBytes(Path.Combine(dir + ".sce_sys", "param.bin"), SaveMeta.FromSfo(new Dictionary<string, object> { { "MAINTITLE", "Dados do jogo" }, { "SUBTITLE", "Exemplo" }, { "DETAIL", "Nível 10" } }, DateTime.UtcNow));
        return dir;
    }
    /// Save descriptografado do PS4 ou do shadPS4: NOME\sce_sys\param.sfo.
    static string Ps4(string dir, string content, string serial = "CUSA03219", string name = "SAVE00")
    {
        W(Path.Combine(dir, "DATA.BIN"), content); Directory.CreateDirectory(Path.Combine(dir, "sce_sys")); W(Path.Combine(dir, "sce_sys", "icon0.png"), "icone");
        File.WriteAllBytes(Path.Combine(dir, "sce_sys", "param.sfo"), Sfo("TITLE_ID", serial, "SAVEDATA_DIRECTORY", name, "MAINTITLE", "Título", "SUBTITLE", "Exemplo", "DETAIL", "Nível 10"));
        File.SetLastWriteTimeUtc(Path.Combine(dir, "sce_sys", "param.sfo"), new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc)); return dir;
    }
    static string SlotDir(Paths p, string user = "1", string name = "SAVE00") { return Path.Combine(p.SaveRoot, user, "CUSA03219", name); }
    static string Data(string slot) { return File.ReadAllText(Path.Combine(slot, "DATA.BIN")); }

    static int Main(string[] a)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        tmp = Path.Combine(Path.GetFullPath(a[0]), "t" + Process.GetCurrentProcess().Id); fake = a[1]; rodar = a[2];
        Directory.CreateDirectory(tmp);
        try
        {
            Run("configuração do launcher", Config);
            Run("validação da pasta do jogo", GameCheck);
            Run("dados da lista de saves", Meta);
            Run("backup e restauração de saves", BackupRestore);
            Run("backup corrompido ou malicioso é recusado", BadBackups);
            Run("restauração desfaz tudo se falhar no meio", Rollback);
            Run("importação de saves", Import);
            Run("limpeza de cache não toca em saves", CacheTest);
            Run("logs: erro, privacidade e issue", LogTest);
            Run("novidades", NewsTest);
            Run("troféus: lista, datas, contagens e imagens", TrophyTest);
            Run("repetição dos botões do controle", PadTest);
            Run("atualização com verificação", UpdateTest);
            Run("opções iguais às de rodar.sh", OptionsTest);
            Run("converter o jogo", ConvertTest);
            Run("abrir o jogo", PlayTest);
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        Console.WriteLine("\n" + ok + " verificações passaram, " + bad + " falharam");
        return bad == 0 ? 0 : 1;
    }

    static void Config()
    {
        var p = New(); W(p.LauncherConfig, "{\"novo\":[1,{\"x\":\"a,b:{\\\"c\\\"}\"}],\"vazio\":[],\"repositorio\":\"dono/projeto\"}");
        Is(new LauncherConfig(New()).Repo == LauncherConfig.DefaultRepo, "projeto do port já configurado");
        var c = new LauncherConfig(p); Is(c.Repo == "dono/projeto" && c.GameDir == "", "lê"); c.GameDir = "D:\\Jogos\\Ação"; c.Save();
        var t = File.ReadAllText(p.LauncherConfig); Is(t.Contains("\"vazio\": []"), "mantém o que não conhece"); c = new LauncherConfig(p); Is(c.GameDir == "D:\\Jogos\\Ação" && c.Repo == "dono/projeto", "relê o que gravou");
        Is((string)((Dictionary<string, object>)((object[])Json.Read(p.LauncherConfig)["novo"])[1])["x"] == "a,b:{\"c\"}", "texto com símbolos intacto");
        W(p.LauncherConfig, "{quebrado"); Fails(() => new LauncherConfig(p), "corrompido", "configuração quebrada avisa");
    }

    static void GameCheck()
    {
        var p = New(); var g = Path.Combine(p.Root, "CUSA03219"); Fails(() => Game.Check(g), "não foi encontrada", "pasta inexistente");
        W(Path.Combine(g, "Image0", "eboot.bin"), ""); Fails(() => Game.Check(g), "extração feita no PS4", "estrutura errada");
        W(Path.Combine(g, "eboot.bin"), "exemplo"); Directory.CreateDirectory(Path.Combine(g, "sce_sys"));
        var sfo = Path.Combine(g, "sce_sys", "param.sfo");
        // Bytes escritos a mao, na ordem que o motor aceita (04 02 = texto, 04 04 = inteiro), para nao depender de Sfo().
        var lit = Psf.Parse(new byte[] { 0, 80, 83, 70, 1, 1, 0, 0, 52, 0, 0, 0, 56, 0, 0, 0, 2, 0, 0, 0, 0, 0, 4, 2, 3, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 2, 0, 4, 4, 4, 0, 0, 0, 4, 0, 0, 0, 4, 0, 0, 0, 65, 0, 66, 0, 79, 75, 0, 0, 7, 0, 0, 0 });
        Is(Psf.Str(lit, "A") == "OK" && (int)lit["B"] == 7, "sfo com bytes fixos");
        File.WriteAllBytes(sfo, Sfo("TITLE_ID", "CUSA00001", "TITLE", "Outro")); Fails(() => Game.Check(g), "Outro", "outro jogo");
        File.WriteAllBytes(sfo, new byte[] { 0, 80, 83, 70, 1, 1, 0, 0, 255, 255, 255, 127, 1, 0, 0, 0, 5, 0, 0, 0 }); Fails(() => Game.Check(g), "param.sfo", "sfo truncado");
        File.WriteAllBytes(sfo, Sfo("TITLE_ID", "CUSA03219", "TITLE", "STAR OCEAN", "APP_VER", "01.00"));
        var i = Game.Check(g + "\\"); Is(i.Serial == "CUSA03219" && i.Version == "01.00" && !i.HasPatch, "jogo aceito");
        Directory.CreateDirectory(g + "-patch"); Is(Game.Check(g).HasPatch, "update detectado");
    }

    static void Meta()
    {
        var b = SaveMeta.FromSfo(new Dictionary<string, object> { { "MAINTITLE", "Título" }, { "SUBTITLE", new string('é', 100) }, { "SAVEDATA_LIST_PARAM", 7 } }, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Is(b.Length == 1328 && SaveMeta.Text(b, 0, 128) == "Título", "tamanho e título"); Is(SaveMeta.Text(b, 128, 128) == new string('é', 63) && b[255] == 0, "texto longo cortado entre letras");
        Is(BitConverter.ToInt32(b, 1280) == 7 && BitConverter.ToInt64(b, 1288) == 1767225600, "parâmetro e data"); Is(SaveMeta.Text(new byte[4], 0, 128) == "", "arquivo curto não quebra");
    }

    static void BackupRestore()
    {
        var p = New(); var s = new Saves(p); Is(s.Backup() == null && s.BackupIfChanged() == null && s.List().Count == 0, "sem saves");
        Save(SlotDir(p), "um"); Save(SlotDir(p, "2"), "dois"); W(Path.Combine(p.SaveRoot, "1", "CUSA99999", "X", "a"), "outro jogo"); W(Path.Combine(p.SaveRoot, "1", "CUSA03219.antes1", "SAVE00", "DATA.BIN"), "guardado");
        var l = s.List(); Is(l.Count == 2 && l[0].Title == "Dados do jogo" && l[0].Detail == "Nível 10" && l[0].Subtitle == "Exemplo", "lista com título, sem as pastas .sce_sys");
        var b = s.Backup(); Saves.Verify(b); using (var z = ZipFile.OpenRead(b)) Is(z.GetEntry("saves/1/CUSA03219/SAVE00.sce_sys/param.bin") != null && !z.Entries.Any(e => e.FullName.Contains("antes1")), "leva os dados da lista");
        Is(s.BackupIfChanged() == null, "nada mudou, não repete"); Thread.Sleep(30);
        File.WriteAllText(Path.Combine(SlotDir(p), "DATA.BIN"), "mudou"); W(Path.Combine(SlotDir(p, "1", "SAVE01"), "DATA.BIN"), "novo");
        var auto = s.BackupIfChanged(); Is(auto != null && Path.GetFileName(auto).StartsWith("saves-auto"), "mudou, guarda antes de jogar");
        var safety = s.Restore(b);
        Is(Data(SlotDir(p)) == "um" && Data(SlotDir(p, "2")) == "dois", "conteúdo voltou"); Is(!Directory.Exists(SlotDir(p, "1", "SAVE01")), "estado igual ao do backup");
        Is(File.Exists(Path.Combine(p.SaveRoot, "1", "CUSA99999", "X", "a")) && File.Exists(Path.Combine(p.SaveRoot, "1", "CUSA03219.antes1", "SAVE00", "DATA.BIN")), "outras pastas intactas");
        s.Restore(safety); Is(Data(SlotDir(p)) == "mudou" && Data(SlotDir(p, "1", "SAVE01")) == "novo", "backup automático desfaz a restauração");
        Is(!Directory.GetDirectories(p.SaveRoot, ".launcher*").Any(), "sem sobras"); Is(s.Backups().Count == 4, "lista de backups");
    }

    static void BadBackups()
    {
        var p = New(); var s = new Saves(p); Save(SlotDir(p), "original"); var b = s.Backup();
        var lie = Path.Combine(tmp, "alterado.zip"); File.Copy(b, lie);
        using (var z = ZipFile.Open(lie, ZipArchiveMode.Update)) { z.GetEntry("saves/1/CUSA03219/SAVE00/DATA.BIN").Delete(); using (var w = new StreamWriter(z.CreateEntry("saves/1/CUSA03219/SAVE00/DATA.BIN").Open())) w.Write("falso"); }
        Fails(() => s.Restore(lie), "corrompido", "conteúdo alterado");
        var half = Path.Combine(tmp, "metade.zip"); File.WriteAllBytes(half, File.ReadAllBytes(b).Take(200).ToArray()); Fails(() => s.Restore(half), "ZIP", "arquivo cortado");
        var slip = Path.Combine(tmp, "fuga.zip"); using (var z = ZipFile.Open(slip, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("../../fuga.txt").Open())) w.Write("x");
        string _; Fails(() => s.Import(slip, out _), "caminhos inválidos", "caminho para fora"); Is(!File.Exists(Path.Combine(p.SaveRoot, "..", "fuga.txt")) && !File.Exists(Path.Combine(p.SaveRoot, "fuga.txt")), "nada escrito fora");
        Is(Data(SlotDir(p)) == "original", "save atual intacto");
    }

    static void Rollback()
    {
        var p = New(); var s = new Saves(p); Save(SlotDir(p), "a"); Save(SlotDir(p, "2"), "b"); var b = s.Backup();
        File.WriteAllText(Path.Combine(SlotDir(p), "DATA.BIN"), "atual"); File.WriteAllText(Path.Combine(SlotDir(p, "2"), "DATA.BIN"), "atual");
        // Arquivo aberto no segundo usuario impede mover a pasta, como um programa usando o save.
        using (File.Open(Path.Combine(SlotDir(p, "2"), "DATA.BIN"), FileMode.Open, FileAccess.Read, FileShare.Read))
            try { s.Restore(b); Is(false, "deveria falhar"); } catch (IOException) { ok++; } catch (UnauthorizedAccessException) { ok++; }
        Is(Data(SlotDir(p)) == "atual" && Data(SlotDir(p, "2")) == "atual", "os dois saves continuam como estavam");
    }

    static void Import()
    {
        var p = New(); var s = new Saves(p); Save(SlotDir(p), "antigo"); string safety;
        var src = Ps4(Path.Combine(tmp, "imp", "qualquer"), "importado");
        Is(s.Import(src, out safety) == 1 && Data(SlotDir(p)) == "importado" && safety != null, "pasta do PS4"); var i = s.List().Single();
        Is(i.Title == "Título" && i.Detail == "Nível 10" && i.Icon != null && i.Modified.ToUniversalTime() == new DateTime(2026, 5, 4, 3, 2, 1) && !Directory.Exists(Path.Combine(SlotDir(p), "sce_sys")), "convertido para o formato deste port");
        s.Restore(safety); Is(Data(SlotDir(p)) == "antigo", "importação pode ser desfeita");
        var zip = Path.Combine(tmp, "save.zip"); ZipFile.CreateFromDirectory(Path.Combine(tmp, "imp"), zip); Is(s.Import(zip, out safety) == 1 && Data(SlotDir(p)) == "importado", "zip do PS4");
        // Backup do launcher antigo: saves\1000\CUSA03219\NOME\sce_sys\param.sfo e manifesto "formato 1".
        var old = Path.Combine(tmp, "antigo"); Ps4(Path.Combine(old, "saves", "1000", "CUSA03219", "SAVE00"), "do antigo"); Ps4(Path.Combine(old, "saves", "1000", "CUSA03219", "SAVE07"), "sete", "CUSA03219", "SAVE07");
        var sums = Directory.GetFiles(old, "*", SearchOption.AllDirectories).ToDictionary(f => f.Substring(old.Length + 1).Replace('\\', '/'), f => (object)Files.Sha256(f)); Json.Write(Path.Combine(old, "manifesto.json"), new Dictionary<string, object> { { "formato", 1 }, { "arquivos", sums } });
        var oldZip = Path.Combine(tmp, "antigo.zip"); ZipFile.CreateFromDirectory(old, oldZip); Is(s.Import(oldZip, out safety) == 2 && Data(SlotDir(p)) == "do antigo" && Data(SlotDir(p, "1", "SAVE07")) == "sete", "backup do launcher antigo é convertido");
        Is(!Directory.Exists(Path.Combine(p.SaveRoot, "1000")), "não cria o usuário do shadPS4"); Fails(() => s.Restore(oldZip), "outra versão do launcher", "restaurar backup antigo direto é recusado");
        var mine = s.Backup(); File.WriteAllText(Path.Combine(SlotDir(p), "DATA.BIN"), "x"); Is(s.Import(mine, out safety) == 2 && Data(SlotDir(p)) == "do antigo", "backup deste launcher pelo Importar");
        var other = New(); Save(SlotDir(other, "1", "SAVE03"), "nativo"); Is(s.Import(other.Root, out safety) == 1 && Data(SlotDir(p, "1", "SAVE03")) == "nativo" && s.List().Count == 3, "pasta de outro port nativo");
        Fails(() => s.Import(Ps4(Path.Combine(tmp, "outro"), "x", "CUSA00001"), out safety), "outro jogo", "save de outro jogo");
        Fails(() => s.Import(Ps4(Path.Combine(tmp, "nome"), "x", "CUSA03219", "..\\..\\x"), out safety), "nome inválido", "nome malicioso");
        var enc = Path.Combine(tmp, "enc"); Directory.CreateDirectory(enc); File.WriteAllBytes(Path.Combine(enc, "SAVE00"), new byte[4096]); File.WriteAllBytes(Path.Combine(enc, "SAVE00.bin"), new byte[96]);
        Fails(() => s.Import(enc, out safety), "criptografado", "save criptografado (pasta)"); Fails(() => s.Import(Path.Combine(enc, "SAVE00"), out safety), "criptografado", "save criptografado (arquivo)");
        W(Path.Combine(tmp, "nada", "a.txt"), "x"); Fails(() => s.Import(Path.Combine(tmp, "nada"), out safety), "Nenhum save", "pasta sem save");
        Is(Data(SlotDir(p)) == "do antigo" && !Directory.GetDirectories(p.SaveRoot, ".launcher*").Any(), "falhas não alteram o save nem deixam sobras");
    }

    static void CacheTest()
    {
        var p = New(); Save(SlotDir(p), "save"); foreach (var f in new[] { "user\\cache\\CUSA03219\\a.bin", "user\\shader\\b", "mapas.txt" }) W(Path.Combine(p.Data, f), "12345"); W(Path.Combine(p.Logs, "x.log"), "12345"); W(p.LauncherConfig, "{}"); W(Path.Combine(p.Translation, "x"), "x");
        var c = new Cache(p); var l = c.List(); Is(l[0].Size == 10 && l[1].Size == 5, "tamanhos"); Is(l.Sum(x => c.Clear(x)) == 15 && c.List().All(x => x.Size == 0), "limpo");
        Is(Data(SlotDir(p)) == "save" && File.Exists(p.LauncherConfig) && File.Exists(Path.Combine(p.Data, "mapas.txt")) && File.Exists(Path.Combine(p.Translation, "x")), "saves, configuração e tradução intactos");
    }

    static void LogTest()
    {
        var p = New(); var u = Environment.UserName; var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); var logs = new Logs(p); var sys = new SystemInfo { Gpu = "Placa de exemplo" };
        Is(logs.Latest() == null && logs.Build(null, "", sys).Error == null, "relatório sem log");
        W(Path.Combine(p.Logs, "20270101-100000.log"), "velho\n"); W(Path.Combine(p.Logs, "ultimo.log"), "x"); W(Path.Combine(p.Logs, "20270101-120000.csv"), "t_s,frame_ms\n1,16\n");
        W(Path.Combine(p.Logs, "20270101-120000.log"), "Run: " + home + "\\jogos em " + Environment.MachineName + "\nalguem@exemplo.com 203.0.113.7:3658 token: abc123\nEnvironment: BB_CONFIG=" + p.Root.Replace('\\', '/') + "/dados/bbport.ini\n" +
            "Guest fault (signal 11) at guest offset 0x3febdd, address 0000000000000000\n  rax 2 rbx 1\n  thread ; calls: +0x3f43ba +0x1bcbe7\n  #2 C:\\WINDOWS\\SYSTEM32\\ntdll.dll+0xc6e06 (?)\n");
        W(Path.Combine(p.User, "savedata", "1", "segredo.bin"), "x"); Is(logs.Latest().Name == "20270101-120000.log", "pega a última partida"); var r = logs.Build(null, "0.3.0", sys, 139);
        Is(r.Error == "Guest fault (signal 11) at guest offset 0x3febdd, address 0000000000000000 |calls: +0x3f43ba +0x1bcbe7", "acha a falha: " + r.Error); Is(r.Body.Contains("Código de saída: 139") && r.Body.Contains("0.3.0"), "versão e código de saída");
        using (var z = ZipFile.OpenRead(r.Zip))
        {
            Is(string.Join(",", z.Entries.Select(e => e.FullName).OrderBy(x => x)) == "20270101-120000.csv,20270101-120000.log,sistema.txt", "só log, tempos e sistema");
            using (var s = new StreamReader(z.GetEntry("20270101-120000.log").Open())) { var t = s.ReadToEnd(); Is(!t.Contains(home) && !t.Contains(p.Root.Replace('\\', '/')) && t.Contains("%PORT%/dados/bbport.ini") && !t.Contains("alguem@") && !t.Contains("203.0.113.7") && !t.Contains("abc123") && (u.Length < 3 || !t.Contains(u)) && !t.Contains(Environment.MachineName), "dados pessoais removidos: " + t); }
        }
        Is(Logs.FindError("Host fault (signal 11) in D:\\MEUS JOGOS\\x y\\bb-probe.exe+0x6dbe6 (?), address 1\n") == "Host fault (signal 11) in bb-probe.exe+0x6dbe6 (?), address 1", "erro sem a pasta"); Is(Logs.FindError("Window: closed\n") == null, "fim normal não é falha");
        Fails(() => Logs.IssueUrl("", r), "não foi configurada", "sem repositório"); Fails(() => Logs.IssueUrl("a/b?x=1", r), "não foi configurada", "repositório inválido");
        var url = Logs.IssueUrl("dono/projeto", r); Is(url.StartsWith("https://github.com/dono/projeto/issues/new?title=Erro") && url.All(c => c > 32 && c < 127) && Uri.UnescapeDataString(url.Split('?')[1]) == "title=" + r.Title + "&body=" + r.Body && url.Length < 8000, "endereço da issue");
        var big = Path.Combine(tmp, "g.log"); File.WriteAllText(big, string.Concat(Enumerable.Repeat("linha\n", 1000))); Is(Logs.ReadTail(big, 100).Length < 200, "log grande é cortado");
    }

    static void NewsTest()
    {
        var n = NewsFile.Parse("solta\n# 0.3.0 | 01/01/2027\r\n- Um\r\n- Dois\n\n# 0.2.0\n- Três\n"); Is(n.Count == 2 && n[0].Version == "0.3.0" && n[0].Date == "01/01/2027" && n[0].Items.SequenceEqual(new[] { "Um", "Dois" }) && n[1].Date == "" && n[1].Items.Count == 1, "lê as versões");
        Is(NewsFile.Read(New()).Count == 0, "sem arquivo");
    }

    static void PadTest()
    {
        var r = new PadRepeat(); Func<double, string, string> s = (t, b) => string.Join(" ", r.Step(new HashSet<string>(b.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)), t));
        Is(s(0, "a") == "a" && s(1, "a") == "" && s(1.1, "") == "", "botão vale uma vez"); Is(s(2, "baixo") == "baixo" && s(2.3, "baixo") == "" && s(2.43, "baixo") == "baixo" && s(2.5, "baixo") == "" && s(2.55, "baixo") == "baixo", "direção segurada repete");
        Is(s(2.6, "") == "" && s(5, "") == "", "para ao soltar"); r.Ignore(new HashSet<string> { "a" }); Is(s(6, "a") == "" && s(6.1, "") == "" && s(6.2, "a") == "a", "botão que veio do jogo não conta");
    }

    static void UpdateTest()
    {
        var tls = System.Net.ServicePointManager.SecurityProtocol; Is((int)tls == 0 || (tls & System.Net.SecurityProtocolType.Tls12) != 0, "aceita TLS 1.2, exigido pelo GitHub: " + tls);
        var pk = Path.Combine(tmp, "pk"); W(Path.Combine(pk, "programa", "bb-probe.exe"), "novo motor"); W(Path.Combine(pk, "programa", "versao.txt"), "0.4.0\n"); W(Path.Combine(pk, "user", "savedata", "1", "a"), "invasor"); W(Path.Combine(pk, "launcher.json"), "invasor"); W(Path.Combine(pk, Updater.LauncherName), "launcher novo");
        var zip = Path.Combine(tmp, "motor.zip"); ZipFile.CreateFromDirectory(pk, zip); var bytes = File.ReadAllBytes(zip); var sha = Files.Sha256(zip);
        string digest = "sha256:" + sha, dl = null; int port = 18000 + Process.GetCurrentProcess().Id % 2000; var root = "http://localhost:" + port;
        using (var srv = new HttpListener())
        {
            srv.Prefixes.Add(root + "/"); srv.Start();
            var th = new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        var c = srv.GetContext(); byte[] o;
                        if (c.Request.Url.AbsolutePath == "/repos/dono/projeto/releases/latest")
                            o = Encoding.UTF8.GetBytes("{\"tag_name\":\"v1\",\"assets\":[{\"name\":\"so5-nativo-win64.zip\",\"size\":" + bytes.Length + ",\"digest\":" + (digest == null ? "null" : "\"" + digest + "\"") + ",\"browser_download_url\":\"" + (dl ?? root + "/m.zip") + "\"}]}");
                        else if (c.Request.Url.AbsolutePath == "/m.zip") o = bytes;
                        else { c.Response.StatusCode = 404; o = new byte[0]; }
                        c.Response.ContentLength64 = o.Length; c.Response.OutputStream.Write(o, 0, o.Length); c.Response.Close();
                    }
                }
                catch (HttpListenerException) { } catch (ObjectDisposedException) { }
            }) { IsBackground = true }; th.Start();
            var p = New(); W(p.LauncherConfig, "{\"meu\":1}"); Save(SlotDir(p), "meu save"); W(p.EngineExe, "motor antigo"); W(Path.Combine(p.Engine, "velha.dll"), "x"); W(Path.Combine(p.Root, Updater.LauncherName), "launcher velho"); var up = new Updater(p, root); double last = 0;
            Func<string, Release> latest = r => up.Latest(r).GetAwaiter().GetResult();
            Fails(() => latest(""), "não foi configurada", "sem repositório"); Fails(() => latest("dono/vazio"), "nenhuma versão", "sem release");
            digest = null; Fails(() => latest("dono/projeto"), "SHA-256", "sem hash publicado");
            digest = "sha256:" + new string('0', 64); Fails(() => up.Install(latest("dono/projeto"), null, CancellationToken.None).GetAwaiter().GetResult(), "não confere", "hash errado"); Is(File.ReadAllText(p.EngineExe) == "motor antigo", "motor antigo mantido");
            digest = "sha256:" + sha; dl = "https://exemplo.invalid/m.zip"; Fails(() => latest("dono/projeto"), "não é confiável", "endereço de outro site"); dl = null;
            up.Install(latest("dono/projeto"), new Direct(v => last = v), CancellationToken.None).GetAwaiter().GetResult();
            Is(File.ReadAllText(p.EngineExe) == "novo motor" && last == 1, "instalou e informou progresso"); Is(File.ReadAllText(p.LauncherConfig) == "{\"meu\":1}" && Data(SlotDir(p)) == "meu save" && !File.Exists(Path.Combine(p.SaveRoot, "1", "a")), "dados do jogador preservados");
            Is(new Engine(p).Version == "0.4.0" && !File.Exists(Path.Combine(p.Engine, "velha.dll")), "versão nova, sem arquivos da antiga"); Is(File.ReadAllText(Path.Combine(p.Root, Updater.LauncherName)) == "launcher novo" && File.Exists(Path.Combine(p.Root, Updater.LauncherName + ".antigo")), "launcher trocado");
            Updater.CleanUp(p); Is(!File.Exists(Path.Combine(p.Root, Updater.LauncherName + ".antigo")), "launcher antigo sai na abertura seguinte");
            using (File.Open(p.EngineExe, FileMode.Open, FileAccess.Read, FileShare.Read)) try { up.Install(latest("dono/projeto"), null, CancellationToken.None).GetAwaiter().GetResult(); Is(false, "deveria falhar com o motor em uso"); } catch (IOException) { ok++; } catch (UnauthorizedAccessException) { ok++; }
            Is(File.ReadAllText(p.EngineExe) == "novo motor", "falha no meio mantém o que havia");
            Is(!Directory.GetDirectories(p.Root, ".baixando*").Any(), "sem sobras"); srv.Stop();
        }
    }
    static void TrophyTest()
    {
        var p = New(); Is(Trophies.List(p).Count == 0, "sem a lista do motor não há erro");
        W(Path.Combine(p.Engine, "trofeus.txt"), "# comentário\n0|P||Todos|Ganhe todos.|Vem sozinho.\n1|B|e|Chefe|Derrote.|História.\n2|R|p|Metade|Ache.|Dica.\nlinha ruim\n");
        var l = Trophies.List(p); Is(l.Count == 3 && l.All(t => !t.Earned) && l[0].Have == 0 && l[0].Goal == 2, "nada ganho ainda");
        Is(l[1].Hidden && !l[1].Missable && l[2].Missable && l[2].GradeName == "Prata" && l[2].Tip == "Dica.", "campos da lista");
        W(Path.Combine(p.User, "trophies.jsonl"), "{\"v\":1,\"title_id\":\"CUSA03219\",\"trophy_id\":2,\"unlocked_at\":\"2026-12-31T22:36:57Z\"}\n{\"v\":1,\"title_id\":\"CUSA03219\",\"trophy_id\":2,\"unlocked_at\":\"2027-02-01T00:00:00Z\"}\n{\"v\":1,\"trophy_id\":99,\"unlocked_at\":\"x\"}\n{\"v\":1,\"tit");
        W(Path.Combine(p.User, "trophy", "NPWR09715_00", "unlocked.txt"), "# ids\n1\n2\n"); W(Path.Combine(p.User, "trophy", "NPWR09715_00", "progresso.txt"), "2=7/312\n77=1/2\nlixo\n");
        using (File.Open(Path.Combine(p.User, "trophies.jsonl"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) l = Trophies.List(p);
        Is(l[1].Earned && l[1].When == null && l[2].Earned && l[2].When == new DateTime(2026, 12, 31, 22, 36, 57, DateTimeKind.Utc).ToLocalTime(), "ganhos e a primeira data, mesmo com o jogo escrevendo"); Is(l[0].Have == 2 && l[2].Have == 7 && l[2].Goal == 312, "contagens");
        var g = Path.Combine(p.Root, "jogo"); Is(Trophies.Icons(g).Count == 0, "jogo sem o pacote"); var f = Path.Combine(g, "sce_sys", "trophy", "trophy00.trp"); W(f, "curto"); Is(Trophies.Icons(g).Count == 0, "pacote inválido");
        var b = new byte[0x60 + 128 + 3]; new byte[] { 0xDC, 0xA2, 0x4D, 0 }.CopyTo(b, 0); b[0x13] = 2; Encoding.ASCII.GetBytes("TROP007.PNG").CopyTo(b, 0x60); b[0x60 + 39] = 0xE0; b[0x60 + 47] = 3; Encoding.ASCII.GetBytes("TROP008.PNG").CopyTo(b, 0xA0); b[0xA0 + 39] = 0xE0; b[0xA0 + 47] = 200; b[0xE0] = 1; b[0xE1] = 2; b[0xE2] = 3;
        File.WriteAllBytes(f, b); var i = Trophies.Icons(g); Is(i.Count == 1 && i[7].SequenceEqual(new byte[] { 1, 2, 3 }), "imagem lida; a que passa do fim é ignorada");
    }
    class Direct : IProgress<double> { readonly Action<double> f; public Direct(Action<double> f) { this.f = f; } public void Report(double v) { f(v); } }

    /// O launcher e o rodar.sh precisam abrir o jogo do mesmo jeito.
    static void OptionsTest()
    {
        var p = New(); Directory.CreateDirectory(p.Translation); var g = new GameInfo { Dir = "D:\\jogo" }; var e = new Engine(p); var mine = e.Options(g, Path.Combine(p.Logs, "a.log"), true); var text = string.Join("\n", File.ReadAllLines(rodar).Where(l => l.Contains("export")));
        var root = p.Root.Replace('\\', '/'); int n = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "(BB_[A-Z_0-9]+)=(\"[^\"]*\"|\\S+)"))
        {
            var k = m.Groups[1].Value; var v = m.Groups[2].Value.Trim('"').Replace("$N", root).Replace("$L", root + "/logs/a").Replace("$G", "D:/jogo").Replace("${BB_HITCH_WATCH-100}", "100").Replace("${CONFIG:-" + root + "/dados/bbport.ini}", root + "/dados/bbport.ini"); string got; n++;
            Is(mine.TryGetValue(k, out got) && got == v, k + ": rodar.sh tem " + v + ", launcher tem " + got);
        }
        Is(mine["BB_LAUNCHER"] == "1" && n >= 15 && n + 1 == mine.Count, "mesma quantidade de opções: " + n + " e " + mine.Count); var play = e.Options(g, "a.log", false); Is(!play.ContainsKey("BB_TEST_MENU") && !play.ContainsKey("BB_PAD_FILE") && !play.ContainsKey("BB_LUA_FILE"), "partida normal sem nada de teste");
    }

    /// Com o jogo ao lado do port, a conversao tem de sair igual a feita pelos programas do motor.
    static void ConvertTest()
    {
        var native = Path.GetDirectoryName(rodar); var near = Path.Combine(Path.GetDirectoryName(native), "CUSA03219");
        var bad = Path.Combine(tmp, "jogo ruim"); Directory.CreateDirectory(bad); string boot = Path.Combine(tmp, "sai", "boot-linked.bin"), content = Path.Combine(tmp, "sai", "content.bin");
        Fails(() => Converter.Run(bad, boot, content), "incompleta", "pasta sem os arquivos"); Is(!File.Exists(boot), "nada escrito quando falta arquivo");
        Fails(() => Game.Folder("C:\\Jogos\\STAR OCEAN 5.PKG"), "criptografado", ".pkg explicado"); Is(Game.Folder("C:\\Jogos\\so5\\eboot.bin") == "C:\\Jogos\\so5", "pasta do eboot.bin");
        Fails(() => Converter.Build(new[] { new byte[100], new byte[100], new byte[100] }), "não pôde ser lido", "arquivo que não é do PS4");
        string dir = Directory.Exists(near) ? new[] { near }.Concat(Directory.GetDirectories(near)).FirstOrDefault(d => File.Exists(Path.Combine(d, "eboot.bin"))) : null, known = Path.Combine(native, "out", "boot-linked.bin");
        if (dir == null || !File.Exists(known)) { Console.WriteLine("        (sem o jogo aqui: conversão real não conferida)"); return; }
        Is(Converter.Missing(dir).Length == 0, "pasta completa"); Converter.Run(dir, boot, content);
        Is(Files.Sha256(boot) == Files.Sha256(known), "boot-linked.bin idêntico"); Is(Files.Sha256(content) == Files.Sha256(Path.Combine(native, "out", "content.bin")), "content.bin idêntico");
        Func<byte[][]> files = () => Converter.Needed.Select(f => File.ReadAllBytes(Path.Combine(dir, f))).ToArray();
        var x = files(); x[0][x[0].Length / 2] ^= 1; Fails(() => Converter.Build(x), "outra versão", "executável modificado");
        x = files(); x[1] = x[1].Take(x[1].Length / 2).ToArray(); Fails(() => Converter.Build(x), "libc.prx não pôde", "biblioteca cortada");
        x = files(); int seg = 32; while ((BitConverter.ToInt64(x[0], seg) & 0x800) == 0) seg += 32; x[0][seg] |= 2; Fails(() => Converter.Build(x), "criptografado", "executável criptografado");
    }

    static void PlayTest()
    {
        var p = new Paths(Path.Combine(tmp, "Pasta com espaço & ação")); var e = new Engine(p); var g = new GameInfo { Dir = "D:\\Meus jogos\\CUSA03219" };
        Fails(() => e.Play(g), "não está instalado", "sem motor"); Directory.CreateDirectory(p.Engine); File.Copy(fake, p.EngineExe); Fails(() => e.Play(g), "preparar", "sem o jogo convertido"); W(p.Boot, "x"); W(p.Content, "x"); Is(e.Problem == null, "pronto");
        Environment.SetEnvironmentVariable("BB_LIXO", "1"); string log; Save(SlotDir(p), "meu");
        using (var x = e.Play(g)) { Is(x.Wait(20000), "terminou"); Is(x.ExitCode == 139, "código de saída"); log = File.ReadAllText(x.Log, Encoding.Default); Is(new Logs(p).Latest().FullName == x.Log, "log no lugar certo"); }
        var root = p.Root.Replace('\\', '/'); var args = log.Replace("\r", "").Split('\n').Where(l => l.StartsWith("arg ")).Select(l => l.Substring(4)).ToArray();
        Is(args.Length == 9 && args[0].EndsWith("/out/boot-linked.bin") && args[4] == "D:/Meus jogos/CUSA03219" && args[3] == "--app0" && args[6].EndsWith("/user") && !args[6].Contains("medida") && args[8] == "0", "argumentos com espaços: " + string.Join("|", args));
        Is(log.Contains("env BB_FPS=30") && !log.Contains("BB_LIXO") && !log.Contains("BB_TEST_MENU"), "variáveis"); Is(Logs.FindError(log) != null, "saída de erro também vai para o log");
        Thread.Sleep(1100); using (var x = e.Play(g, true)) { x.Wait(20000); log = File.ReadAllText(x.Log, Encoding.Default); }
        Is(log.Contains("env BB_TEST_MENU=1") && log.Contains("/medida/user"), "menu de teste usa a cópia"); Is(Data(Path.Combine(p.TestUser, "savedata", "1", "CUSA03219", "SAVE00")) == "meu" && Data(SlotDir(p)) == "meu", "cópia criada, save original intacto");
        using (var x = Process.Start(new ProcessStartInfo(p.EngineExe, "espera") { UseShellExecute = false, CreateNoWindow = true })) { Thread.Sleep(300); Fails(() => e.RequireStopped(), "Feche o jogo", "jogo aberto é percebido"); x.Kill(); x.WaitForExit(); } Is(!e.Running(), "jogo fechado é percebido");
    }
}
