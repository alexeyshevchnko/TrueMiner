// CDP-тест интерактивности веб-редактора: клики, состояние между вкладками, overrides.
// Запускает Edge headless с remote debugging, подключается по WebSocket и выполняет JS.
const http = require('http');
const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');

const EDGE = 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe';
const BASE = 'http://127.0.0.1:5080';
const OUT = process.argv[2] || 'D:\\projects\\TrueMiner\\Agent_Works\\Tileset_Generator_Work\\M1\\ui_interaction_test.json';

function sleep(ms) { return new Promise(r => setTimeout(r, ms)); }
function getJson(url) {
  return new Promise((resolve, reject) => {
    http.get(url, res => {
      let data = '';
      res.on('data', c => data += c);
      res.on('end', () => { try { resolve(JSON.parse(data)); } catch (e) { reject(e); } });
    }).on('error', reject);
  });
}

async function main() {
  const userDir = path.join(process.env.TEMP, 'tg_cdp_profile');
  fs.rmSync(userDir, { recursive: true, force: true });

  const edge = spawn(EDGE, [
    '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
    '--remote-debugging-port=9222',
    `--user-data-dir=${userDir}`,
    '--window-size=1600,950',
    `${BASE}/atlas`
  ], { stdio: 'ignore' });

  let targets = null;
  for (let i = 0; i < 40; i++) {
    await sleep(500);
    try { targets = await getJson('http://127.0.0.1:9222/json/list'); } catch { continue; }
    if (targets && targets.some(t => t.type === 'page' && t.url.includes('/atlas'))) break;
  }
  if (!targets) { console.error('CDP not ready'); edge.kill(); process.exit(2); }
  const page = targets.find(t => t.type === 'page' && t.url.includes('/atlas'));
  if (!page) { console.error('page target not found'); edge.kill(); process.exit(2); }

  const ws = new WebSocket(page.webSocketDebuggerUrl);
  let msgId = 0;
  const pending = new Map();
  const logs = [];
  ws.onmessage = (ev) => {
    const m = JSON.parse(ev.data);
    if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
    if (m.method === 'Runtime.consoleAPICalled') logs.push(m.params.args.map(a => a.value).join(' '));
    if (m.method === 'Runtime.exceptionThrown') logs.push('EXCEPTION: ' + JSON.stringify(m.params.exceptionDetails.text));
  };
  await new Promise(r => ws.onopen = r);

  function send(method, params = {}) {
    return new Promise((resolve) => {
      const id = ++msgId;
      pending.set(id, resolve);
      ws.send(JSON.stringify({ id, method, params }));
    });
  }

  async function evalJs(expr, awaitPromise = false) {
    const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise, timeout: 20000 });
    if (r.result && r.result.exceptionDetails) return { error: r.result.exceptionDetails.text };
    return r.result && r.result.result ? r.result.result.value : undefined;
  }

  await send('Runtime.enable');
  await send('Page.enable');
  await sleep(4000); // гидратация Blazor

  const results = {};

  // 1) рантайм загружен,hydrated
  results.blazorLoaded = await evalJs('typeof Blazor');
  results.frameButtons = await evalJs("document.querySelectorAll('.frame-item').length");
  results.querySelectorRetry = await evalJs("document.querySelectorAll('.frame-item').length");
  results.atlasImg = await evalJs("document.querySelector('.atlas-canvas img') ? document.querySelector('.atlas-canvas img').src : null");

  // 2) клик по 14-му кадру (индекс 13)
  await evalJs("document.querySelectorAll('.frame-item')[13].click()");
  await sleep(1200);
  results.selectedAfterClick = await evalJs("document.querySelector('.atlas-info') ? document.querySelector('.atlas-info').innerText : null");
  results.selectedFrameInfo = await evalJs("document.querySelector('.frames .frame-item.sel .idx') ? document.querySelector('.frames .frame-item.sel .idx').innerText : null");

  // 3) переход на /layers — общий state
  await evalJs("window.location.href='/layers'");
  await sleep(3500);
  results.layersSelectValue = await evalJs("document.querySelector('select') ? document.querySelector('select').value : null");
  results.layersPreview = await evalJs("document.querySelector('.preview-big') ? document.querySelector('.preview-big').src : null");

  // 4) /material — загрузка пресета Rocky и проверка смены атласа
  await evalJs("window.location.href='/material'");
  await sleep(3500);
  results.materialPresetCount = await evalJs("document.querySelectorAll('select option').length");
  const before = await evalJs("document.querySelector('.card img[src*=atlas]') ? document.querySelector('.card img[src*=atlas]').src : null");
  await evalJs("document.querySelector('select').selectedIndex=1; document.querySelector('select').dispatchEvent(new Event('change', {bubbles:true}))");
  await sleep(2500);
  const after = await evalJs("document.querySelector('.card img[src*=atlas]') ? document.querySelector('.card img[src*=atlas]').src : null");
  results.materialAtlasBefore = before;
  results.materialAtlasAfter = after;
  results.materialAtlasChanged = before !== after;

  // 5) /overrides — включить override и сохранить
  await evalJs("window.location.href='/overrides'");
  await sleep(3500);
  await evalJs("const cb=document.querySelector('.card input[type=checkbox]'); cb.click();");
  await sleep(600);
  await evalJs("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('Сохранить переопределение')).click()");
  await sleep(2000);
  results.overridesCount = await evalJs("[...document.querySelectorAll('p')].find(p=>p.textContent.includes('Активных переопределений'))?.innerText");

  // 6) самопроверка на /export
  await evalJs("window.location.href='/export'");
  await sleep(3500);
  await evalJs("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('Самопроверка')).click()");
  await sleep(4000);
  results.selfTestText = await evalJs("[...document.querySelectorAll('p')].find(p=>p.textContent.includes('geometryMismatch'))?.innerText");

  results.consoleLogs = logs;

  fs.writeFileSync(OUT, JSON.stringify(results, null, 2), 'utf8');
  console.log(JSON.stringify(results, null, 2));
  ws.close();
  edge.kill();
}

main().catch(e => { console.error(e); process.exit(1); });