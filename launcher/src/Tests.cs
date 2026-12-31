// Testes da logica com arquivos de exemplo gerados aqui. Nenhum dado do jogo e usado.
// Uso: testes.exe <pasta-temporaria> [caminho\shadps4.exe]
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
    static int ok, bad; static string tmp, engineExe;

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
    static string Save(string dir, string content, string serial = "CUSA03219", string name = "SAVE00")
    {
        W(Path.Combine(dir, "DATA.BIN"), content); Directory.CreateDirectory(Path.Combine(dir, "sce_sys"));
        File.WriteAllBytes(Path.Combine(dir, "sce_sys", "param.sfo"), Sfo("TITLE_ID", serial, "SAVEDATA_DIRECTORY", name, "MAINTITLE", "Dados do jogo", "SUBTITLE", "Exemplo", "DETAIL", "Nível 10"));
        return dir;
    }
    static string SlotDir(Paths p, string user = "1000", string name = "SAVE00") { return Path.Combine(p.Home, user, "savedata", "CUSA03219", name); }
    static string Data(string slot) { return File.ReadAllText(Path.Combine(slot, "DATA.BIN")); }

    static int Main(string[] a)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        tmp = Path.Combine(Path.GetFullPath(a[0]), "t" + Process.GetCurrentProcess().Id); engineExe = a.Length > 1 ? a[1] : null;
        Directory.CreateDirectory(tmp);
        try
        {
            Run("configuração preserva o que não conhece", Config);
            Run("validação da pasta do jogo", GameCheck);
            Run("DLC: regras do motor", DlcTest);
            Run("backup e restauração de saves", BackupRestore);
            Run("backup corrompido ou malicioso é recusado", BadBackups);
            Run("restauração desfaz tudo se falhar no meio", Rollback);
            Run("importação de saves", Import);
            Run("troféus: leitura e reset", TrophyTest);
            Run("limpeza de cache não toca em saves", CacheTest);
            Run("logs: erro, privacidade e issue", LogTest);
            Run("download do motor com verificação", UpdateTest);
            if (engineExe != null) Run("motor real lê e regrava a configuração", RealEngine);
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
        Console.WriteLine("\n" + ok + " verificações passaram, " + bad + " falharam");
        return bad == 0 ? 0 : 1;
    }

    static void Config()
    {
        var p = New(); W(p.EngineConfig, "{\"General\":{\"notification_duration\":6.0,\"volume_slider\":100,\"novo\":[1,{\"x\":\"a,b:{\\\"c\\\"}\"}],\"vazio\":[]},\"GPU\":{}}");
        var c = new EngineConfig(p); Is(c.Get("General", "volume_slider", 0) == 100, "lê inteiro"); Is(c.Get("GPU", "nada", "x") == "x", "valor padrão");
        c.Set("General", "volume_slider", 40); c.Set("Vulkan", "pipeline_cache_enabled", true); c.Save();
        var t = File.ReadAllText(p.EngineConfig); Is(t.Contains("6.0"), "mantém 6.0"); Is(t.Contains("\"vazio\": []"), "mantém lista vazia");
        c = new EngineConfig(p); Is(c.Get("General", "volume_slider", 0) == 40 && c.Get("Vulkan", "pipeline_cache_enabled", false), "relê o que gravou");
        var novo = (object[])Json.Read(p.EngineConfig).Values.OfType<Dictionary<string, object>>().First()["novo"];
        Is((string)((Dictionary<string, object>)novo[1])["x"] == "a,b:{\"c\"}", "texto com símbolos intacto");
        W(p.EngineConfig, "{quebrado"); Fails(() => new EngineConfig(p), "corrompido", "config quebrada avisa");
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

    static void AddDlc(string root, string name, params string[] sfo)
    {
        var d = Path.Combine(root, name, "sce_sys"); Directory.CreateDirectory(d); File.WriteAllBytes(Path.Combine(d, "param.sfo"), Sfo(sfo));
    }
    static void DlcTest()
    {
        const string S = "CUSA03219", Id = "UP0082-CUSA03219_00-EXEMPLODLC000001"; var p = New(); var x = new Dlc(p);
        Is(x.Custom == "" && x.List(S).Count == 0, "sem DLC"); Fails(() => x.Choose(Path.Combine(p.Root, "nada"), S), "não foi encontrada", "pasta inexistente");
        var root = Path.Combine(p.Root, "Conteúdo extra"); var c = Path.Combine(root, S); Directory.CreateDirectory(c); Fails(() => x.Choose(root, S), "Nenhuma DLC encontrada", "pasta vazia");
        W(Path.Combine(c, "a.pkg"), "x"); Fails(() => x.Choose(root, S), "PKG", "PKG explicado"); Fails(() => x.Choose(c, S), "PKG", "PKG explicado na pasta do jogo");
        AddDlc(c, "tema", "CATEGORY", "gd", "CONTENT_ID", Id, "TITLE", "Tema"); Fails(() => x.Choose(root, S), "Não é uma DLC", "categoria errada");
        Is(x.Custom == "" && !File.Exists(p.EngineConfig), "recusa não altera a configuração");
        AddDlc(c, "um", "CATEGORY", "ac", "CONTENT_ID", Id, "TITLE", "Itens"); AddDlc(c, "dois", "CATEGORY", "ac", "CONTENT_ID", "EP0082-CUSA03246_00-EXEMPLODLC000001", "TITLE", "Europa");
        AddDlc(c, "tres", "CATEGORY", "ac", "TITLE", "Sem código"); AddDlc(c, "quatro", "CATEGORY", "ac", "CONTENT_ID", Id + "LONGO", "TITLE", "Longo"); W(Path.Combine(c, "cinco", "sce_sys", "param.sfo"), "lixo");
        W(Path.Combine(c, "solta", "a.txt"), "x"); W(Path.Combine(c, "seis.zar"), "x");
        new EngineConfig(p).Save(); var e = new EngineConfig(p); e.Set("General", "volume_slider", 41); e.Save();
        var l = x.Choose(root + "\\", S); Func<string, string> why = t => l.Single(i => i.Title == t).Problem;
        Is(l.Count == 7 && why("Itens") == null, "DLC válida aceita"); Is(why("Europa").Contains("CUSA03246") && why("Sem código").Contains("código") && why("Longo").Contains("código") && why("cinco").Contains("inválido") && why("Tema").Contains("Não é"), "motivos das recusadas");
        Is(x.Custom == root && new EngineConfig(p).Get("General", "volume_slider", 0) == 41, "grava só a pasta"); x.Clear(); Is(x.Custom == "" && File.Exists(Path.Combine(c, "a.pkg")), "desligar não apaga nada");
        x.Choose(c, S); Is(x.Custom == root, "aceita a própria pasta CUSA"); Is(x.List("CUSA03246").Count == 0, "outro serial não mistura");
        x.Clear(); AddDlc(Path.Combine(p.User, "addcont", S), "um", "CATEGORY", "ac", "CONTENT_ID", Id, "TITLE", "Padrão"); Is(x.List(S).Single().Title == "Padrão", "pasta padrão do motor");
    }

    static void BackupRestore()
    {
        var p = New(); var s = new Saves(p); Is(s.Backup() == null && s.List().Count == 0, "sem saves");
        Save(SlotDir(p), "um"); Save(SlotDir(p, "1001"), "dois"); W(Path.Combine(p.Home, "1000", "savedata", "CUSA99999", "X", "a"), "outro jogo");
        var l = s.List(); Is(l.Count == 2 && l[0].Title == "Dados do jogo" && l[0].Detail == "Nível 10", "lista com título");
        var b = s.Backup(); Saves.Verify(b);
        File.WriteAllText(Path.Combine(SlotDir(p), "DATA.BIN"), "mudou"); W(Path.Combine(SlotDir(p, "1000", "SAVE01"), "DATA.BIN"), "novo");
        var safety = s.Restore(b);
        Is(Data(SlotDir(p)) == "um" && Data(SlotDir(p, "1001")) == "dois", "conteúdo voltou"); Is(!Directory.Exists(SlotDir(p, "1000", "SAVE01")), "estado igual ao do backup");
        Is(File.Exists(Path.Combine(p.Home, "1000", "savedata", "CUSA99999", "X", "a")), "outro jogo intacto");
        s.Restore(safety); Is(Data(SlotDir(p)) == "mudou" && Data(SlotDir(p, "1000", "SAVE01")) == "novo", "backup automático desfaz a restauração");
        Is(!Directory.GetDirectories(p.Home, ".launcher*").Any(), "sem sobras"); Is(s.Backups().Count == 3, "lista de backups");
    }

    static void BadBackups()
    {
        var p = New(); var s = new Saves(p); Save(SlotDir(p), "original"); var b = s.Backup();
        var lie = Path.Combine(tmp, "alterado.zip"); File.Copy(b, lie);
        using (var z = ZipFile.Open(lie, ZipArchiveMode.Update)) { z.GetEntry("saves/1000/CUSA03219/SAVE00/DATA.BIN").Delete(); using (var w = new StreamWriter(z.CreateEntry("saves/1000/CUSA03219/SAVE00/DATA.BIN").Open())) w.Write("falso"); }
        Fails(() => s.Restore(lie), "corrompido", "conteúdo alterado");
        var half = Path.Combine(tmp, "metade.zip"); File.WriteAllBytes(half, File.ReadAllBytes(b).Take(200).ToArray()); Fails(() => s.Restore(half), "ZIP", "arquivo cortado");
        var slip = Path.Combine(tmp, "fuga.zip"); using (var z = ZipFile.Open(slip, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("../../fuga.txt").Open())) w.Write("x");
        string _; Fails(() => s.Import(slip, out _), "caminhos inválidos", "caminho para fora"); Is(!File.Exists(Path.Combine(p.Home, "..", "fuga.txt")) && !File.Exists(Path.Combine(p.Home, "fuga.txt")), "nada escrito fora");
        Is(Data(SlotDir(p)) == "original", "save atual intacto");
    }

    static void Rollback()
    {
        var p = New(); var s = new Saves(p); Save(SlotDir(p), "a"); Save(SlotDir(p, "1001"), "b"); var b = s.Backup();
        File.WriteAllText(Path.Combine(SlotDir(p), "DATA.BIN"), "atual"); File.WriteAllText(Path.Combine(SlotDir(p, "1001"), "DATA.BIN"), "atual");
        // Arquivo aberto no segundo usuario impede mover a pasta, como um programa usando o save.
        using (File.Open(Path.Combine(SlotDir(p, "1001"), "DATA.BIN"), FileMode.Open, FileAccess.Read, FileShare.Read))
            try { s.Restore(b); Is(false, "deveria falhar"); } catch (IOException) { ok++; } catch (UnauthorizedAccessException) { ok++; }
        Is(Data(SlotDir(p)) == "atual" && Data(SlotDir(p, "1001")) == "atual", "os dois saves continuam como estavam");
    }

    static void Import()
    {
        var p = New(); var s = new Saves(p); Save(SlotDir(p), "antigo"); string safety;
        var src = Save(Path.Combine(tmp, "imp", "qualquer"), "importado");
        Is(s.Import(src, out safety) == 1 && Data(SlotDir(p)) == "importado" && safety != null, "pasta");
        s.Restore(safety); Is(Data(SlotDir(p)) == "antigo", "importação pode ser desfeita");
        var zip = Path.Combine(tmp, "save.zip"); ZipFile.CreateFromDirectory(Path.Combine(tmp, "imp"), zip); Is(s.Import(zip, out safety) == 1 && Data(SlotDir(p)) == "importado", "zip");
        Fails(() => s.Import(Save(Path.Combine(tmp, "outro"), "x", "CUSA00001"), out safety), "outro jogo", "save de outro jogo");
        Fails(() => s.Import(Save(Path.Combine(tmp, "nome"), "x", "CUSA03219", "..\\..\\x"), out safety), "nome inválido", "nome malicioso");
        var enc = Path.Combine(tmp, "enc"); Directory.CreateDirectory(enc); File.WriteAllBytes(Path.Combine(enc, "SAVE00"), new byte[4096]); File.WriteAllBytes(Path.Combine(enc, "SAVE00.bin"), new byte[96]);
        Fails(() => s.Import(enc, out safety), "criptografado", "save criptografado (pasta)"); Fails(() => s.Import(Path.Combine(enc, "SAVE00"), out safety), "criptografado", "save criptografado (arquivo)");
        W(Path.Combine(tmp, "nada", "a.txt"), "x"); Fails(() => s.Import(Path.Combine(tmp, "nada"), out safety), "Nenhum save", "pasta sem save");
        Is(Data(SlotDir(p)) == "importado", "falhas não alteram o save");
    }

    static void TrophyTest()
    {
        var p = New(); var t = new Trophies(p); Is(t.List(17).Count == 0 && t.Reset() == null, "sem troféus");
        var set = Path.Combine(p.TrophyDefs, "NPWR00000_00");
        var conf = "<trophyconf><npcommid>NPWR00000_00</npcommid><trophy id=\"000\" hidden=\"no\" ttype=\"P\" pid=\"-1\"/><trophy id=\"001\" hidden=\"yes\" ttype=\"B\" pid=\"000\"/></trophyconf>";
        W(Path.Combine(set, "Xml", "TROPCONF.XML"), conf); W(Path.Combine(set, "Icons", "TROP001.PNG"), "png");
        W(Path.Combine(set, "Xml", "TROP_01.XML"), "<trophyconf><trophy id=\"000\"><name>Exemplo A</name><detail>Detalhe</detail></trophy><trophy id=\"001\"><name>Exemplo B</name><detail/></trophy></trophyconf>");
        var prog = Path.Combine(p.Home, "1000", "trophy", "NPWR00000_00.xml"); W(prog, conf.Replace("ttype=\"B\"", "ttype=\"B\" unlockstate=\"true\" timestamp=\"1767225600\""));
        var l = t.List(17); Is(l.Count == 2 && l[0].Name == "Exemplo A" && !l[0].Unlocked && l[0].Icon == null, "idioma cai para inglês");
        Is(l[1].Unlocked && l[1].Hidden && l[1].Icon != null && l[1].When.Value.ToUniversalTime() == new DateTime(2026, 1, 1), "desbloqueado com data");
        var zip = t.Reset(); Is(File.Exists(zip) && !File.Exists(prog), "reset guarda e apaga"); Is(t.List(17).Count == 2 && t.List(17).All(x => !x.Unlocked), "volta zerado, lista mantida");
        using (var z = ZipFile.OpenRead(zip)) Is(z.Entries.Single().FullName == "1000/trophy/NPWR00000_00.xml", "cópia no zip");
    }

    static void CacheTest()
    {
        var p = New(); Save(SlotDir(p), "save"); foreach (var f in new[] { "cache\\CUSA03219\\a.bin", "shader\\b", "temp\\c", "log\\d.log" }) W(Path.Combine(p.User, f), "12345");
        W(p.EngineConfig, "{}"); W(Path.Combine(p.User, "keys.json"), "{}"); W(Path.Combine(p.TrophyDefs, "x"), "x");
        var c = new Cache(p); var l = c.List(); Is(l[0].Size == 10 && l[1].Size == 5 && l[2].Size == 5, "tamanhos");
        Is(l.Sum(x => c.Clear(x)) == 20 && c.List().All(x => x.Size == 0), "limpo");
        Is(Data(SlotDir(p)) == "save" && File.Exists(p.EngineConfig) && File.Exists(Path.Combine(p.User, "keys.json")) && File.Exists(Path.Combine(p.TrophyDefs, "x")), "saves, chaves e troféus intactos");
    }

    static void LogTest()
    {
        var p = New(); var u = Environment.UserName; var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        W(Path.Combine(p.Logs, "shadps4.log"), "[Loader] <Info> main: Run: " + home + "\\jogos em " + Environment.MachineName + "\n[Net] <Info> alguem@exemplo.com 203.0.113.7:3658 token: abc123\n" +
            "[Debug] <Critical> (shadPS4:GpuCommandProcessor) liverpool_to_vk.h:105 SurfaceFormat: Assertion Failed!\nUnknown data_format=40 and num_format=7\n[Core] <Info> fim\n");
        W(p.EngineConfig, "{\"General\":{\"home_dir\":\"\"}}"); W(Path.Combine(p.User, "keys.json"), "{\"segredo\":1}"); W(Path.Combine(p.User, "users.json"), "{\"shadnet_password\":\"x\"}");
        var logs = new Logs(p); var sys = new SystemInfo { Gpu = "Placa de exemplo" }; var r = logs.Build(null, "0.22.5", sys, -1073741819);
        Is(r.Error != null && r.Error.EndsWith("Unknown data_format=40 and num_format=7"), "acha o erro crítico: " + r.Error); Is(r.Body.Contains("0xC0000005"), "código de saída");
        using (var z = ZipFile.OpenRead(r.Zip))
        {
            Is(string.Join(",", z.Entries.Select(e => e.FullName).OrderBy(x => x)) == "config.json,shadps4.log,sistema.txt", "sem chaves nem contas");
            using (var s = new StreamReader(z.GetEntry("shadps4.log").Open())) { var t = s.ReadToEnd(); Is(!t.Contains(home) && !t.Contains("alguem@") && !t.Contains("203.0.113.7") && !t.Contains("abc123") && (u.Length < 3 || !t.Contains(u)) && !t.Contains(Environment.MachineName), "dados pessoais removidos: " + t); }
        }
        Fails(() => Logs.IssueUrl("", r), "não foi configurada", "sem repositório"); Fails(() => Logs.IssueUrl("a/b?x=1", r), "não foi configurada", "repositório inválido");
        var url = Logs.IssueUrl("dono/projeto", r); Is(url.StartsWith("https://github.com/dono/projeto/issues/new?title=Erro") && url.All(c => c > 32 && c < 127) && Uri.UnescapeDataString(url.Split('?')[1]) == "title=" + r.Title + "&body=" + r.Body && url.Length < 8000, "endereço da issue");
        Is(new Logs(New()).Build(null, "", sys).Error == null, "relatório sem log");
        // Sequencia real do motor: shadps4.log na partida, shad_log.txt com o jogo.
        W(Path.Combine(p.Logs, "shad_log.txt"), "[Input] <Info> a\n[Loader] <Critical> () emulator.cpp:763 lambda: kern_execve failed for /app0/eboot.bin: 8\n");
        var l2 = new Logs(p); var when = DateTime.UtcNow; string f1 = Path.Combine(p.Logs, "shadps4.log"), f2 = Path.Combine(p.Logs, "shad_log.txt");
        File.SetLastWriteTimeUtc(f1, when); File.SetLastWriteTimeUtc(f2, when.AddMinutes(-5)); Is(l2.Latest().Name == "shadps4.log", "log de jogo antigo não vale");
        File.SetLastWriteTimeUtc(f2, when); Is(l2.Latest().Name == "shad_log.txt", "log do jogo vence o empate");
        using (var z = ZipFile.OpenRead(l2.Build(null, "", new SystemInfo(), 0).Zip)) Is(z.GetEntry("shad_log.txt") != null && z.GetEntry("shadps4.log") != null, "relatório leva os dois logs");
        Is(Logs.EndsInError(File.ReadAllText(Path.Combine(p.Logs, "shad_log.txt"))) && !Logs.EndsInError("[A] <Critical> x\n[B] <Info> fim\n") && !Logs.EndsInError(""), "saída 0 com erro crítico no fim");
        var big = Path.Combine(tmp, "g.log"); File.WriteAllText(big, string.Concat(Enumerable.Repeat("linha\n", 1000))); Is(Logs.ReadTail(big, 100).Length < 200, "log grande é cortado");
    }

    static void UpdateTest()
    {
        var tls = System.Net.ServicePointManager.SecurityProtocol; Is((int)tls == 0 || (tls & System.Net.SecurityProtocolType.Tls12) != 0, "aceita TLS 1.2, exigido pelo GitHub: " + tls);
        var pk = Path.Combine(tmp, "pk"); W(Path.Combine(pk, "shadps4.exe"), "novo motor"); W(Path.Combine(pk, "user", "config.json"), "invasor");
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
                            o = Encoding.UTF8.GetBytes("{\"tag_name\":\"v1\",\"assets\":[{\"name\":\"motor-win64.zip\",\"size\":" + bytes.Length + ",\"digest\":" + (digest == null ? "null" : "\"" + digest + "\"") + ",\"browser_download_url\":\"" + (dl ?? root + "/m.zip") + "\"}]}");
                        else if (c.Request.Url.AbsolutePath == "/m.zip") o = bytes;
                        else { c.Response.StatusCode = 404; o = new byte[0]; }
                        c.Response.ContentLength64 = o.Length; c.Response.OutputStream.Write(o, 0, o.Length); c.Response.Close();
                    }
                }
                catch (HttpListenerException) { } catch (ObjectDisposedException) { }
            }) { IsBackground = true }; th.Start();
            var p = New(); W(p.EngineConfig, "{\"meu\":1}"); W(p.EngineExe, "motor antigo"); var up = new Updater(p, root); double last = 0;
            Func<string, Release> latest = r => up.Latest(r).GetAwaiter().GetResult();
            Fails(() => latest(""), "não foi configurada", "sem repositório"); Fails(() => latest("dono/vazio"), "nenhuma versão", "sem release");
            digest = null; Fails(() => latest("dono/projeto"), "SHA-256", "sem hash publicado");
            digest = "sha256:" + new string('0', 64); Fails(() => up.Install(latest("dono/projeto"), null, CancellationToken.None).GetAwaiter().GetResult(), "não confere", "hash errado"); Is(File.ReadAllText(p.EngineExe) == "motor antigo", "motor antigo mantido");
            digest = "sha256:" + sha; dl = "https://exemplo.invalid/m.zip"; Fails(() => latest("dono/projeto"), "não é confiável", "endereço de outro site"); dl = null;
            up.Install(latest("dono/projeto"), new Direct(v => last = v), CancellationToken.None).GetAwaiter().GetResult();
            Is(File.ReadAllText(p.EngineExe) == "novo motor" && last == 1, "instalou e informou progresso"); Is(File.ReadAllText(p.EngineConfig) == "{\"meu\":1}", "dados do jogador preservados");
            Is(!Directory.GetDirectories(p.Root, ".baixando*").Any(), "sem sobras"); srv.Stop();
        }
    }
    class Direct : IProgress<double> { readonly Action<double> f; public Direct(Action<double> f) { this.f = f; } public void Report(double v) { f(v); } }

    static void RealEngine()
    {
        var p = New(); Directory.CreateDirectory(p.User);
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(engineExe), "*.dll").Concat(new[] { engineExe })) File.Copy(f, Path.Combine(p.Engine, Path.GetFileName(f)));
        var games = Path.Combine(p.Root, "jogos"); Directory.CreateDirectory(games);
        var c = new EngineConfig(p); c.Set("General", "volume_slider", 37); c.Set("General", "console_language", 17); c.Set("GPU", "fsr_enabled", true); c.Set("GPU", "full_screen_mode", "Fullscreen (Borderless)"); c.Set("GPU", "present_mode", "Fifo"); c.Set("Vulkan", "pipeline_cache_enabled", true); c.Set("Log", "sync", false); c.Save();
        var extra = Path.Combine(p.Root, "Conteúdo extra"); AddDlc(Path.Combine(extra, "CUSA03219"), "um", "CATEGORY", "ac", "CONTENT_ID", "UP0082-CUSA03219_00-EXEMPLODLC000001"); new Dlc(p).Choose(extra, "CUSA03219");
        using (var x = new Engine(p).Start("--add-game-folder \"" + games + "\"")) { if (!x.WaitForExit(12000)) { x.Kill(); Is(false, "o motor não terminou"); return; } Is(x.ExitCode == 0, "saída " + x.ExitCode); }
        c = new EngineConfig(p);
        Is(c.Get("General", "volume_slider", 0) == 37 && c.Get("General", "console_language", 0) == 17 && c.Get("GPU", "fsr_enabled", false) && c.Get("GPU", "present_mode", "") == "Fifo" && c.Get("GPU", "full_screen_mode", "") == "Fullscreen (Borderless)" && c.Get("Vulkan", "pipeline_cache_enabled", false) && !c.Get("Log", "sync", true), "o motor aceitou os valores do launcher");
        Is(c.Get("GPU", "vblank_frequency", 0) == 60, "o motor completou os padrões"); Is(File.ReadAllText(p.EngineConfig).Contains("jogos"), "comando executado");
        Is(new Dlc(p).Custom == extra, "o motor leu e manteve a pasta de DLC com acento");
        new Dlc(p).Clear(); using (var x = new Engine(p).Start("--set-addon-folder \"" + extra + "\"")) { if (!x.WaitForExit(12000)) { x.Kill(); Is(false, "o motor não terminou"); return; } }
        Is(new Dlc(p).Custom == extra, "o motor grava na mesma opção que o launcher usa");
        Is(new Logs(p).Latest() != null, "o log aparece onde o launcher procura");
    }
}
