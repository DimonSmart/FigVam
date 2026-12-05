const { expect } = require('@playwright/test');

const pageButton = target => `#pages .page-select[data-page-id="${target.pageId}"]`;
const screenButton = target => `#screens .screen-select[data-screen-id="${target.screenId}"]`;
const probeNode = target => `#screen-boundary [data-visual-node="${target.probeNodeId}"]`;
const layer = target => `#layers [role=treeitem][data-id="${target.probeNodeId}"]`;

function seedStream(seed, screens) {
  let state = seed;
  return () => {
    // Independent deterministic streams per scenario and cache mode.
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return screens[1 + Math.floor(state / 0x100000000 * (screens.length - 1))];
  };
}

function createNavigation(page, cdp, recorder, fixture, timeout) {
  const { screens, identity } = fixture;
  const check = expect.configure({ timeout });
  const catalogLink = `a[data-navigation][href="/documents/${identity.documentId}"]`;
  const homeLink = '#editor-view a[data-navigation][href="/"]';
  const checkVisible = locator => check(locator).toBeVisible();
  const waitForCatalog = () => checkVisible(page.locator(catalogLink));
  const click = selector => page.locator(selector).click();
  let current = null;
  let editedText = null;

  async function rendererMetrics() {
    const { metrics } = await cdp.send('Performance.getMetrics');
    return Object.fromEntries(metrics.map(metric => [metric.name, metric.value]));
  }

  async function verifyCanvas(target) {
    const node = page.locator(probeNode(target));
    const row = page.locator(layer(target));
    await node.locator(':scope > .visual-surface').click();
    await check(row).toHaveAttribute('aria-selected', 'true');
    await check(node).toHaveAttribute('data-canvas-editable', '');
  }

  async function verifyPreview(target) {
    const root = page.locator(`#preview-viewport [data-preview-screen="${target.screenId}"]`);
    const numeric = root.locator(`[data-visual-node="${target.numericInputId}"]`);
    const field = numeric.getByRole('spinbutton');
    const before = Number(await field.inputValue());
    await numeric.getByRole('button', { name: 'Increment', exact: true }).click();
    await check(field).toHaveValue(String(before + 1));
  }

  async function measure(role, target, actions, options = {}) {
    if (!target) throw new Error(`Fixture lacks a target for ${role}`);
    const text = target === screens[0] && editedText !== null ? editedText : target.name;
    await page.evaluate(config => window.navigationBenchmark.arm(config), {
      target, actions, text, preview: !!options.preview, images: !!options.images
    });
    const cpuBefore = await rendererMetrics();
    const started = performance.now();
    recorder.start();
    let browser, requests;
    try {
      for (const action of actions) {
        await click(action);
      }
      await page.waitForFunction(() => window.navigationBenchmark.done(), null, { timeout });
      browser = await page.evaluate(() => window.navigationBenchmark.result());
    } catch (error) {
      const observed = await page.evaluate(() => ({
        observer: window.navigationBenchmark?.debug(),
        designStatus: document.getElementById('design-render-status')?.textContent,
        previewStatus: document.getElementById('preview-render-status')?.textContent,
        designNodes: document.querySelectorAll('#screen-boundary [data-visual-node]').length
      }));
      throw new Error(`${role} for ${target.name} failed: ${error.message}\n${JSON.stringify(observed)}\nRecent HTTP requests: ${JSON.stringify(recorder.lastRequests())}`, { cause: error });
    } finally { requests = recorder.stop(); }
    const cpuAfter = await rendererMetrics();
    if (requests.requests.some(request => request.status >= 400)) {
      const errors = requests.requests.filter(request => request.status >= 400);
      throw new Error(`HTTP errors during ${role}: ${JSON.stringify(errors)}`);
    }
    if (options.preview) {
      await verifyPreview(target);
    } else {
      await verifyCanvas(target);
      current = target;
    }
    const verified = await page.evaluate(() => performance.now() - window.navigationBenchmark.debug().clicks[0]);
    return {
      role,
      target: { pageId: target.pageId, screenId: target.screenId, probeNodeId: target.probeNodeId, name: target.name },
      ...browser,
      ...requests,
      readyFromFinalActionMs: browser.readyMs - browser.actionsMs.at(-1),
      canvasInteractionVerifiedMs: options.preview ? null : verified,
      previewInteractionVerifiedMs: options.preview ? verified : null,
      rendererTaskCpuMs: Number.isFinite(cpuAfter.TaskDuration) && Number.isFinite(cpuBefore.TaskDuration)
        ? (cpuAfter.TaskDuration - cpuBefore.TaskDuration) * 1000 : null,
      rendererJsHeapUsedBytes: cpuAfter.JSHeapUsedSize ?? null,
      driverWindowMs: performance.now() - started
    };
  }

  const firstOnPage = target => screens.find(screen => screen.pageId === target.pageId);
  const open = async () => {
    if (current) await click(homeLink);
    await waitForCatalog();
    return measure('open', screens[0], [catalogLink]);
  };
  async function select(target, role, options = {}) {
    if (!current) await open();
    if (!target || current === target) throw new Error(`Expected a different target for ${role}`);
    const actions = current.pageId === target.pageId ? [screenButton(target)] : [pageButton(target)];
    if (current.pageId !== target.pageId && firstOnPage(target) !== target) actions.push(screenButton(target));
    return measure(role, target, actions, options);
  }
  async function resetToFirst() {
    if (!current) await open();
    else if (current !== screens[0]) await select(screens[0], 'prepare');
  }
  async function edit() {
    const started = performance.now();
    const newText = 'Navigation edit verification';
    const field = page.locator('#visual-property-text');
    if (await field.inputValue() !== screens[0].name) throw new Error('Edit must start from the original fixture');
    await field.fill(newText);
    await check(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
    await check(page.locator('#revision')).toContainText(`ревизия ${identity.revision + 1}`);
    await check(page.locator(probeNode(screens[0]) + ' > .visual-surface')).toHaveText(newText);
    editedText = newText;
    return performance.now() - started;
  }
  return {
    waitForCatalog, open, select, resetToFirst, edit, screens,
    firstScreens: screens.filter(screen => firstOnPage(screen) === screen),
    imageScreens: [...screens].filter(screen => screen.images > 0).sort((a, b) => b.images - a.images),
    rush: (targets) => measure('rapid', targets.at(-1), targets.map(pageButton)),
    preview: async () => {
      const result = await measure('preview', current, ['#open-preview'], { preview: true });
      await click('#close-preview');
      await checkVisible(page.locator(probeNode(current)));
      return result;
    }
  };
}

const setup = navigation => navigation.resetToFirst();
const noop = async () => {};
const dto = steps => ({ steps });
const rows = [
  {
    id: '01', name: 'Первое открытие документа', setup: noop, prime: navigation => navigation.open(),
    execute: async navigation => dto([await navigation.open()])
  },
  {
    id: '02', name: 'Экраны одной страницы', setup,
    async execute(navigation) {
      const [a, b] = navigation.screens;
      if (a.pageId !== b?.pageId) throw new Error('Scenario 02 requires two screens on the first page');
      await navigation.resetToFirst();
      return dto([await navigation.select(b, 'samePage')]);
    }
  },
  {
    id: '03', name: 'Экраны разных страниц', setup,
    async execute(navigation) {
      await navigation.resetToFirst();
      return dto([await navigation.select(navigation.firstScreens[1], 'crossPage')]);
    }
  },
  {
    id: '04', name: 'Посещение всех страниц', setup: noop,
    async execute(navigation) {
      const steps = [await navigation.open()];
      for (const target of navigation.firstScreens.slice(1)) steps.push(await navigation.select(target, 'visitPage'));
      return dto(steps);
    }
  },
  {
    id: '05', name: 'Переключение A → B → A → B', setup,
    async execute(navigation) {
      const a = navigation.screens[0], b = navigation.firstScreens[1];
      await navigation.resetToFirst();
      return dto([
        await navigation.select(b, 'firstB'),
        await navigation.select(a, 'returnA'),
        await navigation.select(b, 'repeatB')
      ]);
    }
  },
  {
    id: '06', name: 'Случайные экраны с фиксированным seed', setup,
    primeEachTarget: true,
    async prime(navigation, target) {
      await navigation.resetToFirst();
      await navigation.select(target, 'prepareRandom');
    },
    async execute(navigation, target) {
      await navigation.resetToFirst();
      return dto([await navigation.select(target, 'random')]);
    }
  },
  {
    id: '07', name: 'Быстрое переключение экранов', setup,
    async execute(navigation) {
      const [, b, c] = navigation.firstScreens;
      if (!c) throw new Error('Scenario 07 requires at least three pages');
      await navigation.resetToFirst();
      return dto([await navigation.rush([b, c, b])]);
    }
  },
  {
    id: '08', name: 'Изменение элемента и возврат', setup, reset: true,
    async prime(navigation) {
      await navigation.resetToFirst();
      await navigation.select(navigation.firstScreens[1], 'prepare');
      await navigation.resetToFirst();
    },
    async execute(navigation) {
      const editConfirmedMs = await navigation.edit();
      return {
        editConfirmedMs,
        steps: [
          await navigation.select(navigation.firstScreens[1], 'afterEdit'),
          await navigation.select(navigation.screens[0], 'returnEdited')
        ]
      };
    }
  },
  {
    id: '09', name: 'Переключение между экранами с изображениями', setup,
    async execute(navigation) {
      const [a, b] = navigation.imageScreens;
      await navigation.resetToFirst();
      await navigation.select(a, 'prepareImages', { images: true });
      return dto([await navigation.select(b, 'imageScreen', { images: true })]);
    }
  },
  {
    id: '10', name: 'Preview с кастомными Control Templates', setup,
    async execute(navigation) {
      await navigation.resetToFirst();
      return dto([await navigation.preview()]);
    }
  },
  {
    id: '11', name: 'Повторный обход страниц в одном открытом документе',
    async setup(navigation) {
      await navigation.open();
      await navigation.select(navigation.firstScreens.at(-1), 'prepare');
    },
    async execute(navigation) {
      const steps = [];
      for (const target of navigation.firstScreens) steps.push(await navigation.select(target, 'visitPage'));
      return dto(steps);
    }
  }
];
const benchmarkScenarios = new Map(rows.map(row => [row.id, row]));

module.exports = { createNavigation, benchmarkScenarios, seedStream };
