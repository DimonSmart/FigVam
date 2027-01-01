const { expect } = require('@playwright/test');
// Opening account/application settings leaves the document via the ordinary catalog link.
async function showHome(page, section) {
  if(await page.locator('#editor-view').isVisible()) await page.locator('.document-back').click();
  await expect(page.locator('#documents-view')).toBeVisible();
  await page.locator('#home-'+section).click();
  await expect(page.locator('#home-'+section+'-content')).toBeVisible();
}
// Explicit navigation helpers for Playwright scenarios using FigVam's application shell.
async function show(page, panel) {
  // Wait for async navigation to finish before testing responsive panel visibility.
  await expect(page.locator('#editor-view')).toBeVisible();
  if(panel==='account'||panel==='settings')return showHome(page,panel==='account'?'profile':'settings');
  const settingsSections={share:'collaboration'};
  if(settingsSections[panel]){
    await page.locator('#document-mode-settings').click();
    await page.locator('#settings-section-'+settingsSections[panel]).click();
    await expect(page.locator('#settings-panel-'+settingsSections[panel])).toBeVisible();
    return;
  }
  if(await page.locator('#settings-workspace').isVisible())await page.locator('#document-mode-editor').click();
  if (panel === 'playground-settings') {
    const panelToggle=page.locator('#playground-panel-toggle');
    await expect(panelToggle).toBeVisible();
    if(await panelToggle.getAttribute('aria-expanded')!=='true')await panelToggle.click();
    await expect(page.locator('#playground-settings')).toBeVisible();
    const trigger=page.locator('#playground-settings-toggle');
    if(await trigger.getAttribute('aria-expanded')!=='true')await trigger.click();
    await expect(page.getByRole('complementary',{name:'Конфигурация Playground'})).toBeVisible();
    return;
  }
  if (panel === 'canvas-view') {
    const trigger=page.locator('#canvas-view-trigger');
    if(await trigger.getAttribute('aria-expanded')!=='true')await trigger.click();
    await expect(page.getByRole('dialog',{name:'Настройки вида холста'})).toBeVisible();
    return;
  }
  if (['styles','tokens','fonts','images'].includes(panel)) {
    await page.locator('#document-mode-library').click();
    await page.locator('#library-'+panel).click();
    await expect(page.locator('#library-panel-'+panel)).toBeVisible();
    return;
  }
  if (await page.locator('#library-workspace').isVisible()) {
    await page.locator('#document-mode-editor').click();
  }
  const diagnostics=page.locator('#diagnostics-trigger');
  if(panel==='diagnostics'){
    await expect(diagnostics).toBeVisible();
    if(await diagnostics.getAttribute('aria-expanded')!=='true')await diagnostics.click();
    await expect(page.getByRole('dialog',{name:'Ошибки экрана'})).toBeVisible();
    return;
  }
  if(await page.locator('#diagnostics-trigger[aria-expanded=true]').count())await page.keyboard.press('Escape');
  const variants = page.locator('#screen-variants-trigger');
  if (panel === 'variants') {
    if(!await variants.isVisible())await show(page,'design');
    if (await variants.getAttribute('aria-expanded')!=='true') await variants.click();
    await expect(page.getByRole('dialog',{name:'Варианты экрана'})).toBeVisible();
    return;
  }
  if (await page.locator('#screen-variants-trigger[aria-expanded=true]').count()) await page.keyboard.press('Escape');
  const tabs = {
    layers: 'tab-layers', components: 'tab-components',
    design: 'tab-design', prototype: 'tab-prototype'
  };
  if (panel === 'file' || panel === 'export' || panel === 'rename') {
    const trigger=page.locator('#file-menu-trigger');
    if(panel==='rename'&&await page.locator('#document-rename-dialog').isVisible())return;
    if(panel==='export'&&await page.locator('#export-json').isVisible())return;
    if(await trigger.getAttribute('aria-expanded')!=='true')await trigger.click();
    if(panel==='rename'){const item=page.getByRole('menuitem',{name:'Переименовать…'});if(await item.isEnabled())await item.click();}
    if(panel==='export'){await page.getByRole('menuitem',{name:'Экспорт',exact:true}).hover();await expect(page.locator('#export-json')).toBeVisible();}
    return;
  }
  if(panel==='history'||panel==='version'){
    const history=page.locator('#version-history-panel');
    if(!await history.isVisible()){await show(page,'file');await page.locator('#open-version-history').click();}
    await expect(history).toBeVisible();
    if(panel==='version'&&await page.locator('#open-version-form').isVisible()&&!await page.locator('#version-save').isVisible())await page.locator('#open-version-form').click();
    return;
  }
  const menus = {
    palette: '.palette-options', screen: '.screen-options',
    page: '#pages > li:has(> .page-select[aria-pressed="true"]) > .navigator-context-menu'
  };
  if (tabs[panel]) {
    if (['design','prototype'].includes(panel) && await page.locator('#component-inspector-title').isVisible()) await page.locator('#tab-layers').click();
    const tab = page.locator('#' + tabs[panel]);
    const sidebar = await tab.evaluate(el => el.closest('aside')?.className || '');
    if (sidebar.includes('layers-sidebar') && await page.locator('.layers-sidebar').isHidden()) {
      await page.getByRole('button', { name: 'Показать или скрыть слои' }).click();
    }
    if (sidebar.includes('properties-sidebar') && await page.locator('.properties-sidebar').isHidden()) {
      await page.getByRole('button', { name: 'Показать или скрыть инспектор' }).click();
    }
    if (await tab.getAttribute('aria-selected') !== 'true' || (panel==='components' && !await page.locator('#component-inspector-title').isVisible())) await tab.click();
    await expect(page.locator('#' + (await tab.getAttribute('aria-controls')))).toBeVisible();
    return;
  }
  if (!menus[panel]) throw new Error('Unknown editor panel: ' + panel);
  if (panel === 'screen' || panel === 'page') await show(page, 'layers');
  // A newly added page is selected only after the server has committed the command.
  // Opening the form before that transition can make its controls disappear mid-fill.
  if (panel === 'screen' || panel === 'page') {
    await expect(page.locator('#pages > li > .page-select[aria-pressed="true"]')).toHaveCount(1);
    await expect(page.locator('#page-edit')).not.toHaveAttribute('inert', '');
  }
  const details = page.locator(menus[panel]);
  if (!(await details.evaluate(node => node.open))) await details.locator(':scope > summary').click();
}
async function renameRow(row, kind) {
  await row.locator(':scope > .navigator-context-menu > summary').click();
  await row.locator(':scope > .navigator-context-menu').getByRole('button',
    {name: kind === 'page' ? 'Переименовать страницу' : 'Переименовать экран', exact: true}).click();
}
async function openSize(page, selector) {
  const scope=typeof selector==='string'?page.locator(selector):selector;
  const inline=scope.locator(':scope > .size-editor-fields');
  if(await inline.count()){await expect(inline).toBeVisible();return;}
  const trigger=scope.locator('.size-editor-trigger').first();
  await expect(trigger).toBeVisible();
  if(await trigger.getAttribute('aria-expanded')!=='true')await trigger.click();
  await expect(scope.locator('.size-editor-popup').first()).toBeVisible();
}
async function closeSize(page, selector) {
  const scope=typeof selector==='string'?page.locator(selector):selector;
  const trigger=scope.locator('.size-editor-trigger').first();
  if(await trigger.isVisible()&&await trigger.getAttribute('aria-expanded')==='true')await trigger.click();
  await expect(scope.locator('.size-editor-popup').first()).toBeHidden();
}
module.exports = { show, showHome, renameRow, openSize, closeSize };
