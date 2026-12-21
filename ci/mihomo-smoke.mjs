import { spawn } from 'node:child_process';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';

const config = process.argv[2];
if (!config) throw new Error('A Clash YAML path is required.');
const binary = process.env.MIHOMO_BIN || path.resolve('mihomo');
const port = Number(process.env.MIHOMO_PORT || 9090);
const secret = process.env.MIHOMO_SECRET || '';
const base = `http://127.0.0.1:${port}`;
const work = await mkdtemp(path.join(tmpdir(), 'proxynodehub-mihomo-'));
const child = spawn(binary, ['-d', work, '-f', config], { stdio: ['ignore', 'pipe', 'pipe'] });
let output = '';
for (const stream of [child.stdout, child.stderr]) stream.on('data', chunk => { output = (output + chunk.toString()).slice(-4000); });

const headers = secret ? { Authorization: `Bearer ${secret}` } : {};
const deadline = Date.now() + 30_000;
try {
  let ready = false;
  while (Date.now() < deadline) {
    if (child.exitCode !== null) throw new Error(`mihomo exited before becoming ready.\n${output}`);
    try {
      const response = await fetch(`${base}/version`, { headers, signal: AbortSignal.timeout(2000) });
      if (response.ok) { ready = true; break; }
    } catch { }
    await new Promise(resolve => setTimeout(resolve, 500));
  }
  if (!ready) throw new Error(`mihomo did not become ready.\n${output}`);

  const response = await fetch(`${base}/group/Auto/delay?url=${encodeURIComponent('https://www.gstatic.com/generate_204')}&timeout=5000`, {
    headers, signal: AbortSignal.timeout(15_000)
  });
  if (!response.ok) throw new Error(`Auto delay API returned HTTP ${response.status}.`);
  const delays = Object.values(await response.json()).filter(value => typeof value === 'number' && Number.isFinite(value));
  const working = delays.filter(value => value > 0).length;
  console.log(JSON.stringify({ group: 'Auto', tested: delays.length, working, maxDelayMs: delays.length ? Math.max(...delays) : 0 }, null, 2));
}
finally {
  child.kill('SIGTERM');
  await Promise.race([new Promise(resolve => child.once('exit', resolve)), new Promise(resolve => setTimeout(resolve, 3000))]);
  if (child.exitCode === null) child.kill('SIGKILL');
  await rm(work, { recursive: true, force: true });
}
