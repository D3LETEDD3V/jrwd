package main

import (
	"regexp"
	"strconv"
	"strings"
)

// Te same reguły co w wersji Windows (Detector.cs). Zmieniasz tam - zmień też tu.
type rule struct {
	rx    *regexp.Regexp
	level int
	text  string
	hides bool
}

func ci(s string) *regexp.Regexp { return regexp.MustCompile("(?i)" + s) }

var rules = []rule{
	{ci(`^-agent(path|lib):`), 2, "Natywny agent: ładuje do gry obcą bibliotekę", false},
	{ci(`^-Xrun`), 2, "Stary sposób ładowania do gry obcej biblioteki", false},
	{ci(`^-Xbootclasspath`), 2, "Podkłada własne klasy przed klasami Javy i gry", false},
	{ci(`^-Djava\.system\.class\.loader=`), 2, "Podmienia mechanizm ładowania klas gry", false},
	{ci(`^-D(fabric|loader)\.addMods=`), 2, "Ładuje mody spoza folderu mods, więc nie widać ich w folderze (robią tak też niektóre launchery)", false},
	{ci(`^-Dfml\.coreMods\.load=`), 2, "Ładuje dodatkowy coremod, który może zmieniać kod gry", false},
	{ci(`^-D(fabric\.modsFolder|loader\.modsDir)=`), 1, "Zmienia folder, z którego ładowane są mody", false},
	{ci(`^-Dfabric\.(gameJarPath|remapClasspathFile|classPathGroups)`), 1, "Podmienia pliki gry lub klasy Fabric (normalne tylko przy tworzeniu modów)", false},
	{ci(`^--patch-module`), 1, "Podmienia klasy wewnątrz modułu Javy", false},
	{ci(`^-XX:-UsePerfData$`), 1, "Ukrywa grę przed narzędziami, które wypisują procesy Javy (jps, jcmd, VisualVM)", false},
	{ci(`^-XX:\+DisableAttachMechanism$`), 1, "Blokuje podłączenie narzędzi sprawdzających grę", true},
	{ci(`^-XX:\+EnableDynamicAgentLoading$`), 1, "Jawnie zezwala na dołączanie agentów w trakcie gry", false},
	{ci(`^-Djdk\.attach\.allowAttachSelf(=true)?$`), 1, "Pozwala grze samej dołączyć do siebie agenta", false},
	{ci(`^(-Xverify:none|-noverify|-XX:-BytecodeVerification(Remote|Local))$`), 1, "Wyłącza sprawdzanie poprawności kodu (bywa też w starych poradnikach na FPS)", false},
	{ci(`^-XX:(Flags|VMOptionsFile)=`), 1, "Dodatkowe opcje JVM są schowane w osobnym pliku", true},
	{ci(`^-Dcom\.sun\.management\.jmxremote`), 1, "Włącza zarządzanie grą z zewnątrz (JMX)", false},
	{ci(`^-XX:On(OutOfMemory)?Error=`), 1, "Uruchamia podane polecenie po błędzie gry", false},
	{ci(`^-Xdebug$`), 1, "Tryb debugowania", false},
	{ci(`^@`), 1, "Nie udało się odczytać pliku z argumentami, sprawdź go ręcznie", false},
}

var (
	jdwpRx       = ci(`^-(agentlib:jdwp|agentpath:.*jdwp|Xrunjdwp)`)
	knownAgent   = ci(`^(authlib-injector|theseus|log4j-?(patcher|agent)|nolog4j|sponge-mixin|mixin)[\w.+\-]*\.jar$`)
	cheatName    = ci(`(?:^|[^a-z])(vape(?:v\d|lite|client)?|liquidbounce|meteor-?client|wurst(?:-?client)?|aristois|bleachhack|rusherhack|inertia-?client|ghost-?client|doomsday-?client|kill-?aura|auto-?clicker|x-?ray)(?:[^a-z]|$)`)
	oddFolder    = ci(`[\\/](Temp|Tmp|shm|Downloads|Pobrane|Desktop|Pulpit|\.?Trash)[\\/]`)
	knownTweaker = ci(`^(net\.minecraftforge|cpw\.mods|optifine|com\.mumfrey\.liteloader|net\.fabricmc|org\.spongepowered)\.`)
	gameArgRx    = regexp.MustCompile(`^(--(?:tweakClass|mods|fml\.mods|modListFile))(?:=(.*))?$`)
	addressRx    = ci(`address=([^,]*)`)
	serverRx     = ci(`server=y`)
	localRx      = ci(`^(localhost|127\.[\d.]+|\[?::1\]?)$`)
)

func checkArgs(args []Arg) {
	var hiding []int
	red := false
	for i := range args {
		a := &args[i]
		switch {
		case jdwpRx.MatchString(a.Text):
			a.Level, a.Alert = 2, jdwp(a.Text)
		case strings.HasPrefix(strings.ToLower(a.Text), "-javaagent:"):
			javaAgent(a)
		default:
			for _, r := range rules {
				if r.rx.MatchString(a.Text) {
					a.Level, a.Alert = r.level, r.text
					if r.hides {
						hiding = append(hiding, i)
					}
					break
				}
			}
			checkPaths(a)
		}
		red = red || a.Level == 2
	}
	if red { // ukrywanie się razem z wstrzykiwaniem kodu nie jest przypadkiem
		for _, i := range hiding {
			if args[i].Level < 2 {
				args[i].Level = 2
				args[i].Alert += ", razem z innym podejrzanym argumentem"
			}
		}
	}
}

func checkProcess(c Command, libs map[string]bool) []Arg {
	var res []Arg
	for i, g := range c.Game {
		m := gameArgRx.FindStringSubmatch(g)
		if m == nil {
			continue
		}
		v := m[2]
		if !strings.Contains(g, "=") && i+1 < len(c.Game) {
			v = c.Game[i+1]
		}
		a := Arg{Text: m[1], Value: v, Two: true, Kind: "Argument gry", Level: 1, Alert: "Ładuje mody wskazane poza folderem mods"}
		if m[1] == "--tweakClass" {
			if knownTweaker.MatchString(v) {
				continue
			}
			a.Alert = "Nieznany tweaker, który może zmieniać kod gry"
		}
		checkPaths(&a)
		res = append(res, a)
	}
	has := func(part string) bool {
		for _, a := range c.Jvm {
			if strings.Contains(strings.ToLower(a.Text), part) {
				return true
			}
		}
		return false
	}
	for lib := range libs {
		if strings.HasPrefix(lib, "libjdwp.") && !has("jdwp") {
			res = append(res, Arg{Text: lib, Kind: "Wczytana biblioteka", Level: 2, Alert: "Debugger jest wczytany do gry, choć nie ma go w argumentach"})
		}
		if strings.HasPrefix(lib, "libinstrument.") && !has("-javaagent:") {
			res = append(res, Arg{Text: lib, Kind: "Wczytana biblioteka", Level: 1, Alert: "Gra ma wczytaną obsługę agentów, choć nie ma -javaagent: agenta mógł dołączyć inny program lub mod już po starcie"})
		}
	}
	return res
}

func checkPaths(a *Arg) {
	list := a.Two && isPathList(a.Text)
	items := []string{a.Full()}
	if list {
		items = strings.Split(a.Value, listSep)
	}
	for _, x := range items {
		if m := cheatName.FindStringSubmatch(x); m != nil {
			a.Level, a.Alert = 2, "Zawiera nazwę kojarzoną z cheatami („"+m[1]+"”): "+x
			return
		}
	}
	for _, x := range items {
		if list && a.Level < 1 && oddFolder.MatchString(x) {
			a.Level, a.Alert = 1, "Plik gry ładowany z nietypowego folderu: "+x
			return
		}
	}
}

func javaAgent(a *Arg) {
	p := strings.Trim(strings.SplitN(a.Text[len("-javaagent:"):], "=", 2)[0], `"`)
	file := p[strings.LastIndexAny(p, `/\`)+1:]
	if knownAgent.MatchString(file) && !cheatName.MatchString(p) && !oddFolder.MatchString(p) {
		a.Level, a.Alert = 1, "Agent Java „"+file+"”: wygląda na znany dodatek launchera, ale nazwę pliku można podrobić"
	} else {
		a.Level, a.Alert = 2, "Agent Java „"+file+"”: może dowolnie zmieniać kod gry"
	}
}

func jdwp(text string) string {
	addr := ""
	if m := addressRx.FindStringSubmatch(text); m != nil {
		addr = m[1]
	}
	host := ""
	if i := strings.LastIndex(addr, ":"); i >= 0 {
		host = addr[:i]
	}
	local := host == "" || localRx.MatchString(host)
	s := ""
	if serverRx.MatchString(text) {
		s = "Zdalny debugger: gra czeka na połączenie"
		if addr != "" {
			s += " (" + addr + ")"
		}
		s += ", a kto się połączy, może wykonać w niej dowolny kod"
	} else if local {
		s = "Zdalny debugger: gra łączy się z programem na tym komputerze, który może wykonać w niej dowolny kod"
	} else {
		s = "Zdalny debugger: gra łączy się z programem pod adresem " + addr + ", który może wykonać w niej dowolny kod"
	}
	if local {
		s += ". Normalne tylko przy tworzeniu modów"
	}
	return s
}

var known = [][2]string{
	{`^-Xmx`, "Maksymalna ilość RAM dla gry"}, {`^-Xms`, "Początkowa ilość RAM"}, {`^-Xmn`, "Rozmiar młodej generacji pamięci"}, {`^-Xss`, "Rozmiar stosu wątku"},
	{`^-XX:\+UseG1GC`, "Używa garbage collectora G1"}, {`^-XX:\+UseZGC`, "Używa garbage collectora ZGC (krótkie pauzy)"}, {`^-XX:\+ZGenerational`, "Generacyjny tryb ZGC"},
	{`^-XX:\+UseShenandoahGC`, "Używa garbage collectora Shenandoah"}, {`^-XX:\+UseParallelGC`, "Używa równoległego garbage collectora"},
	{`^-XX:\+UseConcMarkSweepGC`, "Używa starego garbage collectora CMS"}, {`^-XX:\+UseSerialGC`, "Używa jednowątkowego garbage collectora"},
	{`MaxGCPauseMillis`, "Docelowa maks. długość pauzy GC (ms)"}, {`G1NewSizePercent`, "Minimalny udział młodej generacji w pamięci (%)"},
	{`G1MaxNewSizePercent`, "Maksymalny udział młodej generacji w pamięci (%)"}, {`G1ReservePercent`, "Rezerwa wolnej pamięci dla G1 (%)"},
	{`G1HeapRegionSize`, "Rozmiar regionu pamięci G1"}, {`InitiatingHeapOccupancyPercent`, "Przy jakim zapełnieniu pamięci rusza GC (%)"},
	{`^-XX:\+DisableExplicitGC`, "Ignoruje ręczne wywołania GC z kodu"}, {`^-XX:\+ParallelRefProcEnabled`, "Równoległe przetwarzanie referencji w GC"},
	{`^-XX:\+PerfDisableSharedMem`, "Bez pliku statystyk JVM na dysku"}, {`^-XX:\+AlwaysPreTouch`, "Rezerwuje cały RAM od razu przy starcie"},
	{`UnlockExperimentalVMOptions`, "Odblokowuje opcje eksperymentalne"}, {`UnlockDiagnosticVMOptions`, "Odblokowuje opcje diagnostyczne"},
	{`HeapDumpPath`, "Gdzie zapisać zrzut pamięci"}, {`HeapDumpOnOutOfMemoryError`, "Zrzut pamięci, gdy zabraknie RAM-u"},
	{`UseCompactObjectHeaders`, "Mniejsze nagłówki obiektów (mniej RAM-u)"}, {`^(-cp|-classpath|--class-path)$`, "Lista plików .jar gry i bibliotek"},
	{`^-XstartOnFirstThread`, "Wymagane przez okno gry na macOS"}, {`^-Xdock:`, "Nazwa lub ikona gry w Docku macOS"},
	{`^-Djava\.library\.path`, "Folder z natywnymi bibliotekami"}, {`^-Dminecraft\.launcher\.brand`, "Nazwa launchera"}, {`^-Dminecraft\.launcher\.version`, "Wersja launchera"},
	{`^-Dlog4j\.configurationFile`, "Plik konfiguracji logów"}, {`^-Dlog4j2\.formatMsgNoLookups`, "Zabezpieczenie przed luką Log4Shell"},
	{`^-DFabricMcEmu`, "Znacznik Fabric (udaje zwykłego Minecrafta)"}, {`^-Dfabric\.`, "Ustawienie Fabric Loadera"}, {`^-D(fml|forge)\.`, "Ustawienie Forge"},
	{`^-Djna\.tmpdir`, "Folder tymczasowy biblioteki JNA"}, {`^-Dorg\.lwjgl`, "Ustawienie LWJGL (grafika / dźwięk)"}, {`^-Dio\.netty`, "Ustawienie Netty (sieć)"},
	{`^-Dfile\.encoding`, "Kodowanie plików"}, {`^-Djava\.net\.preferIPv4Stack`, "Preferuje IPv4"}, {`^--add-(opens|exports)`, "Otwiera dostęp do wnętrza modułu Javy"},
	{`^--add-modules`, "Dołącza dodatkowe moduły Javy"}, {`^--enable-native-access`, "Zezwala na kod natywny"}, {`^(-p|--module-path)$`, "Lista modułów Javy"},
	{`^-jar$`, "Uruchamia plik .jar"}, {`^-server$`, "Tryb serwerowy JVM"}, {`^-D`, "Właściwość (-D)"},
}
var knownRx = func() (r []*regexp.Regexp) {
	for _, k := range known {
		r = append(r, regexp.MustCompile(k[0]))
	}
	return
}()

func describe(a Arg) string {
	var p []string
	if a.Alert != "" {
		p = append(p, a.Alert)
	}
	if a.Over {
		p = append(p, "⚠ Nadpisany przez późniejszy taki sam argument")
	}
	if a.Alert == "" {
		for i, rx := range knownRx {
			if rx.MatchString(a.Text) {
				p = append(p, known[i][1])
				break
			}
		}
	}
	if len(p) == 0 {
		p = append(p, "Opcja JVM")
	}
	if a.Kind != "" {
		p = append(p, "["+a.Kind+"]")
	}
	if a.Source != "" {
		p = append(p, "["+a.Source+"]")
	}
	return strings.Join(p, "  ")
}

func short(a Arg) string {
	if a.Two && isPathList(a.Text) {
		return a.Text + "  (plików: " + strconv.Itoa(len(pathItems(a))) + ")"
	}
	return a.Full()
}

func pathItems(a Arg) []string {
	return strings.FieldsFunc(a.Value, func(r rune) bool { return string(r) == listSep })
}
