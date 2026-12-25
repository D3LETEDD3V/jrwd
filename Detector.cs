using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace MinecraftJvm
{
    // Szuka argumentów, którymi można dołożyć do gry obcy kod (cheaty, loadery) albo to ukryć.
    // Poziom 2 = podejrzane (czerwone), 1 = do sprawdzenia (pomarańczowe), 0 = zwykłe.
    public static class Detector
    {
        class Rule
        {
            public Regex Rx; public int Level; public string Text; public bool Hides;
            public Rule(string rx, int level, string text, bool hides = false)
            {
                Rx = new Regex(rx, RegexOptions.IgnoreCase); Level = level; Text = text; Hides = hides;
            }
        }

        static readonly Rule[] Rules = {
            new Rule(@"^-agent(path|lib):", 2, "Natywny agent: ładuje do gry obcą bibliotekę DLL"),
            new Rule(@"^-Xrun", 2, "Stary sposób ładowania do gry obcej biblioteki DLL"),
            new Rule(@"^-Xbootclasspath", 2, "Podkłada własne klasy przed klasami Javy i gry"),
            new Rule(@"^-Djava\.system\.class\.loader=", 2, "Podmienia mechanizm ładowania klas gry"),
            new Rule(@"^-D(fabric|loader)\.addMods=", 2, "Ładuje mody spoza folderu mods, więc nie widać ich w folderze (robią tak też niektóre launchery)"),
            new Rule(@"^-Dfml\.coreMods\.load=", 2, "Ładuje dodatkowy coremod, który może zmieniać kod gry"),
            new Rule(@"^-D(fabric\.modsFolder|loader\.modsDir)=", 1, "Zmienia folder, z którego ładowane są mody"),
            new Rule(@"^-Dfabric\.(gameJarPath|remapClasspathFile|classPathGroups)", 1, "Podmienia pliki gry lub klasy Fabric (normalne tylko przy tworzeniu modów)"),
            new Rule(@"^--patch-module", 1, "Podmienia klasy wewnątrz modułu Javy"),
            new Rule(@"^-XX:-UsePerfData$", 1, "Ukrywa grę przed narzędziami, które wypisują procesy Javy (jps, jcmd, VisualVM)", true),
            new Rule(@"^-XX:\+DisableAttachMechanism$", 1, "Blokuje podłączenie narzędzi sprawdzających grę", true),
            new Rule(@"^-XX:\+EnableDynamicAgentLoading$", 1, "Jawnie zezwala na dołączanie agentów w trakcie gry"),
            new Rule(@"^-Djdk\.attach\.allowAttachSelf(=true)?$", 1, "Pozwala grze samej dołączyć do siebie agenta"),
            new Rule(@"^(-Xverify:none|-noverify|-XX:-BytecodeVerification(Remote|Local))$", 1, "Wyłącza sprawdzanie poprawności kodu (bywa też w starych poradnikach na FPS)"),
            new Rule(@"^-XX:(Flags|VMOptionsFile)=", 1, "Dodatkowe opcje JVM są schowane w osobnym pliku", true),
            new Rule(@"^-Dcom\.sun\.management\.jmxremote", 1, "Włącza zarządzanie grą z zewnątrz (JMX)"),
            new Rule(@"^-XX:On(OutOfMemory)?Error=", 1, "Uruchamia podane polecenie po błędzie gry"),
            new Rule(@"^-Xdebug$", 1, "Tryb debugowania"),
            new Rule(@"^@", 1, "Nie udało się odczytać pliku z argumentami, sprawdź go ręcznie"),
        };

        // Znane, zwykle nieszkodliwe agenty. Nazwę pliku łatwo podrobić, dlatego i tak są do sprawdzenia.
        static readonly Regex KnownAgent = new Regex(@"^(authlib-injector|theseus|log4j-?(patcher|agent)|nolog4j|sponge-mixin|mixin)[\w.+\-]*\.jar$", RegexOptions.IgnoreCase);

        static readonly Regex CheatName = new Regex(
            @"(?<![a-z])(vape(v\d|lite|client)?|liquidbounce|meteor-?client|wurst(-?client)?|aristois|bleachhack|rusherhack|" +
            @"inertia-?client|ghost-?client|doomsday-?client|kill-?aura|auto-?clicker|x-?ray)(?![a-z])", RegexOptions.IgnoreCase);

        static readonly Regex OddFolder = new Regex(@"[\\/](Temp|Tmp|Downloads|Pobrane|Desktop|Pulpit|\$Recycle\.Bin)[\\/]", RegexOptions.IgnoreCase);

        static readonly Regex KnownTweaker = new Regex(@"^(net\.minecraftforge|cpw\.mods|optifine|com\.mumfrey\.liteloader|net\.fabricmc|org\.spongepowered)\.", RegexOptions.IgnoreCase);

        // Ocena samych argumentów JVM (wystarczy raz na proces).
        public static void CheckArgs(List<JvmArg> args)
        {
            var hiding = new List<JvmArg>();
            foreach (JvmArg a in args)
            {
                a.Level = 0; a.Alert = null;
                if (Regex.IsMatch(a.Text, @"^-(agentlib:jdwp|agentpath:.*jdwp|Xrunjdwp)", RegexOptions.IgnoreCase)) { Set(a, 2, Jdwp(a.Text)); continue; }
                if (a.Text.StartsWith("-javaagent:", StringComparison.OrdinalIgnoreCase)) { JavaAgent(a); continue; }

                Rule r = Rules.FirstOrDefault(x => x.Rx.IsMatch(a.Text));
                if (r != null)
                {
                    Set(a, r.Level, r.Text);
                    if (r.Hides) hiding.Add(a);
                }
                CheckPaths(a);
            }
            // Ukrywanie się razem z wstrzykiwaniem kodu nie jest przypadkiem.
            if (args.Any(a => a.Level == 2))
                foreach (JvmArg a in hiding.Where(a => a.Level < 2)) Set(a, 2, a.Alert + " – razem z innym podejrzanym argumentem");
        }

        // Ślady poza argumentami JVM: argumenty gry i biblioteki już wczytane do procesu.
        public static List<JvmArg> CheckProcess(ParsedCommand cmd, Process process)
        {
            var res = new List<JvmArg>();
            for (int i = 0; i < cmd.Game.Count; i++)
            {
                Match m = Regex.Match(cmd.Game[i], @"^(--(?:tweakClass|mods|fml\.mods|modListFile))(?:=(.*))?$");
                if (!m.Success) continue;
                string v = m.Groups[2].Success ? m.Groups[2].Value : i + 1 < cmd.Game.Count ? cmd.Game[i + 1] : "";
                if (m.Groups[1].Value == "--tweakClass" && KnownTweaker.IsMatch(v)) continue;
                var a = new JvmArg { Text = m.Groups[1].Value, Value = v, Kind = "Argument gry" };
                Set(a, 1, m.Groups[1].Value == "--tweakClass" ? "Nieznany tweaker, który może zmieniać kod gry" : "Ładuje mody wskazane poza folderem mods");
                CheckPaths(a);
                res.Add(a);
            }

            var dlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (ProcessModule m in process.Modules) dlls.Add(m.ModuleName); }
            catch (Exception) { return res; }
            if (dlls.Contains("jdwp.dll") && !cmd.Jvm.Any(a => a.Text.IndexOf("jdwp", StringComparison.OrdinalIgnoreCase) >= 0))
                res.Add(Loaded("jdwp.dll", 2, "Debugger jest wczytany do gry, choć nie ma go w argumentach"));
            if (dlls.Contains("instrument.dll") && !cmd.Jvm.Any(a => a.Text.StartsWith("-javaagent:", StringComparison.OrdinalIgnoreCase)))
                res.Add(Loaded("instrument.dll", 1, "Gra ma wczytaną obsługę agentów, choć nie ma -javaagent: agenta mógł dołączyć inny program lub mod już po starcie"));
            return res;
        }

        static JvmArg Loaded(string dll, int level, string text)
        {
            var a = new JvmArg { Text = dll, Kind = "Wczytana biblioteka" };
            Set(a, level, text);
            return a;
        }

        static void Set(JvmArg a, int level, string text) { a.Level = level; a.Alert = text; }

        static void CheckPaths(JvmArg a)
        {
            bool cp = a.Value != null && Regex.IsMatch(a.Text, "^(-cp|-classpath|--class-path|-p|--module-path)$");
            IEnumerable<string> items = cp ? a.Value.Split(';') : new[] { a.Full };
            string cheat = items.FirstOrDefault(x => CheatName.IsMatch(x));
            if (cheat != null)
            {
                Set(a, 2, "Zawiera nazwę kojarzoną z cheatami („" + CheatName.Match(cheat).Value + "”): " + cheat);
                return;
            }
            string odd = cp ? items.FirstOrDefault(x => OddFolder.IsMatch(x)) : null;
            if (odd != null && a.Level < 1) Set(a, 1, "Plik gry ładowany z nietypowego folderu: " + odd);
        }

        static void JavaAgent(JvmArg a)
        {
            string path = a.Text.Substring("-javaagent:".Length).Split('=')[0].Trim('"');
            string file = path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            if (KnownAgent.IsMatch(file) && !CheatName.IsMatch(path) && !OddFolder.IsMatch(path))
                Set(a, 1, "Agent Java „" + file + "”: wygląda na znany dodatek launchera, ale nazwę pliku można podrobić");
            else
                Set(a, 2, "Agent Java „" + file + "”: może dowolnie zmieniać kod gry");
        }

        static string Jdwp(string text)
        {
            string address = Regex.Match(text, @"address=([^,]*)", RegexOptions.IgnoreCase).Groups[1].Value;
            bool listens = Regex.IsMatch(text, @"server=y", RegexOptions.IgnoreCase);
            int colon = address.LastIndexOf(':');
            string host = colon < 0 ? "" : address.Substring(0, colon);
            bool local = host == "" || Regex.IsMatch(host, @"^(localhost|127\.[\d.]+|\[?::1\]?)$", RegexOptions.IgnoreCase);
            string who = local ? "na tym komputerze" : "pod adresem " + address;
            string s = listens
                ? "Zdalny debugger: gra czeka na połączenie" + (address == "" ? "" : " (" + address + ")") + ", a kto się połączy, może wykonać w niej dowolny kod"
                : "Zdalny debugger: gra łączy się z programem " + who + ", który może wykonać w niej dowolny kod";
            return s + (local ? ". Normalne tylko przy tworzeniu modów" : "");
        }
    }
}
