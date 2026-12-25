// Minecraft JVM dla Linuksa i macOS: jeden plik, okno otwiera się w przeglądarce.
// Serwer słucha tylko na tym komputerze i kończy się po zamknięciu karty.
package main

import (
	"crypto/rand"
	_ "embed"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"net"
	"net/http"
	"os"
	"os/exec"
	"runtime"
	"sync/atomic"
	"time"
)

//go:embed okno.html
var page []byte

func main() {
	text, quiet := false, false
	for _, a := range os.Args[1:] {
		switch a {
		case "--tekst":
			text = true
		case "--bez-przegladarki":
			quiet = true
		default:
			fmt.Println("Minecraft JVM: pokazuje argumenty JVM uruchomionego Minecrafta.\n\n  (bez opcji)          okno w przeglądarce\n  --tekst              wynik w terminalu, np. na serwerze\n  --bez-przegladarki   tylko wypisz adres okna")
			return
		}
	}
	if runtime.GOOS == "linux" && os.Getenv("DISPLAY") == "" && os.Getenv("WAYLAND_DISPLAY") == "" && !quiet {
		text = true
	}
	if text {
		printText()
		return
	}

	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		fmt.Fprintln(os.Stderr, "Nie udało się otworzyć okna:", err)
		printText()
		os.Exit(1)
	}
	b := make([]byte, 16)
	rand.Read(b)
	key := "/" + hex.EncodeToString(b) + "/" // bez klucza inne programy i strony nie podejrzą danych
	host := l.Addr().String()
	url := "http://" + host + key

	var open atomic.Int32
	var last atomic.Int64
	last.Store(time.Now().Add(3 * time.Minute).UnixNano()) // czas na pierwsze otwarcie karty
	go func() {
		for range time.Tick(time.Second) {
			if open.Load() == 0 && time.Now().UnixNano() > last.Load() {
				os.Exit(0)
			}
		}
	}()

	mux := http.NewServeMux()
	mux.HandleFunc(key+"{$}", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		w.Write(page)
	})
	mux.HandleFunc(key+"dane", func(w http.ResponseWriter, r *http.Request) {
		open.Add(1)
		defer func() { last.Store(time.Now().Add(4 * time.Second).UnixNano()); open.Add(-1) }()
		w.Header().Set("Content-Type", "text/event-stream")
		rc := http.NewResponseController(w)
		all := r.URL.Query().Get("wszystkie") == "1"
		for {
			g := scan(all)
			if g == nil {
				g = []Game{}
			}
			j, _ := json.Marshal(g)
			if _, err := fmt.Fprintf(w, "data: %s\n\n", j); err != nil || rc.Flush() != nil {
				return
			}
			select {
			case <-r.Context().Done():
				return
			case <-time.After(3 * time.Second):
			}
		}
	})
	srv := &http.Server{Handler: http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Host != host {
			http.Error(w, "", http.StatusForbidden)
			return
		}
		h := w.Header()
		h.Set("Cache-Control", "no-store")
		h.Set("Referrer-Policy", "no-referrer")
		h.Set("X-Frame-Options", "DENY")
		h.Set("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'")
		mux.ServeHTTP(w, r)
	}), ReadHeaderTimeout: 5 * time.Second}

	fmt.Println("Okno programu:", url)
	fmt.Println("Zamknij kartę w przeglądarce, aby zakończyć.")
	if !quiet {
		go openBrowser(url)
	}
	srv.Serve(l)
}

func openBrowser(url string) {
	if runtime.GOOS == "darwin" {
		exec.Command("/usr/bin/open", url).Run()
		return
	}
	for _, p := range []string{"xdg-open", "gio", "sensible-browser", "firefox", "chromium", "google-chrome", "brave-browser"} {
		args := []string{url}
		if p == "gio" {
			args = []string{"open", url}
		}
		if _, err := exec.LookPath(p); err != nil {
			continue
		}
		c := exec.Command(p, args...)
		if c.Start() != nil {
			continue
		}
		done := make(chan error, 1)
		go func() { done <- c.Wait() }()
		select {
		case err := <-done:
			if err == nil {
				return
			}
		case <-time.After(5 * time.Second):
			return // przeglądarka działa
		}
	}
	fmt.Println("Nie znalazłem przeglądarki. Otwórz powyższy adres ręcznie.")
}

func printText() {
	red, orange, end := "", "", ""
	if s, err := os.Stdout.Stat(); err == nil && s.Mode()&os.ModeCharDevice != 0 {
		red, orange, end = "\x1b[1;31m", "\x1b[33m", "\x1b[0m"
	}
	games := scan(false)
	if len(games) == 0 {
		fmt.Println("Nie znaleziono uruchomionego Minecrafta.")
	}
	for _, g := range games {
		if !g.Readable {
			fmt.Printf("\n== %s, PID %d: uruchom ten program przez sudo\n", g.Name, g.pid)
			continue
		}
		fmt.Printf("\n== %s, PID %d\n   Limit RAM: %s, zajmuje: %s, Java: %s, launcher: %s\n", g.Name, g.pid, g.Max, g.RAM, g.Java, g.Launcher)
		if g.Red > 0 {
			fmt.Printf("   %sPODEJRZANE ARGUMENTY: %d%s\n", red, g.Red, end)
		} else if g.Orange > 0 {
			fmt.Printf("   %sDo sprawdzenia: %d%s\n", orange, g.Orange, end)
		} else {
			fmt.Println("   Nic podejrzanego w argumentach (nie wyklucza to cheatów w modach)")
		}
		for _, a := range g.Args {
			mark, c := "  ", ""
			if a.Level == 2 {
				mark, c = "!!", red
			} else if a.Level == 1 {
				mark, c = " ?", orange
			}
			fmt.Printf("%s%s %s\n      %s%s\n", c, mark, a.Text, a.Desc, end)
		}
	}
	fmt.Println("\nSponsorowane: https://niestabilnylauncher.pl")
}
