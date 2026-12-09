const fs = require('node:fs/promises');
const { chromium } = require(process.env.PLAYWRIGHT_NODE_MODULE || 'playwright');

const [origin, output, role] = process.argv.slice(2);
if (!/^http:\/\/127\.0\.0\.1:[1-9][0-9]{0,4}$/.test(origin)) {
  throw new Error('Use an HTTP address bound to the local IPv4 loopback interface.');
}

async function signIn(browser, username, password) {
  const page = await browser.newPage();
  try {
    await page.goto(origin + '/signin', { timeout: 20000 });
    if (new URL(page.url()).hostname !== '127.0.0.1') {
      throw new Error('Refusing to submit test credentials to a nonlocal identity provider.');
    }
    await page.locator('#username').fill(username);
    await page.locator('#password').fill(password);
    await page.locator('#kc-login').click();
    await page.waitForURL(origin + '/', { timeout: 20000 });
    await page.getByText('Signed in as ' + username, { exact: true }).waitFor();
    const cookies = await page.context().cookies(origin);
    if (!cookies.length) throw new Error('The Web app did not set a session cookie.');
    return cookies.map(({ name, value }) => `${name}=${value}`).join('; ');
  } finally {
    await page.context().close();
  }
}

async function main() {
  const browser = await chromium.launch({
    executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE || undefined,
    headless: true,
  });
  try {
    if (role === 'admin') {
      const session = await signIn(browser, 'admin', process.env.RAGNAV_BENCH_ADMIN_PASSWORD);
      await fs.writeFile(output, session, { mode: 0o600, flag: 'wx' });
      return;
    }
    const cookies = [];
    for (let first = 1; first <= 20; first += 4) {
      const users = Array.from({ length: 4 }, (_, index) => `bench-reader-${first + index}`);
      cookies.push(...await Promise.all(
        users.map((username) => signIn(browser, username, process.env.RAGNAV_BENCH_READER_PASSWORD))
      ));
    }
    if (new Set(cookies).size !== 20) throw new Error("Expected 20 distinct Reader sessions.");
    await fs.writeFile(output, JSON.stringify(cookies), { mode: 0o600, flag: 'wx' });
    console.log(`Prepared ${cookies.length} authenticated Reader sessions.`);
  } finally {
    await browser.close();
  }
}

main().catch((error) => {
  console.error(error.message.split('\n')[0]);
  process.exitCode = 1;
});
