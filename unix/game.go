package main

import (
	"fmt"
	"path"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
)

// Raw to dane jednego procesu Javy odczytane z systemu.
type Raw struct {
	PID, PPID int
	Exe       string
	Argv      []string
	Env       map[string]string
	Cwd       string
	Started   time.Time
	RAM       int64
	Libs      map[string]bool
	Read      func(string) ([]byte, error)
	Readable  bool
	Parent    string
}

type ArgView struct {
	Text   string   `json:"text"`
	Quoted string   `json:"quoted"`
	Desc   string   `json:"desc"`
	Level  int      `json:"level"`
	Files  []string `json:"files,omitempty"`
}

type Game struct {
	ID       string    `json:"id"`
	Name     string    `json:"name"`
	Sub      string    `json:"sub"`
	Readable bool      `json:"readable"`
	Red      int       `json:"red"`
	Orange   int       `json:"orange"`
	Max      string    `json:"max"`
	RAM      string    `json:"ram"`
	Java     string    `json:"java"`
	Exe      string    `json:"exe"`
	Launcher string    `json:"launcher"`
	Count    int       `json:"count"`
	Args     []ArgView `json:"args"`
	All      string    `json:"all"`
	started  time.Time
	mc       bool
	pid      int
	ppid     int
	same     string
}

var (
	mainRx    = ci(`net\.minecraft|net\.fabricmc|org\.quiltmc|launchwrapper|cpw\.mods|minecraftforge|neoforged|org\.(prismlauncher|multimc|polymc)\.|moonsworth|lunarclient|badlion|bukkit|papermc|optifine`)
	jarRx     = ci(`^(server|.*(minecraft|paper|spigot|purpur|bukkit|forge|fabric|quilt|folia|pufferfish|mohist|arclight|velocity|bungee|waterfall).*)\.jar$`)
	serverMRx = ci(`KnotServer|minecraft\.server|bukkit|papermc`)
	javaVerRx = regexp.MustCompile(`(?m)^JAVA_VERSION="?([^"\r\n]+)`)
	memRx     = regexp.MustCompile(`^(\d+)([kKmMgG]?)$`)
)

func isJavaName(p string) bool { b := path.Base(p); return b == "java" || b == "javaw" }

func scan(all bool) []Game {
	var games []Game
	for _, r := range readProcesses() {
		g := build(r)
		games = append(games, g)
	}
	var res []Game
	for _, g := range games {
		dup := false // skrypt lub "java", który uruchomił właściwą Javę z tymi samymi argumentami
		for _, c := range games {
			dup = dup || (g.Readable && c.ppid == g.pid && c.same == g.same)
		}
		if !dup && (all || g.mc || !g.Readable) {
			res = append(res, g)
		}
	}
	sort.SliceStable(res, func(i, j int) bool {
		if (res[i].Red > 0) != (res[j].Red > 0) {
			return res[i].Red > 0
		}
		return res[i].started.Before(res[j].started)
	})
	return res
}

func build(r Raw) Game {
	g := Game{ID: fmt.Sprintf("%d/%d", r.PID, r.Started.Unix()), Readable: r.Readable, started: r.Started, pid: r.PID, ppid: r.PPID, Exe: r.Exe, Args: []ArgView{}}
	if !r.Readable {
		g.Name, g.Sub = "Java (brak dostępu)", "Potrzebne uprawnienia"
		return g
	}
	g.Java = "?"
	major := 99
	for _, d := range []string{path.Dir(path.Dir(r.Exe)), path.Dir(path.Dir(path.Dir(r.Exe)))} {
		if data, err := r.Read(path.Join(d, "release")); err == nil {
			if m := javaVerRx.FindStringSubmatch(string(data)); m != nil {
				g.Java = m[1]
				major, _ = strconv.Atoi(strings.FieldsFunc(strings.TrimPrefix(m[1], "1."), func(c rune) bool { return c < '0' || c > '9' })[0])
				break
			}
		}
	}
	argv := r.Argv
	if len(argv) > 0 {
		argv = argv[1:]
	}
	c := parse(argv, r.Cwd, r.Read)
	env := func(name string) (res []Arg) {
		for _, a := range parse(splitArgs(r.Env[name], false), r.Cwd, r.Read).Jvm {
			if a.Source != "" {
				a.Source = ", " + a.Source
			}
			a.Source = "zmienna " + name + a.Source
			res = append(res, a)
		}
		return
	}
	before := env("JAVA_TOOL_OPTIONS")
	if major >= 9 {
		before = append(before, env("JDK_JAVA_OPTIONS")...)
	}
	c.Jvm = append(append(before, c.Jvm...), env("_JAVA_OPTIONS")...)
	markOverridden(c.Jvm)
	checkArgs(c.Jvm)

	jar := ""
	if strings.HasSuffix(strings.ToLower(c.Main), ".jar") {
		jar = path.Base(c.Main)
	}
	_, gd := c.GameValue("--gameDir")
	_, at := c.GameValue("--accessToken")
	brand, hasBrand := c.Option("-Dminecraft.launcher.brand=")
	g.mc = (jar != "" && jarRx.MatchString(jar)) || (jar == "" && mainRx.MatchString(c.Main)) || gd || at || hasBrand
	target, _ := c.GameValue("--launchTarget")
	server := (jar != "" && jarRx.MatchString(jar) && !gd) || serverMRx.MatchString(c.Main) || strings.Contains(strings.ToLower(target), "server")
	for _, x := range c.Game {
		server = server || x == "nogui" || x == "--nogui"
	}
	switch {
	case !g.mc && jar != "":
		g.Name = "Java: " + jar
	case !g.mc:
		g.Name = "Java: " + c.Main[strings.LastIndex(c.Main, ".")+1:]
	case server && jar != "":
		g.Name = "Serwer Minecraft (" + jar + ")"
	case server:
		g.Name = "Serwer Minecraft"
	default:
		v, _ := c.GameValue("--version")
		g.Name = strings.TrimSpace("Minecraft " + v)
	}
	g.Launcher = r.Parent
	if hasBrand {
		v, _ := c.Option("-Dminecraft.launcher.version=")
		g.Launcher = strings.TrimSpace(brand + " " + v)
	} else if g.Launcher == "" {
		g.Launcher = "nieznany"
	}
	g.Max = "Domyślny"
	if v, ok := c.Option("-Xmx"); ok {
		g.Max = v
		if m := memRx.FindStringSubmatch(v); m != nil {
			n, _ := strconv.ParseInt(m[1], 10, 64)
			g.Max = size(n << map[string]uint{"k": 10, "m": 20, "g": 30}[strings.ToLower(m[2])])
		}
	}
	g.RAM = size(r.RAM)
	g.Count = len(c.Jvm)
	var q []string
	for _, a := range c.Jvm {
		q = append(q, a.Quoted())
	}
	g.All = strings.Join(q, " ")
	g.same = g.All + "\x00" + c.Main + "\x00" + strings.Join(c.Game, "\x00")

	rows := append(checkProcess(c, r.Libs), c.Jvm...)
	sort.SliceStable(rows, func(i, j int) bool { return rows[i].Level > rows[j].Level })
	for _, a := range rows {
		v := ArgView{Text: short(a), Quoted: a.Quoted(), Desc: describe(a), Level: a.Level}
		if a.Two && isPathList(a.Text) {
			v.Files = pathItems(a)
		}
		g.Args = append(g.Args, v)
		if a.Level == 2 {
			g.Red++
		} else if a.Level == 1 {
			g.Orange++
		}
	}
	g.Sub = fmt.Sprintf("Start %s, PID %d", r.Started.Format("15:04"), r.PID)
	if g.Red > 0 {
		g.Sub = fmt.Sprintf("⚠ Podejrzane argumenty: %d", g.Red)
	}
	return g
}

func size(b int64) string {
	if b >= 1<<30 {
		s := strconv.FormatFloat(float64(b)/(1<<30), 'f', 1, 64)
		return strings.ReplaceAll(strings.TrimSuffix(s, ".0"), ".", ",") + " GB"
	}
	return strconv.FormatInt(b>>20, 10) + " MB"
}
