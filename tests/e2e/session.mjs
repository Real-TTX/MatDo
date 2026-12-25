// What the browser checks share: the sign-in and the browser that is started.
//   MATDO_E2E_EMAIL / MATDO_E2E_PASSWORD: the account; default admin@example.com / Start12345
const email = process.env.MATDO_E2E_EMAIL || 'admin@example.com';
const password = process.env.MATDO_E2E_PASSWORD || 'Start12345';

export async function signIn(page, base) {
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
export function launchTarget(channel) {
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
