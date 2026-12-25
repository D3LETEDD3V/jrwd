package main

import (
	"bytes"
	"os"
	"path"
	"strconv"
	"strings"
	"time"
)

const listSep = ":"

func readProcesses() []Raw {
	var res []Raw
	boot := int64(0)
	if d, err := os.ReadFile("/proc/stat"); err == nil {
		for _, l := range strings.Split(string(d), "\n") {
			if v, ok := strings.CutPrefix(l, "btime "); ok {
				boot, _ = strconv.ParseInt(strings.TrimSpace(v), 10, 64)
			}
		}
	}
	dirs, _ := os.ReadDir("/proc")
	for _, d := range dirs {
		pid, err := strconv.Atoi(d.Name())
		if err != nil || pid == os.Getpid() {
			continue
		}
		p := "/proc/" + d.Name()
		cmd, err := os.ReadFile(p + "/cmdline")
		if err != nil || len(cmd) == 0 {
			continue
		}
		argv := strings.Split(strings.TrimSuffix(string(cmd), "\x00"), "\x00")
		exe, _ := os.Readlink(p + "/exe")
		exe = strings.TrimSuffix(exe, " (deleted)")
		if exe == "" && isJavaName(argv[0]) {
			exe = argv[0]
		}
		java := isJavaName(exe)
		if !java && !bytes.Contains(cmd, []byte("net.minecraft")) && !bytes.Contains(cmd, []byte("--gameDir")) {
			continue
		}
		r := Raw{PID: pid, Exe: exe, Argv: argv, Readable: true, Env: map[string]string{}, Libs: map[string]bool{}}
		if m, err := os.ReadFile(p + "/maps"); err == nil {
			for _, l := range strings.Split(string(m), "\n") {
				if i := strings.IndexByte(l, '/'); i >= 0 {
					r.Libs[path.Base(strings.TrimSuffix(l[i:], " (deleted)"))] = true
				}
			}
		}
		if !java && !r.Libs["libjvm.so"] {
			continue
		}
		r.Cwd, _ = os.Readlink(p + "/cwd")
		if e, err := os.ReadFile(p + "/environ"); err == nil {
			for _, l := range strings.Split(string(e), "\x00") {
				if k, v, ok := strings.Cut(l, "="); ok {
					r.Env[k] = v
				}
			}
		}
		// Gra z Flatpaka lub Snapa widzi inne pliki niż my, dlatego najpierw patrzymy jej oczami.
		r.Read = func(f string) ([]byte, error) {
			if b, err := os.ReadFile(p + "/root" + f); err == nil {
				return b, nil
			}
			return os.ReadFile(f)
		}
		if s, err := os.ReadFile(p + "/stat"); err == nil {
			f := strings.Fields(string(s[bytes.LastIndexByte(s, ')')+1:]))
			if len(f) > 19 {
				r.PPID, _ = strconv.Atoi(f[1])
				t, _ := strconv.ParseInt(f[19], 10, 64)
				r.Started = time.Unix(boot+t/100, 0)
			}
		}
		if s, err := os.ReadFile(p + "/statm"); err == nil {
			if f := strings.Fields(string(s)); len(f) > 1 {
				n, _ := strconv.ParseInt(f[1], 10, 64)
				r.RAM = n * int64(os.Getpagesize())
			}
		}
		if n, err := os.ReadFile("/proc/" + strconv.Itoa(r.PPID) + "/comm"); err == nil && r.PPID > 1 {
			r.Parent = strings.TrimSpace(string(n))
		}
		res = append(res, r)
	}
	return res
}
