// Creates a new showcase page in the granted FigVam document.
// Node.js 22+: FIGVAM_MCP_URL and FIGVAM_MCP_TOKEN must refer to the target document.
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';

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

const initialized = await rpc('initialize', { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'button-showcase', version: '1' } });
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

const api = async (name, args = {}) => (await call(name, args)).body;
const { pageId } = await api('create_page', { name: 'Button Content & Templates Showcase' });
const { screenId } = await api('create_screen', { pageId, name: 'Button Content & Templates Showcase', width: 1000, height: 760 });
const create = async (parentId, kind, properties) => (await api('create_node', { parentId, kind, properties })).nodeId;
const label = (parent, text, props = {}) => create(parent, 'Text', { text, widthMode: 'Content', heightMode: 'Content', textColor: '#FFFFFF', ...props });
const icon = (parent, iconName) => create(parent, 'Icon', { iconName, width: 24, height: 24, strokeColor: '#FFFFFF' });
const caption = (text, x, y) => create(screenId, 'Text', { x, y, width: 280, height: 26, text, fontSize: 14 });
const button = (x, y, properties = {}) => create(screenId, 'Button', { x, y, width: 250, height: 52, gap: 8, paddingLeft: 12, paddingRight: 12, paddingTop: 8, paddingBottom: 8, ...properties });
await caption('01 — Text fallback', 28, 20);
await button(28, 50, { text: 'Continue' });
await caption('02 — Icon left', 350, 20);
const left = await button(350, 50, { text: 'Search', widthMode: 'Content', heightMode: 'Content' });
await icon(left, 'search'); await label(left, 'Search');
await caption('03 — Icon right', 672, 20);
const right = await button(672, 50, { text: 'Next' });
await label(right, 'Next'); await icon(right, 'arrow-right');
await caption('04 — Icon only', 28, 130);
const only = await button(28, 160, { text: 'Settings', width: 52 });
await icon(only, 'settings');
await caption('05 — Image and multiline text', 350, 130);
const imageButton = await button(350, 160, { height: 88, text: 'Profile' });
const { assetId } = await api('upload_asset', { contentType: 'image/png',
  contentBase64: 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=' });
await create(imageButton, 'Image', { asset: assetId, width: 44, height: 44 });
await label(imageButton, 'My profile\nAccount settings', { width: 150, widthMode: 'Fixed' });
await caption('06 — Nested layout', 672, 130);
const complex = await button(672, 160, { height: 88, text: 'Download' });
await icon(complex, 'download');
const stack = await create(complex, 'Frame', { layout: 'Vertical', widthMode: 'Content', heightMode: 'Content', gap: 3 });
await label(stack, 'Download'); await label(stack, 'PDF · 1.2 MB', { fontSize: 12 });
await caption('07 — Shared template, different content', 28, 280);
const shared = [await button(28, 310, { text: 'Save' }), await button(350, 310, { text: 'Send' })];
await icon(shared[0], 'check'); await label(shared[0], 'Save draft');
await label(shared[1], 'Send message'); await icon(shared[1], 'arrow-right');
const componentId = randomUUID();
const batch = async operations => api('execute_batch', { expectedRevision: (await api('get_document')).revision, operations });
await batch([{ id: 'copy', command: 'create_default_control_template', arguments: { nodeId: shared[0], componentId } }]);
const config = (await api('get_node', { nodeId: shared[0] })).items[0].controlTemplate;
assert(config, 'Expected editable template configuration');
await caption('08 — State variants (design states)', 28, 410);
const states = ['Default', 'Hover', 'Pressed', 'Focused', 'Disabled'];
const stateNodes = [];
for (let i = 0; i < states.length; i++) {
  const x = 28 + (i % 3) * 322, y = 450 + Math.floor(i / 3) * 90;
  const state = states[i];
  const id = await button(x, y, { text: state, designState: state, enabled: state !== 'Disabled' });
  await label(id, state); stateNodes.push(id);
}
await batch([...shared.slice(1), ...stateNodes].map((nodeId, i) => ({
  id: 'assign' + i, command: 'set_control_template', arguments: { nodeId, controlTemplate: config }
})));
const revision = (await api('get_document')).revision;
const initial = await api('simulate_preview', { screenId, revision, events: [] });
assert(initial.functionalParts.some(p => p.nodeId === left && p.role === 'ClickSurface'));
for (const state of states.slice(0, -1)) {
  const simulation = await api('simulate_preview', { screenId, revision, events: [{ nodeId: shared[0], role: 'ClickSurface', event: state }] });
  assert.equal(simulation.functionalParts.find(p => p.nodeId === shared[0] && p.role === 'ClickSurface').state, state);
}
await call('simulate_preview', { screenId, revision, events: [{ nodeId: stateNodes.at(-1), role: 'ClickSurface', event: 'Click' }] }, 'PREVIEW_CONTROL_DISABLED');
console.log(JSON.stringify({ pageId, screenId, componentId, revision }, null, 2));
