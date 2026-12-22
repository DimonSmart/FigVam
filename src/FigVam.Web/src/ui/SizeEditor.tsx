import type { ComponentProps, ReactNode } from 'react';
import { ArrowLeftRight } from 'lucide-react';
import { Button } from './Button';
import { NumberInput } from './Inputs';

export interface SizePreset { value:string; label:string }
export const screenSizePresets:readonly SizePreset[]=[
  {value:'1440x900',label:'Desktop · 1440 × 900'},
  {value:'390x844',label:'Mobile · 390 × 844'},
  {value:'768x1024',label:'Tablet · 768 × 1024'},
];

/** Shared presentation only: each caller owns its dimensions, validation and commit policy. */
export function SizeNumberField({label,...input}:ComponentProps<typeof NumberInput>&{label:string}){
  return <label className="size-editor-field" htmlFor={input.id}>
    <span>{label}</span>
    <NumberInput step="any" {...input}/>
  </label>;
}
export function SizeEditor({width,height,preset,onSwap,disabled=false}:{
  width:ReactNode; height:ReactNode;
  preset?:{id?:string;label:string;value:string;options:readonly SizePreset[];onChange(value:string):void};
  onSwap?:()=>void; disabled?:boolean;
}){
  return <div className="size-editor">
    {(preset||onSwap)&&<div className="size-editor-toolbar">
      {preset&&<select id={preset.id} aria-label={preset.label} value={preset.value} disabled={disabled}
        onChange={event=>preset.onChange(event.currentTarget.value)}>
        {preset.options.map(option=><option key={option.value} value={option.value}>{option.label}</option>)}
      </select>}
      {onSwap&&<Button type="button" className="size-editor-swap" title="Поменять ширину и высоту" aria-label="Поменять ширину и высоту"
        disabled={disabled} onClick={onSwap}><ArrowLeftRight size={15} aria-hidden="true"/></Button>}
    </div>}
    <div className="size-editor-fields"><div className="size-editor-axis">{width}</div><div className="size-editor-axis">{height}</div></div>
  </div>;
}
