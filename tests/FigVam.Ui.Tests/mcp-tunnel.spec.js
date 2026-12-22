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
  await page.getByRole('link', { name: 'Tunnel A', exact: true }).click();
  await expect(page).toHaveURL(new RegExp('/documents/' + a + '$'));
  const panel = page.getByRole('region', { name: 'ChatGPT Tunnel' });
  await show(page,'mcp');
  const scope = page.getByRole('checkbox', { name: 'Все мои редактируемые документы' });
  const direct = page.getByRole('switch', { name: 'Прямое MCP-подключение', exact: true });
  const tunnel = panel.getByRole('switch', { name: 'Доступ через ChatGPT', exact: true });
  await expect(scope).not.toBeChecked();
  await expect(scope).toHaveCSS('width', '16px');
  await expect(scope).toHaveCSS('height', '16px');
  await expect(direct).toHaveAttribute('aria-checked', 'false');
  await expect(tunnel).toHaveAttribute('aria-checked', 'false');
  await tunnel.focus();
  await tunnel.press('Space');
  await expect(panel.getByText('Доступ через ChatGPT разрешён', { exact: true })).toBeVisible();
  expect((await call('get_document')).structuredContent.documentId).toBe(a);
  expect((await call('create_page')).isError).not.toBe(true);
  await expect(page.getByLabel('Токен доступа', { exact: true })).toHaveCount(0);
  await expect(tunnel).toHaveAttribute('aria-checked', 'true');
  await scope.check();
  await direct.click();
  await expect(direct).toHaveAttribute('aria-checked', 'true');
  await expect(tunnel).toHaveAttribute('aria-checked', 'true');
  await expect(page.getByRole('region', {name:'Прямое MCP-подключение'})).toContainText('Все доступные для редактирования документы');
  const statusUrl = server.url + '/api/v1/documents/' + a + '/mcp-access';
  const status = await request.get(statusUrl, {headers:{Authorization:'Bearer '+bearer}});
  expect(await status.json()).toMatchObject({enabled:true, workspaceAccess:true, tunnel:{enabled:true, workspaceAccess:false}});
  await direct.click();
  await expect(direct).toHaveAttribute('aria-checked', 'false');
  await expect(tunnel).toHaveAttribute('aria-checked', 'true');
  await expect(page.getByLabel('Токен доступа', {exact:true})).toHaveCount(0);
  expect((await call('get_document')).structuredContent.documentId).toBe(a);
  await page.locator('#document-mode-editor').click();
  async function open(name, documentId) {
    await page.getByRole('link', { name: '← Документы' }).click();
    await page.getByRole('link', { name, exact: true }).click();
    await expect(page).toHaveURL(new RegExp('/documents/' + documentId + '$'));
    await show(page,'mcp');
  }

  await open('Tunnel B', b);
  await expect(panel.getByText('Другой документ уже разрешён', { exact: true })).toBeVisible();
  await expect(tunnel).toBeEnabled();
  await tunnel.click();
  const confirm = page.getByRole('alertdialog', { name: 'Переключить доступ ChatGPT?' });
  await expect(confirm.getByText('Доступ к «Tunnel A» будет автоматически отозван.')).toBeVisible();
  await confirm.getByRole('button', { name: 'Отмена', exact: true }).click();
  await expect(confirm).toHaveCount(0);
  expect((await call('get_document')).structuredContent.documentId).toBe(a);
  await tunnel.click();
  await confirm.getByRole('button', { name: 'Переключить доступ', exact: true }).click();
  await expect(panel.getByText('Доступ через ChatGPT разрешён', { exact: true })).toBeVisible();
  expect((await call('get_document')).structuredContent.documentId).toBe(b);
  expect((await call('create_page')).isError).not.toBe(true);
  await tunnel.click();
  await expect(panel.getByText('Доступ через ChatGPT не предоставлен', { exact: true })).toBeVisible();
  expect((await call('create_page')).structuredContent.code).toBe('MCP_TUNNEL_ACCESS_REQUIRED');
  await page.locator('#document-mode-editor').click();
  await expect(panel).toHaveCount(0);
});
