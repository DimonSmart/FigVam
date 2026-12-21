import { createContext, useContext, useEffect, useRef } from 'react';

export interface ComponentPropertyPicker {
  message:string;
  pick(id:string):void;
  cancel():void;
}
export const ComponentPropertyPickerContext=createContext<((picker:ComponentPropertyPicker|null)=>void)|null>(null);

/** Register the temporary gesture with the editor that owns canvas and layer events. */
export function useComponentPropertyPicker(active:boolean,message:string,pick:(id:string)=>void,cancel:()=>void){
  const publish=useContext(ComponentPropertyPickerContext);
  const handlers=useRef({pick,cancel});
  useEffect(()=>{handlers.current={pick,cancel};},[pick,cancel]);
  useEffect(()=>{
    if(!active||!publish)return;
    publish({message,pick:id=>handlers.current.pick(id),cancel:()=>handlers.current.cancel()});
    return()=>publish(null);
  },[active,message,publish]);
}
