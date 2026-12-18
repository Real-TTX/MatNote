// The notes as files on a real Drive (docs/DRIVE.md): MatNote in a real browser, a real MatDrive or MatCloud next to it. Connects as a person does – the address, the code, the
// page of the Drive that allows it, the notes and the folder –, then changes notes and looks at the files on the Drive through its API. Run by hand, only against throwaway
// servers (it makes accounts and notes):
//   node drive.mjs http://localhost:2301 http://localhost:4810     a standalone MatDrive (its first account is made)
//   node drive.mjs http://localhost:2301 http://localhost:4950     a MatCloud (its setup assistant, or the account admin@example.com)
// Account on all of them: admin@example.com / Start12345 (MatNote: user name admin). MATNOTE_E2E_SHOTS=<folder> keeps pictures.
import { chromium } from 'playwright-core';

const base = (process.argv[2] || 'http://localhost:2301').replace(/\/$/, '');
const drive = (process.argv[3] || 'http://localhost:4810').replace(/\/$/, '');
const password = 'Start12345';
const mail = 'admin@example.com';
const shots = process.env.MATNOTE_E2E_SHOTS;
const root = `E2E ${Date.now().toString(36)}`;
let failures = 0;

function check(ok, what) {
  console.log(`${ok ? '  ok ' : '  FAIL'} ${what}`);
  if (!ok) { failures++; }
}

const isMatDrive = (await fetch(drive + '/api/v1/drive/info').then(r => r.ok ? r.json() : {}).catch(() => ({}))).product === 'MatDrive';
console.log(`-- ${base} with ${isMatDrive ? 'MatDrive' : 'MatCloud'} ${drive}`);
const browser = await chromium.launch({ ...__launchTarget('chromium'), headless: true });
try {
  const there = await (await browser.newContext()).newPage();
  there.setDefaultTimeout(10000);
  await accountOnDrive(there);

  const errors = [];
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  page.setDefaultTimeout(10000);
  page.on('pageerror', e => errors.push(e.message));
  page.on('console', m => { if (m.type() === 'error') { errors.push(`${page.url()}: ${m.text()}`); } });
  await signIn(page);

  // two notes that link to each other, in a folder, and a rich text note that links to one of them
  const folder = await newFolder(page, root);
  const tone = await newNote(page, { title: 'Ton & Grüße (kurz)', type: 'Markdown', folder, content: 'Freundlich.' });
  const main = await newNote(page, { title: 'Code review', type: 'Markdown', folder, content: `Nutze [Ton](note:${tone}).` });
  await newNote(page, { title: 'Alt', type: 'RichText', folder, content: `<h2>Alt</h2><p>Siehe <a class="mn-note-link" data-note-id="${main}" href="/Notes/View?id=${main}">Review</a></p>` });

  // an old connection of a run before goes first
  await page.goto(base + '/Connections');
  if (await page.locator('input[name=RemoveFiles]').count() > 0 || await page.locator('button:has-text("Disconnect")').count() > 0) {
    await page.locator('button:has-text("Disconnect")').last().click();
    await confirm(page);
    await page.waitForURL('**/Connections');
  }

  check(await page.locator('.mat-tabs a[href="/Connections"]').count() === 1, 'Connections is a tab of the account');
  await page.fill('input[name=Server]', 'http://localhost:1');
  await page.click('button:has-text("Connect")');
  check((await page.locator('form.mat-form').innerText()).includes('Nothing answers'), 'an address where nobody answers says so');
  await shot(page, 'drive-1-connect');
  await page.fill('input[name=Server]', drive);
  await page.click('button:has-text("Connect")');
  const code = (await page.locator('[data-drive-code]').innerText()).trim();
  await shot(page, 'drive-2-code');
  const url = await page.locator('a[target=_blank].mat-btn--primary').getAttribute('href');
  await there.goto(url);
  check((await there.content()).includes(code), `the Drive shows the same code (${code})`);
  check((await there.locator('main').innerText()).includes('MatNote'), 'the Drive says that it is MatNote');
  await shot(there, 'drive-3-allow');
  await there.locator(isMatDrive ? 'button[formaction*="Allow"], button:has-text("Allow"), button:has-text("Erlauben")' : 'button:has-text("Verbinden")').first().click();
  await there.waitForLoadState('networkidle');

  await page.locator('input[name=DrivePath]').waitFor({ timeout: 15000 });
  check(true, 'MatNote goes on by itself once it is allowed');
  await shot(page, 'drive-4-setup');
  await page.fill('input[name=DrivePath]', root);
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("Start")')]);
  await synced(page);
  await shot(page, 'drive-5-connected');

  const api = await driveApi();
  let files = await api.files(root);
  const dir = root + '/';
  check(files.get(dir + 'Code review.md') === 'Nutze [Ton](Ton%20%26%20Grüße%20%28kurz%29.md).', 'a note is a file, its link a path');
  check(files.get(dir + 'Ton & Grüße (kurz).md') === 'Freundlich.', 'the linked note is a file too');
  check((files.get(dir + 'Alt.md') || '').includes('[Review](Code%20review.md)'), 'the rich text note was converted and links the file');

  // a new title: the same file, and the link to it follows
  const before = api.ids.get(dir + 'Ton & Grüße (kurz).md');
  await saveNote(page, tone, { title: 'Stimme' });
  await syncNow(page);
  files = await api.files(root);
  check(api.ids.get(dir + 'Stimme.md') === before, 'a renamed note keeps its file');
  check(files.get(dir + 'Code review.md') === 'Nutze [Ton](Stimme.md).', 'the link to it follows');

  // written on the Drive: the note has it by itself, and the file is not touched
  await api.write(api.ids.get(dir + 'Stimme.md'), 'Auf dem Drive geschrieben, siehe [Review](./Code%20review.md).');
  const started = Date.now();
  check(await until(async () => (await noteText(page, tone)).includes('Auf dem Drive geschrieben')), `a text written on the Drive is the note without a click (${Math.round((Date.now() - started) / 1000)} s)`);
  check((await noteText(page, tone)).includes(`(note:${main})`), 'its link names the note');
  await synced(page);
  check((await api.files(root)).get(dir + 'Stimme.md').includes('./Code%20review.md'), 'the file stays as it was written');

  // a new file becomes a note, a renamed one gives it its title
  await api.create(dir.slice(0, -1), root, 'Neu vom Drive.md', 'Gruß von [Stimme](Stimme.md)');
  await api.rename(api.ids.get(dir + 'Code review.md'), 'Durchsicht.md');
  check(await until(async () => { await page.goto(`${base}/Notes?folder=${folder}`); const t = await page.locator('main').innerText(); return t.includes('Neu vom Drive') && t.includes('Durchsicht'); }), 'a new file is a note, a new name its title');

  // both sides wrote: both texts stay
  await page.goto(base + '/Connections');
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("Pause")')]);
  await api.files(root);
  await api.write(api.ids.get(dir + 'Stimme.md'), 'Dort geändert.');
  await saveNote(page, tone, { content: 'Hier geändert.' });
  await page.goto(base + '/Connections');
  await shot(page, 'drive-6-paused');
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("Go on")')]);
  await synced(page);
  files = await api.files(root);
  check(files.get(dir + 'Stimme.md') === 'Hier geändert.' && files.get(dir + 'Stimme (Konflikt Drive).md') === 'Dort geändert.', 'both sides wrote: both texts stay');

  const phone = await context.newPage();
  await phone.setViewportSize({ width: 390, height: 860 });
  await phone.emulateMedia({ colorScheme: 'dark' });
  await phone.goto(base + '/Connections');
  check(await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'the page fits on a phone');
  await shot(phone, 'drive-7-phone');
  await phone.close();

  // disconnect and take the files along
  await page.evaluate(() => { const s = document.querySelector('input[type=checkbox][name=RemoveFiles]'); if (!s.checked) { s.click(); } });
  await page.locator('button:has-text("Disconnect")').last().click();
  await confirm(page);
  await page.locator('input[name=Server]').waitFor({ timeout: 20000 });
  check((await api.files(root)).size === 0, 'disconnecting with the files leaves none of them');
  await page.goto(`${base}/Notes?folder=${folder}`);
  check((await page.locator('main').innerText()).includes('Stimme'), 'the notes are still in MatNote');
  check(errors.length === 0, `no errors in the console (${errors.join(' | ')})`);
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

/** MatUi asks before a button with data-confirm does something. */
async function confirm(page) {
  await Promise.all([page.waitForNavigation(), page.locator('dialog[open] button.mat-btn--primary, dialog[open] button.mat-btn--danger').last().click()]);
}

async function synced(page) {
  for (let i = 0; i < 40; i++) {
    await page.goto(base + '/Connections').catch(() => page.waitForLoadState()); // the page loads itself again when the sync is done: one of the two wins
    const text = await page.locator('main').innerText();
    if (await page.locator('[data-drive-state=Active]').count() === 1 && !text.includes('Syncing') && !text.includes('Not yet')) { return; }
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

async function noteText(page, id) {
  await page.goto(`${base}/Notes/Edit?id=${id}`);
  return page.locator('#note-form [name=Content]').inputValue();
}

async function syncNow(page) {
  await page.goto(base + '/Connections');
  await Promise.all([page.waitForNavigation(), page.click('button:has-text("Sync now")')]);
  await synced(page);
}

async function signIn(page) {
  await page.goto(base + '/Account/Setup');
  if (await page.locator('input[name=Repeat]').count() > 0) {
    await page.fill('input[name=DisplayName]', 'Admin');
    await page.fill('input[name=Username]', 'admin');
    await page.fill('input[name=Email]', mail);
    await page.fill('input[name=Password]', password);
    await page.fill('input[name=Repeat]', password);
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);
  }
  if (new URL(page.url()).pathname.startsWith('/Account')) {
    await page.goto(base + '/Account/Login');
    await page.fill('input[name=Username]', 'admin');
    await page.fill('input[name=Password]', password);
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);
  }
}

async function accountOnDrive(page) {
  await page.goto(drive + '/Account/Login');
  const path = new URL(page.url()).pathname;
  if (path === '/Account/Register') {
    await page.fill('input[name=DisplayName]', 'Admin');
    await page.fill('input[name=Email]', mail);
    await page.fill('input[name=Password]', password);
  } else if (path === '/Account/Setup') {
    await page.fill('#UserName', mail);
    await page.fill('#DisplayName', 'Admin');
    await page.fill('#Password', password);
    await page.fill('#Repeat', password);
  } else {
    await page.locator('input[name=Email], input[name=UserName]').first().fill(mail);
    await page.fill('input[name=Password]', password);
  }
  await Promise.all([page.waitForNavigation(), page.locator('form:has(input[name=Password]) button[type=submit]').first().click()]);
  check(!new URL(page.url()).pathname.startsWith('/Account'), 'signed in at the Drive');
}

async function post(page, path, fields) {
  const token = await page.locator('input[name=__RequestVerificationToken]').first().getAttribute('value');
  return page.request.post(base + path, { form: { ...fields, __RequestVerificationToken: token } });
}

async function newFolder(page, name) {
  await page.goto(base + '/Folders/Edit');
  await page.fill('input[name=Name]', name);
  await Promise.all([page.waitForNavigation(), page.locator('form.mat-form button[type=submit]').first().click()]);
  await page.goto(base + '/Notes');
  const href = await page.locator(`.mat-nav a:has-text("${name}")`).first().getAttribute('href');
  return Number(new URL(href, base).searchParams.get('folder'));
}

/** The form of a note, posted as the page does. */
async function newNote(page, { title, type, folder, content }) {
  await page.goto(`${base}/Notes/Edit?type=${type}&kind=${type}&folder=${folder}&folderId=${folder}`);
  const answer = await form(page, { Title: title, Content: content, Kind: type, Type: type, FolderId: String(folder) });
  return Number(new URL(answer.url()).searchParams.get('id'));
}

async function saveNote(page, id, { title, content }) {
  await page.goto(`${base}/Notes/Edit?id=${id}`);
  await form(page, { ...(title ? { Title: title } : {}), ...(content ? { Content: content } : {}) });
}

async function form(page, change) {
  const fields = await page.evaluate(() => Object.fromEntries(new FormData(document.querySelector('#note-form')).entries().filter(([, v]) => typeof v === 'string')));
  const action = await page.evaluate(() => { const f = document.querySelector('#note-form'); return new URL(f.getAttribute('action') || location.href, location.href).href; });
  const answer = await page.request.post(action, { form: { ...fields, ...change } });
  if (!answer.ok()) { throw new Error(`the note was not saved: ${answer.status()}`); }
  return answer;
}

/** The files of the Drive through its API: the account's password (MatDrive), a device of MatDrive (MatCloud). */
async function driveApi() {
  let auth = 'Basic ' + Buffer.from(`${mail}:${password}`).toString('base64');
  if (!isMatDrive) {
    const login = await fetch(drive + '/api/v1/devices/login', {
      method: 'POST', headers: { 'Content-Type': 'application/json', 'X-MatCloud-Protocol': '1' },
      body: JSON.stringify({ userName: mail, password, deviceName: 'E2E', platform: 'windows', appVersion: '1.0.0', app: 'drive' }),
    }).then(r => r.json());
    auth = 'Bearer ' + login.token;
  }
  const call = async (path, init = {}) => {
    const r = await fetch(`${drive}/api/v1/drive/${path}`, { ...init, headers: { Authorization: auth, 'X-MatCloud-Protocol': '1', ...(init.headers || {}) } });
    if (!r.ok) { throw new Error(`${r.status} ${path}`); }
    return r;
  };
  const ids = new Map();
  const etags = new Map();
  return {
    ids,
    async files(name) {
      ids.clear();
      const found = new Map();
      const walk = async (parent, prefix) => {
        const list = await (await call(`items?limit=500${parent ? `&parentId=${parent}` : ''}`)).json();
        for (const item of list.items) {
          const path = prefix + item.name;
          if (item.kind === 'Folder') { await walk(item.id, path + '/'); } else {
            ids.set(path, item.id);
            etags.set(item.id, item.eTag);
            found.set(path, await (await call(`items/${item.id}/content`)).text());
          }
        }
      };
      const top = (await (await call('items?limit=500')).json()).items.find(i => i.name === name);
      if (top) { await walk(top.id, ''); }
      return found;
    },
    rename: (id, name) => call(`items/${id}/rename`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name }) }),
    async create(path, top, name, text) {
      let parent = (await (await call('items?limit=500')).json()).items.find(i => i.name === top).id;
      for (const part of path.split('/').filter(Boolean)) { parent = (await (await call(`items?limit=500&parentId=${parent}`)).json()).items.find(i => i.name === part).id; }
      await call(`files?parentId=${parent}&name=${encodeURIComponent(name)}`, { method: 'POST', body: text });
    },
    write: (id, text) => call(`items/${id}/content`, { method: 'PUT', headers: { 'If-Match': etags.get(id) }, body: text }),
  };
}

// Never an installed Edge or Chrome on Windows (each start with a fresh profile costs a failed Windows sign-in): Playwright's own headless shell.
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
