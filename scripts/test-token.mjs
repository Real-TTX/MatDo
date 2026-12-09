// A token of the device sign-in from a TEST MatDo, for the apps (ThixDo desktop / iOS) and their tests:
//   node scripts/test-token.mjs http://<test-matdo>:<port> [client] [device name]
// Signs in with the test account admin@example.com / Start12345 (registers it when the MatDo is fresh: the first account becomes the administrator), starts a
// device sign-in (client "thixdo" unless named), allows it in the web like a person and prints the token (mdo_…).
// Only for test servers: it types the password of the test account. MATDO_TEST_EMAIL / MATDO_TEST_PASSWORD name another account.
const [base, client = 'thixdo', deviceName = 'ThixDo-Test'] = process.argv.slice(2);
if (!base) {
  console.error('usage: node scripts/test-token.mjs <MatDo> [client] [device name]');
  process.exit(2);
}

const email = process.env.MATDO_TEST_EMAIL ?? 'admin@example.com';
const password = process.env.MATDO_TEST_PASSWORD ?? 'Start12345';
const cookies = new Map();

async function request(path, options = {}) {
  const headers = { ...(options.headers ?? {}), cookie: [...cookies].map(([k, v]) => `${k}=${v}`).join('; ') };
  const response = await fetch(new URL(path, base), { ...options, headers, redirect: 'manual' });
  for (const line of response.headers.getSetCookie?.() ?? []) {
    const [pair] = line.split(';');
    const index = pair.indexOf('=');
    cookies.set(pair.slice(0, index), pair.slice(index + 1));
  }
  return response;
}

/** GET a page (following redirects inside MatDo), then POST its form (with its antiforgery token) with the fields. */
async function submit(path, fields, handler) {
  let page = await request(path);
  for (let hops = 0; hops < 3 && page.status >= 300 && page.status < 400 && page.headers.get('location'); hops++) {
    const next = new URL(page.headers.get('location'), base);
    path = next.pathname + next.search;
    page = await request(path);
  }
  const html = await page.text();
  const token = html.match(/name="__RequestVerificationToken" type="hidden" value="([^"]+)"/)?.[1]
    ?? html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)?.[1];
  if (!token) {
    throw new Error(`no form on ${path} (${page.status})`);
  }
  const body = new URLSearchParams({ ...fields, __RequestVerificationToken: token });
  const target = handler ? `${path.split('?')[0]}?handler=${handler}` : path;
  return request(target, { method: 'POST', body, headers: { 'content-type': 'application/x-www-form-urlencoded' } });
}

const signedIn = async () => (await request('/Account')).status === 200;

// the local form (with MatIdentity the sign-in page would go there)
await submit('/Account/Login?local=1', { Email: email, Password: password, Remember: 'true' });
if (!(await signedIn())) {
  await submit('/Account/Register', { DisplayName: 'Admin', Email: email, Password: password, ConfirmPassword: password, TimeZone: 'Europe/Berlin' });
  if (!(await signedIn())) {
    await submit('/Account/Login?local=1', { Email: email, Password: password, Remember: 'true' });
  }
}
if (!(await signedIn())) {
  throw new Error(`cannot sign in as ${email}`);
}

const started = await request('/api/apps/v1/device/start', {
  method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ client, deviceName }),
});
if (started.status !== 200) {
  throw new Error(`device/start answered ${started.status}: is this a MatDo with the API for apps?`);
}
const start = await started.json();

const allowed = await submit(`/Account/Apps/Link?code=${encodeURIComponent(start.userCode)}`, { Code: start.userCode }, 'Allow');
if (allowed.status >= 400) {
  throw new Error(`allowing the device failed (${allowed.status})`);
}

const poll = await request('/api/apps/v1/device/poll', {
  method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ deviceCode: start.deviceCode }),
});
if (poll.status !== 200) {
  throw new Error(`no token (${poll.status}: ${await poll.text()})`);
}
const { token } = await poll.json();
console.log(token);
