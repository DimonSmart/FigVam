const { expect } = require('@playwright/test');
async function openImport(page) {
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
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
async function uploadImage(page,file,{duplicate=false}={}) {
  const input=await openImport(page);
  const pending=page.waitForResponse(r=>r.request().method()==='PUT'&&r.url().includes('/assets/'));
  await input.setInputFiles(file);
  if(duplicate)await page.locator('.asset-import-dialog[open]').getByRole('alertdialog').getByRole('button',{name:'Создать копию'}).click();
  const response=await pending;
  expect(response.ok(),await response.text()).toBeTruthy();
  await expect(page.locator('.asset-import-dialog [data-upload-status="done"]')).toHaveCount(1);
  await closeImport(page);
  return new URL(response.url()).pathname.split('/').pop();
}
module.exports={openImport,closeImport,pickAsset,uploadImage};
