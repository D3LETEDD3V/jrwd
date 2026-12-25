package main

import (
	"bytes"
	"encoding/binary"
	"strings"
)

// splitProcArgs rozkłada bufor kern.procargs2 z macOS: liczba argumentów, ścieżka, zera, argumenty, zmienne.
func splitProcArgs(b []byte) (exe string, argv []string, env map[string]string) {
	env = map[string]string{}
	if len(b) < 5 {
		return
	}
	n := int(binary.LittleEndian.Uint32(b))
	b = b[4:]
	next := func() (string, bool) {
		i := bytes.IndexByte(b, 0)
		if i < 0 {
			return "", false
		}
		s := string(b[:i])
		b = b[i+1:]
		return s, true
	}
	exe, _ = next()
	b = bytes.TrimLeft(b, "\x00")
	for len(argv) < n {
		s, ok := next()
		if !ok {
			return
		}
		argv = append(argv, s)
	}
	for {
		s, ok := next()
		if !ok || s == "" {
			return
		}
		if k, v, ok := strings.Cut(s, "="); ok {
			env[k] = v
		}
	}
}
