function installNavigationObserver() {
  performance.setResourceTimingBufferSize(10000);
  const longTasks = PerformanceObserver.supportedEntryTypes.includes('longtask') ? [] : null;
  const observer = longTasks === null ? null : new PerformanceObserver(list => {
    longTasks.push(...list.getEntries());
  });
  observer?.observe({ type: 'longtask', buffered: true });

  let step;
  document.addEventListener('click', event => {
    if (!step || !event.isTrusted) return;
    const selector = step.actions[step.clicks.length];
    if (selector && event.target instanceof Element && event.target.closest(selector)) {
      if (!step.clicks.length) {
        performance.clearResourceTimings();
        observer?.takeRecords();
        if (longTasks) longTasks.length = 0;
      }
      step.clicks.push(performance.now());
    }
  }, true);

  window.addEventListener('figvam-navigation-profile-data-ready', event => {
    if (step && step.clicks.length === step.actions.length && !step.end &&
      event.detail.preview === step.preview && event.detail.screens.at(-1) === step.target.screenId) {
      step.mainDataReady ??= performance.now();
    }
  });

  function visible(element) {
    return !!element?.getBoundingClientRect().width && element.checkVisibility({ checkVisibilityCSS: true });
  }

  function hitTestable(element) {
    const { left, top, width, height } = element.getBoundingClientRect();
    const hit = document.elementFromPoint(left + width / 2, top + height / 2);
    return !!hit && element.contains(hit);
  }

  function observe() {
    requestAnimationFrame(observe);
    if (!step?.clicks.length || step.clicks.length !== step.actions.length || step.end) return;
    const now = performance.now();
    const { screenId, pageId, probeNodeId, numericInputId, tabControlId } = step.target;
    const design = document.querySelector('#screen-boundary');
    const root = step.preview ? document.querySelector(`#preview-viewport [data-preview-screen="${screenId}"]`) : design;
    const probe = root?.querySelector(`[data-visual-node="${probeNodeId}"] > .visual-surface`);
    const row = document.querySelector(`#layers [role=treeitem][data-id="${probeNodeId}"]`);
    const active = step.preview || (
      document.querySelector(`#pages [data-page-id="${pageId}"][aria-pressed=true]`) &&
      document.querySelector(`#screens [data-screen-id="${screenId}"][aria-pressed=true]`));
    const displayed = active && visible(probe) && probe.textContent.trim() === step.text;
    const layersReady = !step.preview && active && visible(row);
    const canvasReady = displayed && hitTestable(probe) && !probe.closest('[data-editor-locked], [inert]');
    step.displayFrames = displayed ? step.displayFrames + 1 : 0;
    // Two frame observations allow a rendering opportunity between them.
    if (step.displayFrames >= 2) step.displayed ??= now;
    if (layersReady) step.layers ??= now;
    if (canvasReady && !step.preview) step.canvas ??= now;
    if (displayed && step.images) {
      const images = [...root.querySelectorAll('img[data-asset-id]')];
      if (images.length && images.every(image => image.complete && image.naturalWidth > 0)) step.imagesReady ??= now;
    }
    if (displayed && step.preview) {
      const numeric = root.querySelector(`[data-visual-node="${numericInputId}"]`);
      const tab = root.querySelector(`[data-visual-node="${tabControlId}"] [role=tab] [data-template-visual]`);
      const increment = numeric?.querySelector('[data-control-part=Increment]');
      if (visible(increment) && visible(tab) && increment.getAttribute('aria-disabled') === 'false') step.templates ??= now;
    }
    if (step.displayFrames >= 2 && (step.preview ? step.templates : canvasReady && layersReady) &&
      (!step.images || step.imagesReady)) step.end = now;
  }
  requestAnimationFrame(observe);

  window.navigationBenchmark = {
    arm(config) { step = { ...config, clicks: [], displayFrames: 0 }; },
    done() { return Boolean(step?.end); },
    debug() { return step; },
    result() {
      const { displayed, canvas, layers, imagesReady, templates, mainDataReady, end, clicks } = step;
      const start = clicks[0];
      const elapsed = timestamp => timestamp == null ? null : timestamp - start;
      const resources = performance.getEntriesByType('resource')
        .filter(entry => entry.startTime >= start && entry.responseEnd <= end)
        .map(entry => ({
          path: new URL(entry.name).pathname,
          type: entry.initiatorType,
          startMs: elapsed(entry.startTime),
          endMs: elapsed(entry.responseEnd),
          transferBytes: entry.transferSize,
          encodedBodyBytes: entry.encodedBodySize,
          decodedBodyBytes: entry.decodedBodySize,
          deliveryType: entry.deliveryType || null
        }));
      if (observer) longTasks.push(...observer.takeRecords());
      const tasks = longTasks?.filter(entry => entry.startTime < end && entry.startTime + entry.duration > start);
      return {
        actionsMs: clicks.map(elapsed),
        screenDisplayedMs: elapsed(displayed),
        canvasHitTestableMs: elapsed(canvas),
        layersReadyMs: elapsed(layers),
        imagesReadyMs: elapsed(imagesReady),
        previewTemplatesReadyMs: elapsed(templates),
        mainDataReadyMs: elapsed(mainDataReady),
        readyMs: elapsed(end),
        resources,
        transferBytes: resources.reduce((total, entry) => total + entry.transferBytes, 0),
        longTasks: tasks?.map(task => ({ startMs: elapsed(task.startTime), durationMs: task.duration })) ?? null,
        longTaskCount: tasks?.length ?? null
      };
    }
  };
}

function requestRecorder(page, profile = false) {
  let active;
  const pending = new Map();
  page.on('request', request => {
    if (!active || !/^https?:/.test(request.url())) return;
    const url = new URL(request.url());
    const query = Object.fromEntries([...url.searchParams]
      .filter(([key]) => ['limit', 'offset', 'revision', 'screenId', 'parentId', 'theme', 'variantId', 'fields'].includes(key)));
    const sample = {
      method: request.method(),
      path: url.pathname,
      query,
      resourceType: request.resourceType(),
      startMs: performance.now() - active.start,
      state: 'pending'
    };
    active.requests.push(sample);
    pending.set(request, sample);
  });
  const complete = (request, state) => {
    const sample = pending.get(request);
    if (!sample) return;
    sample.state = state;
    sample.endMs = performance.now() - active.start;
    if (state === 'failed') sample.error = request.failure()?.errorText;
    pending.delete(request);
  };
  page.on('response', response => {
    const sample = pending.get(response.request());
    if (!sample) return;
    sample.status = response.status();
    if (profile) sample.profileId = response.headers()['x-figvam-navigation-profile'] ?? null;
  });
  page.on('requestfinished', request => complete(request, 'finished'));
  page.on('requestfailed', request => complete(request, 'failed'));
  return {
    start() { active = { start: performance.now(), requests: [] }; },
    lastRequests() { return active?.requests.slice(-12) ?? []; },
    stop() {
      const requests = active?.requests ?? [];
      active = null;
      pending.clear();
      return { httpRequestCount: requests.length, requests };
    }
  };
}

function summarize(values) {
  const numbers = values.filter(Number.isFinite).sort((a, b) => a - b);
  if (!numbers.length) return null;
  const middle = Math.floor(numbers.length / 2);
  return {
    count: numbers.length,
    min: numbers[0],
    mean: numbers.reduce((sum, value) => sum + value, 0) / numbers.length,
    p50: numbers.length % 2 ? numbers[middle] : (numbers[middle - 1] + numbers[middle]) / 2,
    p95: numbers[Math.ceil(numbers.length * .95) - 1],
    max: numbers.at(-1)
  };
}

module.exports = { installNavigationObserver, requestRecorder, summarize };
