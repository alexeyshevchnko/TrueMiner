// Точечная проверка: локальная прокрутка атласа при zoom 8× и независимость масштаба от браузера.
const http = require('http');
const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');

const EDGE = 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe';
const BASE = 'http://127.0.0.1:5080';
const OUT = process.argv[2];
const sleep = ms => new Promise(r => setTimeout(r, ms));
const getJson = url => new Promise((res, rej) => http.get(url, r => { let d = ''; r.on('data', c => d += c); r.on('end', () => { try { res(JSON.parse(d)); } catch (e) { rej(e); } }); }).on('error', rej));

async function main() {
    const userDir = path.join(process.env.TEMP, 'tg_atlas_profile');
    fs.rmSync(userDir, { recursive: true, force: true });
    const edge = spawn(EDGE, ['--headless=new', '--disable-gpu', '--remote-debugging-port=9224',
        `--user-data-dir=${userDir}`, '--window-size=1024,900', `${BASE}/atlas`], { stdio: 'ignore' });

    let page = null;
    for (let i = 0; i < 40 && !page; i++) {
        await sleep(500);
        try { page = (await getJson('http://127.0.0.1:9224/json/list')).find(t => t.type === 'page' && t.url.includes('5080')); } catch { }
    }
    if (!page) { console.error('no page'); edge.kill(); process.exit(2); }

    const ws = new WebSocket(page.webSocketDebuggerUrl);
    let id = 0; const pending = new Map();
    ws.onmessage = ev => { const m = JSON.parse(ev.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } };
    await new Promise(r => ws.onopen = r);
    const send = (method, params = {}) => new Promise(resolve => { const mid = ++id; pending.set(mid, resolve); ws.send(JSON.stringify({ id: mid, method, params })); });
    const evalJs = async (expr, awaitPromise = false) => {
        const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise, timeout: 20000 });
        return r.result && r.result.result ? r.result.result.value : (r.result && r.result.exceptionDetails ? { error: r.result.exceptionDetails.text } : undefined);
    };

    await send('Page.enable'); await send('Runtime.enable');
    await send('Emulation.setDeviceMetricsOverride', { width: 1024, height: 900, deviceScaleFactor: 1, mobile: false });
    await send('Page.navigate', { url: `${BASE}/atlas` });
    await sleep(3500);

    const before = await evalJs(`(() => {
      const av = document.querySelector('.atlas-viewport');
      const canvas = document.querySelector('.atlas-canvas');
      return { clientW: av.clientWidth, scrollW: av.scrollWidth,
               canvasW: Math.round(canvas.getBoundingClientRect().width),
               imgRendering: getComputedStyle(canvas.querySelector('img')).imageRendering,
               pageOverflowX: document.documentElement.scrollWidth - window.innerWidth };
    })()`);

    const setZoom = `(() => {
      const input = document.querySelector('input[type=range]');
      input.value = 8;
      input.dispatchEvent(new Event('input', { bubbles: true }));
      return new Promise(resolve => setTimeout(() => {
        const av = document.querySelector('.atlas-viewport');
        const canvas = document.querySelector('.atlas-canvas');
        av.scrollLeft = 400;
        resolve({
          clientW: av.clientWidth, scrollW: av.scrollWidth,
          scrollLeftAfter: av.scrollLeft,
          canvasW: Math.round(canvas.getBoundingClientRect().width),
          expectedCanvasW: 287 * 8,
          imgRendering: getComputedStyle(canvas.querySelector('img')).imageRendering,
          pageOverflowX: document.documentElement.scrollWidth - window.innerWidth
        });
      }, 900));
    })()`;

    const after = await evalJs(setZoom, true);

    const result = { width: 1024, before, afterZoom8: after };
    fs.writeFileSync(OUT, JSON.stringify(result, null, 2), 'utf8');
    console.log(JSON.stringify(result, null, 2));
    ws.close(); edge.kill();
}
main().catch(e => { console.error(e); process.exit(1); });