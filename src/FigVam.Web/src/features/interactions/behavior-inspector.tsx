import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { useEffect, useRef, useState } from 'react';
import { ExternalLink, X } from 'lucide-react';
import { Button } from '../../ui/Button';
import { BindingDslEditor } from './binding-dsl-editor';
import type { ApiClient } from '../../api/api-client';
import { ApiError } from '../../api/api-client';
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import type { components } from '../../api/schema.generated';
import type { Catalog } from './interaction-catalog';
import { ExpressionEditor, ValueEditor, emptyValue, literal, describeExpression, displayValue, valueTypes, expressionComplete, expressionType, type Variable, type Expression } from './behavior-expression-editor';

type BindingResponse=components['schemas']['BehaviorBindingResponse'];
type Usage=components['schemas']['BehaviorUsage'];
interface Props {
  documentId:string;screenId:string;nodeId:string|null;revision:number;editable:boolean;
  catalog:Catalog;request:ApiClient;isCurrent():boolean;
  synchronize(revision:number,isCurrent:()=>boolean):Promise<unknown>;
}
function message(error:unknown):string{
  return error instanceof ApiError ? [error.code,error.detail??error.message].filter(Boolean).join(': ') : String(error);
}
function VariableFields({draft,onChange}:{draft:Variable;onChange(v:Variable):void}){
  return <>
    <label>{translate("Name ")}<input aria-label={translate("Variable name")} maxLength={128} value={draft.name} onChange={e=>onChange({...draft,name:e.target.value})}/></label>
    <label>{translate("Type ")}<select aria-label={translate("Variable type")} value={draft.type} onChange={e=>{const type=Number(e.target.value);onChange({...draft,type,initialValue:emptyValue(type)});}}>{valueTypes.map((name,i)=><option key={i} value={i}>{name}</option>)}</select></label>
    <label>{translate("Scope ")}<select aria-label={translate("Variable scope")} value={draft.scope??0} onChange={e=>onChange({...draft,scope:Number(e.target.value)})}><option value={0}>{translate("Global")}</option><option value={1}>{translate("Per collection item")}</option></select></label>
    <label>{translate("Allow null ")}<input type="checkbox" checked={draft.allowNull} onChange={e=>onChange({...draft,allowNull:e.target.checked,initialValue:e.target.checked?draft.initialValue:draft.initialValue.boolean==null&&draft.initialValue.string==null&&draft.initialValue.number==null?emptyValue(draft.type):draft.initialValue})}/></label>
    <label>{translate("Initial value")}</label><ValueEditor value={draft.initialValue} fixedType={draft.type} allowNull={draft.allowNull} onChange={initialValue=>onChange({...draft,initialValue})}/>
    <label>{translate("Description ")}<input aria-label={translate("Variable description")} maxLength={1024} value={draft.description??''} onChange={e=>onChange({...draft,description:e.target.value||null})}/></label>
  </>;
}

export function BehaviorInspector(props:Props){
  return <BehaviorInspectorBody key={props.documentId+':'+props.revision+':'+props.nodeId} {...props}/>;
}
function BehaviorInspectorBody({documentId,screenId,nodeId,revision,editable,catalog,request,isCurrent,synchronize}:Props){
  const [variablesOpen,setVariablesOpen]=useState(false),[bindingsOpen,setBindingsOpen]=useState(false);
  const variablesDialog=useRef<HTMLDialogElement>(null);
  useEffect(()=>{const dialog=variablesDialog.current;if(!dialog)return;if(variablesOpen&&!dialog.open)dialog.showModal();else if(!variablesOpen&&dialog.open)dialog.close();},[variablesOpen]);
  const [variable,setVariable]=useState<{creating:boolean;value:Variable}|null>(null);
  const [binding,setBinding]=useState<BindingResponse|null>(null);
  const [property,setProperty]=useState<string>(''),[expression,setExpression]=useState<Expression|null>(null);
  const [dslProperty,setDslProperty]=useState('');
  const [usages,setUsages]=useState<{name:string;items:Usage[];total:number}|null>(null);
  const [error,setError]=useState(''),[busy,setBusy]=useState(false),[retry,setRetry]=useState(false);
  const pending=useRef<DocumentCommandOperation|null>(null),alive=useRef(true);
  const current=()=>alive.current&&isCurrent();
  const base='/api/v1/documents/'+encodeURIComponent(documentId)+'/behavior/';
  const query='?revision='+revision;
  useEffect(()=>{alive.current=true;return()=>{alive.current=false;};},[]);
  useEffect(()=>{
    if(!nodeId||!bindingsOpen)return;
    const controller=new AbortController();
    void request(base+'bindings/'+encodeURIComponent(nodeId)+query,{},controller.signal).then(raw=>{
      if(!controller.signal.aborted&&isCurrent()){
        const value=raw as BindingResponse;
        if(Number(value.revision)!==revision||value.nodeId!==nodeId)throw new Error('Invalid behavior binding response');
        setBinding(value);
      }
    }).catch(e=>{if(!controller.signal.aborted)setError(message(e));});
    return()=>controller.abort();
  },[nodeId,bindingsOpen,revision,request]);
  const commandBase=()=>({commandId:crypto.randomUUID(),expectedRevision:revision});
  async function commit(operation:DocumentCommandOperation){
    if(!current()||busy||!editable)return;
    pending.current=operation;setBusy(true);setError('');setRetry(false);
    try{
      const result=await operation.execute({request,isCurrent:current,
        synchronize:async ack=>{await synchronize(ack.revision,current);return true;}});
      if(!current())return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){pending.current=null;setVariable(null);setProperty('');setExpression(null);setDslProperty('');return;}
      if(result.kind==='rejected'||result.kind==='conflict'){pending.current=null;setError(message(result.error));return;}
      setRetry(true);setError(translate("Command outcome or synchronization is not confirmed. Retry the same operation."));
    }catch(e){if(current()){setRetry(true);setError(message(e));}}
    finally{if(current())setBusy(false);}
  }
  async function loadUsages(v:Variable){
    setError('');try{
      const page=await request(base+'variables/'+encodeURIComponent(v.id)+'/usages'+query+'&limit=100') as components['schemas']['BehaviorUsagesResponse'];
      if(current())setUsages({name:v.name,items:page.items,total:Number(page.total)});
    }catch(e){if(current())setError(message(e));}
  }
  const disabled=busy||retry||!editable;
  const saveVariable=()=>{
    if(!variable)return;
    const {id,name,type,initialValue,allowNull,description,scope}=variable.value;
    const payload={...commandBase(),variable:{id,name,type,initialValue,allowNull,description,scope:scope??0}};
    void commit(variable.creating?prepareDocumentCommand(documentId,'create-variable',payload):prepareDocumentCommand(documentId,'update-variable',payload));
  };
  const expected=property==='context'?3:binding?.supportedProperties[property];
  return <section aria-label={translate("Prototype behavior")} className="behavior-inspector">
    <dialog ref={variablesDialog} className="behavior-variables-dialog" aria-label={translate("Переменные документа")} onCancel={e=>{e.preventDefault();if(!busy)setVariablesOpen(false);}}>
      <div className="behavior-variables-heading"><h3>{translate("Переменные документа")}</h3><Button aria-label={translate("Закрыть переменные документа")} disabled={busy} onClick={()=>setVariablesOpen(false)}><X size={16}/></Button></div>
      {(catalog.variables??[]).map(v=><div key={v.id} className="behavior-variable-row">
        <span><strong>{v.name}</strong> · {v.scope===1?translate("Item · "):''}{valueTypes[v.type]} = {displayValue(v.initialValue)}</span>
        <div><Button type="button" disabled={disabled} onClick={()=>setVariable({creating:false,value:structuredClone(v)})}>{translate("Edit")}</Button>
        <Button type="button" disabled={busy} onClick={()=>void loadUsages(v)}>{translate("Usages")}</Button>
        <Button type="button" disabled={disabled} onClick={async()=>{if(await requestConfirmation(translate("Delete variable ")+v.name+'?',{action:translate('Delete')})&&isCurrent())void commit(prepareDocumentCommand(documentId,'delete-variable',{...commandBase(),variableId:v.id}));}}>{translate("Delete")}</Button></div>
      </div>)}
      <Button type="button" disabled={disabled||(catalog.variables?.length??0)>=128} onClick={()=>setVariable({creating:true,value:{id:crypto.randomUUID(),name:'',type:0,initialValue:emptyValue(0),allowNull:false}})}>{translate("Add variable")}</Button>
      {variable&&<fieldset disabled={disabled}>
        <legend>{variable.creating?translate("New variable"):translate("Edit variable")}</legend>
        <VariableFields draft={variable.value} onChange={value=>setVariable({...variable,value})}/>
        <Button type="button" disabled={!variable.value.name.trim()} onClick={saveVariable}>{translate("Save variable")}</Button>
        <Button type="button" onClick={()=>setVariable(null)}>{translate("Cancel")}</Button>
      </fieldset>}
      {usages&&<div><strong>{usages.name}: {usages.total}{translate(" usages")}</strong><Button type="button" onClick={()=>setUsages(null)}>{translate("Close")}</Button>
        <ul>{usages.items.map((u,i)=><li key={i}>{u.kind} · {u.property??''} {catalog.nodes.find(n=>n.id===u.objectId)?.label??u.objectId}</li>)}</ul>{usages.total>usages.items.length&&<small>{translate("First ")}{usages.items.length}{translate(" usages shown")}</small>}
      </div>}
      {error&&<p role="alert">{error}</p>}
      {retry&&<Button type="button" disabled={busy} onClick={()=>{if(pending.current)void commit(pending.current);}}>{translate("Retry command")}</Button>}
    </dialog>
    {nodeId&&<details open={bindingsOpen} onToggle={e=>setBindingsOpen(e.currentTarget.open)}>
      <summary>{translate("Привязки свойств")}</summary>
      {!binding?<small>{translate("Loading supported properties…")}</small>:<>
        {(binding.canSetBindingContext||binding.bindingContextOwnerId)&&<div className="behavior-variable-row">
          <span><strong>{translate("Binding Context")}</strong> · {binding.bindingContextOwnerId===nodeId?translate("Own"):binding.bindingContextOwnerId?translate("Inherited from ")+(catalog.nodes.find(n=>n.id===binding.bindingContextOwnerId)?.label??'container'):translate("None")} {binding.bindingContextSource&&describeExpression(binding.bindingContextSource,catalog)}</span>
          {binding.canSetBindingContext&&<div><Button type="button" disabled={disabled} onClick={()=>{setProperty('context');setExpression(binding.bindings.context??{type:'datasetValue',datasetId:catalog.datasets[0]?.id??'',binding:{path:[],operation:0,expectedType:4}});}}> {binding.bindings.context?translate("Edit context"):translate("Set context")}</Button>
          {binding.bindings.context&&<Button type="button" disabled={disabled} onClick={()=>void commit(prepareDocumentCommand(documentId,'remove-property-binding',{...commandBase(),nodeId,property:'context'}))}>{translate("Remove context")}</Button>}</div>}
        </div>}
        {Object.entries(binding.dslBindings??{}).map(([name,dsl])=><div key={name} className="behavior-variable-row"><span><strong>{name}</strong> · <code>{dsl}</code></span><div>
          <Button type="button" disabled={disabled} onClick={()=>{setDslProperty(name);setExpression(null);}}>{translate("Редактировать")}</Button>
          <Button type="button" disabled={disabled} onClick={()=>void commit(prepareDocumentCommand(documentId,'remove-property-binding',{...commandBase(),nodeId,property:name}))}>{translate("Удалить")}</Button></div></div>)}
        <label>{translate("Привязать свойство ")}<select aria-label={translate("Свойство привязки данных")} disabled={disabled} value={dslProperty} onChange={e=>{setDslProperty(e.target.value);setExpression(null);}}><option value="">{translate("Выберите свойство")}</option>{Object.keys(binding.dslSupportedProperties??{}).filter(name=>!binding.dslBindings?.[name]).sort().map(name=><option key={name} value={name}>{name}</option>)}{dslProperty&&binding.dslBindings?.[dslProperty]&&<option value={dslProperty}>{dslProperty}</option>}</select></label>
        {dslProperty&&binding.dslSupportedProperties?.[dslProperty]&&<BindingDslEditor key={dslProperty} type={binding.dslSupportedProperties[dslProperty]} saved={binding.dslEditorBindings?.[dslProperty]} parameters={dslProperty.startsWith('parameter:')?[]:binding.dslParameterSources??[]} allowMatch={!dslProperty.startsWith('parameter:')} disabled={disabled} save={dsl=>void commit(prepareDocumentCommand(documentId,'set-property-binding',{...commandBase(),nodeId,property:dslProperty,expression:null,dsl}))} cancel={()=>setDslProperty('')}/>}
        {Object.entries(binding.supportedProperties).map(([name,type])=>{
          const saved=binding.bindings[name];
          return <div key={name} className="behavior-variable-row"><span><strong>{name}</strong> · {saved?describeExpression(saved,catalog):translate("Static")} · {valueTypes[type]}</span>
            <div><Button type="button" disabled={disabled} onClick={()=>{setDslProperty('');setProperty(name);setExpression(saved??literal(type));}}>{saved?translate("Edit"):translate("Bind")}</Button>
            {saved&&<Button type="button" disabled={disabled} onClick={()=>void commit(prepareDocumentCommand(documentId,'remove-property-binding',{...commandBase(),nodeId,property:name}))}>{translate("Remove")}</Button>}</div>
          </div>;
        })}
        {property&&expression&&expected!==undefined&&<fieldset disabled={disabled}>
          <legend>{property}{translate(" binding")}</legend>
          <ExpressionEditor value={expression} onChange={setExpression} catalog={catalog} expected={expected} screenId={screenId} contextSource={property==='context'}/>
          <Button type="button" disabled={!expressionComplete(expression)||expressionType(expression,catalog)!==expected} onClick={()=>void commit(prepareDocumentCommand(documentId,'set-property-binding',{...commandBase(),nodeId,property,expression}))}>{translate("Save binding")}</Button>
          <Button type="button" onClick={()=>{setProperty('');setExpression(null);}}>{translate("Cancel")}</Button>
        </fieldset>}
      </>}
    </details>}
    <Button className="behavior-variables-trigger" aria-haspopup="dialog" disabled={busy||retry} onClick={()=>setVariablesOpen(true)}>{translate("Переменные документа (")}{catalog.variables?.length??0}) <ExternalLink size={13} aria-hidden="true"/></Button>
    {!variablesOpen&&error&&<p role="alert">{error}</p>}
    {!variablesOpen&&retry&&<Button type="button" disabled={busy} onClick={()=>{if(pending.current)void commit(pending.current);}}>{translate("Retry command")}</Button>}
  </section>;
}
