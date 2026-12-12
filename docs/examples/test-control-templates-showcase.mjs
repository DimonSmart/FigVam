// Read-only smoke test of the existing Features Demo document.
// Node.js 22+: FIGVAM_MCP_URL and FIGVAM_MCP_TOKEN must refer to its MCP grant.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';

const url = process.env.FIGVAM_MCP_URL;
const token = process.env.FIGVAM_MCP_TOKEN;
assert(url && token, 'Set FIGVAM_MCP_URL and FIGVAM_MCP_TOKEN');
let id = 0, version, session;

async function rpc(method, params, notification = false) {
  const request = { jsonrpc: '2.0', method, params };
  if (!notification) request.id = ++id;
  const response = await fetch(url, {
    method: 'POST',
    headers: {
      authorization: 'Bearer ' + token,
      'content-type': 'application/json',
      accept: 'application/json, text/event-stream',
      ...(version ? { 'mcp-protocol-version': version } : {}),
      ...(session ? { 'mcp-session-id': session } : {})
    },
    body: JSON.stringify(request),
    signal: AbortSignal.timeout(90000)
  });
  assert(response.ok, 'MCP HTTP ' + response.status + ': ' + method);
  session = response.headers.get('mcp-session-id') ?? session;
  const raw = await response.text();
  if (notification) return;
  const messages = response.headers.get('content-type')?.includes('text/event-stream')
    ? raw.split(/\r?\n\r?\n/).flatMap(block => {
        const data = block.split(/\r?\n/).filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart()).join('\n');
        return data ? [JSON.parse(data)] : [];
      }) : [JSON.parse(raw)];
  const message = messages.find(item => item.id === request.id);
  assert(message && !message.error, JSON.stringify(message?.error ?? 'Missing response: ' + method));
  return message.result;
}

const initialized = await rpc('initialize', { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'showcase-smoke', version: '1' } });
version = initialized.protocolVersion;
await rpc('notifications/initialized', {}, true);
const tools = (await rpc('tools/list', {})).tools;
assert(tools.find(t => t.name === 'render_screen')?.inputSchema.properties.partStates, 'Deploy the updated MCP server first');

async function call(name, args = {}, expectedCode) {
  const result = await rpc('tools/call', { name, arguments: args });
  const body = result.structuredContent ?? JSON.parse(result.content.find(c => c.type === 'text').text);
  if (expectedCode) {
    assert(result.isError, name + ' unexpectedly succeeded');
    assert.equal(body.diagnostics?.[0]?.code, expectedCode);
  } else {
    assert(!result.isError, name + ': ' + JSON.stringify(body));
  }
  return { body, image: result.content?.find(c => c.type === 'image')?.data };
}
const { body: document } = await call('get_document');
assert.equal(document.name, 'Features Demo', 'Grant must belong to Features Demo');
const revision = document.revision;
async function list(name, args = {}) {
  const all = [];
  while (true) {
    const { body } = await call(name, { ...args, revision, offset: all.length, limit: 50 });
    all.push(...body.items);
    if (all.length >= body.total || body.items.length === 0) return all;
  }
}
const pages = (await list('list_pages')).filter(p =>
  /Control Templates/i.test(p.name) && !/Library/i.test(p.name));
assert(pages.length > 0, 'Control Templates Showcase pages not found');
const coverage = { screens: 0, numeric: 0, disabled: 0, tabs: 0, images: 0 };
const addr = p => ({ nodeId: p.nodeId, role: p.role, ...(p.tabId ? { tabId: p.tabId } : {}) });
const find = (parts, p) => parts.find(q => q.nodeId === p.nodeId && q.role === p.role && q.tabId === p.tabId);
const hash = image => createHash('sha256').update(Buffer.from(image, 'base64')).digest('hex');

for (const page of pages) {
  for (const screen of await list('list_screens', { pageId: page.id })) {
    const screenId = screen.id;
    const sim = (events, expectedCode, includeImage = false) =>
      call('simulate_preview', {responseMode:'Full', screenId, revision, events, includeImage }, expectedCode);
    const { body: initial } = await sim([]);
    assert(Array.isArray(initial.functionalParts), 'MCP functional discovery is unavailable');
    const parts = initial.functionalParts;
    if (!parts.length) continue;
    coverage.screens++;
    const step = parts.find(p => p.enabled && ['Increment', 'Decrement'].includes(p.role));
    if (step) {
      const { body } = await sim([{ ...addr(step), event: 'Click' }]);
      const next = Number(body.demoValues[step.nodeId]);
      const direction = step.role === 'Increment' ? 1 : -1;
      const quotient = (step.value - step.minimum) / step.step;
      const nearest = Math.round(quotient);
      const q = Math.abs(quotient - nearest) <= 1e-9 * Math.max(1, Math.abs(quotient)) ? nearest : quotient;
      const expected = step.minimum + (direction > 0 ? Math.floor(q) + 1 : Math.ceil(q) - 1) * step.step;
      assert(Math.abs(next - expected) <= 1e-9 * Math.max(1, Math.abs(expected)), 'Incorrect step');
      const sibling = parts.find(p => p.role === 'ValueEditor' && p.nodeId !== step.nodeId);
      if (sibling && find(body.functionalParts, sibling))
        assert.equal(find(body.functionalParts, sibling).value, sibling.value);
      coverage.numeric++;
    }
    const disabled = parts.find(p => !p.enabled && ['Increment', 'Decrement', 'Header'].includes(p.role));
    if (disabled) {
      const code = disabled.role === 'Header' ? 'PREVIEW_PART_DISABLED'
        : disabled.controlEnabled ? 'NUMERIC_RANGE_LIMIT' : 'PREVIEW_CONTROL_DISABLED';
      await sim([{ ...addr(disabled), event: 'Click' }], code);
      coverage.disabled++;
    }
    const tab = parts.find(p => p.role === 'Header' && p.enabled && !p.selected);
    if (tab) {
      const { body } = await sim([{ ...addr(tab), event: 'Click' }]);
      assert(find(body.functionalParts, tab)?.selected, 'Tab not selected');
      coverage.tabs++;
    }
    const editor = step && parts.find(p => p.nodeId === step.nodeId && p.role === 'ValueEditor' && p.enabled);
    if (editor && !coverage.images) {
      const events = [{ ...addr(step), event: 'Hover' }, { ...addr(editor), event: 'Focused' }];
      const partStates = events.map(({ event, ...address }) => ({ ...address, state: event }));
      const { body, image } = await sim(events, undefined, true);
      assert(find(body.functionalParts, step).state.includes('Hover'));
      assert(find(body.functionalParts, editor).state.includes('Focused'));
      const other = parts.find(p => p.nodeId === step.nodeId && p.role !== step.role && p.role !== editor.role);
      if (other) assert.equal(find(body.functionalParts, other).state, other.state);
      const rendered = await call('render_screen', { screenId, revision, partStates });
      assert(image && rendered.image, 'Missing PNG');
      assert.equal(hash(image), hash(rendered.image), 'Simulation and render differ');
      const layout = await call('get_screen_layout', { screenId, revision, partStates, limit: 50 });
      assert(Array.isArray(layout.body.renderNodes), 'Missing projected layout');
      const { body: reset } = await sim([...events, { ...addr(step), event: 'Default' }]);
      assert.equal(find(reset.functionalParts, step).state, step.state);
      coverage.images++;
    }
    console.log(page.name + ' / ' + screen.name + ': OK');
  }
}
assert(coverage.numeric && coverage.disabled && coverage.tabs && coverage.images, 'Incomplete showcase coverage: ' + JSON.stringify(coverage));
assert.equal((await call('get_document')).body.revision, revision, 'Document revision changed');
console.log(JSON.stringify({ revision, ...coverage, status: 'passed' }));
