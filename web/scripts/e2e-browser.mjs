import { chromium } from 'playwright';
import { spawn } from 'node:child_process';
import { setTimeout as sleep } from 'node:timers/promises';
import { writeFileSync, mkdirSync, readFileSync } from 'node:fs';
import path from 'node:path';

const PORT = 5197;
const server = spawn('npx', ['vite', '--port', String(PORT), '--strictPort'], { cwd: process.cwd(), stdio: ['ignore', 'pipe', 'pipe'], shell: true });
server.stdout.on('data', (d) => process.stdout.write('[vite] ' + d));
server.stderr.on('data', (d) => process.stderr.write('[vite-err] ' + d));
for (let i = 0; i < 40; i++) { try { if ((await fetch(`http://localhost:${PORT}/e2e.html`)).ok) break; } catch {} await sleep(500); }

const browser = await chromium.launch({ headless: true, executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe', args: ['--no-sandbox'] });
const page = await browser.newPage();
// Inject the test video bytes directly into the page, bypassing Vite's flaky fetch of large files.
const videoBytes = readFileSync(path.resolve('.verify/src.mp4'));
await page.addInitScript((b64) => { window.__VIDEO_B64__ = b64; }, videoBytes.toString('base64'));
page.on('console', (m) => console.log('[page]', m.text()));
page.on('pageerror', (e) => console.log('[pageerror]', e.message));
await page.goto(`http://localhost:${PORT}/e2e.html`);
let result = null;
try {
  await page.waitForFunction(() => window.__E2E__ && ['ok', 'error'].includes(window.__E2E__.status), { timeout: 300000 });
  result = await page.evaluate(() => window.__E2E__);
} catch (e) {
  console.error('wait failed:', e.message);
  console.error('log tail:', (await page.locator('#log').textContent()).slice(-3000));
}
console.log('RESULT:', JSON.stringify(result, null, 2));

// Pull blobs out to disk for byte-level inspection.
if (result && result.status === 'ok') {
  const blobs = await page.evaluate(() => (window.__E2E_BLOBS__ || []).map((b) => Array.from(b)));
  const outDir = path.resolve('.verify/out');
  mkdirSync(outDir, { recursive: true });
  blobs.forEach((arr, i) => {
    const buf = Buffer.from(arr);
    const file = path.join(outDir, `e2e-${i + 1}_MP.jpg`);
    writeFileSync(file, buf);
    console.log('wrote', file, buf.length);
  });
}
await browser.close();
server.kill('SIGTERM');
process.exit(result && result.status === 'ok' ? 0 : 1);
