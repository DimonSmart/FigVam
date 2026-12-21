import { useContext, useEffect, useId, useState, type ComponentProps } from 'react';
import { TextInput } from '../../ui/Inputs';
import { ImagePickerContext } from './image-picker';
import { readDocumentAssetManifest } from './document-asset-manifest';

/** Keep free text (local/system families) while offering document fonts at the property. */
export function FontFamilyInput({onFocus,...props}:ComponentProps<typeof TextInput>){
  const context=useContext(ImagePickerContext), list=useId();
  const [focused,setFocused]=useState(false),[names,setNames]=useState<string[]>([]);
  useEffect(()=>{
    if(!context||!focused)return;
    let active=true;
    void readDocumentAssetManifest(context).then(manifest=>{if(active)setNames(manifest.fonts?.map(f=>f.name)??[]);})
      .catch(()=>{if(active)setNames([]);});
    return()=>{active=false;};
  },[context?.scope,context?.revision,focused]);
  useEffect(()=>{setNames([]);setFocused(false);},[context?.scope]);
  return <><TextInput {...props} list={names.length?list:undefined} onFocus={event=>{setFocused(true);onFocus?.(event);}}/>
    <datalist id={list}>{names.map(name=><option key={name} value={name}/>)}</datalist></>;
}
