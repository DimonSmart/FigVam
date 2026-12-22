const { expect } = require('@playwright/test');

async function openCreateDocument(page) {
  const name = page.getByLabel('Имя нового документа');
  if (!(await name.isVisible())) await page.locator('#open-create-document').click();
  await expect(name).toBeVisible();
}

async function openImportDocument(page) {
  const file = page.getByLabel('Файл документа (document.json или .figvam)');
  if (!(await file.isVisible())) await page.locator('#open-import-document').click();
  await expect(file).toBeVisible();
}

module.exports = { openCreateDocument, openImportDocument };
