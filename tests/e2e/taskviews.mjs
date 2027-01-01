// The views of all tasks (/Tasks: list, board, calendar) and of a project, at the width of a phone, a tablet and a computer:
//   node taskviews.mjs http://localhost:6006 [folder for screenshots]
// Needs nothing in the account: it makes two projects of its own, with names of this run, and deletes them at the end.
import { chromium } from 'playwright-core';
import { signIn, launchTarget } from './session.mjs';

const base = (process.argv[2] || 'http://localhost:6006').replace(/\/$/, '');
const shots = process.argv[3];
const run = Date.now().toString(36);
const A = `Haus ${run}`, B = `Garten ${run}`;
let failed = 0;
const check = (ok, what) => { console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) { failed++; } };

const browser = await chromium.launch({ ...launchTarget('chromium'), headless: true });
try {
  const first = await browser.newContext({ locale: 'de-DE', timezoneId: 'Europe/Berlin', viewport: { width: 1280, height: 900 } });
  const p = await first.newPage();
  p.setDefaultTimeout(10000);
  await signIn(p, base);
  const ids = {};
  for (const name of [A, B]) {
    await p.goto(base + '/Projects/Edit');
    await p.locator('input[name="Name"]').fill(name);
    await Promise.all([p.waitForNavigation(), p.locator('.mat-main form button[type=submit]').first().click()]);
    ids[name] = new URL(p.url()).searchParams.get('id');
  }
  for (const text of [`Fenster putzen ${run} heute #"${A}"`, `Regal bauen ${run} #"${A}"`, `Rasen mähen ${run} jeden Samstag #"${B}"`]) {
    const project = text.includes(A) ? A : B;
    await p.goto(`${base}/Projects/View?id=${ids[project]}&qa=qa-loose`);
    const editor = p.locator('#qa-loose textarea').first();
    await editor.fill(text.replace(/ #".*$/, ''));
    await Promise.all([p.waitForNavigation(), editor.press('Enter')]);
  }
  const state = await first.storageState();

  for (const [width, height] of [[390, 844], [768, 1024], [1280, 900]]) {
    const touch = width < 1000;
    const c = await browser.newContext({ locale: 'de-DE', timezoneId: 'Europe/Berlin', viewport: { width, height }, hasTouch: touch, isMobile: touch, reducedMotion: 'reduce', storageState: state });
    const page = await c.newPage();
    page.setDefaultTimeout(10000);
    const errors = [];
    page.on('pageerror', e => { if (!/ViewTransition|Transition was/.test(e.message)) { errors.push(e.message); } });
    for (const [where, address] of [['all tasks', '/Tasks'], ['project', `/Projects/View?id=${ids[A]}`]]) {
      for (const view of ['board', 'calendar', 'list']) {
        await page.goto(base + address);
        await page.locator(`.md-viewswitch button[value=${view}]`).click();
        await page.locator(`.md-view--${view}`).waitFor();
        await page.goto(base + address);
        const pressed = await page.locator('.md-viewswitch [aria-pressed=true]').getAttribute('value');
        const fits = await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth);
        const shown = await page.locator({ board: '[data-board]', calendar: '[data-cal]', list: '.md-tasks' }[view]).first().isVisible();
        // the switch of the views and what stands beside it are one row
        const rows = await page.evaluate(() => new Set([...document.querySelectorAll('.mat-page__actions > *')].map(x => { const r = x.getBoundingClientRect(); return Math.round(r.top + r.height / 2); })).size);
        check(pressed === view && shown && fits && rows === 1, `${width} px, ${where}: ${view} is shown, kept and fits (${[pressed, shown, fits, rows]})`);
        if (shots) { await page.screenshot({ path: `${shots}/${where.replace(' ', '-')}-${width}-${view}.png` }); }
      }
    }
    check(errors.length === 0, `${width} px: no script error ${errors.join(' | ')}`);
    await c.close();
  }

  // the board of all tasks: a column per project, a card to another column = another project
  await p.goto(base + '/Tasks');
  await Promise.all([p.waitForNavigation(), p.locator('.md-viewswitch button[value=board]').click()]);
  const list = id => p.locator(`[data-board-project="${id}"]`);
  const card = p.locator('[data-board] .md-card', { hasText: `Regal bauen ${run}` });
  check(await list(ids[A]).locator('.md-card').count() === 2 && await list(ids[B]).locator('.md-card').count() === 1, 'a column per project with its cards');
  const handle = card.locator('[data-board-handle]');
  await handle.focus();
  await p.keyboard.press('Space');
  const before = await p.locator('[data-board-list]').evaluateAll((l, id) => l.findIndex(x => x.dataset.boardProject === id), ids[A]);
  const after = await p.locator('[data-board-list]').evaluateAll((l, id) => l.findIndex(x => x.dataset.boardProject === id), ids[B]);
  for (let i = 0; i < Math.abs(after - before); i++) { await p.keyboard.press(after > before ? 'ArrowRight' : 'ArrowLeft'); }
  await Promise.all([p.waitForNavigation(), p.keyboard.press('Space')]);
  check(await list(ids[B]).locator('.md-card', { hasText: 'Regal bauen' }).count() === 1, 'the keyboard moves a card to another project');

  await list(ids[A]).scrollIntoViewIfNeeded();
  const from = await card.boundingBox(), to = await list(ids[A]).boundingBox();
  await p.mouse.move(from.x + 90, from.y + 14);
  await p.mouse.down();
  await p.mouse.move(from.x + 60, from.y + 24, { steps: 4 });
  await p.mouse.move(to.x + 60, to.y + 20, { steps: 8 });
  await Promise.all([p.waitForNavigation(), p.mouse.up()]);
  check(await list(ids[A]).locator('.md-card', { hasText: 'Regal bauen' }).count() === 1, 'the mouse moves a card to another project');

  await p.goto(base + '/Tasks');
  await Promise.all([p.waitForNavigation(), p.locator('.md-viewswitch button[value=calendar]').click()]);
  check(await p.locator('.md-cal__grid [data-task]', { hasText: `Rasen mähen ${run}` }).count() === 1 && await p.locator('.md-cal__grid [data-task]', { hasText: `Fenster putzen ${run}` }).count() === 1
    && await p.locator('.md-cal__undated [data-task]', { hasText: `Regal bauen ${run}` }).count() === 1, 'the calendar has the tasks of every project');
  await Promise.all([p.waitForNavigation(), p.locator('[data-cal-page="1"]').click()]);
  check(/\/Tasks\?/.test(p.url()) && await p.locator('[data-cal]').isVisible(), 'the next month stays on the page of all tasks');
  await Promise.all([p.waitForNavigation(), p.locator('.md-viewswitch button[value=list]').click()]);
  for (const id of Object.values(ids)) { await p.goto(`${base}/Projects/Edit?id=${id}`); await p.locator('button.mat-btn--danger, button[formaction*=Delete]').first().click(); const ok = p.locator('dialog[open] .mat-btn--danger, .mat-dialog .mat-btn--danger').last(); await Promise.all([p.waitForNavigation(), ok.click()]); }
  await p.goto(base + '/Projects');
  check(await p.getByText(run).count() === 0, 'the projects of this run are gone');
} finally {
  await browser.close();
}
console.log(failed ? `${failed} checks failed` : 'all passed');
process.exitCode = failed ? 1 : 0;
