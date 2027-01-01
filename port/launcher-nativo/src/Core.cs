// Logica do launcher, sem interface. Os testes em Tests.cs usam estas mesmas classes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Sem esta linha o Windows aplica as regras do .NET 4.0, sem TLS 1.2, e o GitHub recusa a conexao.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace So5
{
    /// Erro esperado, com mensagem pronta para mostrar ao jogador.
    public class UserError : Exception { public UserError(string m) : base(m) { } }

    public static class Json
    {
        static JavaScriptSerializer S() { return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }; }

        public static Dictionary<string, object> Read(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, object>();
            return Parse(File.ReadAllText(path, Encoding.UTF8), Path.GetFileName(path));
        }
        public static Dictionary<string, object> Parse(string text, string name)
        {
            try
            {
                var d = S().DeserializeObject(text) as Dictionary<string, object>;
                if (d != null) return d;
            }
            catch (ArgumentException) { }
            throw new UserError("O arquivo " + name + " está corrompido e não pôde ser lido.");
        }
        public static void Write(string path, object data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Indent(S().Serialize(data)), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
        static string Indent(string s)
        {
            var b = new StringBuilder(); int depth = 0; bool str = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (str) { b.Append(c); if (c == '\\') b.Append(s[++i]); else if (c == '"') str = false; continue; }
                if (c == '"') { str = true; b.Append(c); }
                else if (c == '{' || c == '[')
                {
                    if (i + 1 < s.Length && (s[i + 1] == '}' || s[i + 1] == ']')) { b.Append(c).Append(s[++i]); continue; }
                    b.Append(c).Append('\n').Append(' ', ++depth * 2);
                }
                else if (c == '}' || c == ']') b.Append('\n').Append(' ', --depth * 2).Append(c);
                else if (c == ',') b.Append(",\n").Append(' ', depth * 2);
                else if (c == ':') b.Append(": ");
                else b.Append(c);
            }
            return b.Append('\n').ToString();
        }
    }

    /// Pastas do port nativo. No modo portatil, tudo fica ao lado do launcher;
    /// com --pasta (ex.: RecompLauncher), dados/saves ficam em Root e o motor em Install.
    public class Paths
    {
        public readonly string Root;
        public readonly string Install;
        public Paths(string root, string engineRoot = null)
        {
            Root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Install = string.IsNullOrEmpty(engineRoot) ? Root : Path.GetFullPath(engineRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        string In(params string[] s) { return Path.Combine(new[] { Root }.Concat(s).ToArray()); }
        public string Engine { get { return Path.Combine(Install, "programa"); } }
        public string EngineExe { get { return Path.Combine(Engine, "bb-probe.exe"); } }
        /// Codigo do jogo ja convertido a partir do eboot.bin do dono.
        public string Boot { get { return In("out", "boot-linked.bin"); } }
        public string Content { get { return In("out", "content.bin"); } }
        public string Translation
        {
            get
            {
                var data = In("traducao", "arquivos");
                if (Directory.Exists(data) || string.Equals(Root, Install, StringComparison.OrdinalIgnoreCase)) return data;
                return Path.Combine(Install, "traducao", "arquivos");
            }
        }
        public string User { get { return In("user"); } }
        /// Copia do save usada pelo menu de teste.
        public string TestUser { get { return In("medida", "user"); } }
        public string Data { get { return In("dados"); } }
        public string Logs { get { return In("logs"); } }
        public string SaveRoot { get { return Path.Combine(User, "savedata"); } }
        public string Backups { get { return In("backups"); } }
        public string Reports { get { return In("relatorios"); } }
        public string LauncherConfig { get { return In("launcher.json"); } }
    }

    public class LauncherConfig
    {
        readonly string file; readonly Dictionary<string, object> d;
        public LauncherConfig(Paths p) { file = p.LauncherConfig; d = Json.Read(file); }
        string G(string k) { object v; return d.TryGetValue(k, out v) ? v as string ?? "" : ""; }
        public string GameDir { get { return G("pasta_do_jogo"); } set { d["pasta_do_jogo"] = value; } }
        /// "dono/projeto" no GitHub. Sem nada gravado, o do port; apagado em Manutencao, fica vazio.
        public const string DefaultRepo = "LUUKASR1/so5-launcher";
        public string Repo { get { return d.ContainsKey("repositorio") ? G("repositorio") : DefaultRepo; } set { d["repositorio"] = value; } }
        public void Save() { Json.Write(file, d); }
        public static bool ValidRepo(string r)
        {
            return Regex.IsMatch(r ?? "", @"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}$");
        }
    }

    /// param.sfo
    public static class Psf
    {
        public static Dictionary<string, object> Read(string path) { return Parse(File.ReadAllBytes(path)); }
        public static Dictionary<string, object> Parse(byte[] b)
        {
            var r = new Dictionary<string, object>();
            try
            {
                if (b.Length < 20 || b[0] != 0 || b[1] != 'P' || b[2] != 'S' || b[3] != 'F') throw new UserError("param.sfo inválido.");
                int keys = BitConverter.ToInt32(b, 8), data = BitConverter.ToInt32(b, 12), n = BitConverter.ToInt32(b, 16);
                if (n < 0 || n > 1000) throw new UserError("param.sfo inválido.");
                for (int i = 0; i < n; i++)
                {
                    int e = 20 + i * 16, k = keys + BitConverter.ToUInt16(b, e), end = k;
                    while (b[end] != 0) end++;
                    int fmt = BitConverter.ToUInt16(b, e + 2), len = BitConverter.ToInt32(b, e + 4), off = data + BitConverter.ToInt32(b, e + 12);
                    var name = Encoding.UTF8.GetString(b, k, end - k);
                    if (fmt == 0x0404) r[name] = BitConverter.ToInt32(b, off);
                    else if (fmt == 0x0204) r[name] = Encoding.UTF8.GetString(b, off, len).TrimEnd('\0');
                    else { var raw = new byte[len]; Array.Copy(b, off, raw, 0, len); r[name] = raw; }
                }
            }
            catch (Exception e) when (e is IndexOutOfRangeException || e is ArgumentException || e is OverflowException) { throw new UserError("param.sfo inválido."); }
            return r;
        }
        public static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string ?? "" : ""; }
    }

    public class GameInfo { public string Dir, Serial, Title, Version, Icon, Background; public bool HasPatch; }

    public static class Game
    {
        public static readonly string[] Serials = { "CUSA03219", "CUSA03246" };

        /// A pasta do jogo a partir do arquivo escolhido. Um .pkg e criptografado, e o launcher nao decifra nada.
        public static string Folder(string file)
        {
            if (file.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase)) throw new UserError("O .pkg é um pacote criptografado, e o launcher não abre a proteção dele. Use a pasta do jogo já extraído (CUSA03219, versão 01.00) e escolha o eboot.bin dentro dela.");
            return Path.GetDirectoryName(file);
        }
        public static GameInfo Check(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new UserError("A pasta do jogo não foi encontrada.");
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            var sfo = Path.Combine(dir, "sce_sys", "param.sfo");
            if (!File.Exists(Path.Combine(dir, "eboot.bin")) || !File.Exists(sfo))
                throw new UserError("Esta pasta não parece uma extração feita no PS4: ela precisa ter eboot.bin e sce_sys\\param.sfo juntos.");
            var p = Psf.Read(sfo);
            string serial = Psf.Str(p, "TITLE_ID"), title = Psf.Str(p, "TITLE");
            if (!Serials.Contains(serial) && title.IndexOf("Integrity and Faithlessness", StringComparison.OrdinalIgnoreCase) < 0)
                throw new UserError("Este jogo é \"" + title + "\" (" + serial + "). O launcher só funciona com Star Ocean: Integrity and Faithlessness.");
            Func<string, string> opt = n => { var f = Path.Combine(dir, "sce_sys", n); return File.Exists(f) ? f : null; };
            return new GameInfo
            {
                Dir = dir, Serial = serial, Title = title, Version = Psf.Str(p, "APP_VER"),
                Icon = opt("icon0.png"), Background = opt("pic1.png") ?? opt("pic0.png"),
                HasPatch = Directory.Exists(Path.Combine(Path.GetDirectoryName(dir) ?? dir, serial + "-patch"))
            };
        }
    }

    public static class Files
    {
        public const long MaxUnpacked = 8L << 30;

        public static long Size(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        public static string Human(long n)
        {
            string[] u = { "B", "KB", "MB", "GB" }; double v = n; int i = 0;
            while (v >= 1024 && i < 3) { v /= 1024; i++; }
            return v.ToString(i == 0 ? "0" : "0.#", CultureInfo.GetCultureInfo("pt-BR")) + " " + u[i];
        }
        public static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from)) Copy(d, Path.Combine(to, Path.GetFileName(d)));
        }
        /// Extrai recusando caminhos que saiam do destino e arquivos descompactados grandes demais.
        public static void Unzip(string zip, string to)
        {
            var root = Path.GetFullPath(to).TrimEnd('\\') + "\\"; long total = 0;
            Directory.CreateDirectory(root);
            using (var z = OpenZip(zip))
                foreach (var e in z.Entries)
                {
                    var name = e.FullName.Replace('/', '\\');
                    if (name.Contains(":") || Path.IsPathRooted(name)) throw new UserError("O ZIP contém caminhos inválidos.");
                    var dest = Path.GetFullPath(Path.Combine(root, name));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new UserError("O ZIP contém caminhos inválidos.");
                    if (name.EndsWith("\\")) { Directory.CreateDirectory(dest); continue; }
                    if ((total += e.Length) > MaxUnpacked) throw new UserError("O conteúdo do ZIP é grande demais.");
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, false);
                }
        }
        public static ZipArchive OpenZip(string zip)
        {
            try { return ZipFile.OpenRead(zip); }
            catch (InvalidDataException) { throw new UserError("O arquivo não é um ZIP válido ou está corrompido."); }
        }
        public static string Sha256(Stream s)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }
        public static string Sha256(string path) { using (var f = File.OpenRead(path)) return Sha256(f); }
        public static string Unique(string dir, string name, string ext)
        {
            Directory.CreateDirectory(dir);
            var stamp = name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"); var p = Path.Combine(dir, stamp + ext);
            for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, stamp + "-" + i + ext);
            return p;
        }
        public static void Delete(string dir) { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    public class SaveInfo { public string User, Serial, Name, Title, Subtitle, Detail, Icon, Dir; public DateTime Modified; public long Size; }
    public class BackupInfo { public string File, Kind; public DateTime Date; public long Size; }

    /// Dados que a lista de saves do jogo mostra (runtime_savedata.c): titulo 128, subtitulo 128, detalhe 1024, parametro, data.
    public static class SaveMeta
    {
        public const int Size = 1328;
        public static byte[] FromSfo(Dictionary<string, object> q, DateTime modifiedUtc)
        {
            var b = new byte[Size]; object n;
            Put(b, 0, 128, Psf.Str(q, "MAINTITLE")); Put(b, 128, 128, Psf.Str(q, "SUBTITLE")); Put(b, 256, 1024, Psf.Str(q, "DETAIL"));
            if (q.TryGetValue("SAVEDATA_LIST_PARAM", out n) && n is int) BitConverter.GetBytes((int)n).CopyTo(b, 1280);
            BitConverter.GetBytes(new DateTimeOffset(modifiedUtc).ToUnixTimeSeconds()).CopyTo(b, 1288);
            return b;
        }
        static void Put(byte[] b, int at, int room, string s)
        {
            var t = Encoding.UTF8.GetBytes(s); int n = Math.Min(t.Length, room - 1);
            while (n > 0 && n < t.Length && (t[n] & 0xC0) == 0x80) n--; // nao corta uma letra ao meio
            Array.Copy(t, 0, b, at, n);
        }
        public static string Text(byte[] b, int at, int room)
        {
            if (b.Length < at + room) return "";
            int n = Array.IndexOf(b, (byte)0, at, room); return Encoding.UTF8.GetString(b, at, (n < 0 ? at + room : n) - at);
        }
    }

    /// Saves do motor nativo: savedata\<usuario>\<serial>\NOME (os dados) e NOME.sce_sys (titulo e icone).
    public class Saves
    {
        const string DefaultUser = "1", Meta = ".sce_sys";
        readonly Paths p;
        public Saves(Paths p) { this.p = p; }

        IEnumerable<string[]> Groups()
        {
            if (!Directory.Exists(p.SaveRoot)) yield break;
            foreach (var u in Directory.GetDirectories(p.SaveRoot).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d+$")))
                foreach (var s in Directory.GetDirectories(u).Where(d => Game.Serials.Contains(Path.GetFileName(d))))
                    yield return new[] { Path.GetFileName(u), Path.GetFileName(s), s };
        }

        public List<SaveInfo> List()
        {
            var r = new List<SaveInfo>();
            foreach (var g in Groups())
                foreach (var d in Directory.GetDirectories(g[2]).Where(x => !x.EndsWith(Meta, StringComparison.OrdinalIgnoreCase)))
                {
                    var files = new DirectoryInfo(d).GetFiles("*", SearchOption.AllDirectories); string name = Path.GetFileName(d), bin = Path.Combine(d + Meta, "param.bin"), icon = Path.Combine(d + Meta, "icon0.png");
                    var s = new SaveInfo
                    {
                        User = g[0], Serial = g[1], Name = name, Dir = d, Title = name, Subtitle = "", Detail = "", Icon = File.Exists(icon) ? icon : null,
                        Size = files.Sum(f => f.Length) + Files.Size(d + Meta), Modified = files.Length > 0 ? files.Max(f => f.LastWriteTime) : Directory.GetLastWriteTime(d)
                    };
                    if (File.Exists(bin))
                    {
                        var b = File.ReadAllBytes(bin); var t = SaveMeta.Text(b, 0, 128); if (t != "") s.Title = t;
                        s.Subtitle = SaveMeta.Text(b, 128, 128); s.Detail = SaveMeta.Text(b, 256, 1024); s.Modified = File.GetLastWriteTime(bin);
                    }
                    r.Add(s);
                }
            return r.OrderByDescending(s => s.Modified).ToList();
        }

        public List<BackupInfo> Backups()
        {
            if (!Directory.Exists(p.Backups)) return new List<BackupInfo>();
            return new DirectoryInfo(p.Backups).GetFiles("saves*.zip").OrderByDescending(f => f.LastWriteTime)
                .Select(f => new BackupInfo { File = f.FullName, Date = f.LastWriteTime, Size = f.Length, Kind = f.Name.StartsWith("saves-auto") ? "Automático" : "Manual" }).ToList();
        }

        /// Antes de jogar: so cria outro backup se algum arquivo mudou desde o ultimo.
        public string BackupIfChanged()
        {
            var last = Backups().FirstOrDefault(); var files = Groups().SelectMany(g => new DirectoryInfo(g[2]).EnumerateFiles("*", SearchOption.AllDirectories)).ToList();
            if (files.Count == 0 || last != null && files.All(f => f.LastWriteTime < last.Date && f.CreationTime < last.Date)) return null;
            return Backup(true);
        }

        /// Cria o backup e devolve o caminho, ou null se nao houver saves.
        public string Backup(bool auto = false)
        {
            var groups = Groups().Where(g => Directory.EnumerateFiles(g[2], "*", SearchOption.AllDirectories).Any()).ToList();
            if (groups.Count == 0) return null;
            var file = Files.Unique(p.Backups, auto ? "saves-auto" : "saves", ".zip"); var tmp = file + ".tmp";
            try
            {
                var hashes = new Dictionary<string, object>();
                using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    foreach (var g in groups)
                        foreach (var f in Directory.GetFiles(g[2], "*", SearchOption.AllDirectories))
                        {
                            var name = "saves/" + g[0] + "/" + g[1] + "/" + f.Substring(g[2].Length + 1).Replace('\\', '/');
                            z.CreateEntryFromFile(f, name, CompressionLevel.Optimal);
                            hashes[name] = Files.Sha256(f);
                        }
                    using (var w = new StreamWriter(z.CreateEntry("manifesto.json").Open(), new UTF8Encoding(false)))
                        w.Write(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new Dictionary<string, object> {
                            { "formato", Format }, { "criado_em", DateTime.UtcNow.ToString("o") }, { "arquivos", hashes } }));
                }
                Verify(tmp);
                File.Move(tmp, file);
                return file;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        /// 1 = launcher antigo (saves do shadPS4); 2 = port nativo.
        const int Format = 2;
        static Dictionary<string, object> Manifest(ZipArchive z)
        {
            var m = z.GetEntry("manifesto.json"); if (m == null) return null;
            using (var r = new StreamReader(m.Open(), Encoding.UTF8)) return Json.Parse(r.ReadToEnd(), "manifesto.json");
        }
        static int FormatOf(Dictionary<string, object> m) { object v; return m != null && m.TryGetValue("formato", out v) && v is int ? (int)v : 0; }

        /// Confere todos os arquivos do backup com o manifesto.
        public static void Verify(string zip, int format = Format)
        {
            using (var z = Files.OpenZip(zip))
            {
                var m = Manifest(z);
                if (m == null) throw new UserError("Este ZIP não é um backup criado pelo launcher.");
                if (FormatOf(m) != format) throw new UserError("Este backup é de outra versão do launcher. Use Importar ZIP.");
                object list; var hashes = m.TryGetValue("arquivos", out list) ? list as Dictionary<string, object> : null;
                var entries = z.Entries.Where(e => e.FullName != "manifesto.json" && !e.FullName.EndsWith("/")).ToList();
                if (hashes == null || hashes.Count != entries.Count) throw new UserError("O backup está incompleto.");
                foreach (var e in entries)
                {
                    object want;
                    if (!Regex.IsMatch(e.FullName, @"^saves/\d+/CUSA\d{5}/.") || !hashes.TryGetValue(e.FullName, out want)) throw new UserError("O backup contém arquivos inesperados.");
                    string got;
                    try { using (var s = e.Open()) got = Files.Sha256(s); }
                    catch (InvalidDataException) { got = ""; }
                    if (got != want as string) throw new UserError("O backup está corrompido: " + e.FullName);
                }
            }
        }

        /// Substitui os saves pelos do backup. Antes, guarda os atuais em um backup automatico.
        public string Restore(string zip)
        {
            Verify(zip);
            var safety = Backup(true); var tmp = Staging();
            try
            {
                Files.Unzip(zip, tmp);
                var moves = new List<string[]>();
                foreach (var u in Directory.GetDirectories(Path.Combine(tmp, "saves")))
                    foreach (var s in Directory.GetDirectories(u))
                        moves.Add(new[] { s, Path.Combine(p.SaveRoot, Path.GetFileName(u), Path.GetFileName(s)) });
                Swap(moves, tmp);
                return safety;
            }
            finally { Files.Delete(tmp); }
        }

        string Staging() { var d = Path.Combine(p.SaveRoot, ".launcher-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

        /// Troca pastas; se algo falhar no meio, devolve as originais.
        static void Swap(List<string[]> moves, string tmp)
        {
            var undo = new Stack<string[]>();
            try
            {
                for (int i = 0; i < moves.Count; i++)
                {
                    string from = moves[i][0], to = moves[i][1], old = null;
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    if (Directory.Exists(to)) { old = Path.Combine(tmp, "antigo-" + i); Directory.Move(to, old); }
                    undo.Push(new[] { to, old });
                    Directory.Move(from, to);
                }
            }
            catch
            {
                foreach (var u in undo) { Files.Delete(u[0]); if (u[1] != null) Directory.Move(u[1], u[0]); }
                throw;
            }
        }

        /// Importa um backup (deste launcher ou do antigo), saves deste port ou saves descriptografados do PS4 (pasta ou .zip).
        /// Devolve quantos saves entraram.
        public int Import(string source, out string safety)
        {
            var tmp = Staging(); safety = null;
            try
            {
                var dir = source;
                if (File.Exists(source))
                {
                    if (!IsZip(source))
                    {
                        if (EncryptedPair(source)) throw Encrypted();
                        throw new UserError("Escolha um arquivo .zip ou a pasta do save.");
                    }
                    int f; using (var z = Files.OpenZip(source)) f = FormatOf(Manifest(z));
                    if (f == Format) { safety = Restore(source); return List().Count; }
                    if (f == 1) Verify(source, 1); // backup do launcher antigo: confere e segue como save do PS4
                    dir = Path.Combine(tmp, "zip"); Files.Unzip(source, dir);
                }
                else if (!Directory.Exists(source)) throw new UserError("O caminho escolhido não existe.");

                var moves = new List<string[]>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int count = 0;
                Action<string, string, Action<string, string>> take = (serial, name, fill) =>
                {
                    if (!Game.Serials.Contains(serial)) throw new UserError("Este save é de outro jogo (" + (serial == "" ? "sem identificação" : serial) + ").");
                    if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.-]{1,64}$") || name.Trim('.') == "" || name.EndsWith(Meta, StringComparison.OrdinalIgnoreCase)) throw new UserError("O save tem um nome inválido.");
                    if (!seen.Add(serial + "/" + name)) throw new UserError("Há dois saves com o mesmo nome: " + name + ".");
                    string data = Path.Combine(tmp, "novo-" + count), meta = data + Meta, to = Path.Combine(p.SaveRoot, DefaultUser, serial, name); count++;
                    Directory.CreateDirectory(data); Directory.CreateDirectory(meta); fill(data, meta);
                    moves.Add(new[] { data, to }); moves.Add(new[] { meta, to + Meta });
                };
                // Saves deste port: NOME ao lado de NOME.sce_sys\param.bin, dentro de uma pasta com o codigo do jogo.
                foreach (var bin in Directory.GetFiles(dir, "param.bin", SearchOption.AllDirectories).Where(f => Path.GetDirectoryName(f).EndsWith(Meta, StringComparison.OrdinalIgnoreCase)))
                {
                    var m = Path.GetDirectoryName(bin); var d = m.Substring(0, m.Length - Meta.Length); if (!Directory.Exists(d)) continue;
                    if (new FileInfo(bin).Length != SaveMeta.Size) throw new UserError("Os dados do save " + Path.GetFileName(d) + " estão danificados.");
                    take(Path.GetFileName(Path.GetDirectoryName(d)), Path.GetFileName(d), (data, meta) => { Files.Copy(d, data); Files.Copy(m, meta); });
                }
                // Saves do PS4 ou do shadPS4: NOME\sce_sys\param.sfo.
                foreach (var sfo in Directory.GetFiles(dir, "param.sfo", SearchOption.AllDirectories).Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "sce_sys", StringComparison.OrdinalIgnoreCase)))
                {
                    var s = Path.GetDirectoryName(Path.GetDirectoryName(sfo)); var q = Psf.Read(sfo); var name = Psf.Str(q, "SAVEDATA_DIRECTORY"); if (name == "") name = Path.GetFileName(s);
                    if (Path.GetFileName(s).StartsWith("sce_bu", StringComparison.OrdinalIgnoreCase)) continue; // copia interna do console
                    take(Psf.Str(q, "TITLE_ID"), name, (data, meta) =>
                    {
                        Files.Copy(s, data); Files.Delete(Path.Combine(data, "sce_sys"));
                        var when = File.GetLastWriteTimeUtc(sfo); var bin = Path.Combine(meta, "param.bin"); File.WriteAllBytes(bin, SaveMeta.FromSfo(q, when)); File.SetLastWriteTimeUtc(bin, when);
                        var icon = Path.Combine(s, "sce_sys", "icon0.png"); if (File.Exists(icon)) File.Copy(icon, Path.Combine(meta, "icon0.png"));
                    });
                }
                if (count == 0)
                {
                    if (Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Any(EncryptedPair)) throw Encrypted();
                    throw new UserError("Nenhum save foi encontrado. Um save descriptografado tem a pasta sce_sys com o arquivo param.sfo.");
                }
                safety = Backup(true);
                Swap(moves, tmp);
                return count;
            }
            finally { Files.Delete(tmp); }
        }

        static bool IsZip(string f) { using (var s = File.OpenRead(f)) return s.ReadByte() == 'P' && s.ReadByte() == 'K'; }

        /// No PS4 um save criptografado sao dois arquivos: NOME e NOME.bin (a chave lacrada, 96 bytes).
        static bool EncryptedPair(string f)
        {
            var key = f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ? f : f + ".bin";
            return File.Exists(key) && new FileInfo(key).Length == 96 && File.Exists(key.Substring(0, key.Length - 4));
        }
        static UserError Encrypted()
        {
            return new UserError("Este save ainda está criptografado pelo PS4. A chave fica no console, então o PC não consegue abri-lo. " +
                "Exporte o save descriptografado no próprio PS4 e importe a pasta aqui.");
        }
    }

    public class CacheItem { public string Name, Note, Warning; public string[] Dirs; public long Size; }

    public class Cache
    {
        readonly Paths p;
        public Cache(Paths p) { this.p = p; }
        public List<CacheItem> List()
        {
            var l = new List<CacheItem> {
                new CacheItem { Name = "Efeitos compilados", Note = "Deixam o jogo mais liso. Limpe só se aparecer erro gráfico ou se trocar a placa de vídeo.",
                    Warning = "Eles serão compilados de novo enquanto você joga, com engasgos no começo.", Dirs = new[] { Path.Combine(p.Data, "user", "cache"), Path.Combine(p.Data, "user", "shader") } },
                new CacheItem { Name = "Registros das partidas", Note = "Servem para achar a causa de um problema.", Warning = "Sem eles não dá para enviar o log de partidas anteriores.", Dirs = new[] { p.Logs } } };
            foreach (var c in l) c.Size = c.Dirs.Sum(d => Files.Size(d));
            return l;
        }
        /// Esvazia somente as pastas listadas acima. Saves e configuracoes nao entram.
        public long Clear(CacheItem c)
        {
            long freed = 0;
            foreach (var d in c.Dirs.Select(x => new DirectoryInfo(x)).Where(x => x.Exists))
            {
                foreach (var f in d.GetFiles("*", SearchOption.AllDirectories))
                    try { var n = f.Length; f.Delete(); freed += n; } catch (IOException) { } catch (UnauthorizedAccessException) { }
                foreach (var s in d.GetDirectories()) try { s.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return freed;
        }
    }

    public class SystemInfo
    {
        public string Os = "?", Cpu = "?", Gpu = "?", Ram = "?";
        public bool Avx2, Vulkan;
        [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint f);

        public static SystemInfo Read()
        {
            var s = new SystemInfo { Avx2 = IsProcessorFeaturePresent(40), Vulkan = File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll")) };
            s.Os = Q("Win32_OperatingSystem", o => ((string)o["Caption"]).Trim() + " " + o["Version"]);
            s.Cpu = Q("Win32_Processor", o => Regex.Replace((string)o["Name"], @"\s+", " ").Trim());
            s.Gpu = Q("Win32_VideoController", o => o["Name"] + " (driver " + o["DriverVersion"] + ")");
            s.Ram = Q("Win32_ComputerSystem", o => Math.Round(Convert.ToDouble(o["TotalPhysicalMemory"]) / (1 << 30)) + " GB");
            return s;
        }
        static string Q(string cls, Func<ManagementBaseObject, string> f)
        {
            try { using (var q = new ManagementObjectSearcher("SELECT * FROM " + cls)) using (var r = q.Get()) return string.Join("; ", r.Cast<ManagementBaseObject>().Select(f)); }
            catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException) { return "?"; }
        }
    }

    public class Report { public string Zip, Error, Title, Body; }

    public class Logs
    {
        const int MaxLog = 20 * 1024 * 1024;
        readonly Paths p;
        public Logs(Paths p) { this.p = p; }

        /// Cada partida grava logs\AAAAMMDD-HHMMSS.log.
        public FileInfo Latest()
        {
            if (!Directory.Exists(p.Logs)) return null;
            return new DirectoryInfo(p.Logs).GetFiles("*.log").Where(f => Regex.IsMatch(f.Name, @"^\d{8}-\d{6}(-\d+)?\.log$")).OrderByDescending(f => f.Name, StringComparer.Ordinal).FirstOrDefault();
        }

        /// Remove nome de usuario, nome do PC, pasta do port, e-mails e IPs publicos do texto.
        public string Sanitize(string t)
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var v in new[] { new[] { p.Root, "%PORT%" }, new[] { profile, "%USERPROFILE%" } })
                foreach (var f in new[] { v[0].Replace("\\", "\\\\"), v[0], v[0].Replace("\\", "/") }) t = Regex.Replace(t, Regex.Escape(f), v[1], RegexOptions.IgnoreCase);
            foreach (var n in new[] { Environment.UserName, Environment.MachineName }.Where(x => x.Length > 2))
                t = Regex.Replace(t, @"(?<![A-Za-z0-9])" + Regex.Escape(n) + @"(?![A-Za-z0-9])", "<oculto>", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+\.[A-Za-z0-9.-]+", "<e-mail>");
            t = Regex.Replace(t, @"(?i)\b(token|password|senha|npid)\b(""?\s*[:=]\s*)(""[^""]*""|\S+)", "$1$2<oculto>");
            return Regex.Replace(t, @"(?<![\d.])(?!127\.|10\.|192\.168\.|0\.)(?:\d{1,3}\.){3}\d{1,3}:\d+", "<ip>");
        }

        public static string ReadTail(string f, int max)
        {
            using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bool cut = s.Length > max; if (cut) s.Seek(-max, SeekOrigin.End);
                using (var r = new StreamReader(s, Encoding.UTF8))
                {
                    if (cut) r.ReadLine();
                    return (cut ? "[início cortado: o log passava de " + Files.Human(max) + "]\n" : "") + r.ReadToEnd();
                }
            }
        }

        /// Ultima falha do log e, se o motor a escreveu, a sequencia de chamadas do jogo.
        public static string FindError(string log)
        {
            var lines = log.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
                if (Regex.IsMatch(lines[i], @"^(Host fault|Guest fault|STOP:|ERROR:|Assertion|terminate called)"))
                {
                    var m = lines[i].Trim(); var calls = lines.Skip(i + 1).Take(6).FirstOrDefault(l => l.Contains("calls:")); if (calls != null) m += " |" + calls.Substring(calls.IndexOf("calls:"));
                    m = Regex.Replace(m.Replace("\r", ""), @"[A-Za-z]:[\\/][^*?""<>|:]*[\\/](?=[^\\/]+\.(exe|dll))", ""); // so o nome do programa, sem a pasta
                    return m.Length > 400 ? m.Substring(0, 400) : m;
                }
            return null;
        }

        /// Monta o ZIP local. Nada e enviado: o jogador revisa e anexa. Saves nunca entram.
        public Report Build(GameInfo game, string engineVersion, SystemInfo sys, int? exitCode = null)
        {
            var latest = Latest();
            var log = latest == null ? "" : Sanitize(ReadTail(latest.FullName, MaxLog));
            var err = FindError(log);
            var info = new StringBuilder()
                .AppendLine("Port nativo: " + (string.IsNullOrEmpty(engineVersion) ? "versão desconhecida" : engineVersion))
                .AppendLine("Jogo: " + (game == null ? "não configurado" : game.Serial + " versão " + game.Version + (game.HasPatch ? " com update" : "")))
                .AppendLine("Windows: " + sys.Os).AppendLine("Processador: " + sys.Cpu).AppendLine("Placa de vídeo: " + sys.Gpu).AppendLine("Memória: " + sys.Ram);
            if (exitCode != null) info.AppendLine("Código de saída: " + exitCode.Value);
            var text = Sanitize(info.ToString()).Replace("\r", "");
            var zip = Files.Unique(p.Reports, "relatorio", ".zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                Action<string, string> add = (n, t) => { using (var w = new StreamWriter(z.CreateEntry(n).Open(), new UTF8Encoding(false))) w.Write(t); };
                add("sistema.txt", text);
                if (log != "")
                {
                    add(latest.Name, log);
                    var csv = Path.ChangeExtension(latest.FullName, ".csv"); if (File.Exists(csv)) add(Path.GetFileName(csv), ReadTail(csv, MaxLog)); // tempos de quadro
                }
            }
            var title = err == null ? "Problema: " : "Erro: " + (err.Length > 110 ? err.Substring(0, 110) + "…" : err);
            var body = "**O que aconteceu**\n(descreva o que você estava fazendo)\n\n**Sistema**\n```\n" + text + "```\n" +
                (err == null ? "" : "\n**Último erro no log**\n```\n" + err + "\n```\n") + "\n**Log**\nAnexe aqui o arquivo `" + Path.GetFileName(zip) + "`.\n";
            return new Report { Zip = zip, Error = err, Title = title, Body = body };
        }

        public static string IssueUrl(string repo, Report r)
        {
            if (!LauncherConfig.ValidRepo(repo)) throw new UserError("A página do projeto no GitHub ainda não foi configurada.");
            var body = r.Body.Length > 3000 ? r.Body.Substring(0, 3000) : r.Body;
            return "https://github.com/" + repo + "/issues/new?title=" + Uri.EscapeDataString(r.Title) + "&body=" + Uri.EscapeDataString(body);
        }
    }

    public class TrophyInfo
    {
        public int Id, Have = -1, Goal; public char Grade; public bool Hidden, Missable, Earned; public DateTime? When; public string Name, Asks, Tip;
        public string GradeName { get { return Grade == 'P' ? "Platina" : Grade == 'O' ? "Ouro" : Grade == 'R' ? "Prata" : "Bronze"; } }
    }
    /// Trofeus: a lista vem com o motor (trofeus.txt) e o que foi ganho, da pasta do jogador, onde o motor anota.
    public static class Trophies
    {
        const string Set = "NPWR09715_00";
        public const string Guide = "https://www.gamerguides.com/star-ocean-integrity-and-faithlessness/extras/trophy-guide/trophy-guide-1";
        static IEnumerable<string> Lines(string f)
        {
            if (!File.Exists(f)) return new string[0];
            // O jogo pode estar aberto e escrevendo.
            using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd().Replace("\r", "").Split('\n');
        }
        public static List<TrophyInfo> List(Paths p)
        {
            var all = new List<TrophyInfo>();
            foreach (var c in Lines(Path.Combine(p.Engine, "trofeus.txt")).Where(l => !l.StartsWith("#")).Select(l => l.Split('|')))
            {
                int id; if (c.Length != 6 || c[1].Length != 1 || !int.TryParse(c[0], out id)) continue;
                all.Add(new TrophyInfo { Id = id, Grade = c[1][0], Hidden = c[2].Contains("e"), Missable = c[2].Contains("p"), Name = c[3], Asks = c[4], Tip = c[5] });
            }
            var by = all.ToDictionary(t => t.Id); TrophyInfo x; int n; string dir = Path.Combine(p.User, "trophy", Set);
            foreach (var l in Lines(Path.Combine(dir, "unlocked.txt"))) if (int.TryParse(l, out n) && by.TryGetValue(n, out x)) x.Earned = true;
            foreach (var l in Lines(Path.Combine(p.User, "trophies.jsonl")))
            {
                var m = Regex.Match(l, "\"trophy_id\":(\\d{1,4}),\"unlocked_at\":\"([^\"]+)\""); DateTime when;
                if (!m.Success || !by.TryGetValue(int.Parse(m.Groups[1].Value), out x)) continue;
                x.Earned = true; // a primeira vez e a que vale
                if (x.When == null && DateTime.TryParse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out when)) x.When = when.ToLocalTime();
            }
            foreach (var l in Lines(Path.Combine(dir, "progresso.txt")))
            {
                var m = Regex.Match(l, @"^(\d{1,4})=(\d{1,6})/(\d{1,6})$"); if (m.Success && by.TryGetValue(int.Parse(m.Groups[1].Value), out x)) { x.Have = int.Parse(m.Groups[2].Value); x.Goal = int.Parse(m.Groups[3].Value); }
            }
            if (by.TryGetValue(0, out x)) { x.Have = all.Count(t => t.Earned && t.Id != 0); x.Goal = all.Count - 1; }
            return all;
        }
        /// As imagens ficam na copia do jogo do dono, sem criptografia, em um pacote de arquivos com nome.
        public static Dictionary<int, byte[]> Icons(string gameDir)
        {
            var r = new Dictionary<int, byte[]>(); var f = Path.Combine(gameDir, "sce_sys", "trophy", "trophy00.trp"); if (!File.Exists(f)) return r;
            var b = File.ReadAllBytes(f); Func<int, int, long> be = (at, size) => { long v = 0; for (int i = 0; i < size; i++) v = v << 8 | b[at + i]; return v; };
            if (b.Length < 0x60 || be(0, 4) != 0xDCA24D00) return r;
            for (long i = 0, n = be(0x10, 4); i < n && 0x60 + 64 * (i + 1) <= b.Length; i++)
            {
                int e = (int)(0x60 + 64 * i); var m = Regex.Match(Encoding.ASCII.GetString(b, e, 32), @"^TROP(\d{3})\.PNG\0"); long from = be(e + 32, 8), size = be(e + 40, 8);
                if (!m.Success || from < 0 || size < 1 || from > b.Length || size > b.Length - from) continue;
                var icon = new byte[size]; Array.Copy(b, from, icon, 0, size); r[int.Parse(m.Groups[1].Value)] = icon;
            }
            return r;
        }
    }

    public class News { public string Version, Date; public List<string> Items = new List<string>(); }

    /// novidades.txt: "# versao | data" seguido de linhas "- texto". A versao mais nova vem primeiro.
    public static class NewsFile
    {
        public static List<News> Parse(string text)
        {
            var r = new List<News>();
            foreach (var l in text.Replace("\r", "").Split('\n').Select(x => x.Trim()))
                if (l.StartsWith("# ")) { var a = l.Substring(2).Split('|'); r.Add(new News { Version = a[0].Trim(), Date = a.Length > 1 ? a[1].Trim() : "" }); }
                else if (l.StartsWith("- ") && r.Count > 0) r[r.Count - 1].Items.Add(l.Substring(2).Trim());
            return r;
        }
        public static List<News> Read(Paths p) { var f = Path.Combine(p.Engine, "novidades.txt"); return File.Exists(f) ? Parse(File.ReadAllText(f, Encoding.UTF8)) : new List<News>(); }
    }

    public class Release { public string Version, Url, Sha256; public long Size; }

    /// Baixa a versao nova das releases do projeto. So instala se o SHA-256 publicado conferir.
    public class Updater
    {
        public const string Asset = "so5-nativo-win64.zip";
        readonly Paths p; readonly string api; readonly HttpClient http;
        public Updater(Paths p, string api = "https://api.github.com")
        {
            this.p = p; this.api = api;
            http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("so5-launcher/2.0");
        }

        bool Allowed(string url)
        {
            Uri u; if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme == "https") return u.Host == "github.com" || u.Host == "api.github.com";
            return u.IsLoopback && api.StartsWith("http://localhost:"); // apenas nos testes
        }

        public async Task<Release> Latest(string repo)
        {
            if (!LauncherConfig.ValidRepo(repo)) throw new UserError("A página do projeto no GitHub ainda não foi configurada.");
            Dictionary<string, object> d;
            try
            {
                using (var r = await http.GetAsync(api + "/repos/" + repo + "/releases/latest"))
                {
                    if (r.StatusCode == System.Net.HttpStatusCode.NotFound) throw new UserError("O projeto ainda não publicou nenhuma versão.");
                    if (!r.IsSuccessStatusCode) throw new UserError("O GitHub respondeu com erro " + (int)r.StatusCode + ". Tente mais tarde.");
                    d = Json.Parse(await r.Content.ReadAsStringAsync(), "de versões");
                }
            }
            catch (HttpRequestException) { throw new UserError("Sem conexão com o GitHub. Verifique a internet."); }
            object assets; d.TryGetValue("assets", out assets);
            var a = (assets as object[] ?? new object[0]).OfType<Dictionary<string, object>>().FirstOrDefault(x => Psf.Str(x, "name") == Asset);
            if (a == null) throw new UserError("A última versão não traz o arquivo " + Asset + ".");
            string url = Psf.Str(a, "browser_download_url"), dig = Psf.Str(a, "digest");
            if (!Regex.IsMatch(dig, "^sha256:[0-9a-f]{64}$")) throw new UserError("A versão publicada não informa o SHA-256, então não será instalada.");
            if (!Allowed(url)) throw new UserError("O endereço de download não é confiável.");
            return new Release { Version = Psf.Str(d, "tag_name"), Url = url, Sha256 = dig.Substring(7), Size = Convert.ToInt64(a.ContainsKey("size") ? a["size"] : 0) };
        }

        /// So entram a pasta "programa" e o proprio launcher; saves, configuracao, traducao e cache ficam como estao.
        public async Task Install(Release r, IProgress<double> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(p.Root);
            var tmp = Path.Combine(p.Root, ".baixando-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(tmp);
            try
            {
                var zip = Path.Combine(tmp, Asset);
                try
                {
                    using (var res = await http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        res.EnsureSuccessStatusCode();
                        long total = res.Content.Headers.ContentLength ?? r.Size, done = 0; var buf = new byte[1 << 17]; int n;
                        using (var src = await res.Content.ReadAsStreamAsync()) using (var dst = File.Create(zip))
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n, ct); done += n;
                                if (progress != null && total > 0) progress.Report(Math.Min(1, (double)done / total));
                            }
                    }
                }
                catch (Exception e) when (e is HttpRequestException || e is IOException) { throw new UserError("O download foi interrompido. Tente novamente."); }
                if (Files.Sha256(zip) != r.Sha256) throw new UserError("O arquivo baixado não confere com o SHA-256 publicado e foi descartado.");
                var dir = Path.Combine(tmp, "novo"); await Task.Run(() => Files.Unzip(zip, dir));
                string engine = Path.Combine(dir, "programa"), launcher = Path.Combine(dir, LauncherName);
                if (!File.Exists(Path.Combine(engine, "bb-probe.exe"))) throw new UserError("O pacote baixado não contém o motor.");
                var old = Path.Combine(tmp, "antigo"); bool had = Directory.Exists(p.Engine);
                if (had) Directory.Move(p.Engine, old);
                try { Directory.Move(engine, p.Engine); }
                catch { if (had) Directory.Move(old, p.Engine); throw; }
                if (File.Exists(launcher))
                {
                    // Um programa aberto pode ser renomeado, mas nao apagado: o antigo sai na proxima abertura.
                    string now = Path.Combine(p.Root, LauncherName), gone = now + ".antigo"; if (File.Exists(gone)) File.Delete(gone);
                    if (File.Exists(now)) File.Move(now, gone);
                    try { File.Move(launcher, now); } catch { if (File.Exists(gone)) File.Move(gone, now); throw; }
                }
            }
            finally { try { Files.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        public const string LauncherName = "Star Ocean 5.exe";
        /// Apaga o que uma atualizacao anterior deixou para tras.
        public static void CleanUp(Paths p)
        {
            var gone = Path.Combine(p.Root, LauncherName + ".antigo");
            try { if (File.Exists(gone)) File.Delete(gone); if (Directory.Exists(p.Root)) foreach (var d in Directory.GetDirectories(p.Root, ".baixando-*")) Files.Delete(d); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// Uma partida em andamento.
    public class Session : IDisposable
    {
        internal IntPtr Handle; public int Id; public string Log;
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        public bool Wait(int ms) { return WaitForSingleObject(Handle, ms < 0 ? uint.MaxValue : (uint)ms) == 0; }
        public int ExitCode { get { int c; GetExitCodeProcess(Handle, out c); return c; } }
        /// A janela do jogo ja apareceu?
        public bool HasWindow { get { try { using (var x = Process.GetProcessById(Id)) return x.MainWindowHandle != IntPtr.Zero; } catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { return false; } } }
        public void Dispose() { if (Handle != IntPtr.Zero) CloseHandle(Handle); Handle = IntPtr.Zero; }
    }

    public class Engine
    {
        readonly Paths p;
        public Engine(Paths p) { this.p = p; }
        public bool Installed { get { return File.Exists(p.EngineExe); } }
        public string Version { get { var f = Path.Combine(p.Engine, "versao.txt"); return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; } }
        /// O codigo do jogo ja foi convertido para o motor?
        public bool Converted { get { return File.Exists(p.Boot) && File.Exists(p.Content); } }
        /// Converte a partir da copia da pessoa, se ainda nao foi feito.
        public void Prepare(GameInfo g) { if (!Converted) Converter.Run(g.Dir, p.Boot, p.Content); }
        /// O que impede de jogar, ou null.
        public string Problem
        {
            get
            {
                if (!Installed) return "O jogo ainda não está instalado. Abra Atualizar para baixar.";
                if (!Converted) return "Falta preparar o jogo. Escolha a pasta dele.";
                return null;
            }
        }

        /// Qualquer copia do motor dentro desta pasta conta: todas usam os mesmos saves.
        public bool Running()
        {
            foreach (var x in Process.GetProcessesByName("bb-probe"))
                using (x) try
                    {
                        var f = x.MainModule.FileName;
                        if (f.StartsWith(p.Engine + "\\", StringComparison.OrdinalIgnoreCase) || f.StartsWith(p.Root + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException) { }
            return false;
        }
        public void RequireStopped() { if (Running()) throw new UserError("Feche o jogo antes de continuar."); }

        static string Fwd(string s) { return s.Replace('\\', '/'); }
        /// As mesmas opcoes de nativo\rodar.sh.
        public Dictionary<string, string> Options(GameInfo g, string log, bool test)
        {
            var d = new Dictionary<string, string> {
                { "BB_GAME_PROFILE", "none" }, { "BB_FRAME_HOOKS", "0" }, { "BB_FPS", "30" }, { "BB_VBLANK_HZ", "60" },
                { "BB_DATA_DIR", Fwd(p.Data) }, { "BB_CONFIG", Fwd(Path.Combine(p.Data, "bbport.ini")) },
                { "BB_COPY_GPU_BUFFERS", "1" }, { "BB_GPU_WRITE_TWINS", "1" }, { "BB_GPU_WRITE_TWINS_MAX", "65536" },
                // Anotam no registro as duas falhas raras ainda em aberto: memoria alta e quadros acima de 100 ms.
                { "BB_LIST_UNRESOLVED", "1" }, { "BB_MEMORY_WATCH", "10240" }, { "BB_HITCH_WATCH", "100" },
                { "BB_FRAME_LOG", Fwd(Path.ChangeExtension(log, ".csv")) }, { "BB_SHADER_GAME_DIR", Fwd(g.Dir) },
                // O menu do jogo oferece voltar ao launcher.
                { "BB_LAUNCHER", "1" } };
            if (Directory.Exists(p.Translation)) d["BB_APP0_OVERLAY"] = Fwd(p.Translation);
            if (test) { d["BB_TEST_MENU"] = "1"; d["BB_LUA_FILE"] = Fwd(Path.Combine(p.Data, "ordem.lua")); d["BB_PAD_FILE"] = Fwd(Path.Combine(p.Data, "controle.txt")); }
            return d;
        }

        public Session Play(GameInfo g, bool test = false)
        {
            RequireStopped(); if (Problem != null) throw new UserError(Problem);
            if (test && !Directory.Exists(Path.Combine(p.TestUser, "savedata")) && Directory.Exists(p.SaveRoot)) Files.Copy(p.SaveRoot, Path.Combine(p.TestUser, "savedata"));
            foreach (var d in new[] { p.Data, p.Logs, test ? p.TestUser : p.User }) Directory.CreateDirectory(d);
            var log = Path.Combine(p.Logs, DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            var args = "\"" + p.EngineExe + "\" \"" + Fwd(p.Boot) + "\" --content-profile \"" + Fwd(p.Content) + "\" --app0 \"" + Fwd(g.Dir) + "\" --user \"" + Fwd(test ? p.TestUser : p.User) + "\" --timeout 0";
            return Start(args, Options(g, log, test), log);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo { public int cb; public string reserved, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, n; public IntPtr r2, stdin, stdout, stderr; }
        [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr process, thread; public int pid, tid; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, string env, string dir, ref StartupInfo si, out ProcessInfo pi);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        /// O jogo escreve direto no arquivo de log: assim ele continua mesmo que o launcher seja fechado.
        Session Start(string cmd, Dictionary<string, string> options, string log)
        {
            var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
            {
                var k = (string)v.Key;
                if (k.StartsWith("BB_", StringComparison.OrdinalIgnoreCase)) continue;
                // A ponte RL_SESSION / RL_ACH_TEST fica no processo do launcher.
                if (string.Equals(k, "RL_SESSION", StringComparison.OrdinalIgnoreCase) || string.Equals(k, "RL_ACH_TEST", StringComparison.OrdinalIgnoreCase)) continue;
                env[k] = (string)v.Value;
            }
            foreach (var o in options) env[o.Key] = o.Value;
            var block = string.Concat(env.Select(v => v.Key + "=" + v.Value + "\0")) + "\0";
            using (var o = new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete | FileShare.Inheritable))
            using (var i = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete | FileShare.Inheritable))
            {
                var h = o.SafeFileHandle.DangerousGetHandle(); ProcessInfo pi;
                var si = new StartupInfo { flags = 0x100, stdin = i.SafeFileHandle.DangerousGetHandle(), stdout = h, stderr = h }; si.cb = Marshal.SizeOf(si);
                // Sem janela de console, com as variaveis em Unicode.
                if (!CreateProcessW(p.EngineExe, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, true, 0x08000000 | 0x400, block, p.Data, ref si, out pi))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(pi.thread); return new Session { Handle = pi.process, Id = pi.pid, Log = log };
            }
        }
    }

    /// Transforma o estado dos botoes em comandos: um ao apertar e, com a direcao segurada, repeticoes.
    public class PadRepeat
    {
        string held = ""; double next;
        public const double First = 0.42, Every = 0.11;
        static readonly string[] Directions = { "cima", "baixo", "esquerda", "direita" };
        public List<string> Step(HashSet<string> now, double t)
        {
            var r = now.Where(b => !before.Contains(b)).ToList(); before = new HashSet<string>(now);
            var dir = r.FirstOrDefault(b => Directions.Contains(b));
            if (dir != null) { held = dir; next = t + First; }
            else if (held != "" && !now.Contains(held)) held = "";
            else if (held != "" && t >= next) { r.Add(held); next = t + Every; }
            return r;
        }
        HashSet<string> before = new HashSet<string>();
        /// Ao voltar para o launcher, um botao ainda segurado no jogo nao vira comando.
        public void Ignore(HashSet<string> now) { before = new HashSet<string>(now); held = ""; }
    }
}
