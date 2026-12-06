const { execFileSync } = require('node:child_process');
const { createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');
const { parseArgs } = require('node:util');
const { chromium } = require('@playwright/test');
const { bearer, loadFixture, startServer } = require('./run-navigation-benchmark');
const { summarize } = require('./navigation-browser');
const { createDemo } = require('./demo-overlay');
const { arm, finish, openClient, selectProbe, textField, viewport, waitForDisplay } = require('./synchronization-browser');
const { openMcp } = require('./synchronization-mcp');

const scenarios = {
  '01': 'Изменение свойства элемента активного экрана',
  '02': 'Изменение независимого неактивного экрана',
  '03': 'Серия команд через MCP',
  '04': 'Атомарный пакет через MCP',
  '05': 'Изменение общего вложенного компонента'
};
const documentRoute = /^\/api\/v1\/documents\/[^/]+/;
const catalogRoute = /^\/(pages|assets|tokens|styles|components|datasets|scenarios|versions)$|^\/pages\/[^/]+\/screens$|^\/screens\/[^/]+\/variants$/;
const read = request => request.method === 'GET';
const route = request => request.path.replace(documentRoute, '');

function measureClient(client, activeScreen) {
  const normal = client.requests.filter(request => !request.sse);
  const catalogReads = normal.filter(request => read(request) && catalogRoute.test(route(request)));
  const activeNodes = normal.filter(request => read(request) &&
    ((route(request) === '/nodes' && request.query.screenId === activeScreen.screenId) ||
      route(request) === '/nodes/' + activeScreen.probeNodeId));
  const activeLayout = normal.filter(request => read(request) && route(request) === '/screens/' + activeScreen.screenId + '/layout');
  const transfer = normal.filter(request => Number.isFinite(request.receivedBytes));
  const cacheHits = normal.filter(request => request.diskCache || request.servedFromCache);
  return {
    ...client,
    httpRequests: normal.length,
    responseTransferBytes: transfer.reduce((total, request) => total + request.receivedBytes, 0),
    responsesWithKnownTransferBytes: transfer.length,
    requestBodyBytes: normal.every(request => request.requestBodyBytes !== null)
      ? normal.reduce((total, request) => total + request.requestBodyBytes, 0) : null,
    sseConnectionRequests: client.requests.length - normal.length,
    browserHttpCacheHits: cacheHits.length,
    catalogReads: catalogReads.map(request => request.path),
    activeNodeReads: activeNodes.length,
    activeLayoutReads: activeLayout.length,
    fullReadSignature: hasFullReadSignature(catalogReads)
  };
}

function hasFullReadSignature(reads) {
  return reads.some(request => route(request) === '/pages') &&
    reads.some(request => /^\/pages\/[^/]+\/screens$/.test(route(request))) &&
    reads.some(request => route(request) === '/tokens') &&
    reads.some(request => route(request) === '/styles');
}

function measureMcpObserver(traffic, target, commands) {
  const client = measureClient(traffic, target);
  const readsByRevision = Object.groupBy(traffic.requests.filter(request => read(request) && !request.sse),
    request => request.query.revision ?? 'unpinned');
  const seriesRevisions = new Set(commands.map(command => String(command.revision)));
  return {
    ...client,
    fullReadSignatureRevisions: commands.filter(command => hasFullReadSignature(readsByRevision[command.revision] ?? []))
      .map(command => command.revision),
    otherFullReadSignatureGroups: Object.entries(readsByRevision)
      .filter(([revision, reads]) => !seriesRevisions.has(revision) && hasFullReadSignature(reads))
      .map(([revision]) => revision)
  };
}

async function mcpOperation(mcp, first, second, active, inactive, revision, value, timeout) {
  const text = { active: value + ' A', inactive: value + ' B' };
  const renamedScreen = { id: active.screenId, name: value + ' Screen' };
  const [firstLayouts, secondLayouts] = await Promise.all([
    arm(first, active, revision, text.active, renamedScreen),
    arm(second, inactive, revision, text.inactive, renamedScreen)
  ]);
  const commands = [];
  for (const [screen, expectedText] of [[active, text.active], [inactive, text.inactive]]) {
    const expectedRevision = revision - 3 + commands.length;
    commands.push(await mcp.command('set_node_properties',
      { nodeId: screen.probeNodeId, properties: { text: expectedText }, expectedRevision }, expectedRevision + 1));
  }
  commands.push(await mcp.command('rename_screen', { screenId: renamedScreen.id, name: renamedScreen.name }, revision));
  const [firstDisplay, secondDisplay] = await Promise.all([waitForDisplay(first, timeout), waitForDisplay(second, timeout)]);
  const readyAt = Math.max(firstDisplay.readyAt, secondDisplay.readyAt);
  const [firstTraffic, secondTraffic] = await Promise.all([
    finish(first, firstDisplay, firstLayouts, readyAt, timeout),
    finish(second, secondDisplay, secondLayouts, readyAt, timeout)
  ]);
  const errors = [...firstTraffic.requests, ...secondTraffic.requests].filter(request => request.status >= 400);
  if (errors.length) throw new Error('HTTP errors during MCP series: ' + JSON.stringify(errors));
  const acknowledgedAt = commands.at(-1).acknowledgedAt;
  return {
    revision, text, renamedScreen, acknowledgedAt, readyAt, latencyMs: Math.max(0, readyAt - acknowledgedAt),
    signedLatencyMs: readyAt - acknowledgedAt, seriesToDisplayMs: readyAt - commands[0].startedAt,
    mcp: { commands, httpRequests: commands.length,
      requestBodyBytes: commands.reduce((sum, command) => sum + command.requestBodyBytes, 0),
      responseBodyBytes: commands.reduce((sum, command) => sum + command.responseBodyBytes, 0) },
    firstObserver: measureMcpObserver(firstTraffic, active, commands),
    secondObserver: measureMcpObserver(secondTraffic, inactive, commands)
  };
}

async function batchOperation(mcp, first, second, active, inactive, revision, value, timeout) {
  const text = { active: value + ' A', inactive: value + ' B' };
  const renamedScreen = { id: active.screenId, name: value + ' Screen' };
  const [firstLayouts, secondLayouts] = await Promise.all([
    arm(first, active, revision, text.active, renamedScreen),
    arm(second, inactive, revision, text.inactive, renamedScreen)
  ]);
  const operations = [
    { id: 'active', command: 'set_node_properties', arguments: { nodeId: active.probeNodeId, properties: { text: text.active } } },
    { id: 'inactive', command: 'set_node_properties', arguments: { nodeId: inactive.probeNodeId, properties: { text: text.inactive } } },
    { id: 'screen', command: 'rename_screen', arguments: { screenId: active.screenId, name: renamedScreen.name } }
  ];
  const command = await mcp.command('execute_batch', { expectedRevision: revision - 1, operations }, revision);
  const [firstDisplay, secondDisplay] = await Promise.all([waitForDisplay(first, timeout), waitForDisplay(second, timeout)]);
  const readyAt = Math.max(firstDisplay.readyAt, secondDisplay.readyAt);
  const [firstTraffic, secondTraffic] = await Promise.all([
    finish(first, firstDisplay, firstLayouts, readyAt, timeout),
    finish(second, secondDisplay, secondLayouts, readyAt, timeout)
  ]);
  for (const traffic of [firstTraffic, secondTraffic]) {
    const errors = traffic.requests.filter(request => request.status >= 400);
    if (errors.length) throw new Error('HTTP errors during batch: ' + JSON.stringify(errors));
    const revisions = traffic.events.map(event => event.revision);
    if (traffic.streamError) throw new Error('SSE observer failed: ' + traffic.streamError);
    if (revisions.length !== 1 || revisions[0] !== revision) {
      throw new Error('Expected exactly one published final revision: ' + JSON.stringify(traffic.events));
    }
  }
  return {
    revision, text, renamedScreen, acknowledgedAt: command.acknowledgedAt, readyAt,
    latencyMs: Math.max(0, readyAt - command.acknowledgedAt), signedLatencyMs: readyAt - command.acknowledgedAt,
    seriesToDisplayMs: readyAt - command.startedAt,
    mcp: { commands: [command], httpRequests: 1, requestBodyBytes: command.requestBodyBytes, responseBodyBytes: command.responseBodyBytes },
    firstObserver: measureMcpObserver(firstTraffic, active, [command]),
    secondObserver: measureMcpObserver(secondTraffic, inactive, [command])
  };
}

async function componentOperation(mcp, first, second, active, inactive, componentNodeId, revision, value, timeout) {
  const [firstLayouts, secondLayouts] = await Promise.all([
    arm(first, active, revision, active.name, null, value),
    arm(second, inactive, revision, inactive.name)
  ]);
  const command = await mcp.command('set_node_properties',
    { nodeId: componentNodeId, properties: { text: value }, expectedRevision: revision - 1 }, revision);
  const [firstDisplay, secondDisplay] = await Promise.all([waitForDisplay(first, timeout), waitForDisplay(second, timeout)]);
  const readyAt = Math.max(firstDisplay.readyAt, secondDisplay.readyAt);
  const [firstTraffic, secondTraffic] = await Promise.all([
    finish(first, firstDisplay, firstLayouts, readyAt, timeout), finish(second, secondDisplay, secondLayouts, readyAt, timeout)
  ]);
  const errors = [...firstTraffic.requests, ...secondTraffic.requests].filter(request => request.status >= 400);
  if (errors.length) throw new Error('HTTP errors during component edit: ' + JSON.stringify(errors));
  return { revision, text: value, acknowledgedAt: command.acknowledgedAt, readyAt,
    latencyMs: Math.max(0, readyAt - command.acknowledgedAt), signedLatencyMs: readyAt - command.acknowledgedAt,
    seriesToDisplayMs: readyAt - command.startedAt,
    mcp: { commands: [command], httpRequests: 1, requestBodyBytes: command.requestBodyBytes, responseBodyBytes: command.responseBodyBytes },
    firstObserver: measureMcpObserver(firstTraffic, active, [command]),
    secondObserver: measureMcpObserver(secondTraffic, inactive, [command]) };
}

async function operation(writer, observer, active, target, revision, text, timeout) {
  const [writerLayouts, observerLayouts] = await Promise.all([
    arm(writer, target, revision, text),
    observer && arm(observer, active, revision, active.name)
  ]);
  const field = writer.page.locator(textField);
  await field.fill(text);
  await field.press('Tab');
  try {
    const [writerDisplay, observerDisplay] = await Promise.all([
      waitForDisplay(writer, timeout),
      observer && waitForDisplay(observer, timeout)
    ]);
    const readyAt = Math.max(writerDisplay.readyAt, observerDisplay?.readyAt ?? -Infinity);
    const [writerTraffic, observerTraffic] = await Promise.all([
      finish(writer, writerDisplay, writerLayouts, readyAt, timeout),
      observer && finish(observer, observerDisplay, observerLayouts, readyAt, timeout)
    ]);
    const writes = writerTraffic.requests.filter(request => request.method === 'POST' &&
      route(request) === '/commands/set-node-properties');
    if (writes.length !== 1 || writes[0].status < 200 || writes[0].status >= 300 || !writes[0].responseAt) {
      throw new Error('Expected exactly one successful property command: ' + JSON.stringify(writes));
    }
    const clients = [writerTraffic, observerTraffic].filter(Boolean);
    const errors = clients.flatMap(client => client.requests.filter(request => request.status >= 400));
    if (errors.length) throw new Error('HTTP errors during operation: ' + JSON.stringify(errors));
    if (observer) {
      // Check the changed screen after the traffic window, while keeping navigation out of the measured edit.
      await selectProbe(observer, target, text, timeout);
      await selectProbe(observer, active, active.name, timeout);
    }
    const acknowledgedAt = writes[0].responseAt;
    return {
      revision, text, acknowledgedAt, readyAt, latencyMs: Math.max(0, readyAt - acknowledgedAt),
      signedLatencyMs: readyAt - acknowledgedAt,
      writer: measureClient(writerTraffic, target),
      observer: observerTraffic ? measureClient(observerTraffic, active) : null,
      observedEditedValue: observer ? text : null
    };
  } catch (error) {
    const state = await Promise.all([writer, observer].filter(Boolean).map(client => client.page.evaluate(() => ({
      revision: document.querySelector('#revision')?.textContent,
      field: document.querySelector('#visual-property-text')?.value,
      status: document.querySelector('#visual-inspector-status')?.textContent,
      error: document.querySelector('#error')?.textContent
    })).catch(() => null)));
    throw new Error(`Revision ${revision}: ${error.message}\nEditor states: ${JSON.stringify(state)}`, { cause: error });
  }
}

async function runSeries(browser, options, fixture, series, checkpoint) {
  const { active, inactive } = series.targets;
  const target = series.scenario === '02' ? inactive : active;
  const server = await startServer(options.server, fixture.database);
  let writer, observer;
  try {
    writer = await openClient(browser, server, bearer, fixture, options.timeoutMs, series.scenario === '04');
    if (series.scenario !== '01') observer = await openClient(browser, server, bearer, fixture, options.timeoutMs, series.scenario === '04');
    await selectProbe(writer, target, target.name, options.timeoutMs);
    let mcp;
    if (['03', '04', '05'].includes(series.scenario)) {
      await selectProbe(observer, inactive, inactive.name, options.timeoutMs);
      mcp = await openMcp(writer.page, server, options.timeoutMs);
      series.mcp = { protocolVersion: mcp.protocolVersion, initializeContentType: mcp.initializeContentType };
      if (series.scenario === '05') {
        await writer.page.getByRole('button', { name: 'Preview', exact: true }).click();
        await writer.page.locator('#preview-viewport').getByText('In review', { exact: true }).first().waitFor();
      }
    }
    const demo = createDemo(writer.page, options.warmups + options.iterations, { enabled: options.demo });
    for (let index = 0; index < options.warmups + options.iterations; index++) {
      const revision = fixture.identity.revision + (index + 1) * (series.scenario === '03' ? 3 : 1);
      const phase = index < options.warmups ? 'warmup' : 'measurement';
      await demo.step(series.name, fixture.identity.shape.name + ' · ' + (index + 1));
      const value = 'Synchronization ' + String(index + 1).padStart(3, '0');
      const sample = mcp
        ? series.scenario === '05'
          ? await componentOperation(mcp, writer, observer, active, inactive, fixture.structure.synchronization.componentTextNodeId, revision, value, options.timeoutMs)
          : await (series.scenario === '04' ? batchOperation : mcpOperation)(mcp, writer, observer, active, inactive, revision, value, options.timeoutMs)
        : await operation(writer, observer, active, target, revision, value, options.timeoutMs);
      series.samples.push({ phase, ...sample });
      series.summary = summarizeSeries(series);
      await checkpoint();
      const rateLimited = [...writer.rateLimited, ...(observer?.rateLimited ?? [])];
      if (rateLimited.length) throw new Error('HTTP 429 in browser: ' + JSON.stringify(rateLimited));
    }
  } finally {
    try { await Promise.all([writer?.context.close(), observer?.context.close()]); }
    finally { await server.close(); }
  }
}

function summarizeSeries(series) {
  const samples = series.samples.filter(sample => sample.phase === 'measurement');
  const stats = (client, metric) => summarize(samples.map(sample => sample[client]?.[metric]));
  if (['03', '04', '05'].includes(series.scenario)) {
    const observerStats = observer => ({
      httpRequests: stats(observer, 'httpRequests'),
      responseTransferBytes: stats(observer, 'responseTransferBytes'),
      activeLayoutReads: stats(observer, 'activeLayoutReads'),
      browserLayoutCount: stats(observer, 'browserLayoutCount'),
      browserHttpCacheHits: stats(observer, 'browserHttpCacheHits'),
      probeDomMutationRecords: stats(observer, 'probeDomMutationRecords'),
      probeWrappersReplaced: samples.filter(sample => sample[observer].probeWrapperReplaced).length,
      revisionsWithFullReadSignature: samples.flatMap(sample => sample[observer].fullReadSignatureRevisions).length,
      seriesWithFullReadOnEveryRevision: samples.filter(sample =>
        sample[observer].fullReadSignatureRevisions.length === sample.mcp.commands.length).length,
      otherFullReadSignatureGroups: samples.flatMap(sample => sample[observer].otherFullReadSignatureGroups).length
    });
    return {
      latencyMs: summarize(samples.map(sample => sample.latencyMs)),
      signedLatencyMs: summarize(samples.map(sample => sample.signedLatencyMs)),
      seriesToDisplayMs: summarize(samples.map(sample => sample.seriesToDisplayMs)),
      measuredRevisions: samples.reduce((sum, sample) => sum + sample.mcp.commands.length, 0),
      mcpRequests: stats('mcp', 'httpRequests'),
      mcpRequestBodyBytes: stats('mcp', 'requestBodyBytes'),
      mcpResponseBodyBytes: stats('mcp', 'responseBodyBytes'),
      firstObserver: observerStats('firstObserver'),
      secondObserver: observerStats('secondObserver')
    };
  }
  return {
    latencyMs: summarize(samples.map(sample => sample.latencyMs)),
    signedLatencyMs: summarize(samples.map(sample => sample.signedLatencyMs)),
    writerHttpRequests: stats('writer', 'httpRequests'),
    writerResponseTransferBytes: stats('writer', 'responseTransferBytes'),
    observerHttpRequests: stats('observer', 'httpRequests'),
    observerResponseTransferBytes: stats('observer', 'responseTransferBytes'),
    writerOperationsWithCatalogReads: samples.filter(sample => sample.writer.catalogReads.length).length,
    observerOperationsWithActiveNodeOrLayoutReads: series.scenario === '02' ? samples.filter(sample =>
      sample.observer.activeNodeReads || sample.observer.activeLayoutReads).length : null,
    writerOperationsWithFullReadSignature: samples.filter(sample => sample.writer.fullReadSignature).length,
    observerOperationsWithFullReadSignature: series.scenario === '02'
      ? samples.filter(sample => sample.observer.fullReadSignature).length : null
  };
}

function targets(fixture) {
  const [active, inactive] = fixture.screens;
  const sync = fixture.structure.synchronization;
  if (!fixture.identity.shape.synchronization || !sync?.dependentScreens.includes(active.screenId) ||
    !sync.independentScreens.includes(inactive?.screenId) || active.pageId !== inactive.pageId) {
    throw new Error('Expected the synchronization fixture with two independent text probes on the first page');
  }
  return { active, inactive };
}

async function main() {
  const { values } = parseArgs({ options: {
    fixture: { type: 'string', multiple: true }, server: { type: 'string' }, revision: { type: 'string' },
    output: { type: 'string' }, scenarios: { type: 'string', default: '01,02,03,04,05' },
    iterations: { type: 'string', default: '20' }, warmups: { type: 'string', default: '3' },
    'timeout-ms': { type: 'string', default: '15000' }, smoke: { type: 'boolean' }, demo: { type: 'boolean' }
  } });
  if (!values.fixture?.length || !values.server || !values.output || !/^[0-9a-f]{40}$/.test(values.revision ?? '')) {
    throw new Error('Supply --fixture <manifest directory>, --server <Release server DLL>, --revision <40-character commit>, --output <new JSON file>');
  }
  function integer(name, minimum) {
    const number = Number(values[name]);
    if (!Number.isSafeInteger(number) || number < minimum) throw new Error(`--${name} must be an integer >= ${minimum}`);
    return number;
  }
  const options = {
    iterations: integer('iterations', values.smoke || values.demo ? 1 : 20),
    warmups: integer('warmups', values.smoke || values.demo ? 0 : 1),
    timeoutMs: integer('timeout-ms', 1), demo: Boolean(values.demo), smoke: Boolean(values.smoke),
    server: path.resolve(values.server)
  };
  const selected = [...new Set(values.scenarios.split(','))];
  if (selected.some(id => !Object.hasOwn(scenarios, id))) throw new Error('Available scenarios: ' + Object.keys(scenarios).join(','));
  const fixtures = await Promise.all(values.fixture.map(directory => loadFixture(path.resolve(directory))));
  const sha256 = async file => createHash('sha256').update(await fs.readFile(file)).digest('hex');
  const environment = {
    revision: values.revision, playwright: require('playwright/package.json').version, node: process.version,
    os: os.platform(), osRelease: os.release(), arch: os.arch(), cpu: os.cpus()[0]?.model, logicalCpus: os.cpus().length,
    ramBytes: os.totalmem(), viewport, dotnet: execFileSync('dotnet', ['--list-runtimes'], { encoding: 'utf8' })
      .trim().split(/\r?\n/).map(line => line.split(' [')[0]),
    serverSha256: await sha256(options.server),
    frontendSha256: await sha256(path.join(path.dirname(options.server), 'wwwroot/editor.js')),
    ...options
  };
  const output = path.resolve(values.output);
  await fs.writeFile(output, '', { flag: 'wx' });
  const result = {
    schemaVersion: 1, startedAt: new Date().toISOString(), status: 'running', environment,
    unavailable: {
      fullSynchronizationCount: 'A matching HTTP signature or emitted recovery message is observable. Internal invocations and undisclosed causes are unavailable.',
      canvasUpdates: 'Mutation records and node replacement are scoped to the visible probe. Internal renderer calls and model reconstruction are unavailable.',
      serverLayoutRecomputations: 'HTTP layout reads and Chromium DOM layout counts do not measure server layout computations.',
      applicationCacheHitsMissesAndSize: 'No uninstrumented server or frontend model cache counters. Chromium HTTP cache hits are separate.',
      mcpWireBytes: 'MCP captures UTF-8 request and decoded response bodies. HTTP headers and transport framing are unavailable.',
      sseBytes: 'Open streams span operations. A completed HTTP response byte count does not describe SSE payload per operation.'
    },
    series: []
  };
  const started = performance.now();
  const checkpoint = async () => {
    await fs.writeFile(output + '.tmp', JSON.stringify(result, null, 2) + '\n');
    for (let attempt = 0; ; attempt++) {
      try {
        await fs.rename(output + '.tmp', output);
        return;
      } catch (error) {
        // A Windows reader can temporarily hold the previous checkpoint open.
        if (attempt === 5 || !['EPERM', 'EBUSY'].includes(error.code)) throw error;
        await delay(25 * (attempt + 1));
      }
    }
  };
  let browser;
  try {
    browser = await chromium.launch({ headless: !options.demo });
    environment.browser = browser.version();
    for (const fixture of fixtures) {
      for (const id of selected) {
        const { screens, ...structure } = fixture.structure;
        const series = {
          scenario: id, name: scenarios[id], fixture: { ...fixture.identity, structure, screenCount: screens.length },
          targets: targets(fixture), samples: []
        };
        console.log(fixture.identity.shape.name, id, series.name);
        result.series.push(series);
        const seriesStarted = performance.now();
        try { await runSeries(browser, options, fixture, series, checkpoint); }
        finally { series.wallMs = performance.now() - seriesStarted; }
      }
    }
    result.status = 'complete';
  } catch (error) {
    result.status = 'failed';
    result.error = error.message;
    throw error;
  } finally {
    await browser?.close();
    result.finishedAt = new Date().toISOString();
    result.wallMs = performance.now() - started;
    await checkpoint();
  }
}

main().catch(error => {
  console.error(error);
  process.exitCode = 1;
});

