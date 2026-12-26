import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { TextInput } from '../../ui/Inputs';
import { createViewModel } from '../../app/view-model';
import { useRef } from 'react';
import { Button } from '../../ui/Button';
import { ApiError, type ApiClient } from '../../api/api-client';
import { requiredRecord, aborted, errorMessage } from '../../api/decode';
const roleLabels = {Viewer:translate("Просмотр"),Editor:translate("Редактирование"),Owner:translate("Владелец")} as const;
type Role=keyof typeof roleLabels;
function isRole(role:string):role is Role{return Object.hasOwn(roleLabels,role);}
interface Workspace {isEditorVisible():boolean;documentId:string|null;documentRole:string|null;navigationEpoch:number;token:string|null}
interface Options {
  model:ReturnType<typeof createMembersModel>;
  element(id:string):HTMLElement;request:ApiClient;findRole(id:string,signal:AbortSignal):Promise<string|null>;
  openDocument(id:string):Promise<unknown>;loadList():Promise<unknown>;message(status?:string,error?:string):void;
  workspace:Workspace;
}
interface State {busy:boolean;status:string;error:string;resetKey:number}
function MemberForm({state,change}:{state:State;change(remove:boolean,id:string,role:string):void}){
  const id=useRef<HTMLInputElement>(null),role=useRef<HTMLSelectElement>(null);
  function submit(remove:boolean){
    if(!id.current||!role.current)return;
    change(remove,id.current.value,role.current.value);
  }
  return <>
    <h2 id="members-title">{translate("Управление участниками")}</h2><p>{translate("Укажите разрешённого пользователя по email (либо его ID).")}</p>
    <form id="member-form" key={state.resetKey} onSubmit={e=>{e.preventDefault();submit(false);}}>
      <label htmlFor="member-id">{translate("ID участника")}</label><TextInput ref={id} id="member-id" list="member-options" required maxLength={256} autoComplete="off" disabled={state.busy}/><datalist id="member-options"/>
      <label htmlFor="member-role">{translate("Роль участника")}</label><select ref={role} id="member-role" disabled={state.busy} defaultValue="Viewer">{Object.entries(roleLabels).map(([value,label])=><option key={value} value={value}>{label}</option>)}</select>
      <Button type="submit" disabled={state.busy}>{translate("Назначить роль")}</Button><Button id="member-remove" disabled={state.busy} onClick={()=>submit(true)}>{translate("Удалить участника")}</Button>
    </form><StatusMessage id="member-status">{state.status}</StatusMessage><InlineError id="member-error">{state.error}</InlineError>
  </>;
}
function MembersView({visible,state,change}:{visible:boolean}&Parameters<typeof MemberForm>[0]){
  return <section id="member-management" aria-labelledby="members-title" hidden={!visible}><MemberForm state={state} change={change}/></section>;
}
export function createMembersModel(){return createViewModel(MembersView);}
export function createMembers({model,element,request,findRole,openDocument,loadList,message,workspace}:Options){
  let visible=false;
  let controller:AbortController|null=null,state:State={busy:false,status:'',error:'',resetKey:0};
  function render(patch:Partial<State>={}){state={...state,...patch};model.publish({visible,state,change:(remove,id,role)=>void changeMember(remove,id,role)});}
  function reset(){controller?.abort();controller=null;visible=false;render({busy:false,status:'',error:'',resetKey:state.resetKey+1});}
  async function changeMember(remove:boolean,memberId:string,role:string){
    if(controller||workspace.documentRole!=='Owner'||!workspace.token||!workspace.documentId||!workspace.isEditorVisible())return;
    render({status:'',error:''});
    if(!memberId.trim()||memberId.length>256||(remove&&memberId.includes('/'))){render({error:translate("Укажите корректный ID участника (от 1 до 256 символов; для удаления без /).")});element('member-id').focus();return;}
    if(!remove&&!isRole(role)){render({error:translate("Выберите допустимую роль.")});return;}
    const id=workspace.documentId,epoch=workspace.navigationEpoch,requestToken=workspace.token;
    if(remove&&!(await requestConfirmation(translate("Удалить участника «")+memberId+translate("» из документа?"),{action:translate("Удалить")})))return;
    if(controller||id!==workspace.documentId||epoch!==workspace.navigationEpoch||requestToken!==workspace.token||workspace.documentRole!=='Owner'||!workspace.isEditorVisible())return;
    const op=new AbortController();
    controller=op;
    const active=()=>controller===op&&!op.signal.aborted&&epoch===workspace.navigationEpoch&&workspace.token===requestToken&&id===workspace.documentId&&workspace.isEditorVisible();
    render({busy:true,status:translate("Сохранение…")});let accepted=false;
    try{
      const path='/api/v1/documents/'+encodeURIComponent(id)+'/members'+(remove?'/'+encodeURIComponent(memberId):'');
      const result=requiredRecord(await request(path,remove?{method:'DELETE'}:{method:'PUT',body:JSON.stringify({memberId,role})},op.signal));
      if(!active())return;
      if(result.code!=='ACCEPTED'||typeof result.documentId!=='string'||result.documentId.toLowerCase()!==id.toLowerCase())throw new TypeError(translate("Некорректное подтверждение"));
      accepted=true;const currentRole=await findRole(id,op.signal);if(!active())return;
      const success=remove?translate("Участник удалён."):translate("Роль участника назначена: ")+(isRole(role)?roleLabels[role]:role)+'.';
      if(currentRole!=='Owner'){
        if(currentRole){const reopening=openDocument(id),nextEpoch=workspace.navigationEpoch;await reopening;if(nextEpoch===workspace.navigationEpoch&&workspace.token&&workspace.documentId===id&&workspace.isEditorVisible())message(success+translate(" Ваши права изменились."));}
        else{const loading=loadList(),nextEpoch=workspace.navigationEpoch;await loading;if(nextEpoch===workspace.navigationEpoch&&workspace.token)message(success+translate(" Доступ к документу больше не предоставлен."));}
        return;
      }
      render({status:success});
    }catch(error){
      if(!active()||aborted(error))return;
      if(accepted||error instanceof TypeError){
        const loading=loadList(),nextEpoch=workspace.navigationEpoch;await loading;
        if(nextEpoch===workspace.navigationEpoch&&workspace.token)message('',accepted?translate("Изменение сохранено, но не удалось проверить ваши права. Откройте документ снова."):translate("Не удалось подтвердить результат. Проверьте доступ и повторите запрос при необходимости."));
        return;
      }
      const code=error instanceof ApiError?error.code:undefined,status=error instanceof ApiError?error.status:undefined;
      render({status:'',error:code==='LAST_OWNER'?translate("Нельзя удалить последнего Owner или изменить его роль."):status===400||code==='INVALID_MEMBER'?translate("Некорректный ID участника или роль. Проверьте введённые данные."):status===403?translate("Нет прав управлять участниками документа."):errorMessage(error)});
    }finally{if(active()){controller=null;render({busy:false});}}
  }
  render();return{reset,prepare(role:string|null){visible=role==='Owner';render();}};
}
