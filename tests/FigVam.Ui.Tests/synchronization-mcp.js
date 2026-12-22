const { randomUUID } = require('node:crypto');
const { expect } = require('@playwright/test');
const { show } = require('./ui-panels');

async function openMcp(page, server, timeout) {
  const menu=page.locator('#settings-panel-mcp');
  await show(page,'mcp');
  await menu.getByRole('switch',{name:'Прямое MCP-подключение'}).click();
  const secret = menu.getByLabel('Токен доступа', { exact: true });
  await expect(secret).toBeVisible();
  const token = await secret.inputValue();
  const endpoint = new URL(await menu.getByLabel('Адрес MCP-сервера').inputValue());
  if (endpoint.origin !== server.url || endpoint.pathname !== '/mcp' || endpoint.search || endpoint.hash) {
    throw new Error('Expected the direct loopback MCP endpoint');
  }
  await page.locator('#document-mode-editor').click();

  let nextId = 0;
  let protocolVersion;
  let session;
  async function rpc(method, params, notification = false) {
    const id = notification ? undefined : ++nextId;
    const body = JSON.stringify({ jsonrpc: '2.0', id, method, params });
    const headers = {
      Authorization: 'Bearer ' + token, Accept: 'application/json, text/event-stream',
      'Content-Type': 'application/json',
      ...(protocolVersion && { 'MCP-Protocol-Version': protocolVersion }),
      ...(session && { 'Mcp-Session-Id': session })
    };
    const startedAt = performance.timeOrigin + performance.now();
    const response = await fetch(endpoint, { method: 'POST', headers, body, redirect: 'error',
      signal: AbortSignal.timeout(timeout) });
    const responseAt = performance.timeOrigin + performance.now();
    if (!response.ok) throw new Error(`MCP ${method}: HTTP ${response.status}`);
    const responseBody = await response.text();
    const acknowledgedAt = performance.timeOrigin + performance.now();
    if (notification) return;
    const contentType = response.headers.get('content-type');
    const message = contentType?.startsWith('text/event-stream')
      ? responseBody.split(/\r?\n\r?\n/).flatMap(event => {
        const data = event.split(/\r?\n/).filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart());
        return data.length ? [JSON.parse(data.join('\n'))] : [];
      }).find(item => item.id === id)
      : JSON.parse(responseBody);
    if (message?.id !== id || message.error || !message.result || message.result.isError) {
      throw new Error(`MCP ${method} failed: ${JSON.stringify(message?.error ?? message?.result?.structuredContent)}`);
    }
    session = response.headers.get('mcp-session-id') ?? session;
    return { result: message.result, startedAt, responseAt, acknowledgedAt, contentType, status: response.status,
      requestBodyBytes: Buffer.byteLength(body), responseBodyBytes: Buffer.byteLength(responseBody) };
  }

  const initialized = await rpc('initialize', { protocolVersion: '2025-11-25', capabilities: {},
    clientInfo: { name: 'FigVam synchronization benchmark', version: '1' } });
  protocolVersion = initialized.result.protocolVersion;
  if (!protocolVersion) throw new Error('MCP initialization did not negotiate a protocol version');
  await rpc('notifications/initialized', {}, true);
  const available = (await rpc('tools/list', {})).result.tools;
  for (const name of ['set_node_properties', 'rename_screen', 'execute_batch', 'set_token_value']) {
    if (!available.some(tool => tool.name === name)) throw new Error('MCP tool missing: ' + name);
  }
  return {
    protocolVersion, initializeContentType: initialized.contentType,
    async call(name, args = {}) {
      return (await rpc('tools/call', { name, arguments: args })).result;
    },
    async command(name, args, expectedResultRevision) {
      const { result, ...timing } = await rpc('tools/call', { name, arguments: { ...args, commandId: randomUUID() } });
      const revision = result.structuredContent?.revision;
      if (revision !== expectedResultRevision) {
        throw new Error(`MCP ${name}: expected revision ${expectedResultRevision}, got ${revision}`);
      }
      return { tool: name, arguments: args, revision, ...timing };
    }
  };
}

module.exports = { openMcp };
