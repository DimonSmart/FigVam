import { t as translate } from "../i18n/language";
import { useRef, useState, type ComponentProps, type ReactNode } from 'react';
import { ArrowLeftRight, Check, ChevronDown } from 'lucide-react';
import { Popover } from '@base-ui/react/popover';
import { Button } from './Button';
import { NumberInput } from './Inputs';

export interface SizePreset { value:string; label:string }
export const screenSizePresets:readonly SizePreset[]=[
  {value:'1440x900',label:translate("Desktop · 1440 × 900")},
  {value:'390x844',label:translate("Mobile · 390 × 844")},
  {value:'768x1024',label:translate("Tablet · 768 × 1024")},
];

export function sizeSummary(width:string|number|null|undefined,height:string|number|null|undefined){
  return (width==null||width===''?'—':width)+' × '+(height==null||height===''?'—':height);
}

/** Shared presentation only: each caller owns its dimensions, validation and commit policy. */
export function SizeNumberField({label,...input}:ComponentProps<typeof NumberInput>&{label:string}){
  return <label className="size-editor-field" htmlFor={input.id}>
    <span>{label}</span>
    <NumberInput step="any" {...input}/>
  </label>;
}
export function SizeEditorFields({width,height,onSwap,disabled=false}:{
  width:ReactNode; height:ReactNode; onSwap?:()=>void; disabled?:boolean;
}){
  return <div className={'size-editor-fields'+(onSwap?' size-editor-fields--swap':'')}>
    <div className="size-editor-axis">{width}</div><div className="size-editor-axis">{height}</div>
    {onSwap&&<Button type="button" className="size-editor-swap" title={translate("Поменять ширину и высоту")} aria-label={translate("Поменять ширину и высоту")}
      disabled={disabled} onClick={onSwap}><ArrowLeftRight size={15} aria-hidden="true"/></Button>}
  </div>;
}
export function SizeEditor({label,summary,width,height,preset,onSwap,disabled=false,children,feedback,open:controlledOpen,onOpenChange,initialFocus,keepOpenOnSubmit=false,side='bottom'}:{
  label:string;summary:string;width:ReactNode; height:ReactNode;
  preset?:{id?:string;label:string;value:string;options:readonly SizePreset[];onChange(value:string):void};
  onSwap?:()=>void; disabled?:boolean;children?:ReactNode;feedback?:ReactNode;
  open?:boolean;onOpenChange?(open:boolean):void;side?:'bottom'|'right';
  initialFocus?:Popover.Popup.Props['initialFocus'];keepOpenOnSubmit?:boolean;
}){
  const [internalOpen,setInternalOpen]=useState(false);
  const open=controlledOpen??internalOpen;
  const host=useRef<HTMLDivElement>(null),trigger=useRef<HTMLButtonElement>(null);
  function setOpen(next:boolean){setInternalOpen(next);onOpenChange?.(next);}
  function changeOpen(next:boolean,details:Popover.Root.ChangeEventDetails){
    if(!next&&keepOpenOnSubmit){
      const form=host.current?.closest('form');
      const event=details.event;
      const isSubmit=(target:EventTarget|null)=>target instanceof Element&&
        target.closest('button[type="submit"],input[type="submit"]')?.closest('form')===form;
      if(form&&(isSubmit(event.target)||event instanceof FocusEvent&&isSubmit(event.relatedTarget))){
        details.cancel();return;
      }
    }
    setOpen(next);
  }
  return <div className="size-editor">
    <Popover.Root open={open} onOpenChange={changeOpen}>
      <div className="size-editor-row">
        <span className="size-editor-label">{label}</span>
        <Popover.Trigger type="button" ref={trigger} className="size-editor-trigger"
          aria-label={label+': '+summary} title={label+': '+summary}>
          <span>{summary}</span><ChevronDown size={14} aria-hidden="true"/>
        </Popover.Trigger>
      </div>
      {/* Keep the popup within its owning form, including the navigator's top-layer menu. */}
      <div className="size-editor-portal-host" ref={host}/>
      <Popover.Portal container={host}>
        <Popover.Positioner positionMethod="fixed" side={side} align={side==='right'?'start':'end'} sideOffset={4}
          collisionPadding={8} className="size-editor-positioner">
          <Popover.Popup aria-label={label+translate(" — настройка")} className="size-editor-popup" initialFocus={initialFocus}
            onKeyDown={event=>{if(event.key==='Escape'&&!event.nativeEvent.isComposing){
              event.preventDefault();event.stopPropagation();setOpen(false);trigger.current?.focus();
            }}}>
            <SizeEditorFields width={width} height={height} onSwap={onSwap} disabled={disabled}/>
            {feedback}
            {preset&&<div className="size-editor-presets" id={preset.id} role="group" aria-label={preset.label}>
              <span className="size-editor-presets-title">{translate("Типовые размеры")}</span>
              {preset.options.map(option=><Button type="button" key={option.value} className="size-editor-preset"
                data-preset={option.value} aria-pressed={preset.value===option.value} disabled={disabled}
                onClick={()=>preset.onChange(option.value)}>
                <span>{option.label}</span>{preset.value===option.value&&<Check size={15} aria-hidden="true"/>}
              </Button>)}
            </div>}
            {children}
          </Popover.Popup>
        </Popover.Positioner>
      </Popover.Portal>
    </Popover.Root>
  </div>;
}
