// The whole thing on a real Jellyfin: both plugins, a fake Stash, and the situations Playbill is made for.
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';

const JF = process.env.JF || 'http://127.0.0.1:8096', STASH = 'http://127.0.0.1:9999', MEDIA = process.env.MEDIA;
const ID = '6f0b1f3e-6c0a-4a53-9b0e-3f6f5b2f7c41';
const sleep = ms => new Promise(r => setTimeout(r, ms));
let token = '', failed = 0, ran = 0;
const ok = (what, got, want = true) => { ran++; const a = JSON.stringify(got), b = JSON.stringify(want); if (a === b) console.log('ok   ' + what); else { failed++; console.log(`FAIL ${what}\n     got  ${a}\n     want ${b}`); } };

async function jf(method, path, body) {
  const r = await fetch(JF + path, { method, headers: { Authorization: `MediaBrowser Client="test", Device="ci", DeviceId="ci", Version="1"${token && `, Token="${token}"`}`, ...(body !== undefined && { 'content-type': 'application/json' }) }, body: body === undefined ? undefined : JSON.stringify(body) });
  const t = await r.text();
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${t.slice(0, 300)}`);
  try { return JSON.parse(t); } catch { return t; }
}
const stash = s => fetch(STASH + '/test', { method: 'POST', body: JSON.stringify({ updated_at: new Date().toISOString().slice(0, 19) + 'Z', ...s }) });
async function until(what, fn, seconds = 150) { for (let i = 0; i < seconds; i++) { const v = await fn().catch(() => null); if (v) { ok(what, true); return v; } await sleep(1000); } ok(what, 'not within ' + seconds + ' s'); return null; }
const file = name => { const p = `${MEDIA}/${name}`; mkdirSync(p.slice(0, p.lastIndexOf('/')), { recursive: true }); execFileSync('ffmpeg', ['-v', 'error', '-y', '-f', 'lavfi', '-i', 'color=c=gray:s=320x180:d=2', '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-metadata', 'genre=Adult', p]); };

const anna = { id: '1', name: 'Anna Ax', gender: 'FEMALE' }, bob = { id: '2', name: 'Bob Bee', gender: 'MALE' }, kim = { id: '3', name: 'Kim Kay', nopic: true };
const net = { name: 'Site One', parent_studio: { name: 'Big Network' } };
file('Other/Site One/first.mp4'); file('Other/Site One/second.mp4'); file('Other/Site One/third.mp4'); file('Movies/Real Movie (1999)/Real Movie (1999).mp4');
await stash({ id: '7', path: '/media/Other/Site One/first.mp4', title: 'First Scene', details: 'About the first.', director: 'Dan Director', date: '2020-05-06', rating100: 80, organized: true, studio: net, tags: [{ name: 'HD' }, { name: 'Outdoor' }], performers: [anna, bob, kim], updated_at: '2026-01-01T00:00:00Z' });
await stash({ id: '8', path: '/media/Other/Site One/second.mp4', title: '', updated_at: '2026-01-01T00:00:00Z' });

// Jellyfin's first start
await until('Jellyfin is up', async () => (await fetch(JF + '/System/Info/Public')).ok, 120);
await sleep(3000);
await until('setup', async () => { await jf('POST', '/Startup/Configuration', { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' }); await jf('GET', '/Startup/User'); return true; }, 60);
await jf('POST', '/Startup/User', { Name: 'admin', Password: 'ci-only' });
await jf('POST', '/Startup/Complete');
const login = await jf('POST', '/Users/AuthenticateByName', { Username: 'admin', Pw: 'ci-only' });
token = login.AccessToken; const user = login.User.Id;
const plugins = await jf('GET', '/Plugins');
ok('both plugins run', plugins.filter(p => /Stash/.test(p.Name)).map(p => p.Name + ' ' + p.Status).sort(), ['Stash (Extended) Active', 'Stash Playbill Active']);
const start = await jf('GET', `/Plugins/${ID}/Configuration`);
ok('settings taken over from the older plugin', [start.StashUrl, start.StashApiKey, start.TagStyle, start.Enabled], ['http://127.0.0.1:9999', 'test-key', 'Tags', false]);

const old = 'Stash (Extended)';
const options = f => ({ LibraryOptions: { Enabled: true, EnableRealtimeMonitor: false, EnableInternetProviders: true, MetadataSavers: [], TypeOptions: [{ Type: 'Movie', MetadataFetchers: f, MetadataFetcherOrder: f, ImageFetchers: f, ImageFetcherOrder: f, ImageOptions: [] }] } });
await jf('POST', '/Library/VirtualFolders?name=Movies&collectionType=movies&paths=%2Fmedia%2FMovies&refreshLibrary=false', options([]));
await jf('POST', '/Library/VirtualFolders?name=Scenes&collectionType=movies&paths=%2Fmedia%2FOther&refreshLibrary=false', options([old]));
const items = async () => Object.fromEntries((await jf('GET', `/Users/${user}/Items?Recursive=true&IncludeItemTypes=Movie,Video&Fields=Path,Overview,Studios,Tags,Genres,People,ProviderIds,OriginalTitle,PremiereDate`)).Items.map(i => [i.Path.split('/').pop().split('.')[0], i]));
const full = async i => jf('GET', `/Users/${user}/Items/${i.Id}`);
const get = async name => { const i = (await items())[name]; return i && full(i); };
const people = i => (i.People || []).map(p => p.Type + ':' + p.Name).sort();
const studios = i => (i.Studios || []).map(s => s.Name).sort();
const idle = () => until('idle', async () => { const x = await jf('GET', '/StashPlaybill/Status'); return !x.busy && !x.asked; }, 120);
const scan = async () => { await jf('POST', '/Library/Refresh'); await sleep(2000); await until('scan done', async () => (await jf('GET', '/ScheduledTasks')).find(t => t.Key === 'RefreshLibrary').State === 'Idle', 180); };
await scan();
await until('all four files are in', async () => Object.keys(await items()).length === 4);
await sleep(3000);
let first = await get('first');
ok('the older plugin lets the man and the director through', people(first), ['Actor:Anna Ax', 'Actor:Bob Bee', 'Actor:Dan Director', 'Actor:Kim Kay']);
ok('the file has a genre', first.Genres, ['Adult']);
const movieBefore = JSON.stringify(await get('Real Movie (1999)'));
const before = JSON.stringify(first);

// Preview
ok('test button', await jf('POST', '/StashPlaybill/Test', { Url: 'http://127.0.0.1:9999/', Key: 'test-key' }), { ok: true, text: 'Connected to Stash v0.32.0, 2 scenes.' });
ok('test button, wrong key', (await jf('POST', '/StashPlaybill/Test', { Url: 'http://127.0.0.1:9999', Key: 'x' })).ok, false);
await jf('POST', '/StashPlaybill/Preview'); await sleep(1500); await idle();
let s = await jf('GET', '/StashPlaybill/Status');
console.log(JSON.stringify(s.preview, null, 1));
ok('preview counts', [s.preview.libraries, s.preview.titles, s.preview.changed, s.preview.notInStash, s.preview.notReady], [['Scenes'], 3, 1, 1, 1]);
ok('preview says who is left out', Object.keys(s.preview.leftOut).sort(), ['Bob Bee (male)', 'Dan Director (director)']);
ok('preview says who has no gender', Object.keys(s.preview.noGender), ['Kim Kay']);
ok('preview changed nothing', JSON.stringify(await get('first')), before);

// on
await jf('POST', `/Plugins/${ID}/Configuration`, { ...start, Enabled: true, EveryMinutes: 1 });
await until('first full check by itself', async () => (await jf('GET', '/StashPlaybill/Status')).full, 60);
first = await get('first');
ok('man and director are gone', people(first), ['Actor:Anna Ax', 'Actor:Kim Kay']);
ok('the genre from the file stays', first.Genres, ['Adult']);
ok('network and studio', studios(first), ['Big Network', 'Site One']);
ok('performer photo is there', !!(first.People.find(p => p.Name === 'Anna Ax').PrimaryImageTag));
const still = await get('second');
ok('a half-filled scene is left alone', [still.Name, studios(still)], ['second', []]);

// Stash gets filled in after Jellyfin scanned: the reason this exists
await stash({ id: '8', title: 'Second Scene', details: 'Came later.', date: '2021-02-03', studio: { name: 'Site One' }, performers: [anna, bob], tags: [{ name: 'Late' }] });
await stash({ id: '9', path: '/media/Other/Site One/third.mp4', title: 'Third Scene', studio: { name: 'Site Two' }, performers: [kim] });
const second = await until('late info arrives', async () => { const i = await get('second'); return i.Name === 'Second Scene' && i; });
ok('with everything', second && [second.Overview, second.PremiereDate?.slice(0, 10), second.ProductionYear, studios(second), people(second), second.Tags, second.OfficialRating], ['Came later.', '2021-02-03', 2021, ['Site One'], ['Actor:Anna Ax'], ['Late'], 'XXX']);
await sleep(2000);
const second2 = await get('second');
ok('and its pictures', [second2.BackdropImageTags.length, !!second2.ImageTags.Logo], [1, true]);
const third = await until('a scene that did not exist yet arrives too', async () => { const i = await get('third'); return i.Name === 'Third Scene' && i; });
ok('third studio', third && studios(third), ['Site Two']);

// the older plugin puts the man back when Jellyfin fetches everything again
await jf('POST', `/Items/${first.Id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=Default&replaceAllMetadata=true&replaceAllImages=false`);
await until('he is back for a moment', async () => people(await get('first')).includes('Actor:Bob Bee'), 40);
await until('and gone again', async () => !people(await get('first')).some(p => /Bob|Dan/.test(p)));

// a locked field stays
first = await get('first');
await jf('POST', `/Items/${first.Id}`, { ...first, Name: 'My own title', LockedFields: ['Name'] });
await stash({ id: '7', title: 'Other title', details: 'New text.' });
await until('the rest follows', async () => (await get('first')).Overview === 'New text.');
ok('a locked title stays', (await get('first')).Name, 'My own title');

// a new file that Stash knows already
file('Other/Site One/fourth.mp4');
await stash({ id: '10', path: '/media/Other/Site One/fourth.mp4', title: 'Fourth Scene', studio: net, performers: [bob, anna] });
await scan();
await until('a new file ends up right', async () => { const i = await get('fourth'); return i?.Name === 'Fourth Scene' && people(i).join() === 'Actor:Anna Ax'; });

// collections: one is there already with a movie of his own in it
const all = await items();
await jf('POST', `/Collections?Name=Site%20One&Ids=${all['Real Movie (1999)'].Id}`);
const sets = async () => Object.fromEntries((await jf('GET', `/Users/${user}/Items?Recursive=true&IncludeItemTypes=BoxSet`)).Items.map(b => [b.Name, b]));
const inside = async b => (await jf('GET', `/Users/${user}/Items?ParentId=${b.Id}&Fields=Path`)).Items.map(i => i.Path.split('/').pop().split('.')[0]).sort();
const conf = await jf('GET', `/Plugins/${ID}/Configuration`);
ok('collections are off by themselves', [conf.MakeCollections, conf.MorePictures, conf.StudioMin, conf.PerformerMin], [false, false, 50, 10]);
const mins = { StudioMin: 2, NetworkMin: 2, PerformerMin: 3 };
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf, ...mins });
// right after saving, like the page does with unsaved changes: the preview waits for the check that saving starts
await sleep(20);
ok('preview is taken while busy', (await jf('POST', '/StashPlaybill/Preview')).ok, true);
ok('but not twice', (await jf('POST', '/StashPlaybill/Preview')).ok, false);
await sleep(500); await idle();
s = await jf('GET', '/StashPlaybill/Status');
const plan = s.preview.collections.map(c => [c.name, c.kind, c.titles, c.new, c.added, c.others]).sort();
ok('preview lists the collections', plan, [['Anna Ax', 'performer', 3, true, 3, 0], ['Big Network', 'network', 2, true, 2, 0], ['Site One', 'studio', 3, false, 3, 1]]);
ok('preview counts pictures', s.preview.filled['studio logos'] >= 2 && s.preview.filled['performer backdrops'] === 2, true);
ok('preview made none', Object.keys(await sets()), ['Site One']);
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf, ...mins, MakeCollections: true, MorePictures: true });
await until('collections and pictures run by themselves', async () => { const x = await jf('GET', '/StashPlaybill/Status'); return x.collections && x.pictures && !x.busy; }, 90);
s = await jf('GET', '/StashPlaybill/Status');
console.log(JSON.stringify([s.collections.collections, s.pictures.filled, s.collections.failed, s.pictures.failed]));
let b = await sets();
ok('three collections, none double', Object.keys(b).sort(), ['Anna Ax', 'Big Network', 'Site One']);
ok('his own movie stays in', await inside(b['Site One']), ['Real Movie (1999)', 'first', 'fourth', 'second']);
ok('the network has its titles', await inside(b['Big Network']), ['first', 'fourth']);
ok('no man has a collection', !b['Bob Bee'], true);
await sleep(4000); b = await sets();
ok('all have a poster or backdrop', Object.values(b).map(x => x.BackdropImageTags.length), [1, 1, 1]);
const pic = async (id, type) => { const r = await fetch(`${JF}/Items/${id}/Images/${type}`); if (!r.ok) return false; const d = Buffer.from(await r.arrayBuffer()); mkdirSync('shots', { recursive: true }); writeFileSync(`shots/card-${id.slice(0, 6)}.jpg`, d); return d.length > 500; };
const st = Object.fromEntries((await jf('GET', `/Studios?userId=${user}`)).Items.map(x => [x.Name, x]));
ok('studio cards, from a png and an svg', [await pic(st['Site One'].Id, 'Thumb'), await pic(st['Big Network'].Id, 'Thumb')], [true, true]);
ok('performer backdrop', (await full(first.People.find(p => p.Name === 'Anna Ax'))).BackdropImageTags.length, 1);
ok('nothing failed', [s.collections.failed, s.pictures.failed], [0, 0]);
await jf('POST', `/Items/${b['Big Network'].Id}`, { ...(await full(b['Big Network'])), Name: 'My Network' });
// a title that changes studio leaves the one made here, not the one that was there
await stash({ id: '7', studio: { name: 'Site Two' } });
await until('the studio follows', async () => studios(await get('first')).join() === 'Site Two');
await jf('POST', '/StashPlaybill/Run'); await sleep(2000); await idle(); await sleep(2000); await idle(); await sleep(2000); await idle();
b = await sets();
ok('taken out of our own collection', await inside(b['My Network']), ['fourth']);
ok('a renamed one is not made again, and Site Two has two now', Object.keys(b).sort(), ['Anna Ax', 'My Network', 'Site One', 'Site Two']);
ok('left in the older one', (await inside(b['Site One'])).includes('first'), true);

// nothing left to do, nothing touched that isn't ours
await jf('POST', '/StashPlaybill/Run'); await sleep(1500); await idle();
s = await jf('GET', '/StashPlaybill/Status');
ok('a second full check changes nothing', [s.full.changed, s.full.failed, s.full.same], [0, 0, 4]);
const clean = x => { const o = JSON.parse(x); delete o.UserData; delete o.Etag; delete o.DateLastMediaAdded; delete o.ParentLogoItemId; return o; };
ok('the movie library was never touched', clean(JSON.stringify(await get('Real Movie (1999)'))), clean(movieBefore));
const t = await (await fetch(STASH + '/test')).json();
ok('nothing was written to Stash', t.bad, []);
const code = await fetch(JF + '/StashPlaybill/Status').then(r => r.status);
ok('no login, no answer', code, 401);
console.log(`\n${ran - failed} of ${ran} ok, Stash was asked ${t.asked} times`);
process.exit(failed ? 1 : 0);
