package main

import (
	"errors"
	"fmt"
	"reflect"
	"strings"
	"testing"
)

func levels(c Command) string {
	checkArgs(c.Jvm)
	var r []string
	for _, a := range c.Jvm {
		r = append(r, fmt.Sprint(a.Level))
	}
	return strings.Join(r, ",")
}

func TestRules(t *testing.T) {
	no := func(string) ([]byte, error) { return nil, errors.New("x") }
	for _, c := range [][2]string{
		{"-agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=203.0.113.7:11429 -XX:-UsePerfData", "2,1"},
		{"-XX:-UsePerfData", "1"}, {"-agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=*:5005", "2"}, {"-Xrunjdwp:address=127.0.0.1:5005", "2"},
		{"-agentpath:/x/a.so", "2"}, {"-javaagent:/x/loader.jar=abc", "2"}, {"-javaagent:/x/authlib-injector-1.2.5.jar=ely.by", "1"}, {"-javaagent:/home/a/Downloads/theseus.jar", "2"},
		{"-Dfabric.addMods=/x/m.jar", "2"}, {"-Xbootclasspath/a:/x.jar", "2"}, {"-noverify", "1"}, {"-cp /m/a.jar:/home/a/Pobrane/b.jar", "1"}, {"-cp /tmp/b.jar", "1"},
		{"-cp /m/a.jar:/m/liquidbounce-b73.jar", "2"}, {"-Xmx4G -Xms4G -XX:+UseG1GC -XX:+PerfDisableSharedMem -XstartOnFirstThread -Dusing.aikars.flags=https://mcflags.emc.gs", "0,0,0,0,0,0"},
		{"-Djava.library.path=/tmp/natives -Dio.netty.native.workdir=/x", "0,0"}, {"--add-opens java.base/java.lang=ALL-UNNAMED -p /m/x.jar -cp /m/vaporwave.jar:/m/xrayon.jar", "0,0,0"}, {"@brak.txt", "1"},
	} {
		if g := levels(parse(strings.Fields(c[0]), "/", no)); g != c[1] {
			t.Errorf("%s: %s, chcę %s", c[0], g, c[1])
		}
	}
}

func TestFilesAndOverride(t *testing.T) {
	files := map[string]string{"/s/u.txt": "# -Xmx1G\n-Xmx6G\n\"-Dp=C:\\\\a b\"\n", "/s/w.txt": "-p a:b cpw.mods.bootstraplauncher.BootstrapLauncher --launchTarget forgeserver", "/s/o": "-XX:-UsePerfData"}
	c := parse([]string{"-Xmx2G", "-XX:VMOptionsFile=o", "@u.txt", "@w.txt", "nogui"}, "/s", func(f string) ([]byte, error) {
		if s, ok := files[f]; ok {
			return []byte(s), nil
		}
		return nil, errors.New(f)
	})
	markOverridden(c.Jvm)
	var got []string
	for _, a := range c.Jvm {
		got = append(got, fmt.Sprint(a.Quoted(), "|", a.Source, "|", a.Over))
	}
	want := []string{"-Xmx2G||true", "-XX:VMOptionsFile=o||false", "-XX:-UsePerfData|opcje z o|false", "-Xmx6G|plik u.txt|false", `"-Dp=C:\a b"|plik u.txt|false`, "-p a:b|plik w.txt|false"}
	if !reflect.DeepEqual(got, want) || c.Main != "cpw.mods.bootstraplauncher.BootstrapLauncher" || strings.Join(c.Game, " ") != "--launchTarget forgeserver nogui" {
		t.Errorf("%q\n%s %q", got, c.Main, c.Game)
	}
}

func TestMacProcArgs(t *testing.T) {
	exe, argv, env := splitProcArgs([]byte("\x03\x00\x00\x00/j/bin/java\x00\x00\x00\x00java\x00-Da=\x00Main\x00HOME=/u\x00_JAVA_OPTIONS=-Xmx1G\x00\x00"))
	if exe != "/j/bin/java" || !reflect.DeepEqual(argv, []string{"java", "-Da=", "Main"}) || env["_JAVA_OPTIONS"] != "-Xmx1G" || len(env) != 2 {
		t.Error(exe, argv, env)
	}
}
