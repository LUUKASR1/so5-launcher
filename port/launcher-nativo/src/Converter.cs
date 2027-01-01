// SPDX-License-Identifier: GPL-2.0-or-later
// Converte o executavel do jogo (eboot.bin, libc.prx e libSceFios2.prx da copia da propria pessoa) no arquivo que o motor
// abre: out\boot-linked.bin, formato BBPROBE5. Mesma saida, byte a byte, de motor/scripts/prepare.py + link_modules.py (bbport).
// Nao decifra nada: arquivos ainda protegidos sao recusados.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace So5
{
    public static class Converter
    {
        /// SHA-256 da imagem carregada (nao do arquivo: o involucro muda com o programa que extraiu).
        public const string GameImage = "107226707c274bff9d1eff69ab8872bbaae108d84f63fe1109b56a931cfc530a", LibcImage = "84b7f4cf06921405f5cc3f19f49b76a222c79226d43e8c7c3d1562cc574890d1", FiosImage = "9a6cc4f9a79f536d3aa5abf904ca00e8c7d50adb804e914dbd654c924efd669c";
        public static readonly string[] Needed = { "eboot.bin", "sce_module\\libc.prx", "sce_module\\libSceFios2.prx" };
        const int Limit = 512 * 1024 * 1024;

        class Header { public uint Type, Flags; public long Offset, Vaddr, Filesz, Memsz, Align; }
        class Symbol { public string Name, Key, Nid, LibraryName, Library, Module; public int Type, Binding, Section; public long Value, Size; }
        struct Reloc { public long Target, Kind, Value, Addend; }
        struct RawReloc { public long Target, Symbol, Addend; public uint Kind; }
        struct Ident { public string Name; public int Version; public string Text { get { return Name + ":" + Version; } } }

        class Broken : Exception { public Broken(string m) : base(m) { } }

        static ushort U16(byte[] b, long o) { return BitConverter.ToUInt16(b, checked((int)o)); }
        static uint U32(byte[] b, long o) { return BitConverter.ToUInt32(b, checked((int)o)); }
        static long I64(byte[] b, long o) { return BitConverter.ToInt64(b, checked((int)o)); }
        static void Put(byte[] b, long o, long v) { Array.Copy(BitConverter.GetBytes(v), 0, b, checked((int)o), 8); }
        static byte[] Span(byte[] b, long o, long n)
        {
            if (o < 0 || n < 0 || o + n > b.Length) throw new Broken("trecho fora do arquivo");
            var r = new byte[n]; Array.Copy(b, o, r, 0, n); return r;
        }

        class Module
        {
            public byte[] Elf; public long Entry; public List<Header> Headers = new List<Header>();
            public Dictionary<long, long> Tags = new Dictionary<long, long>();
            public Dictionary<string, Ident> Libraries = new Dictionary<string, Ident>(), Modules = new Dictionary<string, Ident>();
            public List<Symbol> Symbols = new List<Symbol>(); public List<RawReloc> Relocs = new List<RawReloc>();
            public IEnumerable<Header> Loads { get { return Headers.Where(p => p.Type == 1 || p.Type == 0x61000010); } }
            public long Size { get { return Loads.Max(p => p.Vaddr + p.Memsz); } }
            public bool Mapped(long a, long n = 8) { return Loads.Any(p => p.Vaddr <= a && a + n <= p.Vaddr + p.Memsz); }

            public Module(byte[] data)
            {
                Unwrap(data);
                var d = Headers.First(p => p.Type == 2); var dynamic = new List<KeyValuePair<long, long>>();
                for (long at = d.Offset; at < d.Offset + d.Filesz; at += 16)
                {
                    long tag = I64(Elf, at); if (tag == 0) break;
                    dynamic.Add(new KeyValuePair<long, long>(tag, I64(Elf, at + 8))); Tags[tag] = I64(Elf, at + 8);
                }
                var l = Headers.First(p => p.Type == 0x61000000); var blob = Span(Elf, l.Offset, l.Filesz);
                var strings = Span(blob, Tags[0x61000035], Tags[0x61000037]);
                Func<long, string> text = o => { int end = Array.IndexOf(strings, (byte)0, checked((int)o)); if (end < 0) throw new Broken("nome sem fim"); return Encoding.ASCII.GetString(strings, (int)o, end - (int)o); };
                foreach (var t in dynamic)
                {
                    bool library = t.Key == 0x61000013 || t.Key == 0x61000015; if (!library && t.Key != 0x6100000d && t.Key != 0x6100000f) continue;
                    var id = new Ident { Name = text(t.Value & 0xffffffff), Version = (int)(t.Value >> 32 & 0xffff) };
                    (library ? Libraries : Modules)[EncodeId((ulong)t.Value >> 48)] = id;
                }
                var table = Span(blob, Tags[0x61000039], Tags[0x6100003f]); if (table.Length % 24 != 0) throw new Broken("tabela de símbolos");
                for (int at = 0; at < table.Length; at += 24)
                {
                    var s = new Symbol { Name = text(U32(table, at)), Type = table[at + 4] & 15, Binding = table[at + 4] >> 4, Section = U16(table, at + 6), Value = I64(table, at + 8), Size = I64(table, at + 16) };
                    Identify(s); Symbols.Add(s);
                }
                foreach (var pair in new[] { new[] { 0x61000029L, 0x6100002dL }, new[] { 0x6100002fL, 0x61000031L } })
                {
                    table = Span(blob, Tags[pair[0]], Tags[pair[1]]); if (table.Length % 24 != 0) throw new Broken("tabela de endereços");
                    for (int at = 0; at < table.Length; at += 24)
                    {
                        long info = I64(table, at + 8);
                        Relocs.Add(new RawReloc { Target = I64(table, at), Kind = (uint)info, Symbol = (long)((ulong)info >> 32), Addend = I64(table, at + 16) });
                    }
                }
            }

            /// NID#biblioteca#modulo, com os numeros deste arquivo trocados pelos nomes. Nomes comuns (module_start) ficam sem chave.
            void Identify(Symbol s)
            {
                var n = s.Name.Split('#'); if (n.Length != 3) return;
                s.Nid = n[0]; s.LibraryName = Libraries[n[1]].Name; s.Library = Libraries[n[1]].Text; s.Module = Modules[n[2]].Text;
                s.Key = s.Nid + "#" + s.Library + "#" + s.Module;
            }

            /// Tira o involucro SELF (so os ja abertos) ou aceita um ELF puro.
            void Unwrap(byte[] data)
            {
                long start = 0; int segments = 0;
                if (data.Length > 64 && U32(data, 0) == 0x1D3D154F) { segments = U16(data, 24); start = 32 + segments * 32; }
                else if (data.Length < 64 || U32(data, 0) != 0x464C457F) throw new Broken("não é um executável de PS4 já aberto");
                if (U32(data, start) != 0x464C457F || data[start + 4] != 2 || data[start + 5] != 1 || data[start + 6] != 1 || U16(data, start + 18) != 62) throw new Broken("não é um executável de PS4 já aberto");
                Entry = I64(data, start + 24); long table = I64(data, start + 32); int count = U16(data, start + 56);
                if (U16(data, start + 54) != 56 || count == 0 || count >= 256) throw new Broken("cabeçalho do executável");
                for (int i = 0; i < count; i++)
                {
                    long h = start + table + i * 56;
                    Headers.Add(new Header { Type = U32(data, h), Flags = U32(data, h + 4), Offset = I64(data, h + 8), Vaddr = I64(data, h + 16), Filesz = I64(data, h + 32), Memsz = I64(data, h + 40), Align = I64(data, h + 48) });
                }
                long end = Headers.Max(p => p.Offset + p.Filesz), head = table + count * 56;
                if (end > Limit || end < head) throw new Broken("tamanho do executável");
                if (start == 0) { Elf = Span(data, 0, Math.Max(end, head)); return; }
                Elf = new byte[end]; Array.Copy(Span(data, start, head), Elf, head);
                var covered = new List<long[]> { new[] { 0L, head } };
                for (int i = 0; i < segments; i++)
                {
                    long flags = I64(data, 32 + i * 32), off = I64(data, 40 + i * 32), size = I64(data, 48 + i * 32), mem = I64(data, 56 + i * 32);
                    if ((flags & 0x800) == 0) continue;
                    if ((flags & 10) != 0) throw new Broken("o arquivo ainda está criptografado ou comprimido");
                    var p = Headers[(int)(flags >> 20 & 4095)]; if (size != p.Filesz || size != mem) throw new Broken("segmento do executável");
                    Array.Copy(Span(data, off, size), 0, Elf, p.Offset, size); covered.Add(new[] { p.Offset, p.Offset + size });
                }
                foreach (var p in Headers)
                    if (p.Filesz != 0 && (p.Type == 1 || p.Type == 2 || p.Type == 0x61000000 || p.Type == 0x61000010) && !covered.Any(c => c[0] <= p.Offset && p.Offset + p.Filesz <= c[1])) throw new Broken("falta uma parte do executável");
            }

            public void Load(byte[] image, long at)
            {
                foreach (var p in Loads)
                {
                    if (p.Filesz > p.Memsz) throw new Broken("segmento do executável");
                    Array.Copy(Span(Elf, p.Offset, p.Filesz), 0, image, at + p.Vaddr, p.Filesz);
                }
            }
            public byte[] Image() { long n = Size; if (n <= 0 || n > Limit) throw new Broken("tamanho do executável"); var b = new byte[n]; Load(b, 0); return b; }
        }

        static string EncodeId(ulong v)
        {
            const string a = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+-";
            var r = a[(int)(v & 63)].ToString(); while ((v >>= 6) != 0) r = a[(int)(v & 63)] + r; return r;
        }
        static string Nid(string name)
        {
            var salt = new byte[] { 0x51, 0x8d, 0x64, 0xa6, 0x35, 0xde, 0xd8, 0xc1, 0xe6, 0xb0, 0x39, 0xb1, 0xc3, 0xe5, 0x52, 0x30 };
            using (var h = SHA1.Create()) return Convert.ToBase64String(h.ComputeHash(Encoding.ASCII.GetBytes(name).Concat(salt).ToArray()).Take(8).Reverse().ToArray()).TrimEnd('=').Replace('/', '-');
        }
        static string Sha(byte[] b) { using (var h = SHA256.Create()) return string.Concat(h.ComputeHash(b).Select(x => x.ToString("x2"))); }

        /// A rotina _init_env da biblioteca do jogo e so um RET? (o motor precisa saber)
        static bool InitEnvIsRet(Module m)
        {
            var nid = Nid("_init_env"); bool ret = false;
            foreach (var s in m.Symbols.Where(x => x.Name.Split('#')[0] == nid && x.Section != 0 && x.Type == 2))
            {
                var p = m.Headers.First(h => h.Type == 1 && (h.Flags & 1) != 0 && h.Vaddr <= s.Value && s.Value < h.Vaddr + h.Filesz);
                ret = s.Size == 1 && m.Elf[p.Offset + s.Value - p.Vaddr] == 0xc3;
            }
            return ret;
        }

        /// `mov r64, fs:[0]` passa a usar GS, que o motor aponta para cada thread do jogo.
        static void PatchThreadPointer(byte[] image, Module m, long at)
        {
            foreach (var p in m.Headers.Where(h => h.Type == 1 && (h.Flags & 1) != 0))
                for (long i = at + p.Vaddr, end = i + p.Filesz; i + 9 <= end; i++)
                    if (image[i] == 0x64 && (image[i + 1] == 0x48 || image[i + 1] == 0x4c) && image[i + 2] == 0x8b && (image[i + 3] & 0xc7) == 4 && image[i + 4] == 0x25 && U32(image, i + 5) == 0) { image[i] = 0x65; i += 8; }
        }

        // Numeros das bibliotecas como as tabelas do motor os escrevem (motor/scripts/import_scopes.py).
        static Dictionary<string, string> Table(string s) { return s.Split(' ').ToDictionary(x => x.Split('=')[0], x => x.Split('=')[1]); }
        static readonly Dictionary<string, string> KnownLibraries = Table("libSceAjm=N libSceAppContent=c libSceAudioIn=Y libSceAudioOut=G libSceAvPlayer=m libSceCommonDialog=Z libSceFios2=F libSceGameLiveStreaming=e libSceGnmDriver=B libSceHttp=K libSceImeDialog=b libSceMouse=U libSceMsgDialog=j libSceNet=E libSceNetCtl=J libSceNpAuth=X libSceNpCommerce=k libSceNpCommon=Q libSceNpManager=R libSceNpMatching2=P libSceNpProfileDialog=h libSceNpScore=o libSceNpSignaling=T libSceNpTrophy=l libSceNpUtility=S libSceNpWebApi=W libScePad=A libScePlayGo=n libScePosix=I libSceRtc=H libSceSaveData=O libSceSaveDataDialog=d libSceScreenShot=g libSceSsl=L libSceSysmodule=M libSceSystemService=V libSceUserService=D libSceVideoOut=C libSceVideoRecording=f libSceVoice=i libSceWebBrowserDialog=a libc=q libkernel=p");
        static readonly Dictionary<string, string> KnownModules = Table("libSceAjm=O libSceAppContentUtil=d libSceAudioIn=Z libSceAudioOut=H libSceAvPlayer=n libSceCommonDialog=a libSceFios2=G libSceGameLiveStreaming=f libSceGnmDriver=C libSceHttp=L libSceImeDialog=c libSceMouse=V libSceMsgDialog=k libSceNet=F libSceNetCtl=K libSceNpAuth=Y libSceNpCommerce=l libSceNpCommon=R libSceNpManager=S libSceNpMatching2=Q libSceNpProfileDialog=i libSceNpScore=p libSceNpSignaling=U libSceNpTrophy=m libSceNpUtility=T libSceNpWebApi=X libScePad=B libScePlayGo=o libSceRtc=I libSceSaveData=P libSceSaveDataDialog=e libSceScreenShot=h libSceSsl=M libSceSysmodule=N libSceSystemService=W libSceUserService=E libSceVideoOut=D libSceVideoRecording=g libSceVoice=j libSceWebBrowserDialog=b libc=q libkernel=J");
        static string Canonical(string name, Module main)
        {
            var n = name.Split('#'); Ident l, m; string a, b;
            if (n.Length != 3 || !main.Libraries.TryGetValue(n[1], out l) || !main.Modules.TryGetValue(n[2], out m)) return name;
            return KnownLibraries.TryGetValue(l.Name, out a) && KnownModules.TryGetValue(m.Name, out b) ? n[0] + "#" + a + "#" + b : n[0] + "#" + l.Name;
        }

        /// Arquivos de dados do jogo e seu tamanho (0: o tamanho pode variar, sao textos que uma traducao troca).
        public static readonly Dictionary<string, long> Data = new Dictionary<string, long> { { "AHSLDiskCachePs4", 310515708 }, { "FAI_main_ps4_0.cpk", 6271678560 }, { "FAI_main_ps4_1.cpk", 1482600416 }, { "FAI_main_ps4_10.cpk", 895485512 }, { "FAI_main_ps4_11.cpk", 1228284720 }, { "FAI_main_ps4_12.cpk", 2163758208 }, { "FAI_main_ps4_13.cpk", 5021080080 }, { "FAI_main_ps4_2.cpk", 3632128584 }, { "FAI_main_ps4_3.cpk", 193987456 }, { "FAI_main_ps4_4.cpk", 1967089544 }, { "FAI_main_ps4_5.cpk", 1918070936 }, { "FAI_main_ps4_6.cpk", 1037524216 }, { "FAI_main_ps4_7.cpk", 442818896 }, { "FAI_main_ps4_8.cpk", 913021704 }, { "FAI_main_ps4_9.cpk", 1239122056 }, { "FAI_main_ps4_LgENG_14.cpk", 0 }, { "FAI_main_ps4_LgENG_Patch.cpk", 0 }, { "FAI_main_ps4_LgFRE_14.cpk", 0 }, { "FAI_main_ps4_LgFRE_Patch.cpk", 0 }, { "FAI_main_ps4_Patch.cpk", 0 }, { "FAI_main_ps4_RgB_17.cpk", 0 }, { "FAI_main_ps4_RgB_Patch.cpk", 0 }, { "FAI_main_ps4_VoENG_15.cpk", 74303256 }, { "FAI_main_ps4_VoENG_16.cpk", 256394872 }, { "FAI_main_ps4_VoENG_Patch.cpk", 0 }, { "FAI_main_ps4_VoJPN_15.cpk", 75417360 }, { "FAI_main_ps4_VoJPN_16.cpk", 259524216 }, { "FAI_main_ps4_VoJPN_Patch.cpk", 0 } };
        /// O que falta na pasta do jogo, e o que veio cortado (copia interrompida).
        public static string[] Missing(string game)
        {
            return Needed.Where(f => !File.Exists(Path.Combine(game, f))).Concat(Data.Select(d => { var f = new FileInfo(Path.Combine(game, d.Key)); return !f.Exists ? d.Key : f.Length < d.Value ? d.Key + " (incompleto)" : null; }).Where(f => f != null)).ToArray();
        }
        public static string Some(string[] l) { return string.Join(", ", l.Take(4)) + (l.Length > 4 ? " e mais " + (l.Length - 4) : ""); }

        /// Converte a partir da pasta do jogo. Nada e escrito nela; a saida so aparece quando esta completa.
        public static void Run(string game, string boot, string content)
        {
            var missing = Missing(game);
            if (missing.Length > 0) throw new UserError("A pasta do jogo está incompleta. Falta: " + Some(missing) + ". Copie ou extraia o jogo de novo.");
            var data = Build(Needed.Select(f => File.ReadAllBytes(Path.Combine(game, f))).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(boot));
            // "BBCONT01", jogo completo, sem parametros.
            Save(content, Encoding.ASCII.GetBytes("BBCONT01").Concat(new byte[] { 3 }).Concat(new byte[19]).ToArray()); Save(boot, data);
        }
        static void Save(string path, byte[] data)
        {
            var tmp = path + ".tmp"; File.WriteAllBytes(tmp, data); if (File.Exists(path)) File.Delete(path); File.Move(tmp, path);
        }

        public static byte[] Build(byte[][] files)
        {
            var modules = new Module[3]; var images = new byte[3][];
            for (int i = 0; i < 3; i++)
            {
                try { modules[i] = new Module(files[i]); images[i] = modules[i].Image(); }
                catch (Exception e) when (e is Broken || e is InvalidOperationException || e is KeyNotFoundException || e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException)
                { throw new UserError(Path.GetFileName(Needed[i]) + " não pôde ser lido (" + (e is Broken ? e.Message : "arquivo danificado") + "). O launcher usa o jogo já extraído; extraia de novo a sua cópia."); }
                if (Sha(images[i]) != new[] { GameImage, LibcImage, FiosImage }[i])
                    throw new UserError(Path.GetFileName(Needed[i]) + " é de outra versão do jogo ou foi modificado. O port funciona com a CUSA03219 versão 01.00, sem alterações.");
            }
            try { return Link(modules, images[0]); }
            catch (Exception e) when (!(e is UserError) && !(e is OutOfMemoryException)) { throw new UserError("A conversão do jogo falhou (" + e.Message + ")."); }
        }

        static byte[] Link(Module[] all, byte[] image)
        {
            var main = all[0]; long size = image.Length;
            var names = new List<string>(); var relocs = new List<Reloc>(); var segments = main.Loads.Select(p => new[] { p.Vaddr, p.Memsz, (long)p.Flags }).ToList();
            var imports = new Dictionary<long, int>(); var identities = new Dictionary<string, int>(); var order = new List<Symbol>();
            if (!main.Mapped(main.Entry, 1)) throw new Broken("entrada do executável");
            foreach (var r in main.Relocs)
            {
                if (!main.Mapped(r.Target)) throw new Broken("endereço fora da imagem");
                if (r.Kind == 8) { relocs.Add(new Reloc { Target = r.Target, Value = r.Addend }); continue; }
                if (r.Kind != 1 && r.Kind != 6 && r.Kind != 7) throw new Broken("tipo de endereço " + r.Kind);
                var s = main.Symbols[(int)r.Symbol];
                if (s.Section == 0xfff1) Put(image, r.Target, s.Value + r.Addend);
                else if (s.Section != 0) relocs.Add(new Reloc { Target = r.Target, Value = s.Value + r.Addend });
                else
                {
                    int index; if (!imports.TryGetValue(r.Symbol, out index)) { imports[r.Symbol] = index = names.Count; names.Add(s.Name); Know(identities, order, s, index); }
                    relocs.Add(Import(s, r.Target, r.Addend, index));
                }
            }
            var spelledLibraries = new Dictionary<string, string>(); foreach (var l in main.Libraries) spelledLibraries[l.Value.Text] = l.Key;
            var spelledModules = new Dictionary<string, string>(); foreach (var l in main.Modules) spelledModules[l.Value.Text] = l.Key;
            PatchThreadPointer(image, main, 0);

            var exports = new Dictionary<string, long[]>(); var byNid = new Dictionary<string, List<long[]>>(); var table = new List<long[]>();
            long at = size + 65535 & ~65535L; int tlsModule = 2;
            foreach (var m in all.Skip(1))
            {
                long n = m.Size; if (at + n > Limit) throw new Broken("imagem grande demais");
                Array.Resize(ref image, (int)(at + n)); m.Load(image, at);
                segments.AddRange(m.Loads.Select(p => new[] { at + p.Vaddr, p.Memsz, (long)p.Flags }));
                var tls = m.Headers.FirstOrDefault(p => p.Type == 7); int id = 0;
                if (tls != null) { if (tls.Filesz > tls.Memsz || !m.Mapped(tls.Vaddr, tls.Memsz)) throw new Broken("dados por thread"); id = tlsModule++; }
                foreach (var r in m.Relocs)
                {
                    if (!m.Mapped(r.Target)) throw new Broken("endereço fora da imagem");
                    long target = r.Target + at;
                    if (r.Kind == 8) { relocs.Add(new Reloc { Target = target, Value = at + r.Addend }); continue; }
                    var s = m.Symbols[(int)r.Symbol];
                    if (r.Kind == 16) { if (s.Name != "" || s.Type != 3 || r.Addend != 0 || id == 0) throw new Broken("dados por thread"); Put(image, target, id); continue; }
                    if (r.Kind != 1 && r.Kind != 6 && r.Kind != 7) throw new Broken("tipo de endereço " + r.Kind);
                    if (s.Section == 0xfff1) Put(image, target, s.Value + r.Addend);
                    else if (s.Section != 0) relocs.Add(new Reloc { Target = target, Value = at + s.Value + r.Addend });
                    else if (s.Key == null && s.Binding == 2) Put(image, target, 0);
                    else
                    {
                        int index;
                        if (!identities.TryGetValue(s.Key ?? "", out index))
                        {
                            if (s.Key == null) throw new Broken("importação sem nome");
                            string a, b; index = names.Count; Know(identities, order, s, index);
                            names.Add(spelledLibraries.TryGetValue(s.Library, out a) && spelledModules.TryGetValue(s.Module, out b) ? s.Nid + "#" + a + "#" + b : s.Nid + "#" + s.LibraryName);
                        }
                        relocs.Add(Import(s, target, r.Addend, index));
                    }
                }
                foreach (var s in m.Symbols.Where(x => x.Section != 0 && (x.Binding == 1 || x.Binding == 2) && x.Key != null && (x.Type == 1 || x.Type == 2)))
                {
                    if (!m.Mapped(s.Value, Math.Max(1, s.Size))) throw new Broken("exportação fora da imagem");
                    var e = new[] { at + s.Value, s.Type == 1 ? 2L : 1L }; exports.Add(s.Key, e);
                    List<long[]> same; var k = s.Nid + "#" + s.LibraryName; if (!byNid.TryGetValue(k, out same)) byNid[k] = same = new List<long[]>(); same.Add(e);
                }
                PatchThreadPointer(image, m, at); long init; m.Tags.TryGetValue(12, out init);
                table.Add(tls == null ? new[] { at, n, at + init, 0, 0, 0, 0 } : new[] { at, n, at + init, at + tls.Vaddr, tls.Memsz, tls.Filesz, id });
                at = at + n + 65535 & ~65535L;
            }

            var bindings = new List<long[]>();
            foreach (var s in order)
            {
                long[] e; List<long[]> same; if (s.Key == null) continue;
                if (!exports.TryGetValue(s.Key, out e) && s.LibraryName == "libSceLibcInternal" && byNid.TryGetValue(s.Nid + "#libc", out same) && same.Count == 1) e = same[0];
                if (e != null) bindings.Add(new[] { identities[s.Key], e[0], e[1] });
            }
            var t = main.Headers.FirstOrDefault(p => p.Type == 7); var param = main.Headers.First(p => p.Type == 0x61000001);
            if (t != null && (t.Filesz > t.Memsz || t.Memsz > 1 << 20 || t.Vaddr + t.Filesz > size)) throw new Broken("dados por thread");
            using (var o = new MemoryStream()) using (var w = new BinaryWriter(o))
            {
                w.Write(Encoding.ASCII.GetBytes("BBPROBE5"));
                foreach (var v in new[] { image.Length, main.Entry, segments.Count, relocs.Count, names.Count, InitEnvIsRet(all[1]) ? 1 : 0, param.Vaddr }) w.Write(v);
                foreach (var v in t == null ? new long[4] : new[] { t.Vaddr, t.Filesz, t.Memsz, t.Align }) w.Write(v);
                w.Write((long)table.Count); foreach (var v in table.SelectMany(x => x)) w.Write(v);
                w.Write((long)bindings.Count); foreach (var v in bindings.SelectMany(x => x)) w.Write(v);
                foreach (var v in segments.SelectMany(x => x)) w.Write(v);
                foreach (var name in names) { var b = Encoding.UTF8.GetBytes(Canonical(name, main)); if (b.Length >= 128) throw new Broken("nome longo demais"); w.Write(b); w.Write(new byte[128 - b.Length]); }
                foreach (var r in relocs) { w.Write(r.Target); w.Write(r.Kind); w.Write(r.Value); w.Write(r.Addend); }
                w.Write(image); w.Flush(); return o.ToArray();
            }
        }
        static void Know(Dictionary<string, int> identities, List<Symbol> order, Symbol s, int index)
        {
            var k = s.Key ?? ""; if (!identities.ContainsKey(k)) order.Add(s); identities[k] = index;
        }
        static Reloc Import(Symbol s, long target, long addend, int index)
        {
            int kind = s.Type == 1 ? 2 : 1; if (kind == 1 && addend != 0 || addend < 0 || addend >= 4096) throw new Broken("importação deslocada");
            return new Reloc { Target = target, Kind = kind, Value = index, Addend = addend };
        }
    }
}
