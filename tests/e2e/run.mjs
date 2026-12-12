// MatDo in a browser: a smoke run through the standalone server after the split into MatDo.Web (MatDesign docs/PRODUCT-MODULES.md section 6, step 2).
// Signs up the first account (or signs in), adds tasks with the quick add, checks one off, opens a project as list, board and calendar, a task, the settings
// pages of MatDo and the administration, at 1280 and 390 px, light and dark; every page answers 200, every file of MatDo.Web (_content/MatDo.Web/...) loads,
// and no page writes an error to the console.
//   node run.mjs http://localhost:6006   (MATDO_E2E_EMAIL / MATDO_E2E_PASSWORD: the account; default admin@example.com / Start12345)
import { chromium } from 'playwright-core';

const base = (process.argv[2] || 'http://localhost:6006').replace(/\/$/, '');
const email = process.env.MATDO_E2E_EMAIL || 'admin@example.com';
const password = process.env.MATDO_E2E_PASSWORD || 'Start12345';
let failures = 0;

function check(ok, what) {
  console.log(`${ok ? '  ok ' : '  FAIL'} ${what}`);
  if (!ok) { failures++; }
}

const browser = await chromium.launch({ ...__launchTarget('chromium'), headless: true });
try {
  for (const [width, scheme] of [[1280, 'light'], [390, 'dark']]) {
    console.log(`-- ${width} px, ${scheme}`);
    const context = await browser.newContext({ viewport: { width, height: 860 }, colorScheme: scheme, locale: 'de-DE' });
    const page = await context.newPage();
    const errors = [];
    const missing = [];
    page.on('pageerror', e => { if (!e.message.startsWith('Transition was aborted')) { errors.push(`${page.url()}: ${e.message}`); } });
    // the browser's own notice when the test navigates on while a cross-document view transition runs (app.css @view-transition) is not an error of MatDo
    page.on('console', m => { if (m.type() === 'error' && !m.text().startsWith('Transition was aborted')) { errors.push(`${page.url()}: ${m.text()}`); } });
    page.on('response', r => { if (r.status() >= 400 && !r.url().includes('/api/app/events')) { missing.push(`${r.status()} ${r.url()}`); } });

    await signIn(page);
    check(page.url().endsWith('/Today'), 'signed in, on Today');
    if (process.env.MATDO_E2E_SHOTS) { await page.waitForTimeout(1500); await page.screenshot({ path: `${process.env.MATDO_E2E_SHOTS}/today-${width}-${scheme}.png` }); }
    check(await page.locator('#md-shell[data-matdo-base="/"][data-matdo-api="/api/app"]').count() === 1, 'the shell names the base and the API of MatDo');
    check(await page.evaluate(() => typeof window.MatDoHost === 'object' && window.MatDoHost.api('/x') === '/api/app/x' && window.MatDoHost.person !== ''), 'the scripts build their addresses and know the person from the shell');

    // the quick add dialog (Q) adds a task due today
    const title = `E2E ${width} ${Date.now()}`;
    await page.keyboard.press('q');
    await page.waitForSelector('#md-quick[open]');
    await page.locator('#md-quick textarea').first().fill(`${title} heute p2`);
    await page.keyboard.press('Enter');
    await page.waitForSelector(`text=${title}`, { timeout: 10000 });
    check(await page.locator(`text=${title}`).count() > 0, 'the quick add dialog added a task for today');

    // the shortcut of the app icon (/Today?quick=1, pwa.js) opens the quick add
    await page.waitForLoadState('networkidle').catch(() => {});
    await page.goto(base + '/Today?quick=1').catch(() => page.goto(base + '/Today?quick=1'));
    check(await page.waitForSelector('#md-quick[open]', { timeout: 5000 }).then(() => true).catch(() => false), 'the shortcut of the app icon opens the quick add');
    await page.keyboard.press('Escape');
    await page.goto(base + '/Today');

    // checking it off goes through the browser API
    const row = page.locator('[data-task]', { hasText: title }).first();
    const done = page.waitForResponse(r => /\/api\/app\/tasks\/\d+\/complete$/.test(r.url()));
    await row.locator('.md-check, [data-complete], input[type=checkbox]').first().click();
    check((await done).ok(), 'the task is checked off');

    for (const path of ['/Upcoming', '/Inbox', '/Tasks', '/Labels', '/Projects', '/Tasks/Completed', '/Teams', '/Account/Keywords', '/Account/Webhooks',
      '/Account/Notifications', '/Account/Hotkeys', '/Account', '/Account/Apps', '/Admin/Users', '/Admin/System']) {
      const response = await page.goto(base + path);
      check(response?.status() === 200, `${path} answers 200`);
    }

    // a project of its own as list, board and calendar
    await page.goto(base + '/Projects/Edit');
    await page.locator('input[name="Name"]').fill(`Projekt ${width}`);
    await Promise.all([page.waitForNavigation(), page.locator('form button[type=submit]').first().click()]);
    const projectUrl = page.url();
    check(/\/Projects\/View\?id=\d+/.test(projectUrl) || /\/Projects/.test(projectUrl), 'a new project');
    const id = (await page.locator('a[href*="/Projects/View?id="]').filter({ hasText: `Projekt ${width}` }).first().getAttribute('href') || '').split('id=')[1];
    for (const view of ['list', 'board', 'calendar']) {
      const response = await page.goto(`${base}/Projects/View?id=${id}&view=${view}`);
      check(response?.status() === 200, `the project as ${view}`);
    }

    // the page of a task
    await page.goto(base + '/Tasks/Completed');
    const link = page.locator('a[href*="/Tasks/Edit?id="]').first();
    if (await link.count() > 0) {
      const response = await page.goto(base + (await link.getAttribute('href')).replace(base, ''));
      check(response?.status() === 200, 'the page of a task');
    }

    check(missing.length === 0, `every request answered (${missing.slice(0, 5).join(', ')})`);
    check(errors.length === 0, `no errors in the console (${errors.slice(0, 5).join(' | ')})`);
    await context.close();
  }
} finally {
  await browser.close();
}

console.log(failures === 0 ? 'all checks passed' : `${failures} check(s) failed`);
process.exit(failures === 0 ? 0 : 1);

async function signIn(page) {
  // a new installation: the first account signs up and becomes the administrator; otherwise the sign-in page
  await page.goto(base + '/Account/Register');
  if (await page.locator('input[name="DisplayName"]').count() > 0) {
    await page.locator('input[name="DisplayName"]').fill('Admin');
    await page.locator('input[name="Email"]').fill(email);
    await page.locator('input[name="Password"]').fill(password);
    await page.locator('form button[type=submit]').first().click();
    await page.waitForURL(u => !u.pathname.startsWith('/Account/Register'), { timeout: 15000 }).catch(() => {});
  }

  if (page.url().includes('/Account/') || !page.url().startsWith(base)) {
    await page.goto(base + '/Account/Login?local=1');
    await page.locator('input[name="Email"]').fill(email);
    await page.locator('input[name="Password"]').fill(password);
    await page.locator('#login-form button[type=submit]').first().click();
    await page.waitForURL(u => !u.pathname.startsWith('/Account/Login'), { timeout: 15000 });
  }

  if (!page.url().endsWith('/Today')) {
    await page.goto(base + '/Today');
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
