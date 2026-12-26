const { execFile, spawn } = require('node:child_process');
const { createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { parseArgs, promisify } = require('node:util');
const { chromium } = require('@playwright/test');
const { installNavigationObserver, requestRecorder, summarize } = require('./navigation-browser');
const { createDemo } = require('./demo-overlay');
const { benchmarkScenarios, seedStream, createNavigation } = require('./navigation-scenarios');

const bearer = 'figvam-navigation-benchmark-loopback-only';
const viewport = { width: 1500, height: 1000 };
const baseline = '90fc72ddfbb0a95e4c63272089d46dc6f3ab8898';
const sha256 = value => createHash('sha256').update(value).digest('hex');
const runCommand = promisify(execFile);
const readPermitLimit = '10000';
const positiveInt = (value, name, minimum = 1, maximum = Number.MAX_SAFE_INTEGER) => {
  const parsed = Number(value);
  if (!Number.isSafeInteger(parsed) || parsed < minimum || parsed > maximum) {
    throw new Error(`${name} must be an integer from ${minimum} to ${maximum}`);
  }
  return parsed;
};

async function loadFixture(directory) {
  const manifestBytes = await fs.readFile(path.join(directory, 'manifest.json'));
  const manifest = JSON.parse(manifestBytes);
  const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/;
  if (!guid.test(manifest.documentId) || !Array.isArray(manifest.structure?.screens)) {
    throw new Error('Invalid fixture manifest');
  }
  const filename = manifest.documentId.replaceAll('-', '') + '.sqlite';
  if (manifest.storageFile !== 'storage/' + filename ||
    (await fs.readdir(path.join(directory, 'storage'))).some(file => file !== filename)) {
    throw new Error('Expected exactly one SQLite fixture without WAL or sidecars');
  }
  const database = path.join(directory, manifest.storageFile);
  const screens = manifest.structure.screens;
  for (const screen of screens) {
    for (const key of ['pageId', 'screenId', 'probeNodeId', 'numericInputId', 'tabControlId']) {
      if (!guid.test(screen[key])) throw new Error(`Invalid fixture screen ${key}`);
    }
  }
  if (!screens.length || screens[0].name !== 'Dashboard 01') throw new Error('Expected the generated fixture screen order');
  return {
    identity: {
      shape: manifest.shape, documentId: manifest.documentId, revision: manifest.revision, owner: manifest.owner,
      stateSha256: manifest.stateSha256, historySha256: manifest.historySha256,
      manifestSha256: sha256(manifestBytes), databaseSha256: sha256(await fs.readFile(database))
    },
    database, screens, structure: manifest.structure
  };
}

async function startServer(dll, database, testAuth = null) {
  const work = await fs.mkdtemp(path.join(os.tmpdir(), 'figvam-navigation-run-'));
  try {
    const storage = path.join(work, 'storage');
    await fs.mkdir(storage);
    await fs.copyFile(database, path.join(storage, path.basename(database)));
    const log = await fs.open(path.join(work, 'server.log'), 'w');
    const child = spawn('dotnet', [dll, '--urls', 'http://127.0.0.1:0'], {
      cwd: path.dirname(dll),
      windowsHide: true,
      env: {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: 'Development',
        Authentication__Mode: 'Local',
        Authentication__LocalDevelopment__Enabled: 'true',
        Authentication__LocalDevelopment__Token: bearer,
        RateLimiting__ReadPermitLimit: readPermitLimit,
        Storage__Directory: storage,
        ...(testAuth ? { ASPNETCORE_ENVIRONMENT: 'Testing', Authentication__Mode: 'Test',
          Authentication__LocalDevelopment__Enabled: 'false', Authentication__Issuer: testAuth.issuer,
          Authentication__Audience: testAuth.audience, Authentication__SigningPublicKeyPem: testAuth.publicKey } : {})
      },
      stdio: ['ignore', 'pipe', log.fd]
    });
    const exited = new Promise(resolve => child.once('close', resolve));
    let tail = '';
    let stopped = false;
    async function stop() {
      if (stopped) return;
      stopped = true;
      child.kill();
      await exited;
      await log.close();
    }
    try {
      const url = await new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error('Server startup timed out')), 60_000);
        const finish = (error, url) => { clearTimeout(timer); error ? reject(error) : resolve(url); };
        let line = '';
        child.stdout.setEncoding('utf8');
        child.stdout.on('data', chunk => {
          log.write(chunk).catch(() => {});
          tail = (tail + chunk).slice(-6000);
          const lines = (line + chunk).split('\n');
          line = lines.pop();
          for (const entry of lines) {
            let record;
            try { record = JSON.parse(entry); } catch { continue; }
            if (record.Category === 'Microsoft.Hosting.Lifetime' && record.EventId === 14) {
              finish(null, record.State.address);
            }
          }
        });
        child.once('error', error => finish(error));
        child.once('exit', code => finish(new Error(`Server exited with code ${code}`)));
      });
      if (!/^http:\/\/127\.0\.0\.1:\d+$/.test(url)) throw new Error(`Expected local server URL, got ${url}`);
      const health = await fetch(url + '/health', { signal: AbortSignal.timeout(60000) });
      if (!health.ok) throw new Error(`Server health returned HTTP ${health.status}`);
      await health.arrayBuffer();
      return {
        url, pid: child.pid,
        async close() {
          await stop();
          await fs.rm(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
        }
      };
    } catch (error) {
      await stop();
      throw new Error(`${error.message}\nServer output:\n${tail}`, { cause: error });
    }
  } catch (error) {
    await fs.rm(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
    throw error;
  }
}

async function backendProcessMetrics(pid) {
  if (process.platform !== 'win32') return null;
  const command = `$benchmarkProcess = [System.Diagnostics.Process]::GetProcessById(${pid})
    @{ cpuMs = $benchmarkProcess.TotalProcessorTime.TotalMilliseconds
       workingSetBytes = $benchmarkProcess.WorkingSet64
       privateBytes = $benchmarkProcess.PrivateMemorySize64 } | ConvertTo-Json -Compress`;
  const { stdout } = await runCommand('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', command],
    { windowsHide: true, timeout: 10000 });
  return JSON.parse(stdout);
}

async function browserProcessMetrics(browser) {
  if (process.platform !== 'win32') return null;
  const cdp = await browser.newBrowserCDPSession();
  try {
    const { processInfo } = await cdp.send('SystemInfo.getProcessInfo');
    const pids = [...new Set(processInfo.map(({ id }) => id))];
    if (!pids.length || !pids.every(pid => Number.isSafeInteger(pid) && pid > 0)) {
      throw new Error('Chromium returned invalid process IDs');
    }
    const command = `$benchmarkProcesses = Get-Process -Id ${pids.join(',')} -ErrorAction SilentlyContinue
      @{ processCount = @($benchmarkProcesses).Count
         privateBytes = ($benchmarkProcesses | Measure-Object PrivateMemorySize64 -Sum).Sum } | ConvertTo-Json -Compress`;
    const { stdout } = await runCommand('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', command],
      { windowsHide: true, timeout: 10000 });
    return { reportedProcessCount: pids.length, ...JSON.parse(stdout) };
  } finally { await cdp.detach(); }
}

async function withSession(browser, options, fixture, callback) {
  const server = await startServer(options.dll, fixture.database);
  try {
    const context = await browser.newContext({ locale: 'ru-RU', viewport, serviceWorkers: 'block' });
    try {
      await context.addInitScript(installNavigationObserver);
      const page = await context.newPage();
      page.setDefaultTimeout(options.timeoutMs);
      const cdp = await context.newCDPSession(page);
      await cdp.send('Performance.enable');
      const recorder = requestRecorder(page, options.profile);
      await page.goto(server.url + '/', { waitUntil: 'domcontentloaded' });
      await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
      await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
      const navigation = createNavigation(page, cdp, recorder, fixture, options.timeoutMs);
      await navigation.waitForCatalog();
      const sampleMemory = async () => {
        await cdp.send('HeapProfiler.collectGarbage');
        const [rendererHeap, dom, chromium, backend] = await Promise.all([
          cdp.send('Runtime.getHeapUsage'), cdp.send('Memory.getDOMCounters'),
          browserProcessMetrics(browser), backendProcessMetrics(server.pid)
        ]);
        return { rendererHeap, dom, chromium, backend };
      };
      return await callback(navigation, page, () => backendProcessMetrics(server.pid), sampleMemory);
    } finally { await context.close(); }
  } finally { await server.close(); }
}

const metrics = ['screenDisplayedMs', 'canvasHitTestableMs', 'canvasInteractionVerifiedMs', 'layersReadyMs', 'mainDataReadyMs',
  'imagesReadyMs', 'previewTemplatesReadyMs', 'previewInteractionVerifiedMs', 'readyMs', 'readyFromFinalActionMs',
  'httpRequestCount', 'transferBytes', 'longTaskCount',
  'rendererTaskCpuMs', 'rendererJsHeapUsedBytes'];
const additiveMetrics = ['readyMs', 'httpRequestCount', 'transferBytes', 'longTaskCount', 'rendererTaskCpuMs'];

async function run(browser, options, fixture, scenario, mode, series, checkpoint) {
  const chosenScreen = seedStream(options.seed, fixture.screens);
  const total = options.warmups + options.iterations;
  const repeat = async (navigation, page, sampleBackend, index) => {
    if (index === options.warmups) {
      for (let iteration = 1; iteration < options.startIteration; iteration++) chosenScreen();
    }
    const randomScreen = chosenScreen();
    if (mode === 'warm' && scenario.prime) {
      if (scenario.reset || index === 0 || scenario.primeEachTarget) await scenario.prime(navigation, randomScreen);
    } else if (index === 0 || mode === 'cold') {
      await scenario.setup(navigation);
    }
    if (options.demo) {
      await createDemo(page, 1, { enabled: true }).step(scenario.name, `${fixture.identity.shape.name} · ${mode}`);
    }
    const measured = index >= options.warmups;
    const backendBefore = measured ? await sampleBackend() : null;
    const started = performance.now();
    const result = await scenario.execute(navigation, randomScreen);
    const wallMs = performance.now() - started;
    if (measured) {
      const backendAfter = backendBefore ? await sampleBackend() : null;
      const totals = Object.fromEntries(additiveMetrics.map(metric => {
        const values = result.steps.map(step => step[metric]);
        return [metric, values.every(Number.isFinite) ? values.reduce((sum, value) => sum + value, 0) : null];
      }));
      series.samples.push({
        iteration: index - options.warmups + options.startIteration,
        wallMs,
        backend: backendAfter ? {
          processCpuMs: backendAfter.cpuMs - backendBefore.cpuMs,
          workingSetBytes: backendAfter.workingSetBytes,
          privateBytes: backendAfter.privateBytes
        } : null,
        totals,
        ...result
      });
      series.summary = summarizeSeries(series);
      await checkpoint();
    }
  };
  if (mode === 'cold' || scenario.reset) {
    for (let index = 0; index < total; index++) {
      await withSession(browser, options, fixture, (navigation, page, sampleBackend) => repeat(navigation, page, sampleBackend, index));
    }
  } else {
    await withSession(browser, options, fixture, async (navigation, page, sampleBackend, sampleMemory) => {
      async function checkpointMemory(completedIterations) {
        (series.memoryCheckpoints ??= []).push({ completedIterations, ...await sampleMemory() });
        await checkpoint();
      }
      for (let index = 0; index < total; index++) {
        if (options.heapCheckpoints && scenario.id === '11' && index === options.warmups) {
          await checkpointMemory(0);
        }
        await repeat(navigation, page, sampleBackend, index);
        const completed = index + 1 - options.warmups;
        if (options.heapCheckpoints && completed > 0 &&
          (scenario.id === '11' || completed === 20 || index === total - 1)) {
          await checkpointMemory(completed);
        }
      }
    });
  }
}

function summarizeSeries(series) {
  const roles = [...new Set(series.samples.flatMap(sample => sample.steps.map(step => step.role)))];
  return {
    wallMs: summarize(series.samples.map(sample => sample.wallMs)),
    editConfirmedMs: summarize(series.samples.map(sample => sample.editConfirmedMs)),
    backend: Object.fromEntries(['processCpuMs', 'workingSetBytes', 'privateBytes'].map(metric =>
      [metric, summarize(series.samples.map(sample => sample.backend?.[metric]))])),
    totals: Object.fromEntries(additiveMetrics.map(metric => [metric, summarize(series.samples.map(sample => sample.totals[metric]))])),
    byStep: Object.fromEntries(roles.map(role => {
      const samples = series.samples.flatMap(sample => sample.steps.filter(step => step.role === role));
      return [role, Object.fromEntries(metrics.map(metric => [metric, summarize(samples.map(step => step[metric]))]))];
    }))
  };
}

async function main() {
  const { values } = parseArgs({ options: {
    fixture: { type: 'string', multiple: true },
    output: { type: 'string' },
    server: { type: 'string' },
    revision: { type: 'string' },
    modes: { type: 'string', default: 'cold,warm' },
    scenarios: { type: 'string', default: [...benchmarkScenarios.keys()].filter(id => id !== '11').join(',') },
    iterations: { type: 'string', default: '30' },
    'start-iteration': { type: 'string' },
    warmups: { type: 'string', default: '3' },
    seed: { type: 'string', default: '5397' },
    'timeout-ms': { type: 'string', default: '1800000' },
    smoke: { type: 'boolean' },
    demo: { type: 'boolean' },
    'heap-checkpoints': { type: 'boolean' }
  } });
  if (!values.fixture?.length || !values.output || !values.revision || !/^[0-9a-f]{40}$/.test(values.revision)) {
    throw new Error('Supply --fixture <manifest directory>, --output <new JSON file> and --revision <40-character build commit>');
  }
  const isBatch = values['start-iteration'] !== undefined;
  const options = {
    iterations: positiveInt(values.iterations, 'iterations', values.smoke || values.demo || isBatch ? 1 : 30),
    startIteration: isBatch ? positiveInt(values['start-iteration'], 'start-iteration') : 1,
    warmups: positiveInt(values.warmups, 'warmups', values.smoke || values.demo ? 0 : 1),
    seed: positiveInt(values.seed, 'seed', 0, 0xffffffff),
    timeoutMs: positiveInt(values['timeout-ms'], 'timeout-ms'),
    smoke: !!values.smoke,
    demo: !!values.demo,
    heapCheckpoints: !!values['heap-checkpoints'],
    profile: Boolean(process.env.FIGVAM_NAVIGATION_PROFILE_OUTPUT),
    dll: path.resolve(values.server || path.join(__dirname, '../../src/FigVam.Server/bin/Release/net10.0/FigVam.Server.dll'))
  };
  const modes = [...new Set(values.modes.split(','))];
  if (modes.some(mode => !['cold', 'warm'].includes(mode))) throw new Error('Use --modes cold,warm or either mode');
  if (isBatch && modes.length !== 1) {
    throw new Error('Use --start-iteration with one mode');
  }
  if (!Number.isSafeInteger(options.startIteration + options.iterations - 1)) {
    throw new Error('The last iteration number exceeds the safe integer range');
  }
  const scenarios = [...new Set(values.scenarios.split(','))].map(id => {
    if (!benchmarkScenarios.has(id)) throw new Error(`Unknown scenario ${id}`);
    return benchmarkScenarios.get(id);
  });
  const fixtures = await Promise.all(values.fixture.map(directory => loadFixture(path.resolve(directory))));
  const serverHash = sha256(await fs.readFile(options.dll));
  const serverDirectory = path.dirname(options.dll);
  const assemblies = (await fs.readdir(serverDirectory)).filter(file => /^FigVam\..+\.dll$/.test(file)).sort();
  const assemblyHashes = Object.fromEntries(await Promise.all(assemblies.map(async file =>
    [file, sha256(await fs.readFile(path.join(serverDirectory, file)))])));
  const webRoot = path.join(path.dirname(options.dll), 'wwwroot');
  const webFiles = (await fs.readdir(webRoot)).filter(file => /\.(?:js|css|html)$/.test(file)).sort();
  if (!webFiles.includes('editor.js')) throw new Error('Production frontend editor.js is missing');
  const frontendHashes = Object.fromEntries(await Promise.all(webFiles.map(async file =>
    [file, sha256(await fs.readFile(path.join(webRoot, file)))])));
  const { stdout } = await runCommand('dotnet', ['--list-runtimes'], { windowsHide: true });
  const dotnetRuntimes = stdout.trim().split(/\r?\n/).map(line => line.split(' [')[0]);
  const output = path.resolve(values.output);
  const reservation = await fs.open(output, 'wx');
  await reservation.close();
  let browser;
  try {
    const result = {
      schemaVersion: 1,
      startedAt: new Date().toISOString(),
      status: 'running',
      baseline,
      environment: {
        browser: null, playwright: require('playwright/package.json').version,
        node: process.version, dotnetRuntimes, os: os.platform(), osRelease: os.release(), arch: os.arch(), cpu: os.cpus()[0]?.model,
        logicalCPUs: os.cpus().length, ramBytes: os.totalmem(), viewport, revision: values.revision,
        serverHash, assemblyHashes, frontendHashes,
        build: 'Release / production frontend', hostEnvironment: 'Development / loopback local authentication', readPermitLimit,
        headless: !options.demo, seed: options.seed, warmups: options.warmups, iterations: options.iterations,
        startIteration: options.startIteration,
        timeoutMs: options.timeoutMs, smoke: options.smoke, demo: options.demo, profile: options.profile,
        heapCheckpoints: options.heapCheckpoints,
        backendProcessSampling: process.platform === 'win32' ? 'System.Diagnostics.Process' : null
      },
      unavailable: {
        ...(options.profile ? {} : { mainDataReadyMs: 'No browser-observable boundary for all primary data independent of UI readiness' }),
        criticalPathHttpRequestCount: 'Request timing does not expose application dependencies',
        ...(options.profile ? {} : {
          backendRecoverCount: 'Requires server instrumentation',
          backendFullDeserializationCount: 'Requires server instrumentation',
          backendFullValidationCount: 'Requires server instrumentation',
          backendAssetHashCountAndBytes: 'Requires server instrumentation',
          backendDocumentIndexCount: 'Requires server instrumentation',
          backendLayoutCount: 'Requires server instrumentation'
        })
      },
      series: []
    };
    const flush = async () => {
      const checkpoint = output + '.tmp';
      await fs.writeFile(checkpoint, JSON.stringify(result, null, 2) + '\n');
      await fs.rename(checkpoint, output);
    };
    try {
      browser = await chromium.launch({ headless: !options.demo });
      result.environment.browser = browser.version();
      for (const fixture of fixtures) {
        for (const mode of modes) {
          for (const scenario of scenarios) {
            const series = { fixture: fixture.identity, scenario: scenario.id, name: scenario.name, mode, samples: [] };
            result.series.push(series);
            process.stdout.write(`${fixture.identity.shape.name} ${mode} ${scenario.id} ${scenario.name}\n`);
            await flush();
            await run(browser, options, fixture, scenario, mode, series, flush);
            series.summary = summarizeSeries(series);
          }
        }
      }
      result.status = 'complete';
    } catch (error) {
      result.status = 'failed';
      result.error = error.message;
      const activeSeries = result.series.at(-1);
      if (activeSeries) activeSeries.summary = summarizeSeries(activeSeries);
      throw error;
    } finally {
      result.finishedAt = new Date().toISOString();
      await flush();
    }
  } finally {
    await browser?.close();
  }
}

if (require.main === module) {
  main().catch(error => {
    console.error(error);
    process.exitCode = 1;
  });
}

module.exports = { summarizeSeries, loadFixture, startServer, bearer };
