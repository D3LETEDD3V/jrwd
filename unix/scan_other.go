//go:build !linux && !darwin

package main

import (
	"errors"
	"strings"
	"time"
)

// Dane próbne: na Windows działa osobny program, tu służą tylko do podglądu wyglądu.
const listSep = ":"

var demoStart = time.Now()

func readProcesses() []Raw {
	no := func(string) ([]byte, error) { return nil, errors.New("brak") }
	mk := func(pid int, args string) Raw {
		return Raw{PID: pid, Exe: "/usr/lib/jvm/bin/java", Argv: strings.Fields("java " + args), Started: demoStart, RAM: 1600 << 20, Readable: true, Read: no}
	}
	tail := " -XX:+UseG1GC -Dminecraft.launcher.brand=ExampleLauncher -cp /g/a.jar:/g/b.jar -Dx=<b>x</b> net.minecraft.client.main.Main --version "
	return []Raw{mk(100, "-Xmx2G"+tail+"1.20.1"), mk(200, "-Xmx4G -agentlib:jdwp=transport=dt_socket,server=n,address=203.0.113.7:11429 -XX:-UsePerfData"+tail+"1.21.11")}
}
