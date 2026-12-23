// The whole thing on a real Jellyfin: both plugins, a fake Stash, and the situations Playbill is made for.
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';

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

const human = p => fetch(STASH + '/test', { method: 'POST', body: JSON.stringify({ person: p }) });
await human({ ...anna, birthdate: '1990-02-03', country: 'CZ', alias_list: ['Ann', 'Annie'], tags: [{ name: 'Tall' }], urls: ['https://a.example/anna'], stash_ids: [{ endpoint: 'https://stashdb.org/graphql', stash_id: 'abc' }] });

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
const annaPage = async () => full((await get('first')).People.find(p => p.Name === 'Anna Ax'));
let page = await annaPage();
ok('her page is filled', [page.PremiereDate?.slice(0, 10), page.ProductionLocations, page.OriginalTitle, page.Tags], ['1990-02-03', ['Czechia'], 'Ann, Annie', ['Tall']]);
const link = (i, n) => (i.ExternalUrls || []).find(x => x.Name === n)?.Url;
ok('her links', [link(page, 'Stash'), link(page, 'StashDB'), link(page, 'Website')], ['http://127.0.0.1:9999/performers/1', 'https://stashdb.org/performers/abc', 'https://a.example/anna']);
ok('a link to the scene', link(first, 'Stash'), 'http://127.0.0.1:9999/scenes/7');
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

await human({ ...anna, birthdate: '1991-02-03', country: 'CZ', alias_list: ['Ann'], updated_at: new Date().toISOString().slice(0, 19) + 'Z' });
await until('a change on a performer arrives', async () => { const p = await annaPage(); return p.PremiereDate?.startsWith('1991-02-03') && p.OriginalTitle === 'Ann'; });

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
// Jellyfin refreshes a new collection by itself; look before and after that, so it's clear who loses what
const mineNow = await inside((await sets())['Site One']).catch(() => []);
await sleep(8000);
const mineLater = await inside((await sets())['Site One']);
if (!mineLater.length) { console.log('note: Jellyfin itself lost the movie from the new collection', mineNow, mineLater); await jf('POST', `/Collections/${(await sets())['Site One'].Id}/Items?Ids=${all['Real Movie (1999)'].Id}`); await sleep(5000); }
ok('his collection holds his movie', await inside((await sets())['Site One']), ['Real Movie (1999)']);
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
ok('collections have the logo, a performer has none', Object.entries(b).map(([n, x]) => [n, !!x.ImageTags.Logo]).sort(), [['Anna Ax', false], ['Big Network', true], ['Site One', true]]);
ok('a collection links to Stash', /\/studios\/\d+$/.test(link(await full(b['Site One']), 'Stash')), true);
const xml = execFileSync('docker', ['exec', 'jf', 'sh', '-c', 'cat "$(find /config -path "*Site One*collection.xml")"']).toString();
ok('Jellyfin can write the collection file', [/<\/Item>\s*$/.test(xml), (xml.match(/<CollectionItem>/g) || []).length], [true, 4]);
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

// a studio without a logo gets its name, and the camera icon an older plugin saved as a logo goes
await stash({ id: '9', studio: { name: 'No Logo Films', nologo: true } });
await until('the studio without a logo is in', async () => studios(await get('third')).join() === 'No Logo Films');
const camera = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><path d="M1 3h5v4H1z"/></svg>';
const up = async (id, type, mime, data) => { const r = await fetch(`${JF}/Items/${id}/Images/${type}`, { method: 'POST', headers: { Authorization: `MediaBrowser Client="test", Device="ci", DeviceId="ci", Version="1", Token="${token}"`, 'content-type': mime }, body: Buffer.from(data).toString('base64') }); if (!r.ok) throw new Error('upload ' + r.status); };
const thirdId = (await get('third')).Id;
await jf('DELETE', `/Items/${thirdId}/Images/Logo`).catch(() => {});
await up(thirdId, 'Logo', 'image/svg+xml', camera);
ok('camera icon is there', !!(await get('third')).ImageTags.Logo, true);
const siteCard = st['Site One'].Id, before2 = (await full({ Id: siteCard })).ImageTags.Thumb;
await jf('POST', '/StashPlaybill/Redraw'); await sleep(1000); await idle(); await sleep(1000);
ok('camera icon is gone', !!(await get('third')).ImageTags.Logo, false);
const st2 = Object.fromEntries((await jf('GET', `/Studios?userId=${user}`)).Items.map(x => [x.Name, x]));
ok('no card failed', (await jf('GET', '/StashPlaybill/Status')).pictures.failed, 0);
ok('the name is the card', await pic(st2['No Logo Films'].Id, 'Thumb'), true);
ok('redraw makes them again', (await full({ Id: siteCard })).ImageTags.Thumb !== before2, true);

await stash({ id: '9', studio: { name: 'Inner Picture', inner: true } });
await until('a studio with a picture inside its logo', async () => studios(await get('third')).join() === 'Inner Picture');
await jf('POST', '/StashPlaybill/Redraw'); await sleep(1000); await idle(); await sleep(1000);
const st3 = Object.fromEntries((await jf('GET', `/Studios?userId=${user}`)).Items.map(x => [x.Name, x]));
ok('its card works', [await pic(st3['Inner Picture'].Id, 'Thumb'), await pic(st3['Site One'].Id, 'Thumb'), (await jf('GET', '/StashPlaybill/Status')).pictures.failed], [true, true, 0]);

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
// own collections
const find = async (kind, q) => (await jf('GET', `/StashPlaybill/Names?kind=${kind}&q=${encodeURIComponent(q)}`)).names;
const [siteTwo] = await find('studio', 'site two'), [bigNet] = await find('studio', 'big net'), [late] = await find('tag', 'late'), [ann] = await find('performer', 'anna');
ok('pickers find them', [siteTwo?.name, bigNet?.note, late?.name, ann?.name], ['Site Two', 'network', 'Late', 'Anna Ax']);
const pick = x => ({ Id: x.id, Name: x.name });
const mix = { Id: 'r1', Name: 'Late Anna', Studios: [], Tags: [pick(late)], AllTags: false, Performers: [pick(ann)], AllPerformers: false, NotTags: [] };
const one = { Id: 'r2', Name: 'Just the network', Studios: [pick(bigNet)], Tags: [], AllTags: false, Performers: [], AllPerformers: false, NotTags: [] };
ok('counting before saving', await jf('POST', '/StashPlaybill/Try', mix), { ok: true, count: 1, titles: ['Second Scene'] });
const conf2 = await jf('GET', `/Plugins/${ID}/Configuration`);
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf2, NetworkMin: 50, OwnCollections: [mix, one] });
await until('they get made', async () => { const x = await sets(); return x['Late Anna'] && x['Just the network']; }, 60);
await sleep(1000); await idle(); b = await sets();
ok('with what fits', [await inside(b['Late Anna']), await inside(b['Just the network'])], [['second'], ['fourth']]);
await until('one studio alone gets its logo, a mix none', async () => { const x = await sets(); return !!x['Just the network'].ImageTags.Logo && !x['Late Anna'].ImageTags.Logo && x['Late Anna'].BackdropImageTags.length === 1; }, 60);
const kept = (await jf('GET', `/Plugins/${ID}/Configuration`)).OwnCollections;
ok('rules are kept', kept.map(r => [r.Name, r.Tags.map(t => t.Name), r.Performers.map(t => t.Name), r.Studios.map(t => t.Name)]), [['Late Anna', ['Late'], ['Anna Ax'], []], ['Just the network', [], [], ['Big Network']]]);
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf2, NetworkMin: 50, OwnCollections: [{ ...mix, Name: 'Anna, late' }] });
await until('a rule with another name renames its collection', async () => { const x = await sets(); return x['Anna, late']?.Id === b['Late Anna'].Id && !x['Late Anna']; }, 60);
ok('one whose rule is gone stays', !!(await sets())['Just the network'], true);
const ar = await jf('GET', '/StashPlaybill/AutoRules');
ok('rules from Auto Collections', ar.rules.map(r => [r.name, r.tags.map(t => t.name), r.studios.map(t => t.name)]), [['Late ones', ['Late'], []], ['Two outside', ['Outdoor'], ['Site Two']]]);

// pictures from before 0.6: nothing is known about them after the restart
const stateFile = execFileSync('docker', ['exec', 'jf', 'sh', '-c', 'find /config -path "*stash-playbill/state.json"']).toString().trim();
const old6 = JSON.parse(execFileSync('docker', ['exec', 'jf', 'cat', stateFile]).toString());
ok('pictures it saved are remembered', Object.keys(old6.Shown).length >= 4, true);
delete old6.Shown;
execFileSync('docker', ['exec', '-i', 'jf', 'sh', '-c', `cat > ${stateFile}`], { input: JSON.stringify(old6) });

// the older plugin goes
execFileSync('docker', ['exec', 'jf', 'sh', '-c', 'rm -rf "/config/plugins/Stash (Extended)_1.3.0.0"']);
execFileSync('docker', ['restart', 'jf']);
await sleep(5000);
await until('Jellyfin is back', async () => (await fetch(JF + '/System/Info/Public')).ok && (await jf('GET', '/StashPlaybill/Status')).version, 120);
ok('only ours is left', (await jf('GET', '/Plugins')).filter(p => /Stash/.test(p.Name)).map(p => p.Name), ['Stash Playbill']);
ok('and it knows', (await jf('GET', '/StashPlaybill/Status')).olderPlugin, false);
await sleep(35000); await idle();
file('Other/Site One/fifth.mp4');
await stash({ id: '11', path: '/media/Other/Site One/fifth.mp4', title: 'Fifth Scene', studio: net, performers: [bob, kim] });
await scan();
await until('a new file without the older plugin', async () => { const i = await get('fifth'); return i?.Name === 'Fifth Scene' && people(i).join() === 'Actor:Kim Kay' && i.BackdropImageTags.length === 1; });
ok('links stay', link(await get('second'), 'Stash'), 'http://127.0.0.1:9999/scenes/8');
ok('pages stay', (await annaPage()).PremiereDate?.slice(0, 10), '1991-02-03');

// changing pictures
const color = c => execFileSync('ffmpeg', ['-v', 'error', '-f', 'lavfi', '-i', `color=c=${c}:s=200x300:d=1`, '-frames:v', '1', '-f', 'mjpeg', '-']);
const bytes = async (id, type) => { const r = await fetch(`${JF}/Items/${id}/Images/${type}`); return r.ok ? createHash('sha256').update(Buffer.from(await r.arrayBuffer())).digest('hex').slice(0, 10) : ''; };
const shown = async name => { const x = (await sets())[name]; return { poster: x.ImageTags.Primary ? await bytes(x.Id, 'Primary') : '', back: await Promise.all(x.BackdropImageTags.map((_, i) => bytes(x.Id, 'Backdrop/' + i))) }; };
const now6 = await items();
for (const [n, c] of [['first', 'red'], ['second', 'green'], ['fourth', 'blue']]) await up(now6[n].Id, 'Primary', 'image/jpeg', color(c));
b = await sets();
await jf('DELETE', `/Items/${b['Site One'].Id}/Images/Backdrop/0`);
await up(b['Site One'].Id, 'Backdrop', 'image/jpeg', color('white')); await up(b['Site One'].Id, 'Primary', 'image/jpeg', color('black'));
await jf('DELETE', `/Items/${b['Anna Ax'].Id}/Images/Primary`);
const hisBefore = await shown('Site One'), annaBefore = await shown('Anna Ax');
ok('one backdrop each, his own pictures are in', [hisBefore.back.length, annaBefore.back.length, !!hisBefore.poster], [1, 1, true]);
const conf6 = await jf('GET', `/Plugins/${ID}/Configuration`);
ok('changing pictures is off by itself', [conf6.RotatePictures, conf6.StudioBackdrops, conf6.StudioDays], [false, 3, 7]);
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf6, RotatePictures: true, PerformerBackdrops: 2, StudioBackdrops: 2 });
await until('more backdrops', async () => (await shown('Anna Ax')).back.length === 2 && (await shown('Site One')).back.length === 2, 90);
await idle();
const anna1 = await shown('Anna Ax'), his1 = await shown('Site One');
ok('the first one is still there, and an empty poster is filled', [anna1.back[0], new Set(anna1.back).size, !!anna1.poster], [annaBefore.back[0], 2, true]);
ok('his own stay first', [his1.back[0], his1.poster], [hisBefore.back[0], hisBefore.poster]);
const kept6 = async () => JSON.stringify(JSON.parse(execFileSync('docker', ['exec', 'jf', 'cat', stateFile]).toString()).Shown[(await sets())['Anna Ax'].Id.replace(/^(.{8})(.{4})(.{4})(.{4})/, '$1-$2-$3-$4-')]);
console.log('remembered', await kept6());
ok('change now', (await jf('POST', '/StashPlaybill/Rotate')).ok, true);
await sleep(1000); await idle();
const anna2 = await shown('Anna Ax'), his2 = await shown('Site One');
console.log('remembered', await kept6());
console.log(JSON.stringify({ annaBefore, anna1, anna2, his1, his2, filled: (await jf('GET', '/StashPlaybill/Status')).pictures.filled }));
ok('one from before 0.6 is known as ours and goes, still two', [anna2.back.includes(anna1.back[0]), new Set(anna2.back).size], [false, 2]);
ok('another poster', !!anna2.poster && anna2.poster !== anna1.poster, true);
ok('his own are untouched', [his2.back[0], his2.poster, his2.back.length], [hisBefore.back[0], hisBefore.poster, 2]);
ok('ours next to it changed', his2.back[1] !== his1.back[1], true);
await jf('POST', '/StashPlaybill/Run'); await sleep(1500); await idle();
ok('nothing changes before its day', await shown('Anna Ax'), anna2);
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf6, RotatePictures: true, PerformerBackdrops: 1, StudioBackdrops: 1 });
await until('fewer: only ours go', async () => { const x = await shown('Site One'); return (await shown('Anna Ax')).back.length === 1 && x.back.length === 1 && x.back[0] === hisBefore.back[0]; }, 90);
ok('no picture failed', (await jf('GET', '/StashPlaybill/Status')).pictures.failed, 0);

// picking a picture under Edit images
const offered = async (id, type) => { const r = await jf('GET', `/Items/${id}/RemoteImages?type=${type}`); return { mine: r.Images.filter(i => i.ProviderName === 'Stash Playbill'), listed: r.Providers.includes('Stash Playbill') }; };
const choose = (id, type, url) => jf('POST', `/Items/${id}/RemoteImages/Download?type=${type}&imageUrl=${encodeURIComponent(url)}`);
b = await sets();
const annaSet = b['Anna Ax'].Id, conf7 = await jf('GET', `/Plugins/${ID}/Configuration`);
ok('picking is off by itself', [conf7.PickPictures, await offered(annaSet, 'Primary')], [false, { mine: [], listed: false }]);
await jf('POST', `/Plugins/${ID}/Configuration`, { ...conf7, PickPictures: true });
await sleep(1500); await idle();
const posters = await offered(annaSet, 'Primary'), backs = await offered(annaSet, 'Backdrop');
ok('a collection offers what its titles have', [posters.listed, posters.mine.length >= 3, backs.mine.length >= 3], [true, true, true]);
ok('nothing about Stash is in the address', [...posters.mine, ...backs.mine].every(i => /^\/StashPlaybill\/Picture\/[\w.-]+$/.test(i.Url)), true);
const look = async u => { const r = await fetch(JF + u); return [r.status, (r.headers.get('content-type') || '').split(';')[0]]; };
ok('the page can show it', await look(posters.mine[0].Url), [200, 'image/jpeg']);
const chop = u => u.replace(/Picture\/(.)/, (_, c) => 'Picture/' + (c === 'A' ? 'B' : 'A'));
ok('a made-up address gives nothing', (await look(chop(posters.mine[0].Url)))[0], 404);
const wasPoster = (await shown('Anna Ax')).poster;
await choose(annaSet, 'Primary', posters.mine.at(-1).Url);
const picked = (await shown('Anna Ax')).poster;
ok('the picked poster is on it', !!picked && picked !== wasPoster, true);
await jf('POST', '/StashPlaybill/Rotate'); await sleep(1000); await idle();
ok('and it stays when pictures change', (await shown('Anna Ax')).poster, picked);
ok('picking a made-up one is refused', await choose(annaSet, 'Primary', chop(posters.mine[0].Url)).then(() => 'taken', e => /: 404/.test(e.message)), true);
// the older plugin left her Stash's silhouette as a photo
const kimId = (await get('first')).People.find(p => p.Name === 'Kim Kay').Id;
await jf('DELETE', `/Items/${kimId}/Images/Primary`).catch(() => {});
const firstNow = await get('first'), annaNow = firstNow.People.find(p => p.Name === 'Anna Ax'), kimNow = firstNow.People.find(p => p.Name === 'Kim Kay');
ok('a performer: the photo and posters of the titles', [(await offered(annaNow.Id, 'Primary')).mine.length >= 3, (await offered(annaNow.Id, 'Backdrop')).mine.length >= 2], [true, true]);
ok('a performer without a photo: only posters', [(await offered(kimNow.Id, 'Primary')).mine.length > 0, !!kimNow.PrimaryImageTag], [true, false]);
const fourthNow = await get('fourth'), logos7 = await offered(fourthNow.Id, 'Logo'), thumbs7 = await offered(fourthNow.Id, 'Thumb');
ok('a title: both logos and the cover', [logos7.mine.length, thumbs7.mine.length], [2, 1]);
ok('straight from Stash', [await look(logos7.mine[1].Url), await look(thumbs7.mine[0].Url)], [[200, 'image/svg+xml'], [200, 'image/jpeg']]);
await choose(fourthNow.Id, 'Thumb', thumbs7.mine[0].Url);
ok('and it can be picked', !!(await get('fourth')).ImageTags.Thumb, true);
ok('a normal movie offers nothing', await offered((await items())['Real Movie (1999)'].Id, 'Primary'), { mine: [], listed: false });
// Jellyfin asks the same during a refresh: then nothing may come from here
await jf('POST', `/Items/${kimNow.Id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh&replaceAllMetadata=false&replaceAllImages=false`);
await sleep(8000);
ok('a refresh doesn\'t pick by itself', !!(await full(kimNow)).ImageTags?.Primary, false);

// a performer's photo as the poster of the collection
const conf8 = await jf('GET', `/Plugins/${ID}/Configuration`);
ok('photos as posters are off by themselves', conf8.PerformerPoster, false);
const annaRule = { Id: 'r3', Name: 'Only Anna', Studios: [], Tags: [], AllTags: false, Performers: [pick(ann)], AllPerformers: false, NotTags: [] };
const photoOn = { ...conf8, PerformerPoster: true, OwnCollections: [...conf8.OwnCollections, annaRule] };
const others = async () => [(await shown('Site One')).poster, (await shown('Anna, late')).poster];
const change = async (url, body) => { await jf('POST', url, body); await sleep(1500); await idle(); };
await up(annaNow.Id, 'Primary', 'image/jpeg', color('yellow'));
const othersBefore = await others();
await change(`/Plugins/${ID}/Configuration`, photoOn);
ok('a picked poster stays with that too', (await shown('Anna Ax')).poster, picked);
await jf('DELETE', `/Items/${annaSet}/Images/Primary`);
await change('/StashPlaybill/Rotate');
await until('both collections about her are there', async () => !!(await shown('Only Anna')).poster, 90);
const photo1 = await shown('Anna Ax');
ok('her photo on both', [!!photo1.poster, photo1.poster === (await shown('Only Anna')).poster], [true, true]);
ok('no title has that one', posters.mine.length > 0 && photo1.poster !== wasPoster && photo1.poster !== picked, true);
await change('/StashPlaybill/Rotate');
ok('it stays when pictures change', (await shown('Anna Ax')).poster, photo1.poster);
await up(annaNow.Id, 'Primary', 'image/jpeg', color('purple'));
await change(`/Plugins/${ID}/Configuration`, photoOn);
const photo2 = await shown('Anna Ax');
ok('a new photo comes along', [!!photo2.poster, photo2.poster !== photo1.poster, photo2.poster === (await shown('Only Anna')).poster], [true, true, true]);
ok('his own poster on the studio stays', (await others())[0], othersBefore[0]);
await change(`/Plugins/${ID}/Configuration`, { ...photoOn, PerformerPoster: false });
const back8 = await shown('Anna Ax');
ok('switched off: a poster of a title again', [!!back8.poster, back8.poster !== photo2.poster], [true, true]);
await change(`/Plugins/${ID}/Configuration`, photoOn);
ok('and on again', (await shown('Anna Ax')).poster, photo2.poster);
ok('no picture failed there', (await jf('GET', '/StashPlaybill/Status')).pictures.failed, 0);
ok('still nothing written to Stash', (await (await fetch(STASH + '/test')).json()).bad, []);
mkdirSync('shots', { recursive: true }); writeFileSync('shots/pick.txt', annaSet);

console.log(`\n${ran - failed} of ${ran} ok, Stash was asked ${t.asked} times`);
process.exit(failed ? 1 : 0);
