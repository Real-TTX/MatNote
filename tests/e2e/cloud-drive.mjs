// The notes of MatCloud's module as files on the Drive of the same account (docs/DRIVE.md step 5), in a real browser against a real MatCloud. Nothing to sign in to: the
// person chooses the notes and the folder. Run by hand, only against a throwaway MatCloud (it makes the first account, notes and files):
//   node cloud-drive.mjs http://localhost:4950
// Account: admin@example.com / Start12345. MATNOTE_E2E_SHOTS=<folder> keeps pictures.
import { chromium } from 'playwright-core';

const base = (process.argv[2] || 'http://localhost:4950').replace(/\/$/, '');
const password = 'Start12345';
const mail = 'admin@example.com';
const shots = process.env.MATNOTE_E2E_SHOTS;
const dir = `Notizen ${Date.now().toString(36)}`;
let failures = 0;

function check(ok, what) {
  console.log(`${ok ? '  ok ' : '  FAIL'} ${what}`);
  if (!ok) { failures++; }
}

const browser = await chromium.launch({ ...__launchTarget('chromium'), headless: true });
try {
  const errors = [];
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  page.setDefaultTimeout(10000);
  page.on('pageerror', e => errors.push(e.message));
  page.on('console', m => { if (m.type() === 'error') { errors.push(`${page.url()}: ${m.text()}`); } });
  await signIn(page);
  const note = await api('note');
  const drive = await api('drive');

  const tone = (await note('POST', 'note/notes', { title: 'Ton & Grüße', type: 'markdown', content: 'Freundlich.' })).id;
  const main = (await note('POST', 'note/notes', { title: 'Durchsicht', type: 'markdown', content: `# Durchsicht\n\nNutze [Ton](note:${tone}).` })).id;

  // MatCloud lets MatNote show a note beside the list
  await page.goto(base + '/Note/Notes?layout=split');
  await page.locator('.mn-notelist a:has-text("Durchsicht")').first().click();
  const pane = page.frameLocator('iframe[name=note-pane]');
  check(await pane.locator('#note-body').innerText().then(t => t.includes('Nutze Ton'), () => false), 'the open note is shown beside the list');
  await shot(page, 'cloud-0-list');

  // the page starts with the choice: no address, no code
  await Promise.all([page.waitForNavigation(), page.locator('.mat-nav a:has-text("Verbindungen")').first().click()]);
  check(new URL(page.url()).pathname === '/Note/Connections', 'Verbindungen is in the menu of MatNote');
  check(await page.locator('input[name=Server]').count() === 0 && await page.locator('input[name=DrivePath]').inputValue() === 'Notizen', 'it asks for no server and proposes the folder Notizen');
  await shot(page, 'cloud-1-setup');
  await page.fill('input[name=DrivePath]', dir);
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("Starten")')]);
  await synced(page);
  await shot(page, 'cloud-2-connected');
  check((await drive('GET', 'drive/recent')).items.length === 0, 'the files are not in "Zuletzt verwendet"');
  let files = await tree(drive);
  check(files.get('Durchsicht.md')?.text === '# Durchsicht\n\nNutze [Ton](Ton%20%26%20Grüße.md).', 'a note is a file, its link a path');
  check((await drive('GET', `drive/items/${files.get('Durchsicht.md').id}/versions`)).versions[0].source === 'MatNote', 'the version says MatNote');

  // on the Drive: the page with its link, and back to the note
  await page.goto(`${base}/Drive/drive/view/${files.get('Durchsicht.md').id}`);
  await Promise.all([page.waitForNavigation(), page.locator('.md-doc a:has-text("Ton")').click()]);
  check(page.url().endsWith('/Drive/drive/view/' + files.get('Ton & Grüße.md').id), 'the link in the file opens the other file');
  await shot(page, 'cloud-3-view');
  await Promise.all([page.waitForNavigation(), page.locator('a:has-text("In MatNote öffnen")').click()]);
  check(page.url().endsWith('/Note/Notes/View?id=' + tone), '"In MatNote öffnen" opens the note');
  await shot(page, 'cloud-4-note');
  const there = context.waitForEvent('page');
  await page.locator('a:has-text("Auf dem Drive öffnen")').click();
  const other = await there;
  await other.waitForLoadState();
  check(other.url().endsWith('/Drive/drive/view/' + files.get('Ton & Grüße.md').id), '"Auf dem Drive öffnen" opens the file');
  await other.close();

  // written on the Drive: the note has it by itself; written in MatNote: the file follows
  await drive('PUT', `drive/items/${files.get('Ton & Grüße.md').id}/content`, 'Sachlich.', files.get('Ton & Grüße.md').etag);
  const started = Date.now();
  check(await until(async () => (await note('GET', 'note/notes/' + tone)).content === 'Sachlich.'), `a text written on the Drive is the note without a click (${Math.round((Date.now() - started) / 1000)} s)`);
  const now = await note('GET', 'note/notes/' + tone);
  await note('PUT', 'note/notes/' + tone, { title: 'Stimme', type: 'markdown', content: 'Sachlich.', base: now.revision });
  await page.goto(base + '/Note/Connections');
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("Jetzt abgleichen")')]);
  await synced(page);
  files = await tree(drive);
  check(files.has('Stimme.md') && files.get('Durchsicht.md').text.includes('[Ton](Stimme.md)'), 'a new title renames the file, and the link to it follows');

  // a file of the Drive that is no note
  const alien = await drive('POST', 'drive/files?name=' + encodeURIComponent(`Fremd ${dir}.md`), 'Ein fremder Text.');
  await page.goto(base + '/Drive/drive');
  const row = page.locator(`[data-name="Fremd ${dir}.md"]`).first();
  check(await row.locator('a[href$="/drive/open/' + alien.id + '"]').count() > 0, 'the list offers MatNote at a Markdown file');
  await shot(page, 'cloud-5-list');
  await page.goto(`${base}/Drive/drive/open/${alien.id}`);
  check((await page.locator('main').innerText()).includes('gehört nicht zu deinen Notizen'), 'a file that is no note says so');
  await shot(page, 'cloud-6-from-drive');
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("In meine Notizen kopieren")')]);
  check(page.url().includes('/Note/Notes/View?id=') && (await page.locator('main').innerText()).includes('Ein fremder Text.'), 'it can be copied into the notes');

  const phone = await context.newPage();
  await phone.setViewportSize({ width: 390, height: 860 });
  await phone.emulateMedia({ colorScheme: 'dark' });
  for (const path of ['/Note/Connections', `/Drive/drive/view/${files.get('Durchsicht.md').id}`, `/Drive/drive/open/${alien.id}`]) {
    await phone.goto(base + path);
    check(await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `fits on a phone: ${path.replace(/\d+$/, 'n')}`);
    await shot(phone, 'cloud-7-phone' + path.replace(/\W+/g, '-').replace(/\d+$/, ''));
  }
  await phone.close();

  // disconnect and take the files along
  await page.goto(base + '/Note/Connections');
  await page.evaluate(() => { const s = document.querySelector('input[type=checkbox][name=RemoveFiles]'); if (!s.checked) { s.click(); } });
  await page.locator('button:has-text("Trennen")').last().click();
  await Promise.all([page.waitForNavigation(), page.locator('dialog[open] button.mat-btn--primary, dialog[open] button.mat-btn--danger').last().click()]);
  await page.locator('input[name=DrivePath]').waitFor({ timeout: 20000 });
  check((await tree(drive)).size === 0, 'disconnecting with the files leaves none of them');
  check((await note('GET', 'note/notes/' + tone)).content === 'Sachlich.', 'the notes stay');
  check(errors.length === 0, `no errors in the console (${errors.join(' | ')})`);
  void main;
} catch (e) {
  check(false, `the run ended: ${String(e.stack || e).slice(0, 700)}`);
} finally {
  await browser.close();
}

console.log(failures === 0 ? 'all checks passed' : `${failures} check(s) failed`);
process.exit(failures === 0 ? 0 : 1);

async function shot(page, name) {
  if (shots) { await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }); }
}

async function signIn(page) {
  await page.goto(base + '/');
  if (page.url().includes('/Account/Setup')) {
    await page.fill('#UserName', mail);
    await page.fill('#DisplayName', 'Admin');
    await page.fill('#Password', password);
    await page.fill('#Repeat', password);
  } else {
    await page.goto(base + '/Account/Login');
    await page.fill('input[name=UserName]', mail);
    await page.fill('input[name=Password]', password);
  }
  await Promise.all([page.waitForNavigation(), page.locator('form:has(input[name=Password]) button[type=submit]').first().click()]);
}

async function synced(page) {
  for (let i = 0; i < 40; i++) {
    await page.goto(base + '/Note/Connections').catch(() => page.waitForLoadState()); // the page loads itself again when the sync is done: one of the two wins
    const text = await page.locator('main').innerText();
    if (await page.locator('[data-drive-state=Active]').count() === 1 && !text.includes('Gleicht ab') && !text.includes('Noch nicht')) { return; }
    await page.waitForTimeout(500);
  }
  check(false, 'the sync ends: ' + (await page.locator('main').innerText()).slice(0, 300).replace(/\n+/g, ' | '));
}

/** Up to 40 seconds: what happens by itself. */
async function until(what) {
  for (const end = Date.now() + 40000; Date.now() < end; await new Promise(r => setTimeout(r, 1000))) {
    if (await what().catch(() => false)) { return true; }
  }
  return false;
}

/** A device of an app: its calls with JSON, or with the bytes of a text. */
async function api(app) {
  const login = await fetch(base + '/api/v1/devices/login', {
    method: 'POST', headers: { 'Content-Type': 'application/json', 'X-MatCloud-Protocol': '1' },
    body: JSON.stringify({ userName: mail, password, deviceName: 'E2E', platform: 'windows', appVersion: '1.0.0', app }),
  });
  const token = (await login.json()).token;
  return async (method, path, body, etag) => {
    const isJson = body && typeof body === 'object';
    const answer = await fetch(`${base}/api/v1/${path}`, {
      method, body: isJson ? JSON.stringify(body) : body,
      headers: { Authorization: 'Bearer ' + token, 'X-MatCloud-Protocol': '1', 'Content-Type': isJson ? 'application/json' : 'application/octet-stream', ...(etag ? { 'If-Match': etag } : {}) },
    });
    if (!answer.ok) { throw new Error(`${method} ${path}: ${answer.status} ${(await answer.text()).slice(0, 200)}`); }
    return (answer.headers.get('content-type') || '').includes('json') ? answer.json() : answer.text();
  };
}

/** The files of the connected folder: name → id, ETag, text. */
async function tree(drive) {
  const top = (await drive('GET', 'drive/items?limit=500')).items.find(i => i.name === dir);
  const files = new Map();
  for (const item of top ? (await drive('GET', `drive/items?limit=500&parentId=${top.id}`)).items : []) {
    files.set(item.name, { id: item.id, etag: item.eTag ?? item.etag, text: await drive('GET', `drive/items/${item.id}/content`) });
  }
  return files;
}

function __launchTarget(channel) {
  if (process.platform !== 'win32') return { channel };
  const fs = process.getBuiltinModule('fs'), path = process.getBuiltinModule('path');
  const root = path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) return { executablePath: exe };
  }
  return { channel };
}
