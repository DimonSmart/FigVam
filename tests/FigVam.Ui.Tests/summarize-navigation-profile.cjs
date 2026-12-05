const fs = require('node:fs');

const [benchmarkPath, profilePath] = process.argv.slice(2);
if (!benchmarkPath || !profilePath) {
  throw new Error('Supply the browser benchmark JSON and its server request NDJSON');
}

const benchmark = JSON.parse(fs.readFileSync(benchmarkPath, 'utf8'));
if (!benchmark.environment.profile) throw new Error('The benchmark did not enable the diagnostic profile');
const requests = fs.readFileSync(profilePath, 'utf8').trim().split(/\r?\n/).filter(Boolean).map(line => JSON.parse(line));
const byId = new Map(requests.map(request => [request.id, request]));
if (byId.size !== requests.length) throw new Error('The profile contains duplicate request identifiers');

function measureStep(step) {
  const missing = [];
  const matched = [];
  for (const browser of step.requests) {
    const server = byId.get(browser.profileId);
    if (server) {
      if (server.path !== browser.path || server.method !== browser.method || server.offset !== (browser.query.offset ?? '')) {
        throw new Error(`Profile request mismatch for ${browser.profileId}`);
      }
      matched.push(server);
    } else {
      missing.push({ path: browser.path, state: browser.state, profileId: browser.profileId ?? null });
    }
  }
  const metrics = {};
  for (const request of matched) {
    for (const [phase, measurement] of Object.entries(request.metrics)) {
      const current = metrics[phase] ??= { count: 0, elapsedMs: 0, bytes: 0 };
      current.count += measurement.count;
      current.elapsedMs += measurement.elapsedMs;
      current.bytes += measurement.bytes;
    }
  }
  return {
    role: step.role,
    screenId: step.target.screenId,
    mainDataReadyMs: step.mainDataReadyMs,
    readyMs: step.readyMs,
    requestCount: step.httpRequestCount,
    matchedRequestCount: matched.length,
    missing,
    metrics
  };
}

console.log(JSON.stringify(benchmark.series.map(series => ({
  fixture: series.fixture.shape.name,
  mode: series.mode,
  scenario: series.scenario,
  samples: series.samples.map(sample => ({
    iteration: sample.iteration,
    steps: sample.steps.map(measureStep)
  }))
})), null, 2));
