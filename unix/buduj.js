// Buduje wersje na Linuksa i macOS i kładzie je w ../strona.
// Potrzebne: go w PATH oraz zmienne NFPM i RCODESIGN ze ścieżkami do tych narzędzi.
// Użycie: node unix/buduj.js
const { execFile, execFileSync } = require('child_process'), fs = require('fs'), path = require('path');
process.chdir(__dirname);
const V = '1.0.0', out = path.resolve('../strona'), tmp = path.resolve('build');
fs.rmSync(tmp, { recursive: true, force: true }); fs.mkdirSync(tmp);
const run = (c, a, env = {}) => new Promise((ok, no) => execFile(c, a, { env: { ...process.env, ...env } }, (e, o, er) => e ? no(new Error(c + ' ' + a.join(' ') + '\n' + o + er)) : ok(o)));
const go = (os, arch, dst) => run('go', ['build', '-trimpath', '-ldflags', '-s -w', '-o', dst, '.'], { GOOS: os, GOARCH: arch, GOARM: '6', CGO_ENABLED: '0' });
const LIN = { amd64: 'x86_64', arm64: 'arm64', 386: 'i386', arm: 'arm', riscv64: 'riscv64' };
const PAK = [['deb', 'amd64', 'x86_64.deb'], ['deb', 'arm64', 'arm64.deb'], ['deb', '386', 'i386.deb'], ['deb', 'arm6', 'arm.deb'], ['rpm', 'amd64', 'x86_64.rpm'], ['rpm', 'arm64', 'arm64.rpm'],
  ['archlinux', 'amd64', 'x86_64.pkg.tar.zst'], ['archlinux', 'arm64', 'arm64.pkg.tar.zst'], ['apk', 'amd64', 'x86_64.apk'], ['apk', 'arm64', 'arm64.apk']];
(async () => {
  const pak = path.join(tmp, 'pakuj.exe');
  execFileSync('go', ['build', '-o', pak, './pakiety']);
  // po dwa naraz, żeby nie zapchać komputera
  const jobs = [...Object.keys(LIN).map(a => () => { fs.mkdirSync(path.join(tmp, a)); return go('linux', a, path.join(tmp, a, 'minecraft-jvm')); }),
    ...['amd64', 'arm64'].map(a => () => go('darwin', a, path.join(tmp, 'mac-' + a)))];
  const worker = async () => { for (let j; j = jobs.shift();) await j(); };
  await Promise.all([worker(), worker()]);

  fs.writeFileSync(path.join(tmp, 'minecraft-jvm.desktop'), '[Desktop Entry]\nType=Application\nName=Minecraft JVM\nComment=Pokazuje argumenty JVM uruchomionego Minecrafta\nExec=minecraft-jvm\nIcon=minecraft-jvm\nTerminal=false\nCategories=Game;Utility;\n');
  await Promise.all(Object.entries(LIN).map(([a, n]) => run(pak, [path.join(out, `minecraft-jvm-linux-${n}.tar.gz`), path.join(tmp, a, 'minecraft-jvm')])));
  await Promise.all(PAK.map(async ([type, arch, name]) => {
    const cfg = path.join(tmp, type + arch + '.yaml'), u = p => p.replace(/\\/g, '/');
    fs.writeFileSync(cfg, `name: minecraft-jvm
arch: ${arch}
platform: linux
version: ${V}
section: utils
maintainer: Minecraft JVM
description: Pokazuje argumenty JVM uruchomionego Minecrafta i oznacza podejrzane.
homepage: https://niestabilnylauncher.pl
contents:
  - {src: "${u(path.join(tmp, arch.replace(/^arm6$/, 'arm'), 'minecraft-jvm'))}", dst: /usr/bin/minecraft-jvm, file_info: {mode: 0755}}
  - {src: "${u(path.join(tmp, 'minecraft-jvm.desktop'))}", dst: /usr/share/applications/minecraft-jvm.desktop, file_info: {mode: 0644}}
  - {src: "${u(path.join(out, 'ikona.png'))}", dst: /usr/share/icons/hicolor/256x256/apps/minecraft-jvm.png, file_info: {mode: 0644}}
`);
    await run(process.env.NFPM, ['package', '-f', cfg, '-p', type, '-t', path.join(out, 'minecraft-jvm-linux-' + name)]);
  }));

  // macOS: jedna aplikacja na Intela i Apple Silicon, podpis lokalny (ad hoc)
  const app = path.join(tmp, 'Minecraft JVM.app'), c = path.join(app, 'Contents');
  fs.mkdirSync(path.join(c, 'MacOS'), { recursive: true }); fs.mkdirSync(path.join(c, 'Resources'));
  await run(process.env.RCODESIGN, ['macho-universal-create', '-o', path.join(c, 'MacOS', 'minecraft-jvm'), path.join(tmp, 'mac-amd64'), path.join(tmp, 'mac-arm64')]);
  fs.copyFileSync('ikona.icns', path.join(c, 'Resources', 'ikona.icns'));
  const kv = { CFBundleName: 'Minecraft JVM', CFBundleDisplayName: 'Minecraft JVM', CFBundleIdentifier: 'pl.niestabilnylauncher.minecraftjvm', CFBundleExecutable: 'minecraft-jvm', CFBundleIconFile: 'ikona', CFBundlePackageType: 'APPL', CFBundleShortVersionString: V, CFBundleVersion: V, LSMinimumSystemVersion: '13.0' };
  fs.writeFileSync(path.join(c, 'Info.plist'), '<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">\n<plist version="1.0"><dict>\n' + Object.entries(kv).map(([k, v]) => `<key>${k}</key><string>${v}</string>\n`).join('') + '<key>LSUIElement</key><true/>\n</dict></plist>\n');
  await run(process.env.RCODESIGN, ['sign', app]);
  await run(pak, [path.join(out, 'minecraft-jvm-macos.zip'), app]);
  console.log(fs.readdirSync(out).filter(f => f.startsWith('minecraft-jvm')).map(f => f + ' ' + (fs.statSync(path.join(out, f)).size / 1048576).toFixed(1) + ' MB').join('\n'));
})().catch(e => { console.error(e.message); process.exit(1); });
