import { t as translate } from "../../i18n/language";
import { useLayoutEffect, useRef } from 'react';
import { Ellipsis, Link2, Pencil, ChevronDown, Plus } from 'lucide-react';
import type { ComponentType } from 'react';
import { createViewModel } from '../../app/view-model';
import {LibraryPopover} from '../../ui/LibraryPopover';
import { Button } from '../../ui/Button';
import { Checkbox, TextInput } from '../../ui/Inputs';
import { inlineRenameEvents } from '../../ui/inline-rename';
import { ResourceUsages } from '../../ui/ResourceUsages';
import type { DesignToken, TokenType, Theme } from '../../core/tokens/token-model';
import {ResourceFolderTree,startResourceDrag,endResourceDrag} from '../../ui/ResourceFolderTree';
import { tokenNameDiagnostics, shortTokenName } from '../../core/tokens/token-groups';
import { resolveTokenValue, tokenValueText } from '../../core/tokens/token-resolution';
import type { ValueField } from '../../ui/property-value';
import { FieldValue } from '../../ui/property-value-editor';
import { types, themes, typeOf, categoryOf, typographyFields } from './token-values';
interface TableProps {
  tokenItems:DesignToken[]; displayed:DesignToken[];group:string[];search:string;selectedToken:string|null;usagesReady:boolean;usageCount:number;hasTypes:boolean;
  selectedIds:ReadonlySet<string>;readOnly:boolean;scope:string;explicitPaths:readonly string[];selectToken(id:string,range:boolean,toggle:boolean):void;selectAlias(id:string):void;
}
function TokenTable({tokenItems,displayed,group,search,selectedToken,usagesReady,usageCount,hasTypes,selectedIds,readOnly,scope,explicitPaths,selectToken,selectAlias}:TableProps){
  const index=new Map(tokenItems.map(token=>[token.id,token]));
  const nameDiagnostics=tokenNameDiagnostics(tokenItems,explicitPaths);
  const nameOf=(id:string)=>index.get(id)?.name??translate("Удалённый токен");
    const rows=displayed.map(item=>{
      const type=typeOf(item),category=categoryOf(item);
      const problems=[nameDiagnostics.get(item.id)].filter((x):x is string=>!!x);
      const sources:string[]=[];
      const cells=themes.map(currentTheme=>{
        const expression=item.values?.[currentTheme];
        const resolved=resolveTokenValue({type:'token',tokenId:item.id},index,currentTheme,item.type,item.category);
        const alias=expression?.expression==='alias';
        const nested=expression?.expression==='literal'&&expression.value.type==='typographyFields'&&typographyFields.some(field=>expression.value.type==='typographyFields'&&expression.value[field.name]?.expression==='alias');
        sources.push(alias?'alias':nested?'mixed':'literal');
        if(resolved.error)problems.push(currentTheme+': '+resolved.error);
        const color=type==='Color'&&!resolved.error&&resolved.value?.type==='color'?resolved.value:undefined;
        const value=resolved.error??tokenValueText(resolved.value);
        const swatch=color&&<span className="token-color-swatch" style={{backgroundColor:'rgba('+[color.red,color.green,color.blue,color.alpha/255].join(',')+')'}}/>;
        return <td key={currentTheme}>
          {alias?<><Button className="token-alias-link" aria-label={'↳ '+nameOf(expression.tokenId)} title={value} disabled={!index.has(expression.tokenId)} onClick={()=>{
            selectAlias(expression.tokenId);
          }}><Link2 size={12} aria-hidden="true"/>{nameOf(expression.tokenId)}</Button><span className="token-resolved-value">{swatch}{value}</span></>:<>{swatch}{value}</>}
        </td>;
      });
      return <tr key={item.id} data-selected={String(selectedIds.has(item.id))} draggable={!readOnly} onDragStart={event=>{const ids=selectedIds.has(item.id)?[...selectedIds]:[item.id];startResourceDrag(event,{scope,kind:'tokens',ids},ids.length===1?item.name:ids.length+translate(" токенов"));}} onDragEnd={endResourceDrag} onClick={event=>{if(!(event.target as HTMLElement).closest('button,input,select,textarea,a'))selectToken(item.id,event.shiftKey,event.ctrlKey||event.metaKey);}}>
        <td><Button title={item.name} aria-pressed={selectedIds.has(item.id)} onClick={event=>selectToken(item.id,event.shiftKey,event.ctrlKey||event.metaKey)}>{shortTokenName(item.name,search.trim()?[]:group)}</Button></td>
        <td>{category?type+'.'+category:type}</td>{cells}
        <td>{sources[0]===sources[1]?(sources[0]==='alias'?translate("Ссылка"):sources[0]==='mixed'?translate("Смешанный"):translate("Значение")):translate("Смешанный")}</td>
        <td>{item.id===selectedToken&&usagesReady?String(usageCount):'—'}</td>
        <td className={problems.length?'token-invalid':undefined} title={problems.join('\n')}>{problems.length?translate("Ошибка"):'—'}</td>
      </tr>;
    });

  return <>{rows.length?rows:<tr><td colSpan={7}>{hasTypes?translate("Нет токенов, соответствующих фильтрам."):translate("Не выбраны типы токенов")}</td></tr>}</>;
}
interface TokenMenuProps {
  editable:boolean; selectedTypes:ReadonlySet<TokenType>;toggleAll():void;toggleType(type:TokenType,checked:boolean):void;
  importTokens():void;exportTokens(theme?:Theme):void;
}
function TokenMenu({editable,selectedTypes,toggleAll,toggleType,importTokens,exportTokens}:TokenMenuProps){
  const all=useRef<HTMLInputElement>(null);
  const allSelected=selectedTypes.size===types.length;
  useLayoutEffect(()=>{if(all.current)all.current.indeterminate=selectedTypes.size>0&&!allSelected;},[selectedTypes,allSelected]);
  return <>
    <LibraryPopover id="token-type-menu" triggerId="token-type-open" label={translate("Отображаемые типы")} filtered={!allSelected}
      trigger={<>{allSelected?translate("Все типы"):translate("Типы: {0}/{1}",selectedTypes.size,types.length)}<ChevronDown size={14}/></>}>
      {()=> <div id="token-type-filter" className="token-type-filter" role="group" aria-label={translate("Отображаемые типы")}>
        <label><Checkbox ref={all} value="" checked={allSelected} onChange={toggleAll}/>{translate("Все типы")}</label>
        {types.map(type=><label key={type}><Checkbox value={type} checked={selectedTypes.has(type)} onChange={event=>toggleType(type,event.currentTarget.checked)}/>{translate(type)}</label>)}
      </div>}
    </LibraryPopover>
    <span className="library-toolbar-spacer"/>
    <LibraryPopover id="token-menu" triggerId="token-menu-open" label={translate("Управление токенами")} trigger={<Ellipsis size={16}/>}>
      {close=><>
        <Button id="token-import-open" hidden={!editable} onClick={()=>{close();importTokens();}}>{translate("Импорт токенов…")}</Button>
        <Button id="token-export" disabled={!editable} onClick={()=>{close();exportTokens();}}>{translate("Экспорт токенов…")}</Button>
        <Button id="token-export-light" disabled={!editable} onClick={()=>{close();exportTokens('Light');}}>{translate("Экспорт Light")}</Button>
        <Button id="token-export-dark" disabled={!editable} onClick={()=>{close();exportTokens('Dark');}}>{translate("Экспорт Dark")}</Button>
      </>}
    </LibraryPopover>
  </>;
}

function ThemeFields({fields}:{fields:ValueField[]}){
  return <>{fields.map((field,index)=><div className="token-theme-row" key={field.id} data-theme={themes[index]} onKeyDown={event=>{if(!event.nativeEvent.isComposing&&event.key==='Enter'&&event.target instanceof HTMLInputElement&&event.target.matches('input:not([type=search]):not([type=color])')){event.preventDefault();event.target.blur();}}}><FieldValue field={field}/></div>)}</>;
}
export type ImportKey='combined'|'light'|'dark';
export type ImportValues=Record<ImportKey|'mapping',string>;
interface TokenPanelProps {
  error:string;status:string;editable:boolean;busy:boolean;detailBusy:boolean;retryVisible:boolean;retry():void;importOpen:boolean;importMode:'combined'|'pair';importValues:ImportValues;importReset:number;
  search:string;creating:boolean;selected:boolean;selectionCount:number;placeholder:string;newName:string;newType:string;newCategory:string;categoryOptions:readonly string[];
  title:string;type:string;diagnostic:string;renaming:boolean;renameName:string;usagesReady:boolean;usageCount:number;
  Menu:ComponentType;Groups:ComponentType;Table:ComponentType;CreateFields:ComponentType;DetailFields:ComponentType;Usage:ComponentType;
  changeSearch(value:string):void;changeImport(key:keyof ImportValues,value:string):void;setImportMode(mode:'combined'|'pair'):void;loadImportFile(key:ImportKey,file:File|null):void;
  submitImport():void;closeImport():void;changeNewName(value:string):void;changeType(type:string):void;changeCategory(category:string):void;create():void;cancelCreate():void;
  beginCreate():void;beginRename():void;cancelRename():void;changeRenameName(name:string):void;rename():void;remove():void;
}
function TokenPanel(p:TokenPanelProps){
  const createName=useRef<HTMLInputElement>(null),renameName=useRef<HTMLInputElement>(null);
  useLayoutEffect(()=>{if(p.creating)createName.current?.focus();},[p.creating]);
  useLayoutEffect(()=>{if(p.renaming){renameName.current?.focus();renameName.current?.select();}},[p.renaming]);
  return <>
      <p id="tokens-status" role="status" aria-live="polite">{p.status}</p>
      <p id="tokens-error" role="alert">{p.error}</p>
      <Button hidden={!p.retryVisible} onClick={p.retry}>{translate("Повторить операцию")}</Button>
      <form id="token-import-form" className="token-import-form" hidden={!p.importOpen} inert={p.busy} onSubmit={event=>{event.preventDefault();p.submitImport();}}>
        <label>
          {translate("Формат импорта")}
          <select id="token-import-mode" value={p.importMode} onChange={event=>p.setImportMode(event.currentTarget.value==='pair'?'pair':'combined')}>
            <option value="combined">{translate("FigVam — обе темы")}</option>
            <option value="pair">{translate("Два файла DTCG")}</option>
          </select>
        </label>
        <label id="token-import-combined-label" hidden={p.importMode!=='combined'}>
          {translate("FigVam JSON")}
          <textarea id="token-import-combined" rows={4} required={p.importMode==='combined'} value={p.importValues.combined} onChange={event=>p.changeImport('combined',event.currentTarget.value)}/>
          <input type="file" accept=".json,application/json" key={p.importReset} id="token-import-combined-file" onChange={event=>p.loadImportFile('combined',event.currentTarget.files?.[0]??null)} aria-label={translate("Файл токенов FigVam")}/>
        </label>
        <label id="token-import-light-label" hidden={p.importMode==='combined'}>
          {translate("DTCG JSON · Light")}
          <textarea id="token-import-light" rows={4} required={p.importMode!=='combined'} value={p.importValues.light} onChange={event=>p.changeImport('light',event.currentTarget.value)}/>
          <input type="file" accept=".json,application/json" key={p.importReset} id="token-import-light-file" onChange={event=>p.loadImportFile('light',event.currentTarget.files?.[0]??null)} aria-label={translate("Файл токенов Light")}/>
        </label>
        <label id="token-import-dark-label" hidden={p.importMode==='combined'}>
          {translate("DTCG JSON · Dark")}
          <textarea id="token-import-dark" rows={4} required={p.importMode!=='combined'} value={p.importValues.dark} onChange={event=>p.changeImport('dark',event.currentTarget.value)}/>
          <input type="file" accept=".json,application/json" key={p.importReset} id="token-import-dark-file" onChange={event=>p.loadImportFile('dark',event.currentTarget.files?.[0]??null)} aria-label={translate("Файл токенов Dark")}/>
        </label>
        <label>
          {translate("Сопоставление типов/категорий (JSON, необязательно)")}
          <textarea id="token-import-mapping" rows={3} value={p.importValues.mapping} onChange={event=>p.changeImport('mapping',event.currentTarget.value)} placeholder={'{"dimensionTypes":{"space":"Spacing"}}'}/>
        </label>
        <Button type="submit">{translate("Импортировать токены")}</Button>
        <Button type="button" onClick={p.closeImport}>{translate("Отмена")}</Button>
      </form>
      <div className="library-toolbar token-workspace-toolbar">
        <Button id="new-token-open" className="primary-action" hidden={!p.editable} disabled={p.busy} onClick={p.beginCreate}><Plus size={16}/>{translate("Токен")}</Button>
        <TextInput id="token-search" value={p.search} onChange={event=>p.changeSearch(event.currentTarget.value)} type="search" placeholder={translate("Поиск токенов")} aria-label={translate("Поиск токенов")}/>
        <p.Menu/>
      </div>
      <div className="token-workspace-grid">
        <div className="token-sidebar">
          <nav id="token-groups" className="token-groups" aria-label={translate("Папки токенов")}><p.Groups/></nav>
        </div>
        <div className="token-table-area">
          <table className="token-table" aria-label={translate("Токены документа")}>
            <thead>
              <tr>
                <th scope="col">{translate("Имя")}</th>
                <th scope="col">{translate("Тип")}</th>
                <th scope="col">{translate("Light")}</th>
                <th scope="col">{translate("Dark")}</th>
                <th scope="col">{translate("Источник")}</th>
                <th scope="col">{translate("Использ.")}</th>
                <th scope="col">{translate("Статус")}</th>
              </tr>
            </thead>
            <tbody id="tokens-list"><p.Table/></tbody>
          </table>
        </div>
        <aside className="token-details-area">
          <p id="token-placeholder" className="token-placeholder" hidden={p.creating||p.selected}>{p.selectionCount>1?translate("Выбрано токенов: {0}",p.selectionCount):translate("Выберите токен или создайте новый.")}</p>
          <form id="token-create" hidden={!p.creating||!p.editable} inert={p.busy} onSubmit={event=>{event.preventDefault();p.create();}}>
            <h3>{translate("Новый токен")}</h3>
            <label htmlFor="new-token-name">{translate("Имя токена")}</label>
            <TextInput id="new-token-name" ref={createName} required maxLength={256} placeholder={p.placeholder} value={p.newName} onChange={event=>p.changeNewName(event.currentTarget.value)}/>
            <label htmlFor="new-token-type">{translate("Тип токена")}</label>
            <select id="new-token-type" value={p.newType} onChange={event=>p.changeType(event.currentTarget.value)}>
              <option value="Color">{translate("Color")}</option>
              <option value="Typography">{translate("Typography")}</option>
              <option value="Dimension">{translate("Dimension")}</option>
              <option value="Number">{translate("Number")}</option>
              <option value="FontFamily">{translate("FontFamily")}</option>
              <option value="FontWeight">{translate("FontWeight")}</option>
              <option value="Fill">{translate("Fill")}</option>
              <option value="Shadow">{translate("Shadow")}</option>
              <option value="Spacing">{translate("Spacing (legacy)")}</option>
              <option value="Geometry">{translate("Geometry (legacy)")}</option>
            </select>
            <label id="new-token-category-label" htmlFor="new-token-category" hidden={!p.categoryOptions.length}>{translate("Назначение")}</label>
            <select id="new-token-category" hidden={!p.categoryOptions.length} value={p.newCategory} onChange={event=>p.changeCategory(event.currentTarget.value)}>{p.categoryOptions.map(option=><option key={option} value={option}>{translate(option)}</option>)}</select>
            <div id="new-token-values" className="token-theme-values"><p.CreateFields/></div>
            <Button type="submit">{translate("Создать токен")}</Button>
            <Button id="new-token-cancel" type="button" onClick={p.cancelCreate}>{translate("Отмена")}</Button>
          </form>
          <div id="token-detail" hidden={p.creating||!p.selected} inert={p.detailBusy}>
            <div className="token-name-header">
              <h3 id="token-detail-title" hidden={p.renaming}>{p.title}</h3>
              <Button id="token-rename-open" hidden={!p.editable||p.renaming} onClick={p.beginRename} className="token-rename-action" type="button" aria-label={translate("Переименовать токен")} title={translate("Переименовать токен")}><Pencil size={14} strokeWidth={1.8} aria-hidden="true"/></Button>
              <form id="token-rename" hidden={!p.renaming} onSubmit={event=>{event.preventDefault();p.rename();}}>
                <TextInput id="token-name" ref={renameName} aria-label={translate("Новое имя токена")} required maxLength={256} value={p.renameName} onChange={event=>p.changeRenameName(event.currentTarget.value)} {...inlineRenameEvents(()=>p.rename(),p.cancelRename)}/>
              </form>
            </div>
            <p id="token-detail-type">{p.type}</p>
            <p className="token-invalid" id="token-detail-diagnostic" role="status">{p.diagnostic}</p>
            <div id="token-values" className="token-theme-values"><p.DetailFields/></div>
            <div id="token-edit" hidden={!p.editable}>
              <Button id="token-delete" type="button" disabled={!p.usagesReady||p.usageCount>0} title={p.usageCount?translate("У токена есть зависимости: ")+p.usageCount:translate("Удалить токен")} onClick={p.remove}>{translate("Удалить неиспользуемый токен")}</Button>
            </div>
            <h4>{translate("Использования")+(p.usagesReady?' · '+p.usageCount:translate(" · загрузка…"))}</h4>
            <ul id="token-usages" aria-label={translate("Прямые и косвенные использования токена")}><p.Usage/></ul>
          </div>
        </aside>
      </div>

  </>;
}
export function createTokenModels(){return {panel:createViewModel(TokenPanel),menu:createViewModel(TokenMenu),groups:createViewModel(ResourceFolderTree),table:createViewModel(TokenTable),usage:createViewModel(ResourceUsages),createFields:createViewModel(ThemeFields),detailFields:createViewModel(ThemeFields)};}

