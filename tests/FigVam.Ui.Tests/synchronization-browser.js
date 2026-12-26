const { expect } = require('@playwright/test');
const { installNavigationObserver, requestRecorder } = require('./navigation-browser');
const { createNavigation } = require('./navigation-scenarios');

const viewport = { width: 1500, height: 1000 };
const textField = '#visual-property-text';

function installSynchronizationObserver({ observeEvents, interruptibleStream }) {
  let step;
  let streamEnds = 0;
  let disconnectStream;
  const originalFetch = window.fetch;
  if (observeEvents) window.fetch = async (...args) => {
    let response = await originalFetch(...args);
    if (new URL(response.url).pathname.endsWith('/events') && response.ok) {
      if (interruptibleStream) {
      const source = response.body.getReader();
      let closed = false;
      const body = new ReadableStream({
        start(controller) {
          disconnectStream = () => { if (!closed) { closed = true; controller.close(); void source.cancel(); } };
        },
        async pull(controller) {
          try {
            const chunk = await source.read();
            if (closed) return;
            if (chunk.done) { closed = true; controller.close(); } else controller.enqueue(chunk.value);
          } catch (error) { if (!closed) { closed = true; controller.error(error); } }
        },
        cancel() { closed = true; return source.cancel(); }
      });
      const originalUrl = response.url;
      response = new Response(body, { status: response.status, statusText: response.statusText, headers: response.headers });
      Object.defineProperty(response, 'url', { value: originalUrl });
      }
      const reader = response.clone().body.getReader();
      const decoder = new TextDecoder();
      (async () => {
        let pending = '';
        while (true) {
          const { value, done } = await reader.read();
          if (done) break;
          pending += decoder.decode(value, { stream: true }).replace(/\r\n/g, '\n');
          let end;
          while ((end = pending.indexOf('\n\n')) >= 0) {
            const frame = pending.slice(0, end);
            pending = pending.slice(end + 2);
            const type = frame.match(/^event: (.*)$/m)?.[1];
            const data = frame.match(/^data: (.*)$/m)?.[1];
            if (step && type === 'CHANGE') step.events.push(JSON.parse(data));
          }
        }
      })().catch(error => { if (step) step.streamError = String(error); }).finally(() => { streamEnds++; });
    }
    return response;
  };
  const pick = target => document.querySelector('#screen-boundary [data-visual-node="' + target.probeNodeId + '"]');
  const probeMutations = new MutationObserver(records => {
    step.mutations += records.length;
  });
  function observe() {
    requestAnimationFrame(observe);
    if (!step || step.readyAt) return;
    const { target, revision, text, renamedScreen, previewText, previewColor } = step;
    const wrapper = pick(target);
    const surface = wrapper?.querySelector(':scope > .visual-surface');
    const row = document.querySelector('#layers [role=treeitem][data-id="' + target.probeNodeId + '"]');
    const selection = document.querySelector('#screens [data-screen-id="' + target.screenId + '"][aria-pressed=true]');
    const status = document.getElementById('revision')?.textContent;
    const field = document.getElementById('visual-property-text');
    const visible = element => element?.checkVisibility({ checkVisibilityCSS: true });
    const renamed = renamedScreen && document.querySelector('#screens [data-screen-id="' + renamedScreen.id + '"]');
    const nameReady = !renamedScreen || (visible(renamed) && renamed.textContent.includes(renamedScreen.name));
    const preview = document.querySelector('#preview-viewport');
    const previewTextReady = !previewText || (visible(preview) && [...preview.querySelectorAll('.visual-surface')].some(element =>
      visible(element) && element.textContent.trim() === previewText) &&
      document.querySelector('#preview-render-status')?.textContent === '');
    const previewColorReady = !previewColor || (visible(preview) && [...preview.querySelectorAll('[data-visual-node]')].some(element => {
      const surface = element.querySelector(':scope > .visual-surface');
      return visible(surface) && element.textContent.includes('In review') && getComputedStyle(surface).backgroundColor === previewColor;
    }) && document.querySelector('#preview-render-status')?.textContent === '');
    const ready = selection && nameReady && previewTextReady && previewColorReady && status?.endsWith('ревизия ' + revision) &&
      visible(surface) && surface.textContent.trim() === text && visible(row) &&
      row.getAttribute('aria-selected') === 'true' && field?.value === text && !field.disabled &&
      !wrapper.closest('[inert], [data-editor-locked]');
    const rect = ready ? surface.getBoundingClientRect() : null;
    const hit = previewText || previewColor ? surface : rect && document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
    step.frames = hit && surface.contains(hit) ? step.frames + 1 : 0;
    if (step.frames === 2) step.readyAt = performance.timeOrigin + performance.now();
  }
  requestAnimationFrame(observe);
  window.synchronizationBenchmark = {
    arm(config) {
      probeMutations.disconnect();
      const wrapper = pick(config.target);
      if (!wrapper) throw new Error('Canvas probe must be rendered before arming');
      step = { ...config, wrapper, frames: 0, mutations: 0, events: [] };
      probeMutations.observe(wrapper, { subtree: true, childList: true, characterData: true, attributes: true });
    },
    done() { return Boolean(step?.readyAt); },
    streamEnds() { return streamEnds; },
    disconnectStream() { if (!disconnectStream) throw new Error('No observed SSE stream'); disconnectStream(); },
    result() {
      step.mutations += probeMutations.takeRecords().length;
      probeMutations.disconnect();
      return {
        readyAt: step.readyAt,
        events: step.events, streamError: step.streamError,
        probeDomMutationRecords: step.mutations,
        probeWrapperReplaced: step.wrapper !== pick(step.target)
      };
    }
  };
}

function recordNetwork(page, cdp, captureRecovery) {
  let active;
  const events = path => path.endsWith('/events');
  function epochMs(timing, timestamp) {
    return timing.wallTime * 1000 + (timestamp - timing.timestamp) * 1000;
  }
  cdp.on('Network.requestWillBeSent', event => {
    if (!active || !/^https?:/.test(event.request.url)) return;
    const url = new URL(event.request.url);
    active.requests.set(event.requestId, {
      method: event.request.method, path: url.pathname, query: Object.fromEntries(url.searchParams),
      requestBodyBytes: event.request.postData !== undefined ? Buffer.byteLength(event.request.postData)
        : event.request.hasPostData ? null : 0,
      startedAt: event.wallTime * 1000, timing: { wallTime: event.wallTime, timestamp: event.timestamp }
    });
  });
  cdp.on('Network.responseReceived', event => {
    const request = active?.requests.get(event.requestId);
    if (!request) return;
    request.status = event.response.status;
    request.responseAt = epochMs(request.timing, event.timestamp);
    request.diskCache = event.response.fromDiskCache;
    request.sse = event.response.mimeType === 'text/event-stream';
  });
  cdp.on('Network.requestServedFromCache', ({ requestId }) => {
    const request = active?.requests.get(requestId);
    if (request) request.servedFromCache = true;
  });
  cdp.on('Network.loadingFinished', event => {
    const request = active?.requests.get(event.requestId);
    if (!request) return;
    request.finishedAt = epochMs(request.timing, event.timestamp);
    request.receivedBytes = event.encodedDataLength;
  });
  cdp.on('Network.loadingFailed', event => {
    const request = active?.requests.get(event.requestId);
    if (!request) return;
    request.finishedAt = epochMs(request.timing, event.timestamp);
    request.error = event.errorText;
  });
  page.on('console', message => {
    if (message.text().startsWith('FigVam synchronization:')) active?.diagnostics.push(message.text());
  });
  page.on('response', response => {
    if (!active || !captureRecovery || !new URL(response.url()).pathname.endsWith('/reconnect')) return;
    const window = active;
    window.recovery.push(response.json().then(body => ({ code: body.code, revision: body.revision,
      events: Array.isArray(body.events) ? body.events.length : null, snapshot: Boolean(body.snapshot) }))
      .catch(error => ({ error: String(error) })));
  });
  return {
    start() { active = { requests: new Map(), diagnostics: [], recovery: [] }; },
    snapshot() {
      return [...active.requests.values()].map(({ timing, ...request }) => ({
        ...request, sse: request.sse ?? events(request.path)
      }));
    },
    diagnostics() { return active.diagnostics; },
    recovery() { return Promise.all(active.recovery); },
    stop() { active = undefined; }
  };
}

async function openClient(browser, server, bearer, fixture, timeout, observeEvents = false, interruptibleStream = false) {
  const context = await browser.newContext({ locale: 'ru-RU', viewport, serviceWorkers: 'block' });
  try {
    await context.addInitScript(installNavigationObserver);
    await context.addInitScript(installSynchronizationObserver, { observeEvents, interruptibleStream });
    const page = await context.newPage();
    page.setDefaultTimeout(timeout);
    await page.goto(server.url + '/', { waitUntil: 'domcontentloaded' });
    await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
    await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
    const cdp = await context.newCDPSession(page);
    await cdp.send('Performance.enable');
    await cdp.send('Network.enable');
    const network = recordNetwork(page, cdp, interruptibleStream);
    const rateLimited = [];
    page.on('response', response => {
      if (response.status() === 429) rateLimited.push(new URL(response.url()).pathname);
    });
    const live = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/events') &&
      response.ok() && response.headers()['content-type']?.startsWith('text/event-stream'));
    const navigation = createNavigation(page, cdp, requestRecorder(page), fixture, timeout);
    await Promise.all([live, navigation.open()]);
    return { page, context, network, cdp, rateLimited };
  } catch (error) {
    await context.close();
    throw error;
  }
}

async function selectProbe(client, target, text, timeout) {
  await client.page.locator('#screens [data-screen-id="' + target.screenId + '"]').click();
  const surface = client.page.locator('#screen-boundary [data-visual-node="' + target.probeNodeId + '"] > .visual-surface');
  await expect(surface).toHaveText(text, { timeout });
  await surface.click();
  await expect(client.page.locator(textField)).toHaveValue(text, { timeout });
  await expect(client.page.locator(textField)).toBeEnabled({ timeout });
}

async function browserLayoutCount(client) {
  const { metrics } = await client.cdp.send('Performance.getMetrics');
  return metrics.find(metric => metric.name === 'LayoutCount')?.value ?? null;
}

async function arm(client, target, revision, text, renamedScreen, previewText, previewColor) {
  const layouts = await browserLayoutCount(client);
  await client.page.evaluate(config => window.synchronizationBenchmark.arm(config), { target, revision, text, renamedScreen, previewText, previewColor });
  client.network.start();
  return layouts;
}

async function waitForDisplay(client, timeout) {
  await client.page.waitForFunction(() => window.synchronizationBenchmark.done(), null, { timeout });
  return client.page.evaluate(() => window.synchronizationBenchmark.result());
}

function receivedRequests(client, cutoff) {
  return client.network.snapshot().filter(request => request.startedAt <= cutoff);
}

async function finish(client, display, layoutsBefore, cutoff, timeout) {
  await expect.poll(() => receivedRequests(client, cutoff).filter(request => !request.sse && !request.finishedAt),
    { timeout, message: 'HTTP requests started by the readiness boundary must settle' }).toEqual([]);
  const requests = receivedRequests(client, cutoff);
  const diagnostics = client.network.diagnostics().slice();
  const recovery = await client.network.recovery();
  client.network.stop();
  const layouts = await browserLayoutCount(client);
  return { ...display, browserLayoutCount: layouts === null || layoutsBefore === null ? null : layouts - layoutsBefore,
    diagnostics, recovery, requests };
}

module.exports = { arm, finish, openClient, selectProbe, textField, viewport, waitForDisplay };
