// The panel of a date on a phone (js/pick.js): it stays open while the keyboard of the phone comes or goes (the window gets lower or higher, its width stays),
// while one pages through the months and opens the repeat; a day chosen is taken; a turned phone still closes it.
//   node datepanel.mjs http://localhost:6006   (the account as in run.mjs; MATDO_E2E_SHOTS: a folder for pictures; MATDO_E2E_PLAYWRIGHT: another playwright-core)
import { signIn, launchTarget } from './session.mjs';
const { chromium } = await import(process.env.MATDO_E2E_PLAYWRIGHT || 'playwright-core');

const base = (process.argv[2] || 'http://localhost:6006').replace(/\/$/, '');
const shots = process.env.MATDO_E2E_SHOTS;
let failures = 0;
function check(ok, what) { console.log(`${ok ? '  ok ' : '  FAIL'} ${what}`); if (!ok) { failures++; } }

const PHONE = { width: 390, height: 844 };
const KEYBOARD = { width: 390, height: 500 };

const browser = await chromium.launch({ ...launchTarget('chromium'), headless: true });
try {
  const context = await browser.newContext({ viewport: PHONE, locale: 'de-DE', hasTouch: true, isMobile: true, timezoneId: 'Europe/Berlin' });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', e => { if (!e.message.startsWith('Transition was')) { errors.push(e.message); } });
  await signIn(page, base);

  const post = (path, body) => page.evaluate(async ([p, b]) => {
    const r = await fetch('/api/app/' + p, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-MatDo-Request': '1' }, body: JSON.stringify(b) });
    return r.ok ? r.json() : { status: r.status };
  }, [path, body]);
  const resize = async size => { await page.setViewportSize(size); await page.waitForTimeout(250); };
  const typing = () => page.evaluate(() => { const a = document.activeElement; return !!a && a.matches('textarea, input:not([type=checkbox]):not([type=hidden]), [contenteditable=true]') && !a.readOnly; });

  async function panel(name, button, pop, taken) {
    console.log(`-- ${name}`);
    await page.setViewportSize(PHONE);
    await button.tap();
    await page.waitForTimeout(150);
    check(await pop.isVisible(), 'a tap opens the panel');
    check(!(await typing()), 'opening it does not call the keyboard');
    await resize(KEYBOARD);
    check(await pop.isVisible(), 'the keyboard comes: still open');
    await resize(PHONE);
    check(await pop.isVisible(), 'the keyboard goes: still open');
    if (!(await pop.isVisible())) { await button.tap(); }
    if (shots) { await page.screenshot({ path: `${shots}/datepanel-${name.replace(/\W+/g, '-')}.png` }); }

    await pop.locator('[data-cal-nav]:visible').last().tap();
    await page.waitForTimeout(150);
    check(await pop.isVisible(), 'the next month: still open');

    if (!(await pop.isVisible())) { await button.tap(); }
    const repeat = pop.locator('[data-due-repeat-open]');
    if (await repeat.count()) {
      await repeat.tap();
      await page.waitForTimeout(300);
      check(await pop.locator('[data-due-repeat-view]').isVisible(), 'the repeat opens');
      await pop.locator('[data-rep-back]').tap();
      check(await pop.isVisible(), 'and goes back');
    }

    await pop.locator('.mat-calendar button', { hasText: /^15$/ }).first().tap();
    await page.waitForTimeout(150);
    check(!(await pop.isVisible()), 'a day closes it');
    const value = await taken();
    check(/^\d{4}-\d{2}-15$/.test(value), `and is taken (${value})`);

    await button.tap();
    await page.waitForTimeout(150);
    await resize({ width: 844, height: 390 });
    check(!(await pop.isVisible()), 'a turned phone closes it');
    await resize(PHONE);
  }

  const task = await post('tasks', { text: 'Waschmaschine reinigen' });
  try {
    await page.goto(base + '/Today?quick=1');
    const quick = page.locator('dialog[open]');
    if (!(await quick.count())) { await page.locator('[data-dialog-open="md-quick"]:visible').first().tap(); }
    await quick.locator('[data-qa-input]').waitFor();
    await quick.locator('[data-qa-input]').tap();
    await page.setViewportSize(KEYBOARD);
    const button = quick.locator('[data-pick-open]').first();
    const id = await button.getAttribute('aria-controls');
    await panel('quick add', button, page.locator('#' + id), () => quick.locator('[data-qa-due]').inputValue());

    await page.goto(`${base}/Tasks/Edit?id=${task.id}`);
    await panel('task', page.locator('[aria-controls="task-due"]'), page.locator('#task-due'), () => page.locator('#task-form input[name="DueDate"]').inputValue());
  } finally {
    await page.goto(base + '/Today');
    await post(`tasks/${task.id}/delete`, {});
  }
  check(errors.length === 0, `no error of a script ${errors.join(' | ')}`);
} finally {
  await browser.close();
}
console.log(failures ? `${failures} failed` : 'all passed');
process.exit(failures ? 1 : 0);
