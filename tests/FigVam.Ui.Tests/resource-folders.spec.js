const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

for(const kind of ['tokens','images']){
  const tokens=kind==='tokens',mode=tokens?'tokens':'images',separator=tokens?'.':'/';
  const rootName=tokens?'Все токены':'Все изображения';
  async function setup(page,request){
    const doc=randomUUID(),base='/api/v1/documents/'+doc,headers={Authorization:'Bearer '+bearer};
    expect((await request.post('/api/v1/documents',{headers,data:{documentId:doc,name:'Resource folders'}})).ok()).toBeTruthy();
    const ids=[randomUUID(),randomUUID(),randomUUID()];
    for(const [index,name] of ['Primary','Secondary','Third'].entries()){
      if(tokens){
        const literal={expression:'literal',value:{type:'spacing',value:8}};
        const response=await request.post(base+'/commands/add-token',{headers,data:{commandId:randomUUID(),tokenId:ids[index],name,type:1,values:{Light:literal,Dark:literal}}});
        expect(response.ok(),await response.text()).toBeTruthy();
      }else{
        const response=await request.put(base+'/assets/'+ids[index]+'?commandId='+randomUUID()+'&name='+name,{headers:{...headers,'Content-Type':'image/svg+xml'},data:'<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10" fill="red"/></svg>'});
        expect(response.ok(),await response.text()).toBeTruthy();
      }
    }
    await page.setViewportSize({width:1400,height:850});
    await page.goto('/documents/'+doc);
    await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
    await page.getByRole('button',{name:'Продолжить',exact:true}).click();
    await expect(page.locator('#editor-view')).toBeVisible();
    await page.locator('#document-mode-'+mode).click();
    const workspace=page.locator(tokens?'#token-workspace':'#image-workspace');
    const tree=workspace.locator('.resource-folder-tree');
    await expect(tree.getByRole('button',{name:rootName,exact:true})).toBeVisible();
    const folder=path=>tree.locator('[data-folder-path="'+path+'"]');
    const select=path=>folder(path).locator('[data-folder-select]');
    // Folder buttons remain focusable while mutation synchronization temporarily disables editing.
    const pressFolder=async(path,key)=>{
      const button=select(path);
      await expect(button).toHaveAttribute('draggable','true');
      await button.press(key);
    };
    const row=name=>tokens?workspace.locator('#tokens-list tr').filter({has:page.getByRole('button',{name,exact:true})}):workspace.locator('.asset-gallery .asset-card').filter({hasText:name});
    const manifest=async()=>{
      const result=await (await request.get(base+(tokens?'/tokens?limit=100':'/assets'),{headers})).json();
      return Object.fromEntries((tokens?result.items:result.assets).map(item=>[item.id,item.name]));
    };
    const folders=async()=>(await (await request.get(base+'/resource-folders?kind='+kind,{headers})).json()).explicitPaths;
    const history=async action=>{const response=await request.post(base+'/commands/'+action,{headers,data:{commandId:randomUUID()}});expect(response.ok(),await response.text()).toBeTruthy();};
    const create=async(parent,name)=>{
      await select(parent).click();
      await tree.getByRole('button',{name:'Создать папку',exact:true}).click();
      await tree.getByLabel('Имя папки',{exact:true}).fill(name);
      await tree.getByLabel('Имя папки',{exact:true}).press('Enter');
      const path=parent?parent+'/'+name:name;
      await expect(folder(path)).toBeVisible();
      await expect.poll(folders).toContain(path);
    };
    return {doc,base,headers,ids,workspace,tree,folder,select,row,manifest,folders,history,create,pressFolder};
  }

  test(kind+': shared folder lifecycle, drag and drop, history and reload',async({page,request})=>{
    const f=await setup(page,request);
    const [one,two,three]=f.ids;
    await f.create('','Products');
    await f.create('Products','Equipment');
    await f.create('','Target');
    await f.select('').click();
    await f.row('Primary').dragTo(f.folder('Products/Equipment'));
    await expect.poll(f.manifest).toMatchObject({[one]:['Products','Equipment','Primary'].join(separator)});
    await f.select('').click();
    await f.row('Secondary').click();
    await f.row('Third').click({modifiers:['Control']});
    await f.row('Secondary').dragTo(f.folder('Products/Equipment'));
    await expect.poll(f.manifest).toMatchObject({[two]:['Products','Equipment','Secondary'].join(separator),[three]:['Products','Equipment','Third'].join(separator)});
    await f.select('Products/Equipment').click();
    await expect(f.row('Primary')).toBeVisible();
    await f.row('Primary').dragTo(f.folder(''));
    await expect.poll(f.manifest).toMatchObject({[one]:'Primary'});
    await expect(f.row('Primary')).toHaveCount(0);
    await f.pressFolder('Products/Equipment','F2');
    await f.tree.getByLabel('Имя папки',{exact:true}).fill('Renamed');
    await f.tree.getByLabel('Имя папки',{exact:true}).press('Enter');
    await expect(f.folder('Products/Renamed')).toBeVisible();
    await expect.poll(f.manifest).toMatchObject({[two]:['Products','Renamed','Secondary'].join(separator)});
    await f.select('Products/Renamed').dragTo(f.folder('Target'));
    await expect(f.folder('Target/Renamed')).toBeVisible();
    await expect.poll(f.manifest).toMatchObject({[two]:['Target','Renamed','Secondary'].join(separator)});
    await f.history('undo');
    await expect(f.folder('Products/Renamed')).toBeVisible();
    await f.history('redo');
    await expect(f.folder('Target/Renamed')).toBeVisible();
    await f.create('Target','Empty');
    await f.pressFolder('Target/Empty','Delete');
    await expect(f.folder('Target/Empty')).toHaveCount(0);
    await f.pressFolder('Target/Renamed','Delete');
    await f.tree.getByRole('alertdialog',{name:'Удалить папку'}).getByRole('button',{name:'Отмена',exact:true}).click();
    await expect(f.folder('Target/Renamed')).toBeVisible();
    await f.pressFolder('Target/Renamed','Delete');
    await f.tree.getByRole('alertdialog',{name:'Удалить папку'}).getByRole('button',{name:'Удалить папку',exact:true}).click();
    await expect(f.folder('Target/Renamed')).toHaveCount(0);
    await expect.poll(f.manifest).toMatchObject({[two]:['Target','Secondary'].join(separator)});
    await f.create('','Persisted');
    await f.select('').click();
    await f.tree.getByRole('button',{name:'Создать папку',exact:true}).click();
    await f.tree.getByLabel('Имя папки',{exact:true}).fill('primary');
    await f.tree.getByLabel('Имя папки',{exact:true}).press('Enter');
    await expect(f.tree.getByRole('alert')).toContainText('Конфликт');
    await f.tree.getByLabel('Имя папки',{exact:true}).press('Escape');
    await page.reload();
    await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
    await page.getByRole('button',{name:'Продолжить',exact:true}).click();
    await page.locator('#document-mode-'+mode).click();
    await expect(f.folder('Persisted')).toBeVisible();
    await expect.poll(f.manifest).toMatchObject({[one]:'Primary',[two]:['Target','Secondary'].join(separator),[three]:['Target','Third'].join(separator)});
  });
  test(kind+': read-only folder tree has no mutation controls',async({page,request})=>{
    await page.route('**/api/v1/documents?*',async route=>{
      const response=await route.fetch(),body=await response.json();
      for(const item of body.items)item.role='Viewer';
      await route.fulfill({response,json:body});
    });
    const f=await setup(page,request);
    await expect(f.tree.getByRole('button',{name:'Создать папку',exact:true})).toHaveCount(0);
    await expect(f.tree.getByRole('button',{name:/Действия папки/})).toHaveCount(0);
    await expect(f.row('Primary')).toHaveAttribute('draggable','false');
  });
  if(!tokens)test('images: external file dropped directly into a folder',async({page,request})=>{
    const f=await setup(page,request);
    await f.create('','Incoming');
    const transfer=await page.evaluateHandle(()=>{const data=new DataTransfer();data.items.add(new File(['<svg xmlns="http://www.w3.org/2000/svg" width="4" height="4"><rect width="4" height="4" fill="blue"/></svg>'],'External.svg',{type:'image/svg+xml'}));return data;});
    await f.folder('Incoming').dispatchEvent('drop',{dataTransfer:transfer});
    await expect.poll(async()=>Object.values(await f.manifest())).toContain('Incoming/External');
  });
}
