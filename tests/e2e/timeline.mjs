// The timeline of the day in a browser (Today; js/day.js, js/drag.js): a task dragged into the day, moved, made longer by its edge and by the keys, dragged out
// again; a repeating one moved just this once; a finger that holds a task; the panel of a date with the duration; no error in the console, no blocked style.
//   node timeline.mjs http://localhost:6006   (the account as in run.mjs; MATDO_E2E_SHOTS: a folder for pictures; MATDO_E2E_PLAYWRIGHT: another playwright-core)
// The tasks it needs are added at the start and deleted at the end.
import { signIn, launchTarget } from './session.mjs';
const { chromium } = await import(process.env.MATDO_E2E_PLAYWRIGHT || 'playwright-core');

const base = (process.argv[2] || 'http://localhost:6006').replace(/\/$/, '');
const shots = process.env.MATDO_E2E_SHOTS;
let failures = 0;
function check(ok, what) { console.log(`${ok ? '  ok ' : '  FAIL'} ${what}`); if (!ok) { failures++; } }

const browser = await chromium.launch({ ...launchTarget('chromium'), headless: true });
try {
  for (const [width, height, scheme, locale] of [[1280, 900, 'light', 'de-DE'], [390, 844, 'dark', 'en-GB']]) {
    const phone = width < 600;
    console.log(`-- ${width} px, ${scheme}, ${locale}`);
    const context = await browser.newContext({ viewport: { width, height }, colorScheme: scheme, locale, hasTouch: phone, isMobile: phone, timezoneId: 'Europe/Berlin' });
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', e => { if (!e.message.startsWith('Transition was')) { errors.push(e.message); } });
    page.on('console', m => { if (m.type() === 'error' && !m.text().startsWith('Transition was')) { errors.push(m.text()); } });
    await signIn(page, base);

    const post = (path, body) => page.evaluate(async ([p, b]) => {
      const r = await fetch('/api/app/' + p, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-MatDo-Request': '1' }, body: JSON.stringify(b) });
      return r.ok ? r.json() : { status: r.status };
    }, [path, body]);
    const added = [];
    async function add(text) { const t = await post('tasks', { text }); added.push(t.id); return t.id; }
    try {
    const report = await add('Quartalsbericht schreiben heute 9-10:30 p1');
    const call = await add('Anruf mit der Bank heute 9:30 15 Min.');
    const run = await add('Laufen jeden Tag 18 Uhr 45 Min. p3');
    // after 18:00 its first day is tomorrow
    await post(`tasks/${run}/due`, { date: new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Berlin' }).format(new Date()) });
    await add('Mittag mit Jule heute 12:30-13:30 p2');
    await add('Unterlagen für die Steuer sammeln heute 1 Std.');
    const shop = await add('Einkaufen heute 30 Min.');
    await add('Fahrrad zur Reparatur bringen gestern p2');

    if (await page.locator('[data-timeline]').count() === 0) {
      await page.goto(base + '/Today');
      if (shots) { await page.screenshot({ path: `${shots}/list-${width}.png` }); }
      await Promise.all([page.waitForNavigation(), page.locator('.md-viewswitch button[value=timeline]').click()]);
    }
    await page.goto(base + '/Today');
    check(await page.locator('[data-timeline]').count() === 1, 'the switch opens the timeline');
    if (shots) { await page.screenshot({ path: `${shots}/day-${width}.png`, fullPage: true }); }

    const block = id => page.locator(`.md-day__block[data-task="${id}"]`);
    const chip = id => page.locator(`.md-day__item[data-task="${id}"]`);
    // the place of a time on the screen, by the scale of the page
    const at = async minute => page.evaluate(m => {
      const track = document.querySelector('[data-day-track]').getBoundingClientRect();
      const points = document.querySelector('[data-timeline]').dataset.points.split(' ').map(p => p.split(':').map(Number));
      for (let i = 1; i < points.length; i++) {
        const [a, b] = [points[i - 1], points[i]];
        if (m <= b[0]) { return { x: track.left + track.width / 2, y: track.top + a[1] + (b[1] - a[1]) * (m - a[0]) / (b[0] - a[0]) }; }
      }
      return null;
    }, minute);
    const reloaded = async action => { const load = page.waitForEvent('load', { timeout: 10000 }); await action(); await load; };
    const show = async minute => { const y = (await at(minute)).y; await page.evaluate(to => window.scrollTo(0, window.scrollY + to - innerHeight / 2), y); await page.waitForTimeout(100); };
    const cdp = await context.newCDPSession(page);
    async function drag(locator, to, picture) {
      await locator.scrollIntoViewIfNeeded();
      const b = await locator.boundingBox();
      const from = { x: b.x + Math.min(b.width / 2, 90), y: b.y + 8 };
      const y = (await at(to)) ? (await at(to)).y : to.y;
      const target = typeof to === 'number' ? { x: (await at(to)).x, y: y + (await locator.getAttribute('data-start') !== null ? 8 : 1) } : to;
      if (phone) {
        const touch = (type, p) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: p ? [{ x: p.x, y: p.y }] : [] });
        await touch('touchStart', from);
        await page.waitForTimeout(450); // held still: the task comes into the hand, no menu
        await touch('touchMove', { x: from.x, y: from.y + 10 });
        await touch('touchMove', target);
        await page.waitForTimeout(150);
        if (picture && shots) { await page.screenshot({ path: `${shots}/${picture}-${width}.png` }); }
        await touch('touchEnd');
      } else {
        await page.mouse.move(from.x, from.y);
        await page.mouse.down();
        await page.mouse.move(from.x + 10, from.y + 10, { steps: 2 });
        await page.mouse.move(target.x, target.y, { steps: 4 });
        await page.waitForTimeout(150);
        if (picture && shots) { await page.screenshot({ path: `${shots}/${picture}-${width}.png` }); }
        await page.mouse.up();
      }
    }

    // from beside the day into it
    check(await chip(shop).count() === 1, 'a task without a time stands beside the day');
    await reloaded(async () => drag(chip(shop), 11 * 60, 'drag'));
    check(await block(shop).getAttribute('data-start') === '660', `dragged into the day: ${await block(shop).getAttribute('data-start')}`);

    // a repeating one, just this once
    await show(18 * 60);
    await reloaded(async () => drag(block(run), 17 * 60 + 15));
    check(await block(run).getAttribute('data-start') === '1035', `the repeating one moved: ${await block(run).getAttribute('data-start')}`);
    await page.waitForTimeout(300);
    const note = await page.locator('.mat-toast').first().innerText().catch(() => '');
    check(/17:15/.test(note), `the note says just this once: ${note.replace(/\n/g, ' ')}`);

    // the length: by the edge, then by the keys
    if (!phone) {
      const edge = await block(shop).locator('[data-day-length]').boundingBox();
      const end = await at(12 * 60);
      await page.mouse.move(edge.x + edge.width / 2, edge.y + edge.height - 2);
      await page.mouse.down();
      await page.mouse.move(edge.x + edge.width / 2, end.y, { steps: 5 });
      if (shots) { await page.screenshot({ path: `${shots}/resize-${width}.png` }); }
      await reloaded(() => page.mouse.up());
      check(await block(shop).getAttribute('data-minutes') === '60', `longer by its edge: ${await block(shop).getAttribute('data-minutes')}`);
    }
    const before = +(await block(shop).getAttribute('data-minutes'));
    await block(shop).locator('[data-day-length]').focus();
    await reloaded(async () => { await page.keyboard.press('ArrowDown'); await page.keyboard.press('ArrowDown'); });
    check(+(await block(shop).getAttribute('data-minutes')) === before + 30, 'longer by the keys');
    check(await page.evaluate(() => document.activeElement.hasAttribute('data-day-length')), 'the handle has the focus again');
    await block(shop).locator('[data-day-move]').focus();
    await reloaded(async () => { await page.keyboard.press('ArrowUp'); await page.keyboard.press('Enter'); });
    check(await block(shop).getAttribute('data-start') === '645', 'earlier by the keys');
    await page.keyboard.press('ArrowUp');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(1100);
    check(await block(shop).getAttribute('data-start') === '645' && await page.locator('.md-day__place').count() === 0, 'Escape puts it back');

    // out of the day again
    await page.evaluate(() => window.scrollTo(0, 0));
    if (await page.evaluate(y => y < innerHeight - 60, (await block(shop).boundingBox()).y)) {
      const head = await page.locator('#h-open').boundingBox();
      await reloaded(async () => drag(block(shop), { x: head.x + 40, y: head.y + 8 }));
      check(await chip(shop).count() === 1, 'out of the day again');
    }

    // a check in the timeline
    const done = page.waitForResponse(r => r.url().endsWith(`/tasks/${call}/complete`));
    await block(call).locator('.md-check').click();
    check((await done).ok(), 'checked off in the timeline');
    await page.waitForTimeout(1000);
    check(await block(call).count() === 0 && await block(report).count() === 1, 'it is gone, the others stay');

    // the quick add: the length in the words, the panel with the duration
    await page.keyboard.press('q');
    await page.waitForSelector('#md-quick[open]');
    await page.locator('#md-quick textarea').first().fill('Angebot morgen 9-10:30');
    await page.waitForTimeout(700);
    const date = await page.locator('#md-quick [data-qa-date-label]').first().innerText().catch(() => '');
    check(/09:00–10:30/.test(await page.locator('#md-quick').innerText()), `the words name the span: ${date}`);
    if (shots) { await page.screenshot({ path: `${shots}/quick-${width}.png` }); }
    await page.locator('#md-quick [aria-controls$="date"], #md-quick [data-qa-date]').first().click();
    await page.waitForTimeout(300);
    if (shots) { await page.screenshot({ path: `${shots}/duepop-${width}.png` }); }
    await page.keyboard.press('Escape');

    // the page of the repeating task says that it was moved this once
    await page.goto(`${base}/Tasks/Edit?id=${run}`);
    check(/17:15/.test(await page.locator('#task-form').innerText()), 'the page of the task names the time of this once');
    if (shots) { await page.screenshot({ path: `${shots}/edit-${width}.png` }); }

    } finally {
      for (const id of added) { await post(`tasks/${id}/delete`, {}).catch(() => {}); }
    }
    check(errors.length === 0, `no errors in the console (${errors.slice(0, 4).join(' | ')})`);
    await context.close();
  }
} finally {
  await browser.close();
}
console.log(failures === 0 ? 'all checks passed' : `${failures} check(s) failed`);
process.exit(failures === 0 ? 0 : 1);
