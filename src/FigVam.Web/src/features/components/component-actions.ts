import { t as translate } from "../../i18n/language";
import type { CanvasNode } from '../../canvas/canvas-model';
import type { components } from '../../api/schema.generated';
import type { NodeEdit } from '../editor/node-command';
import { createTemplateUse } from '../editor/control-template-inspector';
import type { Detail } from './catalog';
type S=components['schemas'];
export interface LibraryEditorContext { canEdit:boolean; canInsert:boolean; canCreate?:boolean; selectionCount?:number; selected:CanvasNode|null; reason:string }
export interface TemplateTarget { id:string; label:string; edit:NodeEdit }
export function templateTargets(definition:Detail,selected:CanvasNode|null,contracts:readonly S['ControlTemplateContract'][],templateKind=definition.controlTemplate?.controlKind??null):TemplateTarget[]{
  const metadata=definition.controlTemplate;
  if(!selected||templateKind!==selected.kind)return [];
  const contract=contracts.find(c=>c.controlKind===selected.kind);
  if(!contract)return [];
  const use=createTemplateUse(definition,contract);
  const roles=Object.values(metadata?.roles??{});
  const full=contract.parts.every(part=>{
    const count=roles.filter(r=>r===part.name).length;
    return count>=Number(part.minimumCount)&&count<=Number(part.maximumCount);
  });
  const result:TemplateTarget[]=[];
  if(selected.kind==='TabControl'){
    if((full||!metadata)&&selected.tabControl)result.push({id:'header',label:translate("Заголовки вкладок"),edit:{action:'set-tab-control',nodeId:selected.id,
      tabControl:{...selected.tabControl,headerTemplate:use.assignment}}});
    return result;
  }
  if(!metadata)return [];
  const old=selected.controlTemplate;
  if(full&&(!old||Object.keys(old.partTemplates).every(role=>roles.includes(role))))
    result.push({id:'full',label:translate("Полный шаблон"),edit:{action:'set-control-template',nodeId:selected.id,
      controlTemplate:{full:use,partTemplates:old?.partTemplates??{}}}});
  if(old&&roles.length===1){
    const role=roles[0];
    const part=contract.parts.find(p=>p.name===role&&p.supportsPartTemplate!==false);
    if(part&&role)result.push({id:'part:'+role,label:translate("Часть: ")+role,edit:{action:'set-control-template',nodeId:selected.id,
      controlTemplate:{...old,partTemplates:{...old.partTemplates,[role]:use}}}});
  }
  return result;
}
