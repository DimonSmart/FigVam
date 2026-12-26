import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { TextInput } from '../../ui/Inputs';
import { createViewModel } from '../../app/view-model';
import { useEffect, useRef } from 'react';
import { RefreshCw, Trash2 } from 'lucide-react';
import { Button } from '../../ui/Button';
import { ApiError, type ApiClient } from '../../api/api-client';
import type { components } from '../../api/schema.generated';
import { array, requiredRecord, text, aborted, errorMessage } from '../../api/decode';
const roleLabels = {Viewer:translate("Просмотр"),Editor:translate("Редактирование"),Owner:translate("Владелец")} as const;
type Role=keyof typeof roleLabels;
function isRole(role:string):role is Role{return Object.hasOwn(roleLabels,role);}
type Member=Omit<components['schemas']['DocumentMemberItem'],'role'>&{role:Role};
function decodeMember(value:unknown):Member{
  const member=requiredRecord(value),role=text(member.role);
  if(!isRole(role)||typeof member.isStorageOwner!=='boolean'||typeof member.isCurrentUser!=='boolean'||typeof member.isDisabled!=='boolean')
    throw new TypeError(translate("Некорректный ответ сервера."));
  return {memberId:text(member.memberId),role,name:member.name==null?null:text(member.name),email:member.email==null?null:text(member.email),
    isStorageOwner:member.isStorageOwner,isCurrentUser:member.isCurrentUser,isDisabled:member.isDisabled};
}
function memberName(member:Member){return member.name||member.email||member.memberId;}
function locked(member:Member){return member.isStorageOwner&&member.isCurrentUser;}
type Change=(action:'add'|'role'|'remove',id:string,role?:string)=>void;
interface Workspace {isEditorVisible():boolean;documentId:string|null;documentRole:string|null;canWrite:boolean;navigationEpoch:number;token:string|null}
interface Options {
  model:ReturnType<typeof createMembersModel>;
  request:ApiClient;findRole(id:string,signal:AbortSignal):Promise<string|null>;
  openDocument(id:string):Promise<unknown>;loadList():Promise<unknown>;message(status?:string,error?:string):void;
  workspace:Workspace;
}
interface State {busy:boolean;loading:boolean;members:Member[]|null;readError:string;status:string;error:string;resetKey:number}
function RoleOptions(){return <>{Object.entries(roleLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}</>;}
function MemberRow({member,disabled,change}:{member:Member;disabled:boolean;change:Change}){
  const name=memberName(member),fixed=locked(member);
  return <tr>
    <td className="member-identity">
      <strong>{name}</strong>
      {member.email&&member.email!==name&&<small>{member.email}</small>}
      {member.isCurrentUser&&<small>{translate("Вы")}</small>}
      {member.isStorageOwner&&<small>{translate("Владелец хранилища")}</small>}
      {member.isDisabled&&<small>{translate("Учётная запись отключена")}</small>}
    </td>
    <td className="member-role">
      {fixed?<span>{roleLabels[member.role]}</span>:<select aria-label={translate("Роль пользователя {0}",name)}
        value={member.role} disabled={disabled||member.isDisabled} onChange={event=>change('role',member.memberId,event.currentTarget.value)}><RoleOptions/></select>}
    </td>
    <td className="member-actions">{!fixed&&<Button aria-label={translate("Удалить участника {0}",name)} title={translate("Удалить участника")}
      disabled={disabled} onClick={()=>change('remove',member.memberId)}><Trash2 size={16} aria-hidden="true"/></Button>}</td>
  </tr>;
}
function AddMemberForm({state,change,writable}:{state:State;change:Change;writable:boolean}){
  const id=useRef<HTMLInputElement>(null),role=useRef<HTMLSelectElement>(null);
  const disabled=!writable||state.busy||state.loading||!state.members;
  return <section className="member-add" aria-labelledby="member-add-title">
    <h3 id="member-add-title">{translate("Добавить участника")}</h3>
    <form id="member-form" key={state.resetKey} onSubmit={event=>{event.preventDefault();if(id.current&&role.current)change('add',id.current.value,role.current.value);}}>
      <label htmlFor="member-id">{translate("Email или ID пользователя")}</label>
      <TextInput ref={id} id="member-id" required maxLength={256} autoComplete="off" disabled={disabled}/>
      <label htmlFor="member-role">{translate("Роль участника")}</label>
      <select ref={role} id="member-role" disabled={disabled} defaultValue="Viewer"><RoleOptions/></select>
      <Button type="submit" disabled={disabled}>{translate("Добавить")}</Button>
    </form>
  </section>;
}
function MembersView({visible,state,change,refresh,writable}:{visible:boolean;state:State;change:Change;refresh():void;writable:boolean}){
  useEffect(()=>{if(visible)refresh();},[visible,refresh]);
  if(!visible)return null;
  const disabled=state.busy||state.loading;
  return <section id="member-management" aria-labelledby="members-title">
    <div className="members-heading">
      <h2 id="members-title">{translate("Пользователи с доступом")}{state.members&&<span className="members-count"> · {state.members.length}</span>}</h2>
      <Button aria-label={translate("Обновить список")} title={translate("Обновить список")} disabled={disabled} onClick={refresh}><RefreshCw size={16} aria-hidden="true"/></Button>
    </div>
    {state.loading&&<StatusMessage>{translate("Загрузка списка участников…")}</StatusMessage>}
    {state.readError?<div><InlineError>{state.readError}</InlineError><Button onClick={refresh}>{translate("Повторить")}</Button></div>:
      state.members?.length?<table className="member-table" aria-labelledby="members-title">
        <thead><tr><th scope="col">{translate("Пользователь")}</th><th scope="col">{translate("Роль")}</th><th scope="col"><span className="visually-hidden">{translate("Действия")}</span></th></tr></thead>
        <tbody>{state.members.map(member=><MemberRow key={member.memberId} member={member} disabled={disabled||!writable} change={change}/>)}</tbody>
      </table>:state.members&&<p>{translate("Нет пользователей с доступом.")}</p>}
    {!writable&&<p>{translate("Квота хранилища не позволяет выполнить запись. Освободите место.")}</p>}
    <AddMemberForm state={state} change={change} writable={writable}/>
    <StatusMessage id="member-status">{state.status}</StatusMessage><InlineError id="member-error">{state.error}</InlineError>
  </section>;
}
export function createMembersModel(){return createViewModel(MembersView);}
export function createMembers({model,request,findRole,openDocument,loadList,message,workspace}:Options){
  let visible=false;
  let controller:AbortController|null=null,state:State={busy:false,loading:false,members:null,readError:'',status:'',error:'',resetKey:0};
  function render(patch:Partial<State>={}){state={...state,...patch};model.publish({visible,state,change,refresh,writable:workspace.canWrite});}
  function reset(){controller?.abort();controller=null;visible=false;render({busy:false,loading:false,members:null,readError:'',status:'',error:'',resetKey:state.resetKey+1});}
  function scope(){
    const id=workspace.documentId,epoch=workspace.navigationEpoch,token=workspace.token;
    if(!id||!token||workspace.documentRole!=='Owner'||!workspace.isEditorVisible())return null;
    return {id,current:()=>id===workspace.documentId&&epoch===workspace.navigationEpoch&&token===workspace.token&&workspace.documentRole==='Owner'&&workspace.isEditorVisible()};
  }
  function path(id:string){return '/api/v1/documents/'+encodeURIComponent(id)+'/members';}
  function change(action:'add'|'role'|'remove',id:string,role?:string){void changeMember(action,id,role);}
  async function loadRoster(id:string,op:AbortController,active:()=>boolean){
    render({loading:true,readError:''});
    try{
      const data=requiredRecord(await request(path(id),{},op.signal));
      if(active())render({members:array(data.items,decodeMember)});
    }catch(error){
      if(active()&&!aborted(error))render({members:null,readError:error instanceof ApiError&&error.status===403?translate("Нет прав управлять участниками документа."):errorMessage(error)});
    }finally{if(active())render({loading:false});}
  }
  function refresh(){void refreshRoster();}
  async function refreshRoster(){
    const ctx=scope();if(!ctx||controller)return;
    const op=new AbortController();controller=op;
    const active=()=>controller===op&&!op.signal.aborted&&ctx.current();
    try{await loadRoster(ctx.id,op,active);}finally{if(active())controller=null;}
  }
  async function changeMember(action:'add'|'role'|'remove',memberId:string,role?:string){
    const ctx=scope();if(controller||!ctx||!state.members||!workspace.canWrite)return;
    render({status:'',error:''});memberId=memberId.trim();
    const remove=action==='remove',adding=action==='add';
    const member=state.members.find(item=>item.memberId===memberId);
    if(!memberId||memberId.length>256||(remove&&memberId.includes('/'))){render({error:translate("Укажите корректный ID участника (от 1 до 256 символов; для удаления без /).")});return;}
    if(!remove&&(!role||!isRole(role))){render({error:translate("Выберите допустимую роль.")});return;}
    if(adding&&(member||state.members.some(item=>item.email?.toLowerCase()===memberId.toLowerCase()))){
      render({error:translate("Пользователь уже имеет доступ. Измените роль в списке.")});return;
    }
    if(!adding&&(!member||locked(member)))return;
    if(member){
      const transfer=member.isStorageOwner;
      const demoteSelf=member.isCurrentUser&&member.role==='Owner'&&role!=='Owner';
      if(remove||transfer||demoteSelf){
        const prompt=remove?translate("Удалить участника «")+memberName(member)+translate("» из документа?"):translate("Изменить роль пользователя «{0}»?",memberName(member));
        const detail=transfer?translate(" Хранилище документа будет передано вам."):demoteSelf?translate(" Вы потеряете право управлять доступом."):'';
        if(!(await requestConfirmation(prompt+detail,{action:remove?translate("Удалить"):translate("Изменить")})))return;
      }
    }
    if(controller||!ctx.current()||!workspace.canWrite)return;
    const op=new AbortController();controller=op;
    const active=()=>controller===op&&!op.signal.aborted&&ctx.current();
    render({busy:true,status:translate("Сохранение…")});let accepted=false;
    try{
      const result=requiredRecord(await request(path(ctx.id)+(remove?'/'+encodeURIComponent(memberId):''),remove?{method:'DELETE'}:{method:adding?'POST':'PATCH',body:JSON.stringify({memberId,role})},op.signal));
      if(!active())return;
      if(result.code!=='ACCEPTED'||typeof result.documentId!=='string'||result.documentId.toLowerCase()!==ctx.id.toLowerCase())throw new TypeError(translate("Некорректное подтверждение"));
      accepted=true;const currentRole=await findRole(ctx.id,op.signal);if(!active())return;
      const success=remove?translate("Участник удалён."):adding?translate("Участник добавлен: {0}.",roleLabels[role as Role]):translate("Роль участника назначена: ")+roleLabels[role as Role]+'.';
      if(currentRole!=='Owner'){
        if(currentRole){const reopening=openDocument(ctx.id),nextEpoch=workspace.navigationEpoch;await reopening;if(nextEpoch===workspace.navigationEpoch&&workspace.token&&workspace.documentId===ctx.id&&workspace.isEditorVisible())message(success+translate(" Ваши права изменились."));}
        else{const loading=loadList(),nextEpoch=workspace.navigationEpoch;await loading;if(nextEpoch===workspace.navigationEpoch&&workspace.token)message(success+translate(" Доступ к документу больше не предоставлен."));}
        return;
      }
      render({status:success,resetKey:adding?state.resetKey+1:state.resetKey});
      await loadRoster(ctx.id,op,active);
    }catch(error){
      if(!active()||aborted(error))return;
      if(accepted||error instanceof TypeError){
        const loading=loadList(),nextEpoch=workspace.navigationEpoch;await loading;
        if(nextEpoch===workspace.navigationEpoch&&workspace.token)message('',accepted?translate("Изменение сохранено, но не удалось проверить ваши права. Откройте документ снова."):translate("Не удалось подтвердить результат. Проверьте доступ и повторите запрос при необходимости."));
        return;
      }
      const code=error instanceof ApiError?error.code:undefined,status=error instanceof ApiError?error.status:undefined;
      render({status:'',error:code==='LAST_OWNER'?translate("Нельзя удалить последнего Owner или изменить его роль."):code==='MEMBER_EXISTS'?translate("Пользователь уже имеет доступ. Измените роль в списке."):code==='MEMBER_NOT_FOUND'?translate("Доступ этого пользователя уже отозван."):status===400||code==='INVALID_MEMBER'?translate("Некорректный ID участника или роль. Проверьте введённые данные."):status===403?translate("Нет прав управлять участниками документа."):errorMessage(error)});
      if(code==='MEMBER_EXISTS'||code==='MEMBER_NOT_FOUND')await loadRoster(ctx.id,op,active);
      if(status===403)render({members:null,readError:translate("Нет прав управлять участниками документа.")});
    }finally{if(active()){controller=null;render({busy:false});}}
  }
  render();return{reset,prepare(role:string|null){if(role==='Owner'){visible=true;render();}else reset();}};
}
