const { expect } = require('@playwright/test');
async function openAccountMcp(page) {
  if (new URL(page.url()).pathname.startsWith('/documents/'))
    await page.getByRole('link',{name:'← Документы'}).click();
  await page.locator('#home-mcp').click();
  await expect(page.locator('#home-mcp-content')).toBeVisible();
  await expect(page.getByRole('switch',{name:'Разрешить MCP-доступ'})).toBeVisible();
  return page.locator('#home-mcp-content');
}
async function issueDocumentToken(page, verifyClipboard=false) {
  const documentUrl=page.url();
  const id=new URL(documentUrl).pathname.split('/').pop();
  const panel=await openAccountMcp(page);
  const enabled=panel.getByRole('switch',{name:'Разрешить MCP-доступ'});
  if(await enabled.getAttribute('aria-checked')!=='true')await enabled.click();
  await expect(enabled).toHaveAttribute('aria-checked','true');
  // Select exactly the document under test; the account is shared across clients.
  const selected=await panel.locator('input[data-document-id]:checked').evaluateAll(inputs=>inputs.map(input=>input.dataset.documentId));
  for(const otherId of selected.filter(value=>value!==id)){const other=panel.locator('input[data-document-id="'+otherId+'"]');await other.click();await expect(other).not.toBeChecked();}
  const checkbox=panel.locator('input[data-document-id="'+id+'"]');
  if(!await checkbox.isChecked())await checkbox.click();
  await expect(checkbox).toBeChecked();
  await panel.getByRole('button',{name:'Создать API-токен'}).click();
  const secret=panel.getByLabel('Новый API-токен',{exact:true});
  await expect(secret).toBeVisible();
  const token=await secret.inputValue(), endpoint=await panel.getByLabel('Адрес MCP-сервера').inputValue();
  if(verifyClipboard) {
    await expect(secret).toHaveAttribute('type','password');
    await page.context().grantPermissions(['clipboard-read','clipboard-write']);
    await panel.getByRole('button',{name:'Копировать токен',exact:true}).click();
    await expect.poll(()=>page.evaluate(()=>navigator.clipboard.readText())).toBe(token);
    await panel.getByRole('button',{name:'Копировать конфигурацию MCP'}).click();
    await expect.poll(async()=>{try{return JSON.parse(await page.evaluate(()=>navigator.clipboard.readText())).mcpServers.figvam.headers.Authorization;}catch{return '';}}).toBe('Bearer '+token);
    await panel.getByRole('button',{name:'Показать',exact:true}).click();
    await expect(secret).toHaveAttribute('type','text');
    await panel.getByRole('button',{name:'Скрыть',exact:true}).click();
  }
  await page.locator('#home-documents').click();
  await page.locator('a[href="/documents/'+id+'"]').click();
  await expect(page).toHaveURL(documentUrl);
  return {token,endpoint};
}
module.exports={openAccountMcp,issueDocumentToken};
