import { t as translate } from "../i18n/language";
import {useEffect,useRef,useState,type DragEvent,type KeyboardEvent,type ReactElement} from 'react';
import {ChevronDown,ChevronRight,Folder,FolderOpen,Plus,Ellipsis} from 'lucide-react';
import {Button} from './Button';
import {TextInput} from './Inputs';
import {folderKey,folderPath,pathSegments,sameFolder,within,findResourceFolder,resourceNameError,splitResourceName,validResourceName,movedResourceName,type NamedResource,type ResourceKind,type ResourceFolderNode,type FolderEdit} from '../core/resource-folders';
type DragData={scope:string;kind:ResourceKind;ids:string[]}|{scope:string;kind:ResourceKind;path:string};
const mime='application/x-figvam-resource';
let activeDrag:DragData|null=null;
export function startResourceDrag(event:DragEvent,data:DragData,label:string){
  activeDrag=data;event.dataTransfer.effectAllowed='move';event.dataTransfer.setData(mime,JSON.stringify(data));event.dataTransfer.setData('text/plain',label);
  const preview=document.createElement('span');preview.className='resource-drag-preview';preview.textContent=label;document.body.append(preview);
  event.dataTransfer.setDragImage(preview,12,12);requestAnimationFrame(()=>preview.remove());
}
export function endResourceDrag(){activeDrag=null;}
export interface ResourceFolderTreeProps {
  tree:ResourceFolderNode;group:string[];collapsed:ReadonlySet<string>;toggle(key:string):void;select(parts:string[]):void;
  rootLabel:string;kind:ResourceKind;scope:string;readOnly:boolean;items:readonly NamedResource[];explicitPaths:readonly string[];
  edit(operation:FolderEdit):void;importFiles?(files:File[],parts:string[]):void;
}
export function ResourceFolderTree(p:ResourceFolderTreeProps){
  const [menu,setMenu]=useState<string|null>(null),[editing,setEditing]=useState<{mode:'create'|'rename';parts:string[];value:string}|null>(null),[deleting,setDeleting]=useState<string[]|null>(null),[error,setError]=useState(''),[drop,setDrop]=useState<string|null>(null);
  const root=useRef<HTMLDivElement>(null),timer=useRef<ReturnType<typeof setTimeout>|null>(null),input=useRef<HTMLInputElement>(null);
  function clearTimer(){if(timer.current!==null)clearTimeout(timer.current);timer.current=null;}
  useEffect(()=>()=>{clearTimer();},[]);
  useEffect(()=>{setMenu(null);setEditing(null);setDeleting(null);setError('');setDrop(null);},[p.scope,p.readOnly]);
  useEffect(()=>{if(editing){input.current?.focus();input.current?.select();}},[editing?.mode,editing?.parts]);
  function begin(mode:'create'|'rename',parts:string[]){
    if(p.readOnly)return;
    setMenu(null);setDeleting(null);setError('');
    if(mode==='create'&&p.collapsed.has(folderKey(parts)))p.toggle(folderKey(parts));
    setEditing({mode,parts,value:mode==='rename'?parts.at(-1)??'':''});
  }
  function submit(){
    if(!editing||p.readOnly)return;
    const value=editing.value.trim(),parent=editing.mode==='create'?editing.parts:editing.parts.slice(0,-1),parts=[...parent,value];
    if(splitResourceName(value,p.kind).length!==1||!validResourceName(value,p.kind)||folderPath(parts).length>256){setError(translate("Введите один непустой сегмент имени папки."));return;}
    const current=findResourceFolder(p.tree,parts);
    if(current&&!(editing.mode==='rename'&&sameFolder(parts,editing.parts))){setError(translate("Папка с таким именем уже существует."));return;}
    if(p.items.some(item=>sameFolder(splitResourceName(item.name,p.kind),parts))){setError(translate("Конфликт имени ресурса и папки."));return;}
    if(editing.mode==='create')p.edit({action:'create',destination:folderPath(parts)});
    else if(folderPath(parts)!==folderPath(editing.parts))p.edit({action:'rename',source:folderPath(editing.parts),destination:folderPath(parts)});
    setEditing(null);setError('');
  }
  function remove(parts:string[]){
    setMenu(null);setError('');
    const node=findResourceFolder(p.tree,parts);
    if(node&&(node.count||node.children.size))setDeleting(parts);else p.edit({action:'delete',source:folderPath(parts)});
  }
  function dragAllowed(data:DragData|null,parts:string[]){
    return !!data&&data.scope===p.scope&&data.kind===p.kind&&(!('path'in data)||!within(parts,pathSegments(data.path)));
  }
  function over(event:DragEvent,node:ResourceFolderNode){
    if(p.readOnly)return;
    const files=!!p.importFiles&&event.dataTransfer.types.includes('Files');
    if(!files&&!dragAllowed(activeDrag,node.segments))return;
    event.preventDefault();event.stopPropagation();event.dataTransfer.dropEffect=files?'copy':'move';
    const key=folderKey(node.segments);
    if(drop!==key){clearTimer();setDrop(key);if(p.collapsed.has(key))timer.current=setTimeout(()=>p.toggle(key),600);}
  }
  function receive(event:DragEvent,node:ResourceFolderNode){
    clearTimer();setDrop(null);if(p.readOnly)return;
    if(p.importFiles&&event.dataTransfer.files.length){event.preventDefault();event.stopPropagation();p.importFiles(Array.from(event.dataTransfer.files),node.segments);return;}
    const raw=event.dataTransfer.getData(mime);if(!raw)return;
    event.preventDefault();event.stopPropagation();
    let data:DragData;try{data=JSON.parse(raw) as DragData;}catch{return;}
    if(!dragAllowed(data,node.segments)){setError(translate("Нельзя переместить папку в себя или её потомка."));return;}
    if('path'in data){const source=pathSegments(data.path);if(sameFolder(source.slice(0,-1),node.segments))return;const target=[...node.segments,source.at(-1)!];if(findResourceFolder(p.tree,target)){setError(translate("Папка с таким именем уже существует."));return;}p.edit({action:'move-folder',source:data.path,destination:folderPath(node.segments)});}
    else if(Array.isArray(data.ids)&&data.ids.length){
      const ids=new Set(data.ids),moving=p.items.filter(i=>ids.has(i.id)),others=p.items.filter(i=>!ids.has(i.id)),names:NamedResource[]=[...others];
      for(const item of moving){const name=movedResourceName(item.name,p.kind,node.segments);const conflict=resourceNameError(name,names,p.kind,null,p.explicitPaths);if(conflict){setError(conflict);return;}names.push({id:item.id,name});}
      p.edit({action:'move-resources',resourceIds:data.ids,destination:folderPath(node.segments)});
    }
    setError('');endResourceDrag();
  }
  function keyboard(event:KeyboardEvent<HTMLButtonElement>,node:ResourceFolderNode){
    const key=folderKey(node.segments),buttons=Array.from(root.current?.querySelectorAll<HTMLButtonElement>('[data-folder-select]')??[]),index=buttons.indexOf(event.currentTarget);
    let next:HTMLButtonElement|undefined;
    switch(event.key){
      case 'ArrowDown':next=buttons[index+1];break;
      case 'ArrowUp':next=buttons[index-1];break;
      case 'Home':next=buttons[0];break;
      case 'End':next=buttons.at(-1);break;
      case 'ArrowRight':if(p.collapsed.has(key))p.toggle(key);else if(node.children.size)next=buttons[index+1];break;
      case 'ArrowLeft':if(node.children.size&&!p.collapsed.has(key))p.toggle(key);else next=buttons.find(b=>b.dataset.folderSelect===folderKey(node.segments.slice(0,-1)));break;
      case 'F2':if(node.segments.length)begin('rename',node.segments);break;
      case 'Delete':if(node.segments.length&&!p.readOnly)remove(node.segments);break;
      case 'ContextMenu':if(!p.readOnly)setMenu(key);break;
      case 'F10':if(event.shiftKey&&!p.readOnly)setMenu(key);else return;break;
      case 'Escape':setMenu(null);setDeleting(null);setEditing(null);break;
      default:return;
    }
    event.preventDefault();event.stopPropagation();next?.focus();
  }
  function editor(){return editing&&<form onSubmit={event=>{event.preventDefault();submit();}}><TextInput ref={input} aria-label={translate("Имя папки")} value={editing.value} onChange={event=>setEditing({...editing,value:event.currentTarget.value})} onKeyDown={event=>{if(event.key==='Escape'){event.preventDefault();event.stopPropagation();setEditing(null);setError('');}}}/><Button type="submit">OK</Button><Button onClick={()=>{setEditing(null);setError('');}}>{translate("Отмена")}</Button></form>;}
  function draw(node:ResourceFolderNode):ReactElement{
    const key=folderKey(node.segments),expanded=!p.collapsed.has(key),isRoot=node.segments.length===0,selected=sameFolder(node.segments,p.group),label=node.segments.at(-1)??p.rootLabel;
    return <div key={key} role="treeitem" aria-selected={selected} aria-expanded={node.children.size?expanded:undefined} className="token-group-branch">
      <div className="token-group-row" data-folder-path={folderPath(node.segments)} data-drop-target={drop===key?'true':undefined}
        style={drop===key?{outline:'2px solid currentColor',outlineOffset:-2}:undefined}
        onContextMenu={event=>{if(!p.readOnly){event.preventDefault();setMenu(menu===key?null:key);}}}
        onDragOver={event=>over(event,node)} onDragLeave={event=>{if(!event.currentTarget.contains(event.relatedTarget as Node|null)){clearTimer();setDrop(null);}}} onDrop={event=>receive(event,node)}>
        {node.children.size?<Button aria-label={(expanded?translate("Свернуть "):translate("Раскрыть "))+(isRoot?translate("все папки"):label)} aria-expanded={expanded} onClick={()=>p.toggle(key)}>{expanded?<ChevronDown size={14}/>:<ChevronRight size={14}/>}</Button>:<span aria-hidden="true"/>}
        <Button className="token-group-select" data-folder-select={key} aria-label={label} aria-pressed={selected} title={folderPath(node.segments)||label} onClick={()=>p.select(node.segments)} onKeyDown={event=>keyboard(event,node)}
          draggable={!isRoot&&!p.readOnly} onDragStart={event=>startResourceDrag(event,{scope:p.scope,kind:p.kind,path:folderPath(node.segments)},label)} onDragEnd={()=>{endResourceDrag();clearTimer();setDrop(null);}}>
          {expanded?<FolderOpen size={14}/>:<Folder size={14}/>}<span className="resource-folder-label">{label}</span><small aria-label={node.count+translate(" ресурсов")}>{node.count}</small>
        </Button>
        {!p.readOnly&&<Button aria-label={translate("Действия папки ")+label} onClick={()=>setMenu(menu===key?null:key)}><Ellipsis size={14}/></Button>}
      </div>
      {menu===key&&!p.readOnly&&<div role="group" aria-label={translate("Действия папки")}><Button onClick={()=>begin('create',node.segments)}>{translate("Новая папка")}</Button>{!isRoot&&<><Button onClick={()=>begin('rename',node.segments)}>{translate("Переименовать")}</Button><Button onClick={()=>remove(node.segments)}>{translate("Удалить")}</Button></>}<Button onClick={()=>setMenu(null)}>{translate("Закрыть")}</Button></div>}
      {editing?.mode==='rename'&&sameFolder(editing.parts,node.segments)&&editor()}
      {deleting&&sameFolder(deleting,node.segments)&&<div role="alertdialog" aria-label={translate("Удалить папку")}><p>{translate("Переместить содержимое в родительскую папку и удалить папку?")}</p><Button onClick={()=>{p.edit({action:'delete',source:folderPath(deleting),promote:true});setDeleting(null);}}>{translate("Удалить папку")}</Button><Button onClick={()=>setDeleting(null)}>{translate("Отмена")}</Button></div>}
      {expanded&&<div role="group" className="token-group-children">{editing?.mode==='create'&&sameFolder(editing.parts,node.segments)&&editor()}{[...node.children.values()].sort((a,b)=>(a.segments.at(-1)??'').localeCompare(b.segments.at(-1)??'')).map(draw)}</div>}
    </div>;
  }
  return <div className="resource-folder-tree"><div className="resource-folder-heading"><strong>{translate("Папки")}</strong>{!p.readOnly&&<Button aria-label={translate("Создать папку")} onClick={()=>begin('create',p.group)}><Plus size={16}/>{translate("Папка")}</Button>}</div><div ref={root} role="tree" aria-label={translate("Папки ресурсов")}>{draw(p.tree)}</div>{error&&<p role="alert">{error}</p>}</div>;
}
