const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');

const visual = id => '[data-visual-node="'+id+'"]';

test('TabControl renders custom headers and switches without document mutations', async ({page,request})=>{
  const documentId=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),controlId=randomUUID();
  const base='/api/v1/documents/'+documentId;
  const headers={Authorization:'Bearer '+bearer};
  async function post(path,data){
    const res=await request.post(path,{headers,data});
    expect(res.ok(),await res.text()).toBeTruthy();
    return res.json();
  }
  async function read(path){
    const res=await request.get(base+'/'+path,{headers});
    expect(res.ok(),await res.text()).toBeTruthy();
    return res.json();
  }
  const command=(name,data)=>post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await post('/api/v1/documents',{documentId,name:'TabControl E2E'});
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:500}});
  const otherScreenId=randomUUID();
  await command('add-screen',{pageId,screenId:otherScreenId,dimensions:{width:800,height:500}});
  await command('add-node',{nodeId:controlId,parentId:screenId,kind:'TabControl'});
  const data=await read('nodes/'+controlId+'?fields=tabControl');
  const config=data.items[0].tabControl;
  const [first,second,third]=config.tabs;
  const inputId=randomUUID();
  await command('add-node',{nodeId:inputId,parentId:first.contentNodeId,kind:'TextInput',properties:{x:{type:'number',value:20},y:{type:'number',value:65}}});
  const current=await read('nodes/'+controlId+'?fields=tabControl');
  const edit=await command('edit-nodes',{expectedRevision:current.revision,operations:[{action:'set-tab-control',nodeId:controlId,tabControl:{...config,tabs:[first,{...second,enabled:false},third]}}]});

  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  const screenButton=id=>page.locator(`#screens .screen-select[data-screen-id="${id}"]`);
  await screenButton(screenId).click();
  const design=page.locator('#screen-boundary');
  await expect(design.locator(visual(controlId)).getByRole('tab')).toHaveCount(3);
  await expect(design.locator(visual(first.contentNodeId))).toHaveCount(1);
  await screenButton(otherScreenId).click();
  await expect(design.locator(visual(controlId))).toHaveCount(0);
  await screenButton(screenId).click();
  await expect(design.locator(visual(first.contentNodeId))).toHaveCount(1);
  // Design can inspect disabled content after returning, using the tab's keyboard controls.
  await design.getByRole('tab',{name:first.title,exact:true}).press('ArrowRight');
  await expect(design.getByRole('tab',{name:second.title,exact:true})).toHaveAttribute('aria-selected','true');
  await expect(design.locator(visual(second.contentNodeId))).toHaveCount(1);
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport [data-preview-screen="'+screenId+'"]');
  const a=preview.getByRole('tab',{name:first.title,exact:true});
  const b=preview.getByRole('tab',{name:second.title,exact:true});
  const c=preview.getByRole('tab',{name:third.title,exact:true});
  await expect(a).toHaveAttribute('aria-selected','true');
  await expect(b).toHaveAttribute('aria-disabled','true');
  const input=preview.locator(visual(inputId)).locator('input');
  await input.fill('kept across tabs');
  await a.focus();
  await page.keyboard.press('ArrowRight');
  await expect(c).toHaveAttribute('aria-selected','true');
  await expect(preview.locator(visual(first.contentNodeId))).toHaveCount(0);
  await expect(preview.locator(visual(third.contentNodeId))).toHaveCount(1);
  await c.focus();
  await page.keyboard.press('ArrowRight');
  await expect(a).toHaveAttribute('aria-selected','true');
  await expect(input).toHaveValue('kept across tabs');
  await c.click();
  await expect(c).toHaveAttribute('aria-selected','true');
  await page.getByRole('button',{name:'Сбросить Preview',exact:true}).click();
  await expect(a).toHaveAttribute('aria-selected','true');
  await expect(input).toHaveValue('');
  const saved=await read('nodes/'+controlId+'?fields=tabControl');
  expect(saved.revision).toBe(edit.revision);
  expect(saved.items[0].tabControl.defaultTabId).toBe(first.contentNodeId);
});

test('Seven editable tab gallery screens project in both themes', async ({server,request})=>{
  test.setTimeout(240_000);
  const {createTabGallery}=await import('../../docs/examples/create-tab-gallery.mjs');
  const gallery=await createTabGallery(server.url,bearer);
  expect(gallery.screens.map(s=>s.name)).toEqual([
    'Material Tabs','Segmented Control','IDE Tabs','Vertical Navigation','Dashboard Tabs','Mobile Navigation','Nested Tabs'
  ]);
  const headers={Authorization:'Bearer '+bearer};
  for(const screen of gallery.screens){
    for(const theme of ['Light','Dark']){
      const params=new URLSearchParams({revision:String(gallery.revision),theme,previewWidth:'820',previewHeight:'520',limit:'100'});
      const res=await request.get('/api/v1/documents/'+gallery.documentId+'/screens/'+screen.screenId+'/layout?'+params,{headers});
      expect(res.ok(),await res.text()).toBeTruthy();
      const layout=await res.json();
      expect(layout.diagnostics,screen.name+' '+theme).toEqual([]);
      const rendered=layout.renderNodes.filter(n=>n.tabHeader?.controlId===screen.controlId);
      expect(rendered).toHaveLength(3);
      expect(rendered.filter(n=>n.tabHeader.selected)).toHaveLength(1);
      expect(layout.boxes.some(b=>b.objectId===screen.tabs[0])).toBeTruthy();
      expect(layout.boxes.some(b=>b.objectId===screen.tabs[1])).toBeFalsy();
      expect(layout.renderNodes.filter(n=>n.tabHeader).length).toBe(screen.name==='Nested Tabs'?6:3);
    }
  }
});
