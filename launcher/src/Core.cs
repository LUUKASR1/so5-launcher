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
using System.Xml.Linq;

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

    /// Pastas do port. Tudo fica ao lado do launcher, separado de outras instalacoes do shadPS4.
    public class Paths
    {
        public readonly string Root;
        public Paths(string root) { Root = Path.GetFullPath(root); }
        public string Engine { get { return Path.Combine(Root, "motor"); } }
        public string EngineExe { get { return Path.Combine(Engine, "shadps4.exe"); } }
        public string User { get { return Path.Combine(Engine, "user"); } }
        public string EngineConfig { get { return Path.Combine(User, "config.json"); } }
        public string Logs { get { return Path.Combine(User, "log"); } }
        public string TrophyDefs { get { return Path.Combine(User, "trophy"); } }
        public string Backups { get { return Path.Combine(Root, "backups"); } }
        public string Reports { get { return Path.Combine(Root, "relatorios"); } }
        public string LauncherConfig { get { return Path.Combine(Root, "launcher.json"); } }
        public string Home
        {
            get
            {
                var custom = new EngineConfig(this).Get("General", "home_dir", "");
                return string.IsNullOrEmpty(custom) ? Path.Combine(User, "home") : custom;
            }
        }
    }

    public class LauncherConfig
    {
        readonly string file; readonly Dictionary<string, object> d;
        public LauncherConfig(Paths p) { file = p.LauncherConfig; d = Json.Read(file); }
        string G(string k) { object v; return d.TryGetValue(k, out v) ? v as string ?? "" : ""; }
        public string GameDir { get { return G("pasta_do_jogo"); } set { d["pasta_do_jogo"] = value; } }
        /// "dono/projeto" no GitHub. Vazio ate a pagina existir.
        public string Repo { get { return G("repositorio"); } set { d["repositorio"] = value; } }
        public string EngineVersion { get { return G("versao_do_motor"); } set { d["versao_do_motor"] = value; } }
        public void Save() { Json.Write(file, d); }
        public static bool ValidRepo(string r)
        {
            return Regex.IsMatch(r ?? "", @"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}$");
        }
    }

    /// config.json do motor. So altera as chaves pedidas e preserva o resto.
    public class EngineConfig
    {
        readonly string file; readonly Dictionary<string, object> d;
        public EngineConfig(Paths p) { file = p.EngineConfig; d = Json.Read(file); }
        public T Get<T>(string group, string key, T fallback)
        {
            object g, v;
            if (!d.TryGetValue(group, out g) || !(g is Dictionary<string, object>)) return fallback;
            if (!((Dictionary<string, object>)g).TryGetValue(key, out v) || v == null) return fallback;
            try { return (T)Convert.ChangeType(v, typeof(T), CultureInfo.InvariantCulture); }
            catch (Exception e) when (e is InvalidCastException || e is FormatException || e is OverflowException) { return fallback; }
        }
        public void Set(string group, string key, object value)
        {
            object g;
            if (!d.TryGetValue(group, out g) || !(g is Dictionary<string, object>)) d[group] = g = new Dictionary<string, object>();
            ((Dictionary<string, object>)g)[key] = value;
        }
        public void Save() { Json.Write(file, d); }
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

    public class DlcItem { public string Dir, Title, Icon, Problem; }

    /// DLC opcional. O motor procura PASTA\SERIAL\DLC\sce_sys\param.sfo e ignora em silencio o que nao segue as regras
    /// (LoadAddonFolder, em app_content.cpp); aqui as mesmas regras viram mensagens.
    public class Dlc
    {
        readonly Paths p;
        public Dlc(Paths p) { this.p = p; }
        /// Pasta escolhida pelo jogador, ou "" se nao houver.
        public string Custom { get { return new EngineConfig(p).Get("General", "addon_install_dir", ""); } }
        string Root { get { var c = Custom; return c == "" ? Path.Combine(p.User, "addcont") : c; } }

        public List<DlcItem> List(string serial) { return List(Root, serial); }
        static List<DlcItem> List(string root, string serial)
        {
            var l = new List<DlcItem>(); var d = Path.Combine(root, serial); if (!Directory.Exists(d)) return l;
            foreach (var f in Directory.GetFiles(d, "*.zar")) l.Add(new DlcItem { Dir = f, Title = Path.GetFileName(f), Problem = "O launcher não consegue conferir arquivos .zar. O motor tentará abrir." });
            foreach (var f in Directory.GetDirectories(d)) if (File.Exists(Path.Combine(f, "sce_sys", "param.sfo"))) l.Add(Check(f, serial));
            return l.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        static DlcItem Check(string dir, string serial)
        {
            var icon = Path.Combine(dir, "sce_sys", "icon0.png");
            var r = new DlcItem { Dir = dir, Title = Path.GetFileName(dir), Icon = File.Exists(icon) ? icon : null };
            Dictionary<string, object> s;
            try { s = Psf.Read(Path.Combine(dir, "sce_sys", "param.sfo")); } catch (UserError) { r.Problem = "param.sfo inválido. Extraia a DLC de novo."; return r; }
            if (Psf.Str(s, "TITLE") != "") r.Title = Psf.Str(s, "TITLE");
            string cat = Psf.Str(s, "CATEGORY"), id = Psf.Str(s, "CONTENT_ID");
            var m = Regex.Match(id, @"^[A-Z]{2}\d{4}-([A-Z]{4}\d{5})_\d{2}-[A-Z0-9]{16}$");
            if (cat != "" && !cat.StartsWith("ac", StringComparison.Ordinal)) r.Problem = "Não é uma DLC.";
            else if (!m.Success) r.Problem = "O código da DLC está ausente ou incorreto.";
            else if (m.Groups[1].Value != serial) r.Problem = "É de outro jogo ou região (" + m.Groups[1].Value + ").";
            return r;
        }

        /// Aceita a pasta que contem SERIAL ou a propria pasta SERIAL. So muda a configuracao; nenhum arquivo e copiado ou alterado.
        public List<DlcItem> Choose(string dir, string serial)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new UserError("A pasta de DLC não foi encontrada.");
            dir = Path.GetFullPath(dir); if (dir.Length > 3) dir = dir.TrimEnd('\\');
            var l = List(dir, serial); var up = Path.GetDirectoryName(dir);
            if (l.Count == 0 && up != null && string.Equals(Path.GetFileName(dir), serial, StringComparison.OrdinalIgnoreCase)) { l = List(up, serial); dir = up; }
            if (l.Count == 0)
                throw new UserError(Directory.GetFiles(dir, "*.pkg").Length > 0 || Directory.Exists(Path.Combine(dir, serial)) && Directory.GetFiles(Path.Combine(dir, serial), "*.pkg").Length > 0
                    ? "Aqui há arquivos PKG, que não podem ser lidos. Use as pastas das DLCs já extraídas no seu PS4."
                    : "Nenhuma DLC encontrada. Cada DLC extraída precisa ficar em uma pasta própria dentro de uma pasta chamada " + serial + ".");
            if (l.All(x => x.Problem != null && !x.Dir.EndsWith(".zar"))) throw new UserError("Nenhuma DLC desta pasta serve para o seu jogo.\n\n" + string.Join("\n", l.Take(5).Select(x => x.Title + ": " + x.Problem)));
            Set(dir); return l;
        }
        public void Clear() { Set(""); }
        void Set(string dir) { var c = new EngineConfig(p); c.Set("General", "addon_install_dir", dir); c.Save(); }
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

    /// Saves do motor: home\<usuario>\savedata\<serial>\<save>, com sce_sys\param.sfo dentro de cada um.
    public class Saves
    {
        const string DefaultUser = "1000";
        readonly Paths p;
        public Saves(Paths p) { this.p = p; }

        IEnumerable<string[]> Groups()
        {
            if (!Directory.Exists(p.Home)) yield break;
            foreach (var u in Directory.GetDirectories(p.Home).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d+$")))
            {
                var sd = Path.Combine(u, "savedata");
                if (!Directory.Exists(sd)) continue;
                foreach (var s in Directory.GetDirectories(sd).Where(d => Game.Serials.Contains(Path.GetFileName(d))))
                    yield return new[] { Path.GetFileName(u), Path.GetFileName(s), s };
            }
        }

        public List<SaveInfo> List()
        {
            var r = new List<SaveInfo>();
            foreach (var g in Groups())
                foreach (var d in Directory.GetDirectories(g[2]).Where(x => !Path.GetFileName(x).StartsWith("sce_bu")))
                {
                    var files = new DirectoryInfo(d).GetFiles("*", SearchOption.AllDirectories);
                    var s = new SaveInfo
                    {
                        User = g[0], Serial = g[1], Name = Path.GetFileName(d), Dir = d, Title = Path.GetFileName(d), Subtitle = "", Detail = "",
                        Size = files.Sum(f => f.Length), Modified = files.Length > 0 ? files.Max(f => f.LastWriteTime) : Directory.GetLastWriteTime(d)
                    };
                    var sfo = Path.Combine(d, "sce_sys", "param.sfo");
                    if (File.Exists(sfo))
                        try
                        {
                            var q = Psf.Read(sfo);
                            if (Psf.Str(q, "MAINTITLE") != "") s.Title = Psf.Str(q, "MAINTITLE");
                            s.Subtitle = Psf.Str(q, "SUBTITLE"); s.Detail = Psf.Str(q, "DETAIL");
                        }
                        catch (UserError) { s.Detail = "Dados do save ilegíveis"; }
                    var icon = Path.Combine(d, "sce_sys", "icon0.png"); if (File.Exists(icon)) s.Icon = icon;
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
                            { "formato", 1 }, { "criado_em", DateTime.UtcNow.ToString("o") }, { "arquivos", hashes } }));
                }
                Verify(tmp);
                File.Move(tmp, file);
                return file;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        /// Confere todos os arquivos do backup com o manifesto.
        public static void Verify(string zip)
        {
            using (var z = Files.OpenZip(zip))
            {
                var m = z.GetEntry("manifesto.json");
                if (m == null) throw new UserError("Este ZIP não é um backup criado pelo launcher.");
                object list; Dictionary<string, object> hashes;
                using (var r = new StreamReader(m.Open(), Encoding.UTF8))
                    hashes = Json.Parse(r.ReadToEnd(), "manifesto.json").TryGetValue("arquivos", out list) ? list as Dictionary<string, object> : null;
                var entries = z.Entries.Where(e => e != m && !e.FullName.EndsWith("/")).ToList();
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
                        moves.Add(new[] { s, Path.Combine(p.Home, Path.GetFileName(u), "savedata", Path.GetFileName(s)) });
                Swap(moves, tmp);
                return safety;
            }
            finally { Files.Delete(tmp); }
        }

        string Staging() { var d = Path.Combine(p.Home, ".launcher-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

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

        /// Importa um backup do launcher (.zip) ou saves ja descriptografados (pasta ou .zip).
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
                    bool ours; using (var z = Files.OpenZip(source)) ours = z.GetEntry("manifesto.json") != null;
                    if (ours) { safety = Restore(source); return List().Count; }
                    dir = Path.Combine(tmp, "zip"); Files.Unzip(source, dir);
                }
                else if (!Directory.Exists(source)) throw new UserError("O caminho escolhido não existe.");

                var found = Directory.GetFiles(dir, "param.sfo", SearchOption.AllDirectories)
                    .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "sce_sys", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetDirectoryName(Path.GetDirectoryName(f))).ToList();
                if (found.Count == 0)
                {
                    if (Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Any(EncryptedPair)) throw Encrypted();
                    throw new UserError("Nenhum save foi encontrado. Um save descriptografado tem a pasta sce_sys com o arquivo param.sfo.");
                }
                var moves = new List<string[]>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in found)
                {
                    var q = Psf.Read(Path.Combine(s, "sce_sys", "param.sfo"));
                    string serial = Psf.Str(q, "TITLE_ID"), name = Psf.Str(q, "SAVEDATA_DIRECTORY");
                    if (name == "") name = Path.GetFileName(s);
                    if (!Game.Serials.Contains(serial)) throw new UserError("Este save é de outro jogo (" + (serial == "" ? "sem identificação" : serial) + ").");
                    if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.-]{1,64}$") || name.Trim('.') == "") throw new UserError("O save tem um nome inválido.");
                    if (!seen.Add(serial + "/" + name)) throw new UserError("Há dois saves com o mesmo nome: " + name + ".");
                    var stage = Path.Combine(tmp, "novo-" + moves.Count); Files.Copy(s, stage);
                    moves.Add(new[] { stage, Path.Combine(p.Home, DefaultUser, "savedata", serial, name) });
                }
                safety = Backup(true);
                Swap(moves, tmp);
                return moves.Count;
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

    public class Trophy { public int Id; public string Name, Detail, Grade, Icon; public bool Hidden, Unlocked; public DateTime? When; }

    /// Definicoes em user\trophy\<NP>\{Xml,Icons}; progresso em home\<usuario>\trophy\<NP>.xml.
    public class Trophies
    {
        readonly Paths p;
        public Trophies(Paths p) { this.p = p; }

        IEnumerable<string> Sets()
        {
            return Directory.Exists(p.TrophyDefs) ? Directory.GetDirectories(p.TrophyDefs).Where(d => File.Exists(Path.Combine(d, "Xml", "TROPCONF.XML"))) : new string[0];
        }
        string Progress(string np, string user) { return Path.Combine(p.Home, user, "trophy", np + ".xml"); }

        static XElement Load(string f)
        {
            try { return XDocument.Load(f).Root; }
            catch (System.Xml.XmlException) { throw new UserError("O arquivo de troféus " + Path.GetFileName(f) + " está corrompido."); }
        }
        static string A(XElement e, string n) { var a = e.Attribute(n); return a == null ? "" : a.Value; }
        static bool B(XElement e, string n) { var v = A(e, n).ToLowerInvariant(); return v == "true" || v == "yes" || v == "1"; }

        public List<Trophy> List(int language, string user = "1000")
        {
            var r = new List<Trophy>();
            foreach (var set in Sets())
            {
                var xml = Path.Combine(set, "Xml"); string np = Path.GetFileName(set);
                var conf = Load(Path.Combine(xml, "TROPCONF.XML"));
                var texts = new[] { "TROP_" + language.ToString("00") + ".XML", "TROP_01.XML", "TROP.XML" }.Select(n => Path.Combine(xml, n)).FirstOrDefault(File.Exists);
                var names = (texts == null ? conf : Load(texts)).Elements("trophy").GroupBy(t => A(t, "id")).ToDictionary(g => g.Key, g => g.First());
                var prog = Progress(np, user);
                var done = File.Exists(prog) ? Load(prog).Elements("trophy").GroupBy(t => A(t, "id")).ToDictionary(g => g.Key, g => g.First()) : new Dictionary<string, XElement>();
                foreach (var t in conf.Elements("trophy"))
                {
                    int id; if (!int.TryParse(A(t, "id"), out id)) continue;
                    XElement text, state; names.TryGetValue(A(t, "id"), out text); done.TryGetValue(A(t, "id"), out state);
                    var icon = Path.Combine(set, "Icons", "TROP" + id.ToString("000") + ".PNG"); long ts;
                    var got = state != null && B(state, "unlockstate");
                    r.Add(new Trophy
                    {
                        Id = id, Grade = A(t, "ttype"), Hidden = B(t, "hidden"), Unlocked = got, Icon = File.Exists(icon) ? icon : null,
                        Name = text == null ? "Troféu " + id : (string)text.Element("name") ?? "Troféu " + id, Detail = text == null ? "" : (string)text.Element("detail") ?? "",
                        When = got && long.TryParse(A(state, "timestamp"), out ts) && ts > 0 && ts < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime : (DateTime?)null
                    });
                }
            }
            return r;
        }

        /// Guarda o progresso em um ZIP e o apaga. O motor o recria zerado ao abrir o jogo.
        public string Reset()
        {
            var files = !Directory.Exists(p.Home) ? new List<string>() : Directory.GetDirectories(p.Home).Select(u => Path.Combine(u, "trophy")).Where(Directory.Exists)
                .SelectMany(d => Directory.GetFiles(d, "*.xml")).ToList();
            if (files.Count == 0) return null;
            var zip = Files.Unique(p.Backups, "trofeus", ".zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var f in files) z.CreateEntryFromFile(f, f.Substring(p.Home.TrimEnd('\\').Length + 1).Replace('\\', '/'));
            using (var z = ZipFile.OpenRead(zip)) if (z.Entries.Count != files.Count) throw new UserError("Não foi possível guardar o progresso atual; nada foi apagado.");
            foreach (var f in files) File.Delete(f);
            return zip;
        }
    }

    public class CacheItem { public string Name, Note; public string[] Dirs; public long Size; }

    public class Cache
    {
        readonly Paths p;
        public Cache(Paths p) { this.p = p; }
        public List<CacheItem> List()
        {
            var l = new List<CacheItem> {
                new CacheItem { Name = "Cache de shaders", Note = "É recriado ao jogar. Os primeiros minutos podem engasgar.", Dirs = new[] { "cache", "shader" } },
                new CacheItem { Name = "Arquivos temporários", Note = "Sobras de execuções anteriores.", Dirs = new[] { "temp", "download" } },
                new CacheItem { Name = "Logs", Note = "Apague só se não for relatar um problema.", Dirs = new[] { "log" } } };
            foreach (var c in l) c.Size = c.Dirs.Sum(d => Files.Size(Path.Combine(p.User, d)));
            return l;
        }
        /// Esvazia somente as pastas listadas acima. Saves, trofeus e configuracoes nao entram.
        public long Clear(CacheItem c)
        {
            long freed = 0;
            foreach (var d in c.Dirs.Select(x => new DirectoryInfo(Path.Combine(p.User, x))).Where(x => x.Exists))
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

        /// O motor abre shadps4.log ao iniciar e troca para shad_log.txt (ou SERIAL.log) quando carrega o jogo.
        public FileInfo Latest()
        {
            if (!Directory.Exists(p.Logs)) return null;
            // Os dois sao fechados juntos na saida, quase no mesmo instante: por isso o de partida leva 2 s de desvantagem.
            return new DirectoryInfo(p.Logs).GetFiles().Where(f => f.Extension == ".log" || f.Name == "shad_log.txt")
                .OrderByDescending(f => f.LastWriteTimeUtc - (f.Name == "shadps4.log" ? TimeSpan.FromSeconds(2) : TimeSpan.Zero)).FirstOrDefault();
        }

        /// O motor pode sair com codigo 0 mesmo sem conseguir abrir o jogo; nesse caso a ultima mensagem e critica.
        public static bool EndsInError(string log)
        {
            var last = log.Split('\n').LastOrDefault(l => l.StartsWith("["));
            return last != null && last.Contains("<Critical>");
        }

        /// Remove nome de usuario, nome do PC, e-mails e IPs publicos do texto.
        public static string Sanitize(string t)
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var v in new[] { profile, profile.Replace("\\", "/"), profile.Replace("\\", "\\\\") }) t = Regex.Replace(t, Regex.Escape(v), "%USERPROFILE%", RegexOptions.IgnoreCase);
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

        /// Ultimo erro critico do log e a linha de detalhe que o motor escreve em seguida.
        public static string FindError(string log)
        {
            var lines = log.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
                if (lines[i].Contains("<Critical>"))
                {
                    var m = Regex.Replace(lines[i], @"^.*?<Critical>\s*", "").Trim();
                    for (int j = i + 1; j < lines.Length && j <= i + 2; j++) { var n = lines[j].Trim(); if (n == "" || n.StartsWith("[")) break; m += " " + n; }
                    return m.Length > 400 ? m.Substring(0, 400) : m;
                }
            return null;
        }

        /// Monta o ZIP local. Nada e enviado: o jogador revisa e anexa.
        /// Chaves (keys.json) e contas (users.json) nunca entram.
        public Report Build(GameInfo game, string engineVersion, SystemInfo sys, int? exitCode = null)
        {
            var latest = Latest();
            var log = latest == null ? "" : Sanitize(ReadTail(latest.FullName, MaxLog));
            var err = FindError(log);
            var info = new StringBuilder()
                .AppendLine("Motor: " + (string.IsNullOrEmpty(engineVersion) ? "desconhecido" : engineVersion))
                .AppendLine("Jogo: " + (game == null ? "não configurado" : game.Serial + " versão " + game.Version + (game.HasPatch ? " com update" : "")))
                .AppendLine("Windows: " + sys.Os).AppendLine("Processador: " + sys.Cpu).AppendLine("Placa de vídeo: " + sys.Gpu).AppendLine("Memória: " + sys.Ram);
            if (exitCode != null) info.AppendLine("Código de saída: 0x" + exitCode.Value.ToString("X8"));
            var text = Sanitize(info.ToString()).Replace("\r", "");
            var zip = Files.Unique(p.Reports, "relatorio", ".zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                Action<string, string> add = (n, t) => { using (var w = new StreamWriter(z.CreateEntry(n).Open(), new UTF8Encoding(false))) w.Write(t); };
                add("sistema.txt", text);
                if (log != "") add(latest.Name, log);
                var boot = Path.Combine(p.Logs, "shadps4.log");
                if (latest != null && latest.Name != "shadps4.log" && File.Exists(boot)) add("shadps4.log", Sanitize(ReadTail(boot, MaxLog)));
                if (File.Exists(p.EngineConfig)) add("config.json", Sanitize(File.ReadAllText(p.EngineConfig)));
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

    public class Release { public string Version, Url, Sha256; public long Size; }

    /// Baixa o motor das releases do projeto. So instala se o SHA-256 publicado conferir.
    public class Updater
    {
        public const string Asset = "motor-win64.zip";
        readonly Paths p; readonly string api; readonly HttpClient http;
        public Updater(Paths p, string api = "https://api.github.com")
        {
            this.p = p; this.api = api;
            http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("so5-launcher/1.0");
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
                    if (r.StatusCode == System.Net.HttpStatusCode.NotFound) throw new UserError("O projeto ainda não publicou nenhuma versão do motor.");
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
                var dir = Path.Combine(tmp, "motor"); await Task.Run(() => Files.Unzip(zip, dir));
                if (!File.Exists(Path.Combine(dir, "shadps4.exe"))) throw new UserError("O pacote baixado não contém o motor.");
                Files.Delete(Path.Combine(dir, "user")); // nunca sobrescreve os dados do jogador
                Files.Copy(dir, p.Engine);
            }
            finally { Files.Delete(tmp); }
        }
    }

    public class Engine
    {
        readonly Paths p;
        public Engine(Paths p) { this.p = p; }
        public bool Installed { get { return File.Exists(p.EngineExe); } }

        public bool Running()
        {
            foreach (var x in Process.GetProcessesByName("shadps4"))
                using (x) try { if (string.Equals(x.MainModule.FileName, p.EngineExe, StringComparison.OrdinalIgnoreCase)) return true; }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException) { }
            return false;
        }
        public void RequireStopped() { if (Running()) throw new UserError("Feche o jogo antes de continuar."); }

        /// A pasta "user" precisa existir ao lado do motor; sem ela, ele usaria %APPDATA%\shadPS4.
        public Process Start(string args)
        {
            if (!Installed) throw new UserError("O motor ainda não está instalado.");
            // Sem a pasta do usuario 1000, o motor abre uma pergunta em ingles sobre migrar saves e fica parado nela.
            foreach (var d in new[] { "savedata", "trophy", "inputs" }) Directory.CreateDirectory(Path.Combine(p.User, "home", "1000", d));
            return Process.Start(new ProcessStartInfo(p.EngineExe, args) { WorkingDirectory = p.Engine, UseShellExecute = false, CreateNoWindow = true });
        }
        public Process Play(GameInfo g) { RequireStopped(); return Start("--game \"" + Path.Combine(g.Dir, "eboot.bin") + "\""); }
    }
}
