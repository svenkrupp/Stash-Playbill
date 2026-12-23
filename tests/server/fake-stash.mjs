// A tiny Stash: enough of its GraphQL for Playbill and for the older Stash plugin. State is changed by the test through /test.
import { createServer } from 'node:http';
import { deflateSync } from 'node:zlib';

const KEY = 'test-key';
let people = [], scenes = [], bad = [], asked = 0;

// a plain coloured png, so pictures can be told apart by size
function png(w, h, color) {
  const rgb = typeof color === 'function' ? null : color;
  const crcT = Array.from({ length: 256 }, (_, n) => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n >>> 0; });
  const crc = b => { let c = 0xffffffff; for (const x of b) c = crcT[(c ^ x) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
  const chunk = (t, d) => { const b = Buffer.concat([Buffer.from(t), d]), o = Buffer.alloc(b.length + 8); o.writeUInt32BE(d.length); b.copy(o, 4); o.writeUInt32BE(crc(b), b.length + 4); return o; };
  const head = Buffer.alloc(13); head.writeUInt32BE(w); head.writeUInt32BE(h, 4); head[8] = 8; head[9] = 2;
  const row = Buffer.concat([Buffer.from([0]), rgb ? Buffer.concat(Array(w).fill(Buffer.from(rgb))) : Buffer.concat(Array.from({ length: w }, (_, x) => Buffer.from(color(x))))]);
  return Buffer.concat([Buffer.from('89504e470d0a1a0a', 'hex'), chunk('IHDR', head), chunk('IDAT', deflateSync(Buffer.concat(Array(h).fill(row)))), chunk('IEND', Buffer.alloc(0))]);
}

// real studio logos are often svg
const svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 300 100"><rect width="300" height="100" rx="20" fill="#3355ff"/></svg>';

const inner = `<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 200 80"><image width="200" height="80" xlink:href="data:image/png;base64,${png(20, 8, [10, 10, 60]).toString('base64')}"/><image width="9" height="9" xlink:href="files/gone.png"></image></svg>`;
const camera = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><path d="M1 3h5v4H1z"/></svg>';
const sid = n => String([...n].reduce((a, c) => (a * 31 + c.charCodeAt(0)) % 9973, 7));
const person = (p, base) => ({ disambiguation: '', gender: null, birthdate: null, death_date: null, country: '', rating100: null, alias_list: [], details: '', updated_at: '2026-01-01T00:00:00Z', urls: [], tags: [], stash_ids: [], ...p, image_path: `${base}/performer/${p.id}/image?t=1${p.nopic ? '&default=true' : ''}` });

function out(s, base) {
  const img = p => p && base + p;
  return { code: '', details: '', director: '', date: null, rating100: null, organized: false, urls: [], stash_ids: [], tags: [], performers: [], studio: null, ...s,
    tags: (s.tags || []).map(t => ({ id: sid(t.name), ...t })),
    files: [{ path: s.path }], paths: { screenshot: img(`/scene/${s.id}/screenshot?t=1`) },
    studio: s.studio ? { id: sid(s.studio.name), ...s.studio, image_path: img(s.studio.nologo ? '/studio/3/image?t=1&default=true' : s.studio.inner ? '/studio/4/image?t=1' : '/studio/1/image?t=1'), parent_studio: s.studio.parent_studio ? { id: sid(s.studio.parent_studio.name), ...s.studio.parent_studio, image_path: img('/studio/2/image?t=1') } : null } : null,
    performers: (s.performers || []).map(p => ({ disambiguation: '', gender: null, ...p, image_path: img(`/performer/${p.id}/image?t=1${p.nopic ? '&default=true' : ''}`) })) };
}

createServer(async (req, res) => {
  const u = new URL(req.url, 'http://' + req.headers.host), base = 'http://' + req.headers.host;
  let body = ''; for await (const c of req) body += c;
  const json = (o, code = 200) => { res.writeHead(code, { 'content-type': 'application/json' }); res.end(JSON.stringify(o)); };
  if (u.pathname === '/test') {
    if (req.method === 'POST') { const p = JSON.parse(body); if (p.person) { people = people.filter(x => x.id !== p.person.id).concat(p.person); return json({}); } const i = scenes.findIndex(s => s.id === p.id); if (i < 0) scenes.push(p); else scenes[i] = { ...scenes[i], ...p }; }
    return json({ bad, asked, scenes: scenes.length });
  }
  if (req.headers.apikey !== KEY) return json({ message: 'no' }, 401);
  if (/\/(scene|studio|performer)\//.test(u.pathname)) {
    if (u.pathname.startsWith('/studio') && u.searchParams.get('default')) { res.writeHead(200, { 'content-type': 'image/svg+xml' }); return res.end(camera); }
    res.writeHead(200, { 'content-type': /^\/studio\/[24]\//.test(u.pathname) ? 'image/svg+xml' : 'image/png' });
    return res.end(u.pathname.startsWith('/scene') ? png(320, 180, x => x % 80 < 40 ? [230, 120, 60] : [40, 80 + 15 * (u.pathname.split('/')[2] % 9), 160]) : u.pathname.startsWith('/studio/4') ? inner : u.pathname.startsWith('/studio/2') ? svg : u.pathname.startsWith('/studio') ? png(200, 60, [200, 60, 60]) : png(100, 150, [60, 160, 90]));
  }
  if (u.pathname !== '/graphql') return json({}, 404);
  asked++;
  const q = req.method === 'POST' ? JSON.parse(body) : { query: u.searchParams.get('query') };
  const text = q.query, v = q.variables || {};
  if (/mutation/.test(text)) { bad.push(text); return json({ errors: [{ message: 'no writing' }] }); }
  const data = {};
  if (/version\{version\}/.test(text)) data.version = { version: 'v0.32.0' };
  let m;
  if (/findScene\(/.test(text)) { const id = v.id || (m = text.match(/findScene\(id:"?(\d+)/)) && m[1]; const s = scenes.find(s => s.id === id); data.findScene = s ? out(s, base) : null; }
  if (/findScenes\(/.test(text)) {
    let list = [...scenes], f = v.s || {};
    const path = f.path?.value ?? ((m = text.match(/path:\{value:"((?:[^"\\]|\\.)*)"/)) ? JSON.parse('"' + m[1].replace(/\\u0027/g, "'") + '"') : null);
    if (path !== null && path !== undefined) list = list.filter(s => s.path === path);
    if (f.updated_at) list = list.filter(s => s.updated_at > f.updated_at.value);
    if (/sort:"updated_at"/.test(text)) list.sort((a, b) => b.updated_at.localeCompare(a.updated_at));
    const per = /per_page:0/.test(text) ? 0 : /per_page:1[,}]/.test(text) ? 1 : v.f?.per_page ?? 25, page = v.f?.page ?? 1;
    data.findScenes = { count: list.length, scenes: list.slice((page - 1) * per, page * per).map(s => out(s, base)) };
  }
  // what the pickers and the own rules ask
  const studiosOf = s => s.studio ? [sid(s.studio.name), ...(s.studio.parent_studio ? [sid(s.studio.parent_studio.name)] : [])] : [];
  const has = (c, ids) => !c ? true : c.modifier === 'EXCLUDES' ? !c.value.some(x => ids.includes(x)) : (c.modifier === 'INCLUDES_ALL' ? c.value.every(x => ids.includes(x)) : c.value.some(x => ids.includes(x))) && !(c.excludes || []).some(x => ids.includes(x));
  if (v.s && data.findScenes && (v.s.studios || v.s.tags || v.s.performers)) {
    const l = scenes.filter(s => has(v.s.studios, studiosOf(s)) && has(v.s.tags, (s.tags || []).map(t => sid(t.name))) && has(v.s.performers, (s.performers || []).map(p => p.id)));
    data.findScenes = { count: l.length, scenes: l.slice(0, 5).map(s => out(s, base)) };
  }
  if (v.f?.q !== undefined) {
    const add = (m, id, o) => { const x = m.get(id) || { id, scene_count: 0, ...o }; x.scene_count++; m.set(id, x); }, st = new Map(), tg = new Map(), pf = new Map();
    for (const s of scenes) { if (s.studio) { const p = s.studio.parent_studio; add(st, sid(s.studio.name), { name: s.studio.name, parent_studio: p ? { name: p.name } : null, child_studios: [] }); if (p) add(st, sid(p.name), { name: p.name, parent_studio: null, child_studios: [{ id: '1' }] }); } (s.tags || []).forEach(t => add(tg, sid(t.name), { name: t.name })); (s.performers || []).forEach(p => add(pf, p.id, { name: p.name, disambiguation: '' })); }
    const pick = m => [...m.values()].filter(x => x.name.toLowerCase().includes(v.f.q.toLowerCase())).sort((a, b) => b.scene_count - a.scene_count);
    return json({ data: /findStudios/.test(text) ? { findStudios: { studios: pick(st) } } : /findTags/.test(text) ? { findTags: { tags: pick(tg) } } : { findPerformers: { performers: pick(pf) } } });
  }
  if (/findPerformer\(/.test(text)) { const p = people.find(p => p.id === (v.id || (text.match(/findPerformer\(id:"?(\d+)/) || [])[1])); data.findPerformer = p ? person(p, base) : null; }
  if (/findPerformers\(/.test(text)) { const f = v.p?.updated_at?.value; const l = people.map(p => person(p, base)).filter(p => (!v.ids || v.ids.includes(p.id)) && (!f || p.updated_at > f)); data.findPerformers = { count: l.length, performers: l }; }
  if (/findStudio\(/.test(text)) data.findStudio = null;
  if (/findStudios\(/.test(text)) data.findStudios = { studios: [] };
  json({ data });
}).listen(9999, '0.0.0.0', () => console.log('fake stash on 9999'));
