// MatNote in a browser: a smoke run through the standalone server after the split into MatNote.Web (MatDesign docs/PRODUCT-MODULES.md section 6, step 2;
// MatNote docs/CLOUD-MODULE.md 1.6). Sets up the first account (or signs in), makes a second account, a folder, a note in it, shares the note with the second
// person (by the exact user name, through the host's seam) and by a link, and opens every page of MatNote and of the shell at 1280 and 390 px, light and dark:
// every page answers 200, every file of MatNote.Web (_content/MatNote.Web/...) loads, the scripts know where MatNote lives, the note pane (embed) and the link
// share (MatNote's own layouts) draw, the second person sees the shared note, and no page writes an error to the console.
//   node run.mjs http://localhost:2301   (MATNOTE_E2E_USER / MATNOTE_E2E_PASSWORD: the account; default admin / Start12345, e-mail admin@example.com)
import { chromium } from 'playwright-core';

const base = (process.argv[2] || 'http://localhost:2301').replace(/\/$/, '');
const user = process.env.MATNOTE_E2E_USER || 'admin';
const password = process.env.MATNOTE_E2E_PASSWORD || 'Start12345';
const shots = process.env.MATNOTE_E2E_SHOTS;
let failures = 0;

function check(ok, what) {
  console.log(`${ok ? '  ok ' : '  FAIL'} ${what}`);
  if (!ok) { failures++; }
}

function watch(page, errors, missing) {
  page.on('pageerror', e => errors.push(`${page.url()}: ${e.message}`));
  page.on('console', m => { if (m.type() === 'error') { errors.push(`${page.url()}: ${m.text()}`); } });
  page.on('response', r => { if (r.status() >= 400) { missing.push(`${r.status()} ${r.url()}`); } });
}

const browser = await chromium.launch({ ...__launchTarget('chromium'), headless: true });
try {
  for (const [width, scheme] of [[1280, 'light'], [390, 'dark']]) {
    console.log(`-- ${width} px, ${scheme}`);
    const context = await browser.newContext({ viewport: { width, height: 860 }, colorScheme: scheme });
    const page = await context.newPage();
    const errors = [];
    const missing = [];
    watch(page, errors, missing);

    await signIn(page, user, password);
    check(new URL(page.url()).pathname === '/', 'signed in, on the start page');
    check(await page.locator('#mn-shell[data-matnote-base=""]').count() === 1, 'the shell names the base of MatNote');
    check(await page.evaluate(() => typeof window.MatNoteHost === 'object' && window.MatNoteHost.page('/Notes') === '/Notes'), 'the scripts build their addresses from the shell');
    check(await page.locator('link[href*="/_content/MatNote.Web/css/app.css"]').count() === 1, 'the layout takes MatNote\'s stylesheet from the library');
    check(await page.locator('.mat-nav a[href="/Notes"]').count() > 0 && await page.locator('.mat-nav a[href="/Admin/Users"]').count() === 1, 'the menu has MatNote\'s items and the shell\'s administration');

    // a second account (the administration of the shell), to share with
    const other = `bea${width}`;
    await page.goto(base + '/Admin/Users/Edit');
    await page.locator('input[name="DisplayName"]').fill(`Bea ${width}`);
    await page.locator('input[name="Username"]').fill(other);
    await page.locator('input[name="Password"]').fill('Start12345');
    await page.evaluate(() => { const m = document.querySelector('input[name="MustChange"]'); if (m) { m.checked = false; } });
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);

    // a folder and a note in it
    await page.goto(base + '/Folders/Edit');
    await page.locator('input[name="Name"]').fill(`Ordner ${width}`);
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);
    const folderId = new URL(page.url()).searchParams.get('folder');
    check(!!folderId, 'a new folder');

    const title = `E2E ${width} ${Date.now()}`;
    await page.goto(`${base}/Notes/Edit?folder=${folderId}&layout=list`);
    await page.locator('input[name="Title"]').fill(title);
    // the first save with a title makes the note (autosave.js keeps it in the edit page); Save note posts the form as well
    await Promise.all([page.waitForURL(/[?&]id=\d+/), page.getByRole('button', { name: 'Save note' }).click()]);
    const noteId = new URL(page.url()).searchParams.get('id');
    check(!!noteId, 'a new note in the folder');

    for (const path of ['/', '/Notes', '/Notes?layout=list', `/Notes?folder=${folderId}`, '/Notes?scope=favorites', '/Folders', '/Tags', '/Tags/Edit', '/Shares', '/Shares/Mine', '/Trash',
      `/Notes/View?id=${noteId}`, `/Notes/Edit?id=${noteId}`, `/Notes/History?id=${noteId}`, `/Notes/Pane?embed=1`, `/Folders/Export?id=${folderId}`, '/Folders/Import',
      '/Account', '/Account/Security', '/Admin/Users', '/Admin/Backups', '/Admin/System']) {
      const response = await page.goto(base + path);
      check(response?.status() === 200, `${path} answers 200`);
    }

    // the split list draws the note in its pane: MatNote's own layout (no menu), with the library's files
    await page.goto(`${base}/Notes?layout=split&id=${noteId}`);
    if (width >= 1100) {
      const pane = page.frameLocator('iframe[name="note-pane"]');
      await pane.locator('body.mn-embed').waitFor({ timeout: 10000 });
      check(await pane.locator('#mn-shell').count() === 1 && await pane.locator('.mat-nav').count() === 0, 'the note pane is MatNote\'s own layout, without the menu');
    }

    if (shots) { await page.goto(`${base}/Notes/View?id=${noteId}`); await page.waitForTimeout(800); await page.screenshot({ path: `${shots}/note-${width}-${scheme}.png` }); }

    // share it with the second person by the exact user name (the host finds the person), and by a link
    await page.goto(`${base}/Shares/Edit?noteId=${noteId}`);
    await page.evaluate(() => { const k = document.querySelector('[name="Kind"]'); k.value = 'User'; k.dispatchEvent(new Event('input', { bubbles: true })); k.dispatchEvent(new Event('change', { bubbles: true })); });
    await page.locator('input[name="UserName"]').fill(other.toUpperCase());
    await Promise.all([page.waitForNavigation(), page.locator('form.mat-form button[type=submit]').first().click()]);
    check(await page.locator('.mat-alert--danger, .mat-field__error:not([hidden])').count() === 0, 'shared with the second person by the user name (as typed, in capitals)');

    await page.goto(`${base}/Shares/Edit?noteId=${noteId}`);
    await page.evaluate(() => { const k = document.querySelector('[name="Kind"]'); k.value = 'Link'; k.dispatchEvent(new Event('input', { bubbles: true })); k.dispatchEvent(new Event('change', { bubbles: true })); });
    await Promise.all([page.waitForNavigation(), page.locator('form.mat-form button[type=submit]').first().click()]);
    const link = await page.locator('#link-url').inputValue().catch(() => '');
    check(/\/s\/[0-9a-f]{32}$/.test(link), `a link share (${link})`);

    // the second person sees the note shared with them
    const second = await browser.newContext({ viewport: { width, height: 860 }, colorScheme: scheme });
    const bea = await second.newPage();
    watch(bea, errors, missing);
    await signIn(bea, other, 'Start12345');
    await bea.goto(base + '/Shares');
    check(await bea.locator(`text=${title}`).count() > 0, 'the second person sees the shared note');
    const shared = await bea.goto(`${base}/Notes/View?id=${noteId}`);
    check(shared?.status() === 200, 'the second person opens it');
    await second.close();

    // the link, seen without an account: MatNote's own public layout
    const visitor = await browser.newContext({ viewport: { width, height: 860 }, colorScheme: scheme });
    const anon = await visitor.newPage();
    watch(anon, errors, missing);
    if (link) {
      const response = await anon.goto(link.replace(/^https?:\/\/[^/]+/, base));
      check(response?.status() === 200 && await anon.locator(`text=${title}`).count() > 0, 'the link share shows the note without an account');
      check(await anon.locator('.mn-public').count() === 1 && await anon.locator('#mn-shell').count() === 1, 'the link share is MatNote\'s public layout');
      if (shots) { await anon.screenshot({ path: `${shots}/share-${width}-${scheme}.png` }); }
    }

    await visitor.close();

    check(missing.length === 0, `every request answered (${missing.slice(0, 5).join(', ')})`);
    check(errors.length === 0, `no errors in the console (${errors.slice(0, 5).join(' | ')})`);
    await context.close();
  }
} finally {
  await browser.close();
}

console.log(failures === 0 ? 'all checks passed' : `${failures} check(s) failed`);
process.exit(failures === 0 ? 0 : 1);

async function signIn(page, name, secret) {
  // a new installation: the setup assistant makes the first account (the administrator); otherwise the sign-in page
  await page.goto(base + '/Account/Setup');
  if (await page.locator('input[name="Repeat"]').count() > 0) {
    await page.locator('input[name="DisplayName"]').fill('Admin');
    await page.locator('input[name="Username"]').fill(name);
    await page.locator('input[name="Email"]').fill('admin@example.com');
    await page.locator('input[name="Password"]').fill(secret);
    await page.locator('input[name="Repeat"]').fill(secret);
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);
  }

  if (new URL(page.url()).pathname.startsWith('/Account')) {
    await page.goto(base + '/Account/Login');
    await page.locator('input[name="Username"]').fill(name);
    await page.locator('input[name="Password"]').fill(secret);
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);
  }

  if (new URL(page.url()).pathname !== '/') {
    await page.goto(base + '/');
  }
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
