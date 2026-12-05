const test = require('node:test');
const assert = require('node:assert/strict');
const { chromium } = require('@playwright/test');
const { installNavigationObserver, summarize } = require('./navigation-browser');
const { benchmarkScenarios, seedStream } = require('./navigation-scenarios');
const { summarizeSeries } = require('./run-navigation-benchmark');

test('series summaries describe accumulated samples before completion', () => {
  const series = { samples: [{ wallMs: 120, totals: { readyMs: 100 }, steps: [{ role: 'target', readyMs: 100 }] }] };
  assert.equal(summarizeSeries(series).byStep.target.readyMs.count, 1);
  series.samples.push({ wallMs: 240, totals: { readyMs: 200 }, steps: [{ role: 'target', readyMs: 200 }] });
  const summary = summarizeSeries(series);
  assert.equal(summary.byStep.target.readyMs.count, 2);
  assert.equal(summary.byStep.target.readyMs.p50, 150);
});

test('summaries count only available samples and use median and nearest-rank P95', () => {
  assert.deepEqual(summarize([100, 1, null, 2, 3]), {
    count: 4, min: 1, mean: 26.5, p50: 2.5, p95: 100, max: 100
  });
  assert.equal(summarize([null]), null);
});

test('the random target sequence repeats for a matching seed and excludes the starting screen', () => {
  const screens = ['A', 'B', 'C', 'D', 'E'];
  const sequence = seed => Array.from({ length: 10 }, seedStream(seed, screens));
  assert.deepEqual(sequence(5397), sequence(5397));
  assert.notDeepEqual(sequence(5397), sequence(5398));
  assert(!sequence(5397).includes('A'));
});

test('the memory scenario repeatedly visits distinct pages without reopening the document', async () => {
  const scenario = benchmarkScenarios.get('11');
  const firstScreens = ['A', 'B', 'C'];
  let opened = 0;
  let active;
  const navigation = {
    firstScreens,
    open: async () => { opened++; active = firstScreens[0]; },
    select: async (target, role) => {
      assert.notEqual(active, target);
      active = target;
      return { target, role };
    }
  };
  await scenario.setup(navigation);
  const expected = firstScreens.map(target => ({ target, role: 'visitPage' }));
  assert.deepEqual((await scenario.execute(navigation)).steps, expected);
  assert.deepEqual((await scenario.execute(navigation)).steps, expected);
  assert.equal(opened, 1);
});

test('readiness requires the active target, a hit-testable canvas probe and the matching layer', async () => {
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage();
    await page.setContent(`
      <button id="navigate">Navigate</button>
      <div id="pages"><button data-page-id="target-page" aria-pressed="false">Page</button></div>
      <div id="screens"><button data-screen-id="target-screen" aria-pressed="false">Screen</button></div>
      <div id="screen-boundary"><div data-visual-node="probe"><div class="visual-surface">Target</div></div></div>
      <div id="layers" role="tree"><div role="treeitem" data-id="wrong-layer">Another layer</div></div>
      <div id="blocker" style="position: fixed; top: 65px; left: 0; width: 100%; height: 25px" hidden></div>
    `);
    await page.evaluate(installNavigationObserver);
    await page.evaluate(() => window.navigationBenchmark.arm({
      target: { pageId: 'target-page', screenId: 'target-screen', probeNodeId: 'probe' },
      text: 'Target', actions: ['#navigate'], preview: false
    }));
    await page.click('#navigate');

    const observed = () => page.evaluate(async () => {
      for (let frame = 0; frame < 3; frame++) await new Promise(requestAnimationFrame);
      return window.navigationBenchmark.debug();
    });
    const reportDataReady = (preview, screen) => page.evaluate(({ preview, screen }) => {
      window.dispatchEvent(new CustomEvent('figvam-navigation-profile-data-ready', { detail: { screens: [screen], preview } }));
    }, { preview, screen });
    await reportDataReady(false, 'other-screen');
    await reportDataReady(true, 'target-screen');
    const wrongTarget = await observed();
    assert.equal(wrongTarget.displayed, undefined);
    assert.equal(wrongTarget.mainDataReady, undefined);
    assert.equal(wrongTarget.end, undefined);
    await reportDataReady(false, 'target-screen');

    await page.evaluate(() => {
      for (const element of document.querySelectorAll('[aria-pressed]')) element.setAttribute('aria-pressed', 'true');
      const bounds = document.querySelector('.visual-surface').getBoundingClientRect();
      const blocker = document.querySelector('#blocker');
      blocker.style.top = bounds.top + 'px';
      blocker.style.height = bounds.height + 'px';
      blocker.hidden = false;
    });
    const coveredCanvas = await observed();
    assert(Number.isFinite(coveredCanvas.displayed));
    assert.equal(coveredCanvas.canvas, undefined);
    assert.equal(coveredCanvas.layers, undefined);
    assert.equal(coveredCanvas.end, undefined);

    await page.evaluate(() => { document.querySelector('#blocker').hidden = true; });
    const missingLayer = await observed();
    assert(Number.isFinite(missingLayer.canvas));
    assert.equal(missingLayer.end, undefined);

    await page.evaluate(() => { document.querySelector('#layers [role=treeitem]').dataset.id = 'probe'; });
    await page.waitForFunction(() => window.navigationBenchmark.done());
    const result = await page.evaluate(() => window.navigationBenchmark.result());
    assert.deepEqual(result.actionsMs, [0]);
    assert(Number.isFinite(result.mainDataReadyMs));
    assert(result.screenDisplayedMs >= result.mainDataReadyMs);
    assert(result.readyMs >= result.screenDisplayedMs);
    assert(result.readyMs >= result.canvasHitTestableMs);
    assert(result.readyMs >= result.layersReadyMs);
  } finally { await browser.close(); }
});
