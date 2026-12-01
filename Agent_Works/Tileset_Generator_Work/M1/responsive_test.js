// Проверка адаптивности: 1920/1366/1280/1024 × 5 вкладок + скриншоты 1366/1024.
// Управление через CDP (headless Edge). Не меняет приложение.
const http = require('http');
const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');

const EDGE = 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe';
const BASE = 'http://127.0.0.1:5080';
const OUTDIR = process.argv[2];
const WIDTHS = [1920, 1366, 1280, 1024];
const ROUTES = ['atlas', 'layers', 'material', 'overrides', 'export'];
const SHOTS = [1366, 1024];

const sleep = ms => new Promise(r => setTimeout(r, ms));
const getJson = url => new Promise((resolve, reject) => {
  http.get(url, res => { let d = ''; res.on('data', c => d += c); res.on('end', () => { try { resolve(JSON.parse(d)); } catch (e) { reject(e); } }); }).on('error', reject);
});

async function main() {
  fs.mkdirSync(OUTDIR, { recursive: true });
  const userDir = path.join(process.env.TEMP, 'tg_resp_profile');
  fs.rmSync(userDir, { recursive: true, force: true });

  const edge = spawn(EDGE, [
    '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
    '--remote-debugging-port=9223', `--user-data-dir=${userDir}`, '--window-size=1920,900',
    `${BASE}/atlas`
  ], { stdio: 'ignore' });

  let page = null;
  for (let i = 0; i < 40 && !page; i++) {
    await sleep(500);
    try {
      const list = await getJson('http://127.0.0.1:9223/json/list');
      page = list.find(t => t.type === 'page' && t.url.includes('127.0.0.1:5080'));
    } catch { }
  }
  if (!page) { console.error('CDP not ready'); edge.kill(); process.exit(2); }

  const ws = new WebSocket(page.webSocketDebuggerUrl);
  let id = 0; const pending = new Map();
  ws.onmessage = ev => {
    const m = JSON.parse(ev.data);
    if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
  };
  await new Promise(r => ws.onopen = r);
  const send = (method, params = {}) => new Promise(resolve => {
    const mid = ++id; pending.set(mid, resolve);
    ws.send(JSON.stringify({ id: mid, method, params }));
  });
  async function evalJs(expr) {
    const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, timeout: 20000 });
    return r.result && r.result.result ? r.result.result.value : undefined;
  }

  await send('Page.enable');
  await send('Runtime.enable');

  const measureJs = `(() => {
    const iw = window.innerWidth;
    const se = document.documentElement;
    const hasScrollableAncestor = el => {
      for (let p = el.parentElement; p; p = p.parentElement) {
        const s = getComputedStyle(p);
        if (/(auto|scroll|hidden)/.test(s.overflowX)) return true;
      }
      return false;
    };
    const offenders = [];
    for (const el of document.querySelectorAll('body *')) {
      const r = el.getBoundingClientRect();
      if (r.width <= 0 || r.height <= 0) continue;
      if (r.right > iw + 1 && !hasScrollableAncestor(el)) {
        offenders.push(el.tagName.toLowerCase() + (el.className ? '.' + [...el.classList].join('.') : '') + ' right=' + Math.round(r.right));
        if (offenders.length >= 6) break;
      }
    }
    const av = document.querySelector('.atlas-viewport');
    return {
      iw,
      docScrollW: se.scrollWidth,
      bodyScrollW: document.body.scrollWidth,
      pageOverflowX: se.scrollWidth - iw,
      offenders,
      atlasViewport: av ? { clientW: av.clientWidth, scrollW: av.scrollWidth, overflowX: av.scrollWidth - av.clientWidth } : null,
      frameListCount: document.querySelectorAll('.frame-item').length,
      buttons: document.querySelectorAll('button').length
    };
  })()`;

  const report = {};

  for (const width of WIDTHS) {
    report[width] = {};
    for (const route of ROUTES) {
      await send('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: 1, mobile: false });
      await send('Page.navigate', { url: `${BASE}/${route}` });
      await sleep(2800);
      const m = await evalJs(measureJs);
      report[width][route] = m;
    }
  }

  // Проверка локальной прокрутки атласа при zoom 8× на ширине 1024
  await send('Emulation.setDeviceMetricsOverride', { width: 1024, height: 900, deviceScaleFactor: 1, mobile: false });
  await send('Page.navigate', { url: `${BASE}/atlas` });
  await sleep(3000);
  const atlasScroll = await evalJs(`(() => {
    const input = document.querySelector('input[type=range]');
    input.value = 8; input.dispatchEvent(new Event('input', {bubbles:true}));
    return new Promise(res => setTimeout(() => {
      const av = document.querySelector('.atlas-viewport');
      av.scrollLeft = 200;
      res({ clientW: av.clientWidth, scrollW: av.scrollWidth, scrollLeft: av.scrollLeft,
            pageOverflowX: document.documentElement.scrollWidth - window.innerWidth });
    }, 800));
  })()`, true);
  report.atlasZoom8LocalScroll = atlasScroll;

  // Скриншоты при 1366 и 1024
  for (const width of SHOTS) {
    await send('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: 1, mobile: false });
    for (const route of ROUTES) {
      await send('Page.navigate', { url: `${BASE}/${route}` });
      await sleep(2600);
      const shot = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
      const file = path.join(OUTDIR, `${route}_${width}.png`);
      fs.writeFileSync(file, Buffer.from(shot.result.data, 'base64'));
    }
  }

  fs.writeFileSync(path.join(OUTDIR, 'responsive_report.json'), JSON.stringify(report, null, 2), 'utf8');
  console.log(JSON.stringify(report, null, 2));
  ws.close();
  edge.kill();
}

main().catch(e => { console.error(e); process.exit(1); });