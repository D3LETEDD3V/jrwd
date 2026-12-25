package main

import (
	"path"
	"regexp"
	"strings"
)

// Arg to jeden argument JVM (albo znalezisko spoza nich, gdy Kind != "").
type Arg struct {
	Text, Value string
	Two         bool   // opcja dwuczęściowa, np. "-cp <ścieżka>"
	Source      string // plik @ lub zmienna środowiskowa; puste = linia poleceń
	Over        bool   // ta sama opcja występuje później jeszcze raz
	Level       int    // 2 = podejrzany, 1 = do sprawdzenia
	Alert, Kind string
}

func (a Arg) Full() string {
	if a.Two {
		return a.Text + " " + a.Value
	}
	return a.Text
}

func quote(s string) string {
	if s != "" && !strings.ContainsAny(s, " \t\n\"") {
		return s
	}
	return `"` + strings.ReplaceAll(s, `"`, `\"`) + `"`
}

func (a Arg) Quoted() string {
	if a.Two {
		return quote(a.Text) + " " + quote(a.Value)
	}
	return quote(a.Text)
}

type Command struct {
	Jvm  []Arg
	Main string
	Game []string
}

func (c Command) GameValue(name string) (string, bool) {
	for i, g := range c.Game {
		if g == name && i+1 < len(c.Game) {
			return c.Game[i+1], true
		}
		if strings.HasPrefix(g, name+"=") {
			return g[len(name)+1:], true
		}
	}
	return "", false
}

// Option zwraca ostatnią (czyli obowiązującą) wartość opcji o danym początku.
func (c Command) Option(prefix string) (string, bool) {
	for i := len(c.Jvm) - 1; i >= 0; i-- {
		if strings.HasPrefix(c.Jvm[i].Text, prefix) {
			return c.Jvm[i].Text[len(prefix):], true
		}
	}
	return "", false
}

var twoPart = map[string]bool{"-cp": true, "-classpath": true, "--class-path": true, "-p": true, "--module-path": true,
	"--upgrade-module-path": true, "--add-modules": true, "--limit-modules": true, "--add-exports": true, "--add-opens": true,
	"--add-reads": true, "--patch-module": true, "--enable-native-access": true, "--source": true, "-d": true, "--describe-module": true}

type token struct {
	text, src string
	lit       bool
}

// parse rozdziela argumenty na: opcje JVM | klasa główna albo jar | argumenty gry.
func parse(argv []string, cwd string, read func(string) ([]byte, error)) Command {
	var r Command
	var t []token
	for _, a := range argv {
		t = append(t, token{text: a})
	}
	load := func(file string) ([]byte, error) {
		if !path.IsAbs(file) {
			file = path.Join(cwd, file)
		}
		return read(file)
	}
	insert := func(at int, items []string, src string) {
		var n []token
		for _, x := range items {
			n = append(n, token{text: x, src: src})
		}
		t = append(t[:at:at], append(n, t[at:]...)...)
	}
	expand := true
	i := 0
	for i < len(t) {
		s, src := t[i].text, t[i].src
		if expand && src == "" && !t[i].lit && len(s) > 1 && s[0] == '@' {
			if s[1] == '@' {
				t[i].text, t[i].lit = s[1:], true
				continue
			}
			data, err := load(s[1:])
			if err != nil {
				r.Jvm = append(r.Jvm, Arg{Text: s, Source: "nie udało się odczytać pliku"})
				i++
				continue
			}
			t = append(t[:i:i], t[i+1:]...)
			insert(i, splitArgs(string(data), true), "plik "+s[1:])
			continue
		}
		if s == "--disable-@files" {
			expand = false
		}
		if f, ok := strings.CutPrefix(s, "-XX:VMOptionsFile="); ok && !strings.HasPrefix(src, "opcje z ") {
			if data, err := load(f); err != nil {
				src = "nie udało się odczytać pliku"
			} else {
				var opts []string
				for _, x := range splitArgs(string(data), false) {
					if strings.HasPrefix(x, "-") {
						opts = append(opts, x)
					}
				}
				insert(i+1, opts, "opcje z "+f)
			}
		}
		if s == "-m" || s == "--module" {
			if i+1 < len(t) {
				r.Main = t[i+1].text
			}
			i += 2
			break
		}
		if !strings.HasPrefix(s, "-") {
			r.Main = s
			i++
			break
		}
		a := Arg{Text: s, Source: src}
		if twoPart[s] && i+1 < len(t) {
			i++
			a.Two, a.Value = true, t[i].text
		}
		r.Jvm = append(r.Jvm, a)
		i++
	}
	for ; i < len(t); i++ {
		r.Game = append(r.Game, t[i].text)
	}
	return r
}

// splitArgs dzieli tekst jak plik @argfile (argfile=true: komentarze # i ukośniki w cudzysłowach)
// albo jak zmienną JAVA_TOOL_OPTIONS (argfile=false).
func splitArgs(text string, argfile bool) []string {
	var res []string
	var b strings.Builder
	in := false
	var q rune
	rs := []rune(text)
	space := func(c rune) bool { return strings.ContainsRune(" \t\r\n\f", c) }
	for i := 0; i < len(rs); i++ {
		c := rs[i]
		switch {
		case q != 0 && c == q:
			q = 0
		case q != 0 && argfile && c == '\\' && i+1 < len(rs):
			i++
			switch rs[i] {
			case '\r', '\n':
				for i+1 < len(rs) && space(rs[i+1]) {
					i++
				}
			case 'n':
				b.WriteRune('\n')
			case 't':
				b.WriteRune('\t')
			case 'r':
				b.WriteRune('\r')
			case 'f':
				b.WriteRune('\f')
			default:
				b.WriteRune(rs[i])
			}
		case q != 0:
			b.WriteRune(c)
		case c == '"' || c == '\'':
			q, in = c, true
		case argfile && c == '#':
			for i+1 < len(rs) && rs[i+1] != '\n' {
				i++
			}
		case space(c):
			if in {
				res = append(res, b.String())
				b.Reset()
				in = false
			}
		default:
			b.WriteRune(c)
			in = true
		}
	}
	if in {
		res = append(res, b.String())
	}
	return res
}

var keyRx = regexp.MustCompile(`^(-X(?:mx|ms|mn|ss)|-XX:[+-]?\w+|-D[^=]+)`)

func markOverridden(args []Arg) {
	seen := map[string]bool{}
	for i := len(args) - 1; i >= 0; i-- {
		k := keyRx.FindString(args[i].Text)
		if strings.HasPrefix(k, "-XX:") {
			k = "-XX:" + strings.TrimLeft(k[4:], "+-")
		}
		if isClassPath(args[i].Text) {
			k = "-cp"
		}
		if k != "" {
			args[i].Over = seen[k]
			seen[k] = true
		}
	}
}

func isClassPath(s string) bool { return s == "-cp" || s == "-classpath" || s == "--class-path" }
func isPathList(s string) bool  { return isClassPath(s) || s == "-p" || s == "--module-path" }
