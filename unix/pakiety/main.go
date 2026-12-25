// Pakuje pliki z zachowaniem praw do uruchamiania (Windows ich nie zna).
// Użycie: pakiety <wynik.zip|wynik.tar.gz> <folder lub plik>
package main

import (
	"archive/tar"
	"archive/zip"
	"compress/gzip"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"time"
)

func must(err error) {
	if err != nil {
		panic(err)
	}
}

func main() {
	out, src := os.Args[1], os.Args[2]
	f, err := os.Create(out)
	must(err)
	defer f.Close()
	now := time.Now()
	var add func(name string, dir bool, mode fs.FileMode, data []byte)
	if strings.HasSuffix(out, ".zip") {
		z := zip.NewWriter(f)
		defer func() { must(z.Close()) }()
		add = func(name string, dir bool, mode fs.FileMode, data []byte) {
			h := &zip.FileHeader{Name: name, Method: zip.Deflate, Modified: now}
			if dir {
				h.Name += "/"
				h.Method = zip.Store
				mode |= fs.ModeDir
			}
			h.SetMode(mode)
			w, err := z.CreateHeader(h)
			must(err)
			_, err = w.Write(data)
			must(err)
		}
	} else {
		g, _ := gzip.NewWriterLevel(f, 9)
		t := tar.NewWriter(g)
		defer func() { must(t.Close()); must(g.Close()) }()
		add = func(name string, dir bool, mode fs.FileMode, data []byte) {
			h := &tar.Header{Name: name, Mode: int64(mode), Size: int64(len(data)), ModTime: now, Typeflag: tar.TypeReg}
			if dir {
				h.Typeflag = tar.TypeDir
				h.Name += "/"
			}
			must(t.WriteHeader(h))
			_, err := t.Write(data)
			must(err)
		}
	}
	base := filepath.Dir(src)
	must(filepath.WalkDir(src, func(p string, d fs.DirEntry, err error) error {
		must(err)
		rel, _ := filepath.Rel(base, p)
		rel = filepath.ToSlash(rel)
		if d.IsDir() {
			add(rel, true, 0o755, nil)
			return nil
		}
		b, err := os.ReadFile(p)
		must(err)
		mode := fs.FileMode(0o644)
		if strings.Contains(rel, "/MacOS/") || filepath.Base(p) == "minecraft-jvm" {
			mode = 0o755
		}
		add(rel, false, mode, b)
		return nil
	}))
}
