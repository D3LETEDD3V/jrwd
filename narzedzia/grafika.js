// Rysuje własne pixelowe tekstury strony oraz ikonę programu (bez plików z gry).
// Użycie: node narzedzia/grafika.js
const fs = require('fs'), path = require('path'), zlib = require('zlib');
const root = path.join(__dirname, '..');
const save = (n, d) => fs.writeFileSync(path.join(root, n), d);
let table = [...Array(256).keys()].map(n => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n >>> 0; });
const crc = b => { let c = ~0; for (const x of b) c = table[(c ^ x) & 255] ^ (c >>> 8); return ~c >>> 0; };
function chunk(type, d) {
  const td = Buffer.concat([Buffer.from(type), d]), b = Buffer.alloc(td.length + 8);
  b.writeUInt32BE(d.length, 0); td.copy(b, 4); b.writeUInt32BE(crc(td), td.length + 4); return b;
}
function png(px) {
  const h = px.length, w = px[0].length, ih = Buffer.alloc(13);
  ih.writeUInt32BE(w, 0); ih.writeUInt32BE(h, 4); ih[8] = 8; ih[9] = 6;
  const raw = Buffer.concat(px.map(r => Buffer.from([0, ...r.flatMap(c => [...Buffer.from(c, 'hex'), 255])])));
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ih), chunk('IDAT', zlib.deflateSync(raw, { level: 9 })), chunk('IEND', Buffer.alloc(0))]);
}
let seed = 7;
const rnd = () => { seed = (seed + 0x6d2b79f5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
const noise = (w, h, cols) => Array.from({ length: h }, () => Array.from({ length: w }, () => cols[Math.floor(rnd() * cols.length)]));
function edge(top, bottom, lo, hi, w = 64, h = 16) {
  const t = noise(w, h, top), b = noise(w, h, bottom), d = Array.from({ length: w }, () => lo + Math.floor(rnd() * (hi - lo + 1)));
  return t.map((r, y) => r.map((c, x) => y < d[x] ? c : b[y][x]));
}
const GRASS = ['5da641', '6bb84c', '529438', '62ad45'], DIRT = ['523a29', '4b3525', '4b3525', '573e2c', '453021'],
  STONE = ['3f4045', '3b3c41', '3b3c41', '434449', '37383d'], BED = ['1f1f22', '2a2a2e', '17171a', '242428'];
save('strona/ziemia.png', png(noise(64, 64, DIRT)));
save('strona/kamien.png', png(noise(64, 64, STONE)));
save('strona/skala.png', png(noise(64, 32, BED)));
save('strona/trawa.png', png(edge(GRASS, DIRT, 4, 8)));
save('strona/ziemia-kamien.png', png(edge(DIRT, STONE, 3, 12)));
save('strona/kamien-skala.png', png(edge(STONE, BED, 3, 12)));
// ikona: blok ziemi z trawą i lupa
const ic = edge(['5da641', '6bb84c', '529438'], ['7d5839', '6e4d31', '8a6342'], 4, 6, 16, 16), W = 'ffffff', K = '1b1c1f';
for (let y = 0; y < 16; y++) for (let x = 0; x < 16; x++) {
  const d = Math.hypot(x - 6.5, y - 6.5);
  if (d < 3.2) ic[y][x] = 'bfe6ff'; else if (d < 4.6) ic[y][x] = W; else if (d < 5.5) ic[y][x] = K;
}
for (let i = 10; i < 15; i++) for (const [dx, c] of [[-1, K], [1, K], [0, W]]) ic[i][i + dx] = c;
const scale = (p, k) => p.flatMap(r => Array(k).fill(r.flatMap(c => Array(k).fill(c))));
const imgs = [1, 2, 3, 4, 16].map(k => [16 * k, png(scale(ic, k))]);
const head = Buffer.alloc(6 + 16 * imgs.length); head.writeUInt16LE(1, 2); head.writeUInt16LE(imgs.length, 4);
let off = head.length;
imgs.forEach(([s, d], i) => {
  const o = 6 + 16 * i; head[o] = head[o + 1] = s % 256; head.writeUInt16LE(1, o + 4); head.writeUInt16LE(32, o + 6);
  head.writeUInt32LE(d.length, o + 8); head.writeUInt32LE(off, o + 12); off += d.length;
});
save('ikona.ico', Buffer.concat([head, ...imgs.map(i => i[1])]));
save('strona/ikona.png', imgs[4][1]);
// ikona macOS
const icns = [['ic07', 8], ['ic08', 16], ['ic09', 32]].map(([t, k]) => { const d = png(scale(ic, k)), h = Buffer.alloc(8); h.write(t); h.writeUInt32BE(d.length + 8, 4); return Buffer.concat([h, d]); });
const ih = Buffer.alloc(8); ih.write('icns'); ih.writeUInt32BE(8 + icns.reduce((s, b) => s + b.length, 0), 4);
save('unix/ikona.icns', Buffer.concat([ih, ...icns]));
