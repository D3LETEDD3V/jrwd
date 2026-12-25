package main

import (
	"os"
	"os/exec"
	"path"
	"strconv"
	"strings"
	"time"

	"golang.org/x/sys/unix"
)

const listSep = ":"

func readProcesses() []Raw {
	var res []Raw
	procs, err := unix.SysctlKinfoProcSlice("kern.proc.all")
	if err != nil {
		return nil
	}
	names := map[int]string{}
	for i := range procs {
		names[int(procs[i].Proc.P_pid)] = unix.ByteSliceToString(procs[i].Proc.P_comm[:])
	}
	for i := range procs {
		k := &procs[i]
		pid := int(k.Proc.P_pid)
		if pid <= 1 || pid == os.Getpid() {
			continue
		}
		r := Raw{PID: pid, PPID: int(k.Eproc.Ppid), Libs: map[string]bool{}, Env: map[string]string{}, Read: os.ReadFile,
			Started: time.Unix(k.Proc.P_starttime.Unix())}
		if r.PPID > 1 {
			r.Parent = names[r.PPID]
		}
		buf, err := unix.SysctlRaw("kern.procargs2", pid)
		if err == nil {
			r.Exe, r.Argv, r.Env = splitProcArgs(buf)
		}
		if len(r.Argv) == 0 { // proces innego użytkownika
			if isJavaName(names[pid]) {
				res = append(res, r)
			}
			continue
		}
		line := strings.Join(r.Argv, " ")
		java := isJavaName(r.Exe) || isJavaName(names[pid])
		if !java && !strings.Contains(line, "net.minecraft") && !strings.Contains(line, "--gameDir") {
			continue
		}
		readOpenFiles(&r)
		if !java && !r.Libs["libjvm.dylib"] {
			continue
		}
		if full, err := resolve(r.Exe); err == nil {
			r.Exe = full
		}
		if out, err := exec.Command("/bin/ps", "-o", "rss=", "-p", strconv.Itoa(pid)).Output(); err == nil {
			n, _ := strconv.ParseInt(strings.TrimSpace(string(out)), 10, 64)
			r.RAM = n << 10
		}
		r.Readable = true
		res = append(res, r)
	}
	return res
}

func resolve(p string) (string, error) {
	if l, err := os.Readlink(p); err == nil {
		if !path.IsAbs(l) {
			l = path.Join(path.Dir(p), l)
		}
		return l, nil
	}
	return p, nil
}

func readOpenFiles(r *Raw) {
	out, _ := exec.Command("/usr/sbin/lsof", "-a", "-p", strconv.Itoa(r.PID), "-d", "cwd,txt", "-Fn").Output()
	cwd := false
	for _, l := range strings.Split(string(out), "\n") {
		if l == "" {
			continue
		}
		switch l[0] {
		case 'f':
			cwd = l == "fcwd"
		case 'n':
			if cwd {
				r.Cwd = l[1:]
			} else {
				r.Libs[path.Base(l[1:])] = true
			}
		}
	}
}
