import { t as translate } from "../../i18n/language";
import { useEffect, useState } from 'react';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import { AccountLogin } from './account-login';
import { TextInput } from '../../ui/Inputs';
import type { ApiClient } from '../../api/api-client';
import { errorMessage, requiredRecord, text } from '../../api/decode';

type Profile = { email:string; name:string|null; about:string|null };
function decode(value:unknown):Profile {
  const item=requiredRecord(value);
  return {email:text(item.email),name:item.name==null?null:text(item.name),about:item.about==null?null:text(item.about)};
}
function AccountProfile({request,signal}:{request:ApiClient;signal:AbortSignal}) {
  const [profile,setProfile]=useState<Profile|null>(null);
  const [name,setName]=useState(''),[about,setAbout]=useState('');
  const [pending,setPending]=useState(false),[error,setError]=useState(''),[saved,setSaved]=useState(false);
  async function load(){
    setError('');setPending(true);
    try {
      const current=decode(await request('/api/users/me',{},signal));
      if(!signal.aborted){setProfile(current);setName(current.name??'');setAbout(current.about??'');}
    }catch(e){if(!signal.aborted)setError(errorMessage(e));}
    finally{if(!signal.aborted)setPending(false);}
  }
  useEffect(()=>{void load();},[signal]);
  async function save(){
    if(pending||!name.trim())return;
    setPending(true);setError('');setSaved(false);
    try{
      const current=decode(await request('/api/users/me',{method:'PUT',body:JSON.stringify({name:name.trim(),about:about.trim()})},signal));
      if(!signal.aborted){setProfile(current);setName(current.name??'');setAbout(current.about??'');setSaved(true);}
    }catch(e){if(!signal.aborted)setError(errorMessage(e));}
    finally{if(!signal.aborted)setPending(false);}
  }
  if(!profile)return <div>{error?<><p role="alert">{error}</p><Button disabled={pending} onClick={()=>void load()}>{translate("Повторить")}</Button></>:<p>{translate("Загрузка профиля…")}</p>}</div>;
  const changed=name.trim()!==(profile.name??'')||about.trim()!==(profile.about??'');
  return <div className="account-profile-settings"><form className="account-profile-form" onSubmit={e=>{e.preventDefault();void save();}}>
    <label htmlFor="profile-email">{translate("Email")}</label>
    <TextInput id="profile-email" readOnly value={profile.email}/>
    <label htmlFor="profile-name">{translate("Отображаемое имя")}</label>
    <TextInput id="profile-name" autoComplete="name" maxLength={100} required value={name} onChange={e=>{setName(e.currentTarget.value);setSaved(false);}} disabled={pending}/>
    <label htmlFor="profile-about">{translate("О себе ")}<span>{translate("Необязательно, видно администраторам")}</span></label>
    <textarea id="profile-about" rows={3} maxLength={300} value={about} onChange={e=>{setAbout(e.currentTarget.value);setSaved(false);}} disabled={pending}/>
    <div className="account-profile-actions"><Button type="submit" className="home-primary" disabled={pending||!changed||!name.trim()}>{translate("Сохранить")}</Button>
      <span role="status">{saved?translate("Профиль сохранён."):''}</span></div>
    {error&&<p role="alert">{error}</p>}
  </form><AccountLogin request={request} signal={signal}/></div>;
}
export function createAccountProfileModel(){return createViewModel(AccountProfile);}
export function createAccountProfile(model:ReturnType<typeof createAccountProfileModel>,request:ApiClient){
  let controller:AbortController|null=null;
  function reset(){controller?.abort();controller=null;model.clear();}
  return {reset,show(){reset();controller=new AbortController();model.publish({request,signal:controller.signal});}};
}
