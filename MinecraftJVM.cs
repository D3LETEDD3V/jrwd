using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

[assembly: AssemblyTitle("Minecraft JVM")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace MinecraftJvm
{
    public class JvmArg
    {
        public string Text;      // np. -Xmx4G albo -cp
        public string Value;     // druga część dla opcji typu "-cp <ścieżka>"
        public string Source;    // null = linia poleceń, inaczej plik @ lub zmienna środowiskowa
        public int Level;        // 2 = podejrzany, 1 = do sprawdzenia
        public string Alert;     // dlaczego został oznaczony
        public string Kind;      // ustawiony dla znalezisk spoza argumentów JVM
        public bool Overridden;  // ta sama opcja występuje później jeszcze raz

        public string Full { get { return Value == null ? Text : Text + " " + Value; } }
        public string Quoted { get { return Value == null ? Quote(Text) : Quote(Text) + " " + Quote(Value); } }

        static string Quote(string s)
        {
            if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '\n', '"' }) < 0) return s;
            string e = Regex.Replace(s, "(\\\\*)\"", "$1$1\\\"");
            return "\"" + Regex.Replace(e, "(\\\\+)$", "$1$1") + "\"";
        }
    }

    public class ParsedCommand
    {
        public List<JvmArg> Jvm = new List<JvmArg>();
        public string Main = "";
        public List<string> Game = new List<string>();

        public string GameValue(string name)
        {
            for (int i = 0; i < Game.Count; i++)
            {
                if (Game[i] == name && i + 1 < Game.Count) return Game[i + 1];
                if (Game[i].StartsWith(name + "=")) return Game[i].Substring(name.Length + 1);
            }
            return null;
        }

        public string Property(string name)
        {
            string p = "-D" + name + "=";
            JvmArg a = Jvm.LastOrDefault(x => x.Text.StartsWith(p));
            return a == null ? null : a.Text.Substring(p.Length);
        }

        public string Option(string prefix)
        {
            JvmArg a = Jvm.LastOrDefault(x => x.Text.StartsWith(prefix));
            return a == null ? null : a.Text.Substring(prefix.Length);
        }
    }

    public static class Parser
    {
        class Token { public string Text, Source; }

        static readonly HashSet<string> TwoPart = new HashSet<string> {
            "-cp", "-classpath", "--class-path", "-p", "--module-path", "--upgrade-module-path",
            "--add-modules", "--limit-modules", "--add-exports", "--add-opens", "--add-reads",
            "--patch-module", "--enable-native-access", "--source", "-d", "--describe-module"
        };

        // Rozdziela linię poleceń na: opcje JVM | klasa główna / jar | argumenty gry.
        public static ParsedCommand Parse(IEnumerable<string> argvWithoutExe, string cwd)
        {
            var r = new ParsedCommand();
            var t = argvWithoutExe.Select(x => new Token { Text = x }).ToList();
            bool expand = true;
            int i = 0;
            while (i < t.Count)
            {
                string s = t[i].Text;
                if (expand && t[i].Source == null && s.StartsWith("@") && s.Length > 1)
                {
                    if (s.StartsWith("@@")) { t[i].Text = s.Substring(1); t[i].Source = ""; continue; }
                    string file = s.Substring(1);
                    try
                    {
                        string path = cwd == null ? file : Path.Combine(cwd, file);
                        if (!Path.IsPathRooted(path)) throw new IOException();
                        var inner = SplitArgFile(File.ReadAllText(path));
                        t.RemoveAt(i);
                        t.InsertRange(i, inner.Select(x => new Token { Text = x, Source = "plik " + file }));
                    }
                    catch (Exception)
                    {
                        r.Jvm.Add(new JvmArg { Text = s, Source = "nie udało się odczytać pliku" });
                        i++;
                    }
                    continue;
                }
                string src = string.IsNullOrEmpty(t[i].Source) ? null : t[i].Source;
                if (s.StartsWith("-XX:VMOptionsFile=") && (src == null || !src.StartsWith("opcje z ")))
                {
                    // Plik z dodatkowymi opcjami JVM - pokazujemy też jego zawartość.
                    string file = s.Substring("-XX:VMOptionsFile=".Length);
                    try
                    {
                        string path = cwd == null ? file : Path.Combine(cwd, file);
                        if (!Path.IsPathRooted(path)) throw new IOException();
                        t.InsertRange(i + 1, SplitEnv(File.ReadAllText(path)).Where(x => x.StartsWith("-"))
                            .Select(x => new Token { Text = x, Source = "opcje z " + file }));
                    }
                    catch (Exception) { src = "nie udało się odczytać pliku"; }
                }
                if (s == "--disable-@files") expand = false;

                if (s == "-m" || s == "--module")
                {
                    if (i + 1 < t.Count) r.Main = t[i + 1].Text;
                    i += 2;
                    break;
                }
                if (!s.StartsWith("-")) { r.Main = s; i++; break; }

                var a = new JvmArg { Text = s, Source = src };
                if (TwoPart.Contains(s) && i + 1 < t.Count) { a.Value = t[i + 1].Text; i++; }
                r.Jvm.Add(a);
                i++;
            }
            for (; i < t.Count; i++) r.Game.Add(t[i].Text);
            return r;
        }

        // Format plików @argfile: białe znaki rozdzielają, # to komentarz, cudzysłowy grupują.
        public static List<string> SplitArgFile(string text)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool inTok = false; char q = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (q != '\0')
                {
                    if (c == q) q = '\0';
                    else if (c == '\\' && i + 1 < text.Length)
                    {
                        char n = text[++i];
                        if (n == '\r' || n == '\n')
                        {
                            while (i + 1 < text.Length && char.IsWhiteSpace(text[i + 1])) i++;
                        }
                        else sb.Append(n == 'n' ? '\n' : n == 't' ? '\t' : n == 'r' ? '\r' : n == 'f' ? '\f' : n);
                    }
                    else sb.Append(c);
                }
                else if (c == '"' || c == '\'') { q = c; inTok = true; }
                else if (c == '#') { while (i + 1 < text.Length && text[i + 1] != '\n') i++; }
                else if (char.IsWhiteSpace(c)) { if (inTok) { res.Add(sb.ToString()); sb.Clear(); inTok = false; } }
                else { sb.Append(c); inTok = true; }
            }
            if (inTok) res.Add(sb.ToString());
            return res;
        }

        // Zmienne typu JAVA_TOOL_OPTIONS: cudzysłowy grupują, ukośniki są dosłowne.
        public static List<string> SplitEnv(string text)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool inTok = false; char q = '\0';
            foreach (char c in text)
            {
                if (q != '\0') { if (c == q) q = '\0'; else sb.Append(c); }
                else if (c == '"' || c == '\'') { q = c; inTok = true; }
                else if (char.IsWhiteSpace(c)) { if (inTok) { res.Add(sb.ToString()); sb.Clear(); inTok = false; } }
                else { sb.Append(c); inTok = true; }
            }
            if (inTok) res.Add(sb.ToString());
            return res;
        }

        static string Key(JvmArg a)
        {
            string s = a.Text;
            Match m = Regex.Match(s, @"^-X(mx|ms|mn|ss)");
            if (m.Success) return m.Value;
            m = Regex.Match(s, @"^-XX:[+-]?(\w+)");
            if (m.Success) return "-XX:" + m.Groups[1].Value;
            m = Regex.Match(s, @"^-D([^=]+)");
            if (m.Success) return "-D" + m.Groups[1].Value;
            if (s == "-cp" || s == "-classpath" || s == "--class-path") return "-cp";
            return null;
        }

        public static void MarkOverridden(List<JvmArg> args)
        {
            var seen = new HashSet<string>();
            for (int i = args.Count - 1; i >= 0; i--)
            {
                string k = Key(args[i]);
                if (k != null && !seen.Add(k)) args[i].Overridden = true;
            }
        }
    }

    public static class Describe
    {
        public static string Category(JvmArg a)
        {
            if (a.Kind != null) return a.Kind;
            string s = a.Text;
            if (s.StartsWith("@")) return "Plik argumentów";
            if (Regex.IsMatch(s, @"^-X(mx|ms|mn|ss)|^-XX:[+-]?(\w*(HeapSize|RAMPercentage|MetaspaceSize|NewSize|StackSize)\b|AlwaysPreTouch|UseLargePages|UseCompressedOops)")) return "Pamięć";
            if (Regex.IsMatch(s, @"GC|^-XX:[+-]?(G1|Z[A-Z]|Shenandoah|SurvivorRatio|MaxTenuring|InitiatingHeap|UseStringDedup|Conc)")) return "Garbage Collector";
            if (Regex.IsMatch(s, @"^-(javaagent|agentlib|agentpath|Xrun|Xdebug)")) return "Agent";
            if (s.StartsWith("-D")) return "Właściwość (-D)";
            if (Regex.IsMatch(s, @"^(-cp|-classpath|--class-path|-p|--module-path|-Xbootclasspath)|^--(add|limit|patch|upgrade|enable-native)")) return "Biblioteki / moduły";
            if (s.StartsWith("-X")) return "Opcja JVM";
            return "Inne";
        }

        static readonly string[,] Known = {
            { @"^-Xmx", "Maksymalna ilość RAM dla gry" },
            { @"^-Xms", "Początkowa ilość RAM" },
            { @"^-Xmn", "Rozmiar młodej generacji pamięci" },
            { @"^-Xss", "Rozmiar stosu wątku" },
            { @"^-XX:\+UseG1GC", "Używa garbage collectora G1" },
            { @"^-XX:\+UseZGC", "Używa garbage collectora ZGC (krótkie pauzy)" },
            { @"^-XX:\+ZGenerational", "Generacyjny tryb ZGC" },
            { @"^-XX:\+UseShenandoahGC", "Używa garbage collectora Shenandoah" },
            { @"^-XX:\+UseParallelGC", "Używa równoległego garbage collectora" },
            { @"^-XX:\+UseConcMarkSweepGC", "Używa starego garbage collectora CMS" },
            { @"^-XX:\+UseSerialGC", "Używa jednowątkowego garbage collectora" },
            { @"MaxGCPauseMillis", "Docelowa maks. długość pauzy GC (ms)" },
            { @"G1NewSizePercent", "Minimalny udział młodej generacji w pamięci (%)" },
            { @"G1MaxNewSizePercent", "Maksymalny udział młodej generacji w pamięci (%)" },
            { @"G1ReservePercent", "Rezerwa wolnej pamięci dla G1 (%)" },
            { @"G1HeapRegionSize", "Rozmiar regionu pamięci G1" },
            { @"InitiatingHeapOccupancyPercent", "Przy jakim zapełnieniu pamięci rusza GC (%)" },
            { @"^-XX:\+DisableExplicitGC", "Ignoruje ręczne wywołania GC z kodu" },
            { @"^-XX:\+ParallelRefProcEnabled", "Równoległe przetwarzanie referencji w GC" },
            { @"^-XX:\+PerfDisableSharedMem", "Bez pliku statystyk JVM na dysku" },
            { @"^-XX:\+AlwaysPreTouch", "Rezerwuje cały RAM od razu przy starcie" },
            { @"UnlockExperimentalVMOptions", "Odblokowuje opcje eksperymentalne" },
            { @"UnlockDiagnosticVMOptions", "Odblokowuje opcje diagnostyczne" },
            { @"UseBASE64Intrinsics", "Sprzętowe przyspieszenie Base64 (+ włączone, - wyłączone)" },
            { @"HeapDumpPath=MojangTricks", "Obejście problemu sterowników Intel (dodaje launcher)" },
            { @"HeapDumpPath", "Gdzie zapisać zrzut pamięci" },
            { @"HeapDumpOnOutOfMemoryError", "Zrzut pamięci, gdy zabraknie RAM-u" },
            { @"UseCompactObjectHeaders", "Mniejsze nagłówki obiektów (mniej RAM-u)" },
            { @"^-javaagent", "Dołącza agenta Java (kod modyfikujący grę)" },
            { @"^-agent(lib|path)", "Dołącza natywnego agenta lub debugger" },
            { @"^(-cp|-classpath|--class-path)$", "Lista plików .jar gry i bibliotek" },
            { @"^-Djava\.library\.path", "Folder z natywnymi bibliotekami (.dll)" },
            { @"^-Dminecraft\.launcher\.brand", "Nazwa launchera" },
            { @"^-Dminecraft\.launcher\.version", "Wersja launchera" },
            { @"^-Dlog4j\.configurationFile", "Plik konfiguracji logów" },
            { @"^-Dlog4j2\.formatMsgNoLookups", "Zabezpieczenie przed luką Log4Shell" },
            { @"^-DFabricMcEmu", "Znacznik Fabric (udaje zwykłego Minecrafta)" },
            { @"^-Dfabric\.", "Ustawienie Fabric Loadera" },
            { @"^-D(fml|forge)\.", "Ustawienie Forge" },
            { @"^-Djna\.tmpdir", "Folder tymczasowy biblioteki JNA" },
            { @"^-Dorg\.lwjgl", "Ustawienie LWJGL (grafika / dźwięk)" },
            { @"^-Dio\.netty", "Ustawienie Netty (sieć)" },
            { @"^-Djavax\.net\.ssl", "Ustawienie certyfikatów SSL" },
            { @"^-Dos\.(name|version)", "Podana nazwa / wersja systemu" },
            { @"^-Dfile\.encoding", "Kodowanie plików" },
            { @"^-Djava\.net\.preferIPv4Stack", "Preferuje IPv4" },
            { @"^--add-opens|^--add-exports", "Otwiera dostęp do wnętrza modułu Javy" },
            { @"^--add-modules", "Dołącza dodatkowe moduły Javy" },
            { @"^--enable-native-access", "Zezwala na kod natywny" },
            { @"^(-p|--module-path)$", "Lista modułów Javy" },
            { @"^-jar$", "Uruchamia plik .jar" },
            { @"^-server$", "Tryb serwerowy JVM" },
        };

        public static string Text(JvmArg a)
        {
            var parts = new List<string>();
            if (a.Alert != null) parts.Add(a.Alert);
            if (a.Overridden) parts.Add("⚠ Nadpisany przez późniejszy taki sam argument");
            for (int i = 0; a.Alert == null && i < Known.GetLength(0); i++)
                if (Regex.IsMatch(a.Text, Known[i, 0])) { parts.Add(Known[i, 1]); break; }
            if (a.Source != null) parts.Add("[" + a.Source + "]");
            return string.Join("  ", parts);
        }

        public static string Short(JvmArg a)
        {
            if (a.Value != null && Regex.IsMatch(a.Text, "^(-cp|-classpath|--class-path|-p|--module-path)$"))
                return a.Text + "  (plików: " + a.Value.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Length + ")";
            return a.Full;
        }
    }

    public class McProcess
    {
        public int Pid, ParentPid;
        public string ExePath, Title = "", JavaVersion = "", ParentName;
        public DateTime Started;
        public long Ram;
        public bool Readable;
        public ParsedCommand Cmd = new ParsedCommand();

        public List<JvmArg> Extra = new List<JvmArg>(); // znaleziska spoza argumentów JVM

        // Podejrzane na górze, reszta w oryginalnej kolejności.
        public List<JvmArg> Rows { get { return Extra.Concat(Cmd.Jvm).OrderByDescending(a => a.Level).ToList(); } }
        public int Count(int level) { return Extra.Concat(Cmd.Jvm).Count(a => a.Level == level); }

        public string Id { get { return Pid + "/" + Started.Ticks; } }

        static readonly Regex MainRx = new Regex(
            @"net\.minecraft|net\.fabricmc|org\.quiltmc|launchwrapper|cpw\.mods|minecraftforge|neoforged|" +
            @"org\.(prismlauncher|multimc|polymc)\.|moonsworth|lunarclient|badlion|bukkit|papermc|optifine",
            RegexOptions.IgnoreCase);
        static readonly Regex JarRx = new Regex(
            @"^(server|.*(minecraft|paper|spigot|purpur|bukkit|forge|fabric|quilt|folia|pufferfish|mohist|arclight|velocity|bungee|waterfall).*)\.jar$",
            RegexOptions.IgnoreCase);

        string JarName
        {
            get
            {
                if (!Cmd.Main.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return null;
                return Cmd.Main.Substring(Cmd.Main.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            }
        }

        public bool IsMinecraft
        {
            get
            {
                if (JarName != null) { if (JarRx.IsMatch(JarName)) return true; }
                else if (MainRx.IsMatch(Cmd.Main)) return true;
                return Cmd.GameValue("--gameDir") != null || Cmd.GameValue("--accessToken") != null
                    || Cmd.Property("minecraft.launcher.brand") != null
                    || Regex.IsMatch(Title, @"^Minecraft\*?\s+\d");
            }
        }

        public bool IsServer
        {
            get
            {
                string target = Cmd.GameValue("--launchTarget") ?? "";
                return (JarName != null && JarRx.IsMatch(JarName) && Cmd.GameValue("--gameDir") == null)
                    || Regex.IsMatch(Cmd.Main, @"KnotServer|minecraft\.server|bukkit|papermc", RegexOptions.IgnoreCase)
                    || target.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0
                    || Cmd.Game.Contains("nogui") || Cmd.Game.Contains("--nogui");
            }
        }

        public string DisplayName
        {
            get
            {
                if (!Readable) return "Java (brak dostępu)";
                if (!IsMinecraft) return "Java: " + (JarName ?? Cmd.Main.Split('.').Last());
                if (IsServer) return "Serwer Minecraft" + (JarName != null ? " (" + JarName + ")" : "");
                Match m = Regex.Match(Title, @"^Minecraft\*?\s+(\d[\w.\-]*)");
                string v = m.Success ? m.Groups[1].Value : Cmd.GameValue("--version");
                return "Minecraft" + (v == null ? "" : " " + v);
            }
        }

        public string Launcher
        {
            get
            {
                string b = Cmd.Property("minecraft.launcher.brand"), v = Cmd.Property("minecraft.launcher.version");
                if (b != null) return b + (v == null ? "" : " " + v);
                return ParentName ?? "nieznany";
            }
        }
    }

    public static class Scanner
    {
        static readonly Dictionary<string, McProcess> cache = new Dictionary<string, McProcess>();

        public static List<McProcess> Scan(bool allJava)
        {
            var found = new List<McProcess>();
            using (var s = new ManagementObjectSearcher(
                "SELECT ProcessId, ParentProcessId, Name, CommandLine, ExecutablePath, CreationDate FROM Win32_Process " +
                "WHERE Name LIKE 'java%' OR CommandLine LIKE '%net.minecraft%' OR CommandLine LIKE '%--gameDir%'"))
            using (var results = s.Get())
                foreach (ManagementObject o in results)
                    using (o)
                    {
                        try
                        {
                            McProcess p = Build(o);
                            if (p != null) found.Add(p);
                        }
                        catch (Exception) { /* proces mógł się zamknąć w trakcie odczytu */ }
                    }

            // java.exe z "javapath" uruchamia właściwą Javę jako proces potomny - pokazujemy tylko ten właściwy.
            found.RemoveAll(p => found.Any(c => c.ParentPid == p.Pid && c.Pid != p.Pid && p.Readable && Same(c, p)));

            var ids = new HashSet<string>(found.Select(p => p.Id));
            foreach (string k in cache.Keys.Where(k => !ids.Contains(k)).ToList()) cache.Remove(k);
            return found.Where(p => allJava || !p.Readable || p.IsMinecraft).OrderByDescending(p => p.Count(2) > 0).ThenBy(p => p.Started).ToList();
        }

        static bool Same(McProcess a, McProcess b)
        {
            return a.Cmd.Main == b.Cmd.Main
                && a.Cmd.Jvm.Select(x => x.Full).SequenceEqual(b.Cmd.Jvm.Select(x => x.Full))
                && a.Cmd.Game.SequenceEqual(b.Cmd.Game);
        }

        static McProcess Build(ManagementObject o)
        {
            string name = (string)o["Name"], exe = o["ExecutablePath"] as string, cmd = o["CommandLine"] as string;
            bool javaName = Regex.IsMatch(name, @"^javaw?\.exe$", RegexOptions.IgnoreCase);
            if (!javaName)
            {
                // Launcher mógł zmienić nazwę java.exe - prawdziwa Java ma obok jvm.dll.
                if (exe == null) return null;
                string dir = Path.GetDirectoryName(exe);
                if (!File.Exists(Path.Combine(dir, @"server\jvm.dll")) && !File.Exists(Path.Combine(dir, @"client\jvm.dll"))) return null;
                if (Regex.IsMatch(name, @"^java[a-z]+\.exe$", RegexOptions.IgnoreCase)) return null; // javac, javap...
            }

            var p = new McProcess
            {
                Pid = Convert.ToInt32(o["ProcessId"]),
                ParentPid = Convert.ToInt32(o["ParentProcessId"]),
                ExePath = exe,
                Readable = !string.IsNullOrEmpty(cmd)
            };
            if (o["CreationDate"] != null) p.Started = ManagementDateTimeConverter.ToDateTime((string)o["CreationDate"]);

            McProcess old;
            if (cache.TryGetValue(p.Id, out old) && old.Readable) p = old;
            else
            {
                try { using (Process pp = Process.GetProcessById(p.ParentPid)) if (pp.StartTime <= p.Started) p.ParentName = pp.ProcessName; }
                catch (Exception) { }
                if (p.Readable) ReadArgs(p, cmd);
                cache[p.Id] = p;
            }
            try
            {
                using (Process pr = Process.GetProcessById(p.Pid)) { p.Title = pr.MainWindowTitle ?? ""; p.Ram = pr.WorkingSet64; p.Extra = Detector.CheckProcess(p.Cmd, pr); }
            }
            catch (Exception) { }
            return p;
        }

        static void ReadArgs(McProcess p, string cmd)
        {
            int major = 0;
            try
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(p.ExePath);
                major = v.FileMajorPart;
                p.JavaVersion = (v.ProductVersion ?? v.FileVersion ?? "").Trim();
            }
            catch (Exception) { }

            string cwd; Dictionary<string, string> env;
            Native.ReadProcess(p.Pid, out cwd, out env);
            p.Cmd = Parser.Parse(Native.SplitCommandLine(cmd).Skip(1), cwd);

            // Zmienne środowiskowe też dokładają argumenty JVM, choć nie widać ich w linii poleceń.
            var before = new List<JvmArg>();
            AddEnv(before, env, "JAVA_TOOL_OPTIONS", cwd);
            if (major >= 9) AddEnv(before, env, "JDK_JAVA_OPTIONS", cwd);
            p.Cmd.Jvm.InsertRange(0, before);
            AddEnv(p.Cmd.Jvm, env, "_JAVA_OPTIONS", cwd);
            Parser.MarkOverridden(p.Cmd.Jvm);
            Detector.CheckArgs(p.Cmd.Jvm);
        }

        static void AddEnv(List<JvmArg> list, Dictionary<string, string> env, string name, string cwd)
        {
            string v;
            if (!env.TryGetValue(name, out v)) return;
            var parsed = Parser.Parse(Parser.SplitEnv(v), cwd);
            foreach (JvmArg a in parsed.Jvm) { a.Source = "zmienna " + name + (a.Source == null ? "" : ", " + a.Source); list.Add(a); }
        }
    }

    static class Native
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CommandLineToArgvW(string cmd, out int n);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr[] info, int len, IntPtr ret);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public static void DarkTitle(IntPtr h) { try { int on = 1; DwmSetWindowAttribute(h, 20, ref on, 4); } catch (Exception) { } }

        public static string[] SplitCommandLine(string cmd)
        {
            int n;
            IntPtr p = CommandLineToArgvW(cmd, out n);
            if (p == IntPtr.Zero) return new string[0];
            try
            {
                var r = new string[n];
                for (int i = 0; i < n; i++) r[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, i * IntPtr.Size));
                return r;
            }
            finally { LocalFree(p); }
        }

        static byte[] Read(IntPtr h, long addr, int size)
        {
            var b = new byte[size]; IntPtr n;
            if (!ReadProcessMemory(h, new IntPtr(addr), b, new IntPtr(size), out n) || n.ToInt64() != size) throw new IOException();
            return b;
        }

        // Folder roboczy i zmienne środowiskowe procesu (tylko odczyt, struktury x64).
        public static void ReadProcess(int pid, out string cwd, out Dictionary<string, string> env)
        {
            cwd = null;
            env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IntPtr h = OpenProcess(0x0410, false, pid); // QUERY_INFORMATION | VM_READ
            if (h == IntPtr.Zero) return;
            try
            {
                var info = new IntPtr[6];
                if (NtQueryInformationProcess(h, 0, info, IntPtr.Size * 6, IntPtr.Zero) != 0) return;
                long pars = BitConverter.ToInt64(Read(h, info[1].ToInt64() + 0x20, 8), 0);
                byte[] us = Read(h, pars + 0x38, 16);
                cwd = Encoding.Unicode.GetString(Read(h, BitConverter.ToInt64(us, 8), BitConverter.ToUInt16(us, 0)));
                long envAddr = BitConverter.ToInt64(Read(h, pars + 0x80, 8), 0);
                long size = BitConverter.ToInt64(Read(h, pars + 0x3F0, 8), 0);
                if (size <= 0 || size > 4 * 1024 * 1024) return;
                foreach (string line in Encoding.Unicode.GetString(Read(h, envAddr, (int)size)).Split('\0'))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) env[line.Substring(0, eq)] = line.Substring(eq + 1);
                }
            }
            catch (Exception) { }
            finally { CloseHandle(h); }
        }
    }
}
