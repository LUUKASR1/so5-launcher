// Ponte de conquistas para o RecompLauncher (protocolo RL_SESSION) e teste local (RL_ACH_TEST).
// Le os trofeus gravados pelo motor em <user>/trophies.jsonl (e unlocked.txt para os ja ganhos)
// e envia eventos "so5_trophy_<id>" ao RecompLauncher. O trofeu 0 (platina) e omitido: o
// RecompLauncher concede Mastered ao completar os outros 40.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace So5
{
    public sealed class RecompAchBridge : IDisposable
    {
        public const string GameSlug = "star-ocean-5";
        public const string EventPrefix = "so5_trophy_";
        public const int TrophyCount = 41; // 0 = platina, 1..40 = conquistas
        const string TrophySet = "NPWR09715_00";

        static readonly Regex JsonlId = new Regex("\"trophy_id\"\\s*:\\s*(\\d{1,4})");
        static readonly Regex TitleIdField = new Regex("\"title_id\"\\s*:\\s*\"([^\"]+)\"");
        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        readonly string userDir, version, sessionEnv, testFile, testLogPath;
        readonly string expectedTitleId;
        readonly HashSet<int> sent = new HashSet<int>();
        readonly object queueLock = new object();
        readonly Queue<string> pending = new Queue<string>();
        readonly Dictionary<string, string> testEvents;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Stopwatch clock = Stopwatch.StartNew();
        Thread worker;
        bool disposed;

        /// Inicia a ponte se RL_SESSION ou RL_ACH_TEST estiverem definidos; caso contrario retorna null.
        public static RecompAchBridge Start(string userDir, string version, string expectedTitleId = "CUSA03219", string testLogDir = null)
        {
            string session = Environment.GetEnvironmentVariable("RL_SESSION");
            string test = Environment.GetEnvironmentVariable("RL_ACH_TEST");
            if (string.IsNullOrWhiteSpace(session) && string.IsNullOrWhiteSpace(test)) return null;
            var b = new RecompAchBridge(userDir, version, expectedTitleId,
                string.IsNullOrWhiteSpace(session) ? null : session.Trim(),
                string.IsNullOrWhiteSpace(test) ? null : test.Trim(),
                testLogDir);
            b.Begin();
            return b;
        }

        RecompAchBridge(string userDir, string version, string expectedTitleId, string sessionEnv, string testFile, string testLogDir)
        {
            this.userDir = userDir;
            this.version = string.IsNullOrWhiteSpace(version) ? "0.9.1" : version.Trim();
            this.expectedTitleId = expectedTitleId;
            this.sessionEnv = sessionEnv;
            this.testFile = testFile;
            this.testLogPath = Path.Combine(string.IsNullOrEmpty(testLogDir) ? Directory.GetCurrentDirectory() : testLogDir, "rl_achievements_test.log");
            this.testEvents = testFile != null ? LoadTestList(testFile) : null;
        }

        void Begin()
        {
            // Trofeus que ja estavam desbloqueados antes desta sessao vao com earlier:true.
            foreach (int id in ReadUnlockedIds(userDir, expectedTitleId))
            {
                if (id <= 0 || id >= TrophyCount) continue;
                sent.Add(id);
                EnqueueEvent(id, 0, true);
            }
            worker = new Thread(Loop) { IsBackground = true, Name = "RecompAchBridge" };
            worker.Start();
        }

        void Loop()
        {
            NamedPipeClientStream pipe = null;
            StreamWriter writer = null;
            int nextConnectTick = Environment.TickCount;
            bool needHello = true;
            try
            {
                while (!stop.WaitOne(250))
                {
                    ScanLive();
                    if (sessionEnv != null)
                        PumpPipe(ref pipe, ref writer, ref nextConnectTick, ref needHello);
                    else
                        DrainToTestLog();
                }
                // Varredura final apos o jogo fechar.
                ScanLive();
                if (sessionEnv != null)
                {
                    int deadline = unchecked(Environment.TickCount + 1500);
                    while (HasPending() && unchecked(deadline - Environment.TickCount) > 0)
                    {
                        PumpPipe(ref pipe, ref writer, ref nextConnectTick, ref needHello);
                        if (HasPending()) Thread.Sleep(50);
                    }
                }
                else
                {
                    DrainToTestLog();
                }
            }
            finally
            {
                ClosePipe(ref pipe, ref writer);
            }
        }

        void ScanLive()
        {
            long frame = (long)(clock.Elapsed.TotalSeconds * 60.0);
            foreach (int id in ReadUnlockedIds(userDir, expectedTitleId))
            {
                if (id <= 0 || id >= TrophyCount) continue;
                if (sent.Add(id)) EnqueueEvent(id, frame, false);
            }
        }

        void EnqueueEvent(int id, long frame, bool earlier)
        {
            string name = EventPrefix + id;
            string line = earlier
                ? "{\"t\":\"event\",\"name\":\"" + name + "\",\"frame\":0,\"earlier\":true}"
                : "{\"t\":\"event\",\"name\":\"" + name + "\",\"frame\":" + frame + "}";
            lock (queueLock) pending.Enqueue(line);
        }

        bool HasPending()
        {
            lock (queueLock) return pending.Count > 0;
        }

        string HelloLine()
        {
            return "{\"t\":\"hello\",\"sdk\":1,\"console\":\"ps4\",\"memory\":0,\"game\":\"" + GameSlug + "\",\"version\":\"" + Escape(version) + "\"}";
        }

        void PumpPipe(ref NamedPipeClientStream pipe, ref StreamWriter writer, ref int nextConnectTick, ref bool needHello)
        {
            try
            {
                if (pipe == null || !pipe.IsConnected)
                {
                    ClosePipe(ref pipe, ref writer);
                    needHello = true;
                    if (unchecked(Environment.TickCount - nextConnectTick) < 0) return;
                    nextConnectTick = unchecked(Environment.TickCount + 2000);
                    pipe = OpenPipe(sessionEnv);
                    if (pipe == null) return;
                    writer = new StreamWriter(pipe, Utf8NoBom, 4096, true) { NewLine = "\n", AutoFlush = true };
                    DrainIncoming(pipe);
                }

                if (needHello)
                {
                    writer.WriteLine(HelloLine());
                    needHello = false;
                }

                while (true)
                {
                    string next;
                    lock (queueLock)
                    {
                        if (pending.Count == 0) break;
                        next = pending.Peek();
                    }
                    writer.WriteLine(next);
                    if (testFile != null) LogTestLine(next);
                    lock (queueLock)
                    {
                        if (pending.Count > 0) pending.Dequeue();
                    }
                }
            }
            catch (IOException) { ClosePipe(ref pipe, ref writer); needHello = true; }
            catch (ObjectDisposedException) { ClosePipe(ref pipe, ref writer); needHello = true; }
            catch (UnauthorizedAccessException) { ClosePipe(ref pipe, ref writer); needHello = true; }
            catch (InvalidOperationException) { ClosePipe(ref pipe, ref writer); needHello = true; }
        }

        void DrainToTestLog()
        {
            while (true)
            {
                string next;
                lock (queueLock)
                {
                    if (pending.Count == 0) break;
                    next = pending.Dequeue();
                }
                LogTestLine(next);
            }
        }

        void LogTestLine(string jsonLine)
        {
            var m = Regex.Match(jsonLine, "\"name\"\\s*:\\s*\"([^\"]+)\"");
            if (!m.Success) return;
            string ev = m.Groups[1].Value;
            bool earlier = jsonLine.Contains("\"earlier\":true");
            string title;
            string msg;
            if (testEvents != null && testEvents.TryGetValue(ev, out title))
                msg = (earlier ? "[earlier] " : "[unlock] ") + title + " (" + ev + ")";
            else
                msg = "PROBLEM unknown event " + ev;
            try
            {
                Console.WriteLine("RecompAch: " + msg);
                Console.Out.Flush();
            }
            catch (IOException) { }
            try
            {
                File.AppendAllText(testLogPath, DateTime.UtcNow.ToString("o") + " " + msg + Environment.NewLine, Utf8NoBom);
            }
            catch (IOException) { }
        }

        static NamedPipeClientStream OpenPipe(string session)
        {
            // No Windows o RecompLauncher passa "\\.\pipe\RecompLauncher-<sessao>".
            const string WinPrefix = @"\\.\pipe\";
            if (session.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) return null;
            string pipeName = session.StartsWith(WinPrefix, StringComparison.OrdinalIgnoreCase)
                ? session.Substring(WinPrefix.Length)
                : session;
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                client.Connect(250);
                return client;
            }
            catch (TimeoutException) { client.Dispose(); return null; }
            catch (IOException) { client.Dispose(); return null; }
            catch (UnauthorizedAccessException) { client.Dispose(); return null; }
        }

        // Consome mensagens enviadas pelo launcher (quiet, list, peek) para nao encher o buffer do pipe.
        static void DrainIncoming(NamedPipeClientStream pipe)
        {
            var t = new Thread(() =>
            {
                try
                {
                    using (var r = new StreamReader(pipe, Utf8NoBom, false, 4096, true))
                        while (pipe.IsConnected && r.ReadLine() != null) { }
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }) { IsBackground = true, Name = "RecompAchRead" };
            t.Start();
        }

        static void ClosePipe(ref NamedPipeClientStream pipe, ref StreamWriter writer)
        {
            if (writer != null) { try { writer.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { } writer = null; }
            if (pipe != null) { try { pipe.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { } pipe = null; }
        }

        static string Escape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// Le os ids ja desbloqueados em <user>/trophies.jsonl e <user>/trophy/NPWR09715_00/unlocked.txt.
        public static List<int> ReadUnlockedIds(string userDir, string expectedTitleId = "CUSA03219")
        {
            var ids = new SortedSet<int>();
            if (string.IsNullOrEmpty(userDir)) return new List<int>();

            string unlockedTxt = Path.Combine(userDir, "trophy", TrophySet, "unlocked.txt");
            foreach (var line in SafeLines(unlockedTxt))
            {
                int n;
                if (int.TryParse(line.Trim(), out n) && n >= 0 && n < TrophyCount) ids.Add(n);
            }

            string jsonl = Path.Combine(userDir, "trophies.jsonl");
            foreach (var line in SafeLines(jsonl))
            {
                var tm = TitleIdField.Match(line);
                if (tm.Success && !string.IsNullOrEmpty(expectedTitleId) &&
                    !string.Equals(tm.Groups[1].Value, expectedTitleId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var m = JsonlId.Match(line);
                int n;
                if (m.Success && int.TryParse(m.Groups[1].Value, out n) && n >= 0 && n < TrophyCount) ids.Add(n);
            }

            return new List<int>(ids);
        }

        static Dictionary<string, string> LoadTestList(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var d = Json.Parse(File.ReadAllText(path, Encoding.UTF8), Path.GetFileName(path));
                object achObj;
                if (!d.TryGetValue("achievements", out achObj)) return map;
                var list = achObj as object[];
                if (list == null) return map;
                foreach (var item in list)
                {
                    var e = item as Dictionary<string, object>;
                    if (e == null) continue;
                    string ev = Psf.Str(e, "event");
                    string title = Psf.Str(e, "title");
                    if (!string.IsNullOrEmpty(ev)) map[ev] = title;
                }
            }
            catch (IOException) { }
            catch (UserError) { }
            return map;
        }

        static string[] SafeLines(string path)
        {
            if (!File.Exists(path)) return new string[0];
            try
            {
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd().Replace("\r", "").Split('\n');
            }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            stop.Set();
            if (worker != null && worker != Thread.CurrentThread) worker.Join(3000);
            stop.Dispose();
        }
    }
}
