const { expect } = require('@playwright/test');
async function openImport(page) {
  await page.locator('#document-mode-images').click();
  await page.locator('#image-workspace > header').getByRole('button',{name:'Импортировать',exact:true}).click();
  return page.locator('.asset-import-dialog[open] input[type=file]');
}
async function closeImport(page) {
  await page.locator('.asset-import-dialog[open]').getByRole('button',{name:'Закрыть',exact:true}).click();
  await page.locator('#document-mode-editor').click();
}
async function pickAsset(page, trigger, id) {
  await trigger.click();
  await page.locator('.asset-picker-dialog[open] .asset-card[data-asset-id="'+id+'"]').click();
}
async function uploadImage(page,file) {
  const input=await openImport(page);
  const pending=page.waitForResponse(r=>r.request().method()==='PUT'&&r.url().includes('/assets/'));
  const acceptDuplicate=dialog=>dialog.accept();
  page.on('dialog',acceptDuplicate);
  try { await input.setInputFiles(file); } finally { /* confirmation may arrive after file selection */ }

  const response=await pending.finally(()=>page.off('dialog',acceptDuplicate));
  expect(response.ok(),await response.text()).toBeTruthy();
  await expect(page.locator('.asset-import-dialog [data-upload-status="done"]')).toHaveCount(1);
  await closeImport(page);
  return new URL(response.url()).pathname.split('/').pop();
}
module.exports={openImport,closeImport,pickAsset,uploadImage};
