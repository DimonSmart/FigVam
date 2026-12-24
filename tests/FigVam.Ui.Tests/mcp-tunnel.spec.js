const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
const { show } = require('./ui-panels');

// A synthetic test-only local transport credential, never an OpenAI API key.
const key = 'fvmt_' + 'A'.repeat(64);
test.use({ tunnelKey: key });

test('ChatGPT tunnel can be granted, revoked and switched without copying tokens', async ({ page, request, server }) => {
  await page.setViewportSize({ width: 1700, height: 1100 });
  const a = randomUUID(), b = randomUUID();
  for (const [documentId, name] of [[a, 'Tunnel A'], [b, 'Tunnel B']]) {
    const response = await request.post(server.url + '/api/v1/documents', {
      headers: { Authorization: 'Bearer ' + bearer }, data: { documentId, name }
    });
    expect(response.ok()).toBeTruthy();
  }
  let id = 0, version;
  async function rpc(method, params, notification = false) {
    const response = await request.post(server.url + '/mcp', {
      headers: { 'X-FigVam-Tunnel-Key': key, Accept: 'application/json, text/event-stream',
        ...(version ? { 'MCP-Protocol-Version': version } : {}) },
      data: { jsonrpc: '2.0', ...(notification ? {} : { id: ++id }), method, params }
    });
    expect(response.ok(), 'MCP ' + method).toBeTruthy();
    if (notification) return;
    const body = await response.text();
    const message = body.startsWith('{') ? JSON.parse(body) :
      body.split(/\r?\n/).filter(line => line.startsWith('data: ')).map(line => JSON.parse(line.slice(6))).find(message => message.id === id);
    expect(message?.error).toBeUndefined();
    return message.result;
  }
  version = (await rpc('initialize', { protocolVersion: '2025-11-25', capabilities: {},
    clientInfo: { name: 'FigVam tunnel test', version: '1' } })).protocolVersion;
  await rpc('notifications/initialized', {}, true);
  const discoveredTools = (await rpc('tools/list', {})).tools;
  expect(discoveredTools.map(t => t.name)).toEqual(expect.arrayContaining(['get_document', 'list_guides', 'create_screen_variant', 'set_screen_variant_properties', 'remove_screen_variant_override']));
  const call = (name, args = {}) => rpc('tools/call', { name, arguments: args });
  expect((await call('get_document')).structuredContent.code).toBe('MCP_TUNNEL_ACCESS_REQUIRED');

  await page.goto(server.url);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  const panel=await require('./mcp-account-helpers').openAccountMcp(page);
  const enabled=panel.getByRole('switch',{name:'Разрешить MCP-доступ'});
  await expect(enabled).toHaveAttribute('aria-checked','false');
  await enabled.click();
  await panel.getByRole('checkbox',{name:'Tunnel A'}).click();
  await expect(panel.getByRole('checkbox',{name:'Tunnel A'})).toBeChecked();
  await panel.getByRole('button',{name:'Подключить локальный туннель ChatGPT'}).click();
  await expect(panel.getByText('ChatGPT Tunnel (local)',{exact:true})).toBeVisible();
  expect((await call('get_document')).structuredContent.documentId).toBe(a);
  await panel.getByRole('checkbox',{name:'Tunnel A'}).click();
  await expect(panel.getByRole('checkbox',{name:'Tunnel A'})).not.toBeChecked();
  await panel.getByRole('checkbox',{name:'Tunnel B'}).click();
  await expect(panel.getByRole('checkbox',{name:'Tunnel B'})).toBeChecked();
  expect((await call('get_document')).structuredContent.documentId).toBe(b);
  expect((await call('get_document',{targetDocumentId:a})).structuredContent.code).toBe('DOCUMENT_SCOPE_MISMATCH');
  await enabled.click();
  await expect(enabled).toHaveAttribute('aria-checked','false');
  expect((await call('create_page')).structuredContent.code).toBe('MCP_TUNNEL_ACCESS_REQUIRED');
});
