import { t as translate } from "../../i18n/language";
import { ColorPicker } from '../../ui/ColorPicker';
import { TextInput } from '../../ui/Inputs';
import { StatusMessage } from '../../ui/Feedback';
import { createViewModel } from '../../app/view-model';
import type { AuthPolicy } from '../../api/auth-client';
import { ApiError } from '../../api/api-client';
import { requiredRecord, text, array, aborted } from '../../api/decode';
interface Point { x: number; y: number }
interface Participant { actorId: string | null; name: string; color: string; screenId: string | null; selectedIds: string[]; cursor: Point | null }
interface Context { token: string | null; documentId: string | null; navigationEpoch: number; selectedLayer: {id:string} | null; selectedScreen: string | null }
interface Options { auth: AuthPolicy; isEditorVisible(): boolean;  models:ReturnType<typeof createPresenceModels>; element(id:string):HTMLElement; getContext():Context; toViewportPoint(point:Point):Point }
function participant(value:unknown):Participant {
  const p=requiredRecord(value), color=text(p.color);
  if(!/^#[0-9a-fA-F]{6}$/.test(color))throw new TypeError('Invalid presence color');
  let cursor:Point|null=null;
  if(p.cursor!=null){const c=requiredRecord(p.cursor);if(typeof c.x!=='number'||typeof c.y!=='number'||!Number.isFinite(c.x)||!Number.isFinite(c.y))throw new TypeError('Invalid presence cursor');cursor={x:c.x,y:c.y};}
  return {actorId:p.actorId==null?null:text(p.actorId),name:text(p.name),color,screenId:p.screenId==null?null:text(p.screenId),selectedIds:array(p.selectedIds,text),cursor};
}
type Marker={p:Participant;i:number;x:number;y:number};
function PresenceList({participants}:{participants:Participant[]}){
  return <>{participants.map((p,i)=><li key={p.actorId??i}><details><summary><span className="presence-swatch" style={{backgroundColor:p.color}} aria-hidden="true"/>{p.name}</summary><small>{translate("Цвет ")+p.color+translate(" · экран: ")+(p.screenId||translate("не выбран"))+translate(" · выбранные ID: ")+(p.selectedIds.length?p.selectedIds.join(', '):translate("нет"))+' · '+(p.cursor?translate("курсор: ")+p.cursor.x+', '+p.cursor.y:translate("курсор недоступен"))}</small></details></li>)}</>;
}
function PresenceBadge({participants}:{participants:Participant[]}){
  return participants.length>1?<span className="presence-count" aria-label={translate("Участников: ")+participants.length} title={translate("Участников: ")+participants.length}>{participants.length}</span>:null;
}
function PresenceMarkers({visible,animate=false}:{visible:Marker[];animate?:boolean}){
  return <>{visible.map(({p,i,x,y})=><span key={p.actorId??i} className="presence-marker" data-animate={animate} style={{left:x,top:y,borderColor:p.color}}>{'◆ '+p.name}</span>)}</>;
}
function PresenceSettings({name,color,status,changeName,changeColor}:{name:string;color:string;status:string;changeName(value:string):void;changeColor(value:string):void}){
  return <><label htmlFor="presence-name">{translate("Ваше имя для участников")}</label><TextInput id="presence-name" maxLength={128} value={name} autoComplete="off" onChange={event=>changeName(event.currentTarget.value)}/><label htmlFor="presence-color">{translate("Ваш цвет")}</label><ColorPicker id="presence-color" label={translate("Ваш цвет")} value={color} onCommit={changeColor}/><StatusMessage id="presence-status">{status}</StatusMessage></>;
}
export function createPresenceModels(){return {list:createViewModel(PresenceList),badge:createViewModel(PresenceBadge),markers:createViewModel(PresenceMarkers),settings:createViewModel(PresenceSettings)};}
const cursorPreference = 'figvam.presence.showCursors';
const sendInterval = 100;
const heartbeatInterval = 10000;
function loadCursorPreference(){
  try{return localStorage.getItem(cursorPreference)!=='false';}catch{return true;}
}
export function createPresence({auth,models,element,getContext,toViewportPoint,isEditorVisible}:Options){
  let renderedParticipants:Participant[]|undefined;
  let controller:AbortController|null=null,sendTimer:ReturnType<typeof setTimeout>|undefined,readTimer:ReturnType<typeof setTimeout>|undefined;
  let participants:Participant[]=[],cursor:Point|null=null,cursorScreen:string|null=null,lastRead=0,ownActorId:string|null=null;
  let streamLive=false,streamEpoch=0,readFallback:(()=>void)|undefined;
  let showCursors=loadCursorPreference();
  let name=translate("Участник"),color='#2455a4',status='';
  function renderSettings(){
    models.settings.publish({name,color,status,changeName:value=>{name=value;renderSettings();},changeColor:value=>{color=value;renderSettings();}});
  }
  function setStatus(value:string){if(status===value)return;status=value;renderSettings();}
  renderSettings();
  function render(animate=false){
    const screen=getContext().selectedScreen, area=element('viewport');
    const visible=showCursors?participants.flatMap((p,i)=>{
      if(!screen||p.screenId!==screen||!p.cursor||(ownActorId!==null&&p.actorId===ownActorId))return [];
      const {x,y}=toViewportPoint(p.cursor);
      return x>=0&&y>=0&&x<area.clientWidth&&y<area.clientHeight?[{p,i,x,y}]:[];
    }):[];
    if(renderedParticipants!==participants){renderedParticipants=participants;models.list.publish({participants});models.badge.publish({participants});}
    models.markers.publish({visible,animate});
  }
  function setShowCursors(value:boolean){
    showCursors=value;
    try{localStorage.setItem(cursorPreference,String(value));}catch{/* The setting still applies during this session. */}
    render();
  }
  function clearTimers(){clearTimeout(sendTimer);clearTimeout(readTimer);sendTimer=readTimer=undefined;}
  function stop(){
    controller?.abort();controller=null;clearTimers();readFallback=undefined;participants=[];cursor=null;cursorScreen=null;ownActorId=null;
    streamLive=false;streamEpoch++;lastRead=0;render();setStatus('');
  }
  function accept(value:unknown){
    const result=requiredRecord(value);
    if(result.code!=='PRESENCE')throw new TypeError('Invalid presence');
    const next=array(result.participants,participant);
    if(result.selfActorId!=null)ownActorId=text(result.selfActorId);
    participants=next;lastRead=Date.now();render(true);
    setStatus(participants.length?translate("Присутствующие участники обновлены."):translate("Сейчас участников нет."));
  }
  function receive(value:unknown){
    if(!controller||controller.signal.aborted||!isEditorVisible())return;
    try{
      accept(value);
      if(!streamLive){streamLive=true;streamEpoch++;clearTimeout(readTimer);readTimer=undefined;}
    }catch{/* An invalid ephemeral frame must not interrupt document synchronization. */}
  }
  function streamLost(){
    if(!streamLive)return;
    streamLive=false;streamEpoch++;readFallback?.();
  }
  function start(){
    const {token,documentId,navigationEpoch}=getContext();
    if(controller||!token||!documentId||!isEditorVisible())return;
    const requestToken=token,operation=new AbortController();controller=operation;
    const active=()=>{const ctx=getContext();return controller===operation&&!operation.signal.aborted&&ctx.documentId===documentId&&ctx.token===token&&ctx.navigationEpoch===navigationEpoch&&isEditorVisible();};
    const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/presence';
    let lastSent='',lastSentAt=0,nextSendAt=0,reading=false;
    async function exchange(method:'GET'|'PUT',body?:string):Promise<unknown>{
      if(!active())throw new DOMException('Cancelled','AbortError');
      const response=await fetch(path,{method,signal:AbortSignal.any([operation.signal,AbortSignal.timeout(5000)]),cache:'no-store',credentials:auth.credentialsMode(),redirect:'error',headers:{...auth.authHeaders(requestToken,method),...(body?{'Content-Type':'application/json'}:{})},...(body?{body}:{})});
      if(!active())throw new DOMException('Cancelled','AbortError');
      if(!response.ok)throw new ApiError(response.status,{});
      return response.json();
    }
    function failed(error:unknown){
      if(!active()||aborted(error))return false;
      if(error instanceof ApiError&&[401,403,404].includes(error.status)){
        stop();setStatus(translate("Присутствие недоступно: доступ к документу потерян."));return false;
      }
      if(!streamLive&&Date.now()-lastRead>=60000){participants=[];render();}
      setStatus(translate("Не удалось обновить присутствие. Повторная попытка автоматически."));
      return true;
    }
    // Slow read fallback for disconnected streams and older servers. Never let a
    // delayed HTTP response overwrite a newer stream snapshot.
    async function read(){
      if(!active()||streamLive||reading)return;
      reading=true;clearTimeout(readTimer);readTimer=undefined;
      const epoch=streamEpoch;
      try{
        const result=await exchange('GET');
        if(active()&&!streamLive&&epoch===streamEpoch)accept(result);
      }catch(error){if(!streamLive&&epoch===streamEpoch)failed(error);}
      finally{
        reading=false;
        if(active()&&!streamLive)readTimer=setTimeout(()=>void read(),heartbeatInterval);
      }
    }
    readFallback=()=>{void read();};
    async function tick(){
      if(!active())return;
      const {selectedLayer,selectedScreen}=getContext();
      const payload=JSON.stringify({name:name.trim().slice(0,128)||translate("Участник"),color,
        cursor:cursorScreen===selectedScreen?cursor:null,selectedIds:selectedLayer?[selectedLayer.id]:[],screenId:selectedScreen});
      const now=Date.now();
      if(now>=nextSendAt&&(payload!==lastSent||now-lastSentAt>=heartbeatInterval)){
        // One in-flight write at a time; while awaiting acknowledgement we keep
        // only the latest local state rather than queueing old mouse positions.
        try{
          await exchange('PUT',payload);
          if(!active())return;
          lastSent=payload;lastSentAt=Date.now();
        }catch(error){
          if(!failed(error))return;
          nextSendAt=Date.now()+(error instanceof ApiError&&error.status===429?30000:1000);
        }
      }
      if(active())sendTimer=setTimeout(()=>void tick(),sendInterval);
    }
    setStatus(translate("Загрузка участников…"));void tick();void read();
  }
  return {start,stop,render:()=>render(),receive,streamLost,setShowCursors,get showCursors(){return showCursors;},
    setCursor(point:Point|null,screen:string|null){cursor=point;cursorScreen=screen;}};
}
