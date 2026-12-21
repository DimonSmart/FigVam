import { guidedAlias, parseGuidedScenario, validGuidedDuration, type GuidedBinding, type GuidedMarkdown, type GuidedScenario, type GuidedStep } from './guided-preview';

type LocatorNode = {id:string; kind:string; tag?:string};
type Catalog = {screens:ReadonlySet<string>; nodes:ReadonlyMap<string,readonly LocatorNode[]>};
type Command =
  | {kind:'highlight'; alias:string; ms:number; line:number}
  | {kind:'click'; alias:string; line:number}
  | {kind:'fill'; alias:string; value:string; line:number}
  | {kind:'expect'|'require'; alias:string; line:number}
  | {kind:'banner'; ms:number; line:number};
type Section={heading:string; line:number; prose:string[]; commands:Command[]};
const problem=(line:number,message:string):never=>{throw new Error('Строка '+line+': '+message);};

export function readGuidedMarkdown(source:string) {
  if(source.length>50_000)throw new Error('Markdown слишком большой.');
  const sections:Section[]=[];
  let name='', section:Section|undefined, fence=0, seenFence=false;
  for(const [index, raw] of source.split(/\r?\n/).entries()){
    const line=index+1, value=raw.trim();
    if(fence){
      if(value==='\x60\x60\x60'){fence=0;continue;}
      if(!value)continue;
      if(!section)problem(line,'Нужен заголовок шага.');
      section!.commands.push(readCommand(value,line));
      continue;
    }
    if(!value){section?.prose.push('');continue;}
    if(value.startsWith('# ')){
      if(name||section)problem(line,'Название указывается один раз перед шагами.');
      name=value.slice(2).trim();
    }else if(value.startsWith('## ')){
      if(!name)problem(line,'Сначала укажите название: # Сценарий.');
      section={heading:value.slice(3).trim(),line,prose:[],commands:[]};
      sections.push(section);seenFence=false;
    }else if(value==='\x60\x60\x60figvam'){
      if(!section||seenFence)problem(line,'В шаге допускается один блок figvam.');
      fence=line;seenFence=true;
    }else if(value.startsWith('\x60\x60\x60')){
      problem(line,'Поддерживаются только блоки figvam.');
    }else if(section){
      section.prose.push(value);
    }else{
      problem(line,'Пояснение должно находиться под заголовком шага.');
    }
  }
  if(fence)problem(fence,'Закройте блок figvam.');
  if(!name||!sections.length)throw new Error('Нужны название (#) и хотя бы один шаг (##).');
  if(name.length>120||sections.length>50)throw new Error('До 120 символов в названии и до 50 шагов.');
  return {name,sections};
}

function duration(text:string,line:number){
  const ms=/^\d+(?:\.\d{1,3})?s$/.test(text)?Math.round(Number(text.slice(0,-1))*1000):NaN;
  if(!validGuidedDuration(ms))return problem(line,'Длительность от 0.1s до 30s.');
  return ms;
}
function readCommand(text:string,line:number):Command {
  if(text.startsWith('banner '))return {kind:'banner',line,ms:duration(text.slice(7).trim(),line)};

  const match=/^(highlight|click|fill|expect screen|require screen) @([a-z][a-z0-9_-]{0,63})(?:[ \t]+(.+))?$/.exec(text);
  if(!match||!match[2])return problem(line,'Ожидается highlight @client-name 1s, click @save, fill @client-name "текст" или require screen @next-screen.');
  const verb=match[1],alias=match[2],arg=match[3]??'';
  if(verb==='highlight')return {kind:'highlight',alias,line,ms:duration(arg,line)};
  if(verb==='fill'){
    let value:unknown;
    try{value=JSON.parse(arg);}catch{return problem(line,'Текст для fill нужен в двойных кавычках.');}
    if(typeof value!=='string'||!value.trim()||value.length>1024)return problem(line,'Введите демонстрационный текст до 1024 символов.');
    return {kind:'fill',alias,line,value};
  }
  if(arg)return problem(line,'Лишние аргументы команды.');
  return {kind:verb==='click'?'click':verb==='require screen'?'require':'expect',alias,line};
}

export function compileGuidedMarkdown(scenarioId:string, startScreenId:string, source:GuidedMarkdown,catalog:Catalog):GuidedScenario{
  const {name,sections}=readGuidedMarkdown(source.text);
  const used=new Map<string,GuidedBinding>();
  let screenId=startScreenId;
  if(!catalog.screens.has(screenId))throw new Error('Стартовый экран не найден.');
  function bound(cmd:Exclude<Command,{kind:'banner'}>,screenId:string):GuidedBinding {
    const saved=used.get(cmd.alias)??(Object.hasOwn(source.bindings,cmd.alias)?source.bindings[cmd.alias]:undefined);
    let binding=saved;
    if(!binding&&cmd.kind!=='expect'&&cmd.kind!=='require'){
      const tagged=catalog.nodes.get(screenId)?.filter(n=>n.tag===cmd.alias)??[];
      if(tagged.length>1)return problem(cmd.line,'Тег @'+cmd.alias+' неоднозначен на этом экране. Выберите элемент.');
      const hit=tagged[0];
      if(hit)binding={screenId,nodeId:hit.id};
    }
    if(!binding)return problem(cmd.line,'Привяжите @'+cmd.alias+' в редакторе.');
    if(cmd.kind==='expect'||cmd.kind==='require'){
      if(binding.nodeId||!catalog.screens.has(binding.screenId))return problem(cmd.line,'@'+cmd.alias+' должен ссылаться на существующий экран.');
    }else{
      if(binding.screenId!==screenId)return problem(cmd.line,'@'+cmd.alias+' находится на другом экране.');
      const node=catalog.nodes.get(screenId)?.find(n=>n.id===binding!.nodeId);
      if(!node)return problem(cmd.line,'Элемент @'+cmd.alias+' удалён или перенесён на другой экран. Обновите привязку.');
      if(cmd.kind==='click'&&node.kind!=='Button'||cmd.kind==='fill'&&node.kind!=='TextInput')
        return problem(cmd.line,'Тип элемента @'+cmd.alias+' не подходит для '+cmd.kind+'.');
    }
    used.set(cmd.alias,binding);
    return binding;
  }
  const steps=sections.flatMap((section):GuidedStep[]=>{
    const prose=section.prose.join('\n').trim();
    const step:GuidedStep={text:prose||section.heading,heading:section.heading,screenId,action:'note'};
    if(step.text.length>500||section.heading.length>120)problem(section.line,'До 120 символов в заголовке и до 500 в пояснении.');
    const prefix:GuidedStep[]=[];
    for(const [index,cmd] of section.commands.entries()){
      if(step.expect)problem(cmd.line,'expect screen должен быть последней командой шага.');
      if(cmd.kind==='banner'){
        if(index!==0&&!(index===1&&section.commands[0]?.kind==='require'))problem(cmd.line,'banner ставится перед подсветкой или действием.');
        prefix.push({action:'banner',screenId,text:step.text,heading:step.heading,durationMs:cmd.ms});
        step.text='';step.heading=undefined;continue;
      }
      if(cmd.kind==='require'){
        if(index!==0)problem(cmd.line,'require screen ставится первым в шаге.');
        screenId=bound(cmd,screenId).screenId;step.screenId=screenId;
        prefix.push({action:'require',screenId,text:''});continue;
      }
      // A pinned target can declare the screen of its own step without a
      // second instruction on the preceding action.
      if(cmd.kind!=='expect'&&step.action==='note'&&!step.highlight&&
        section.commands[0]?.kind!=='require'&&Object.hasOwn(source.bindings,cmd.alias)){
        const pinned=source.bindings[cmd.alias];
        if(pinned?.nodeId)step.screenId=screenId=pinned.screenId;
      }
      const binding=bound(cmd,screenId);
      if(cmd.kind==='highlight'){
        if(step.highlight||step.action!=='note')problem(cmd.line,'Одна подсветка до действия в шаге.');
        step.highlight={nodeId:binding.nodeId!,ms:cmd.ms};
      }else if(cmd.kind==='expect'){
        step.expect={screenId:binding.screenId};
      }else{
        if(step.action!=='note')problem(cmd.line,'В шаге может быть только один click или fill.');
        step.nodeId=binding.nodeId;step.action=cmd.kind==='fill'?'input':'click';
        if(cmd.kind==='fill')step.value=cmd.value;
      }
    }
    if(step.expect?.screenId)screenId=step.expect.screenId;
    if(prefix.length&&step.action==='note'){
      if(step.highlight)step.action='highlight';
      else if(!step.expect&&(!prose||prefix.some(s=>s.action==='banner')))return prefix;
      else if(!step.text){step.text=prose||section.heading;step.heading=section.heading;}
    }
    return [...prefix,step];
  });
  return parseGuidedScenario(JSON.stringify({id:scenarioId,name,startScreenId,steps,markdown:{text:source.text,bindings:Object.fromEntries(used)}}));
}

export function suggestedGuidedAlias(label:string, bindings:Record<string,GuidedBinding>, binding:GuidedBinding){
  const current=Object.entries(bindings).find(([,existing])=>existing.screenId===binding.screenId&&existing.nodeId===binding.nodeId);
  if(current)return current[0];
  const slug=label.toLowerCase().replace(/[^a-z0-9_-]+/g,'-').replace(/^[^a-z]+|[-_]+$/g,'').slice(0,55);
  const base=guidedAlias.test(slug)?slug:binding.nodeId?'element':'screen';
  let alias=base, counter=2;
  while(Object.hasOwn(bindings,alias))alias=base+'-'+counter++;
  return alias;
}
