import { createAppearanceSpec, type LegacyProperty } from './appearance-value';
import { t as translate } from "../i18n/language";
import catalog from 'virtual:figvam-lucide';
import type { ColorChannels, DesignToken, GradientStop, LinearGradientValue, NodePropertyValue, Resolution, ResolvableValue, ShadowValue, Theme, TokenMap } from '../core/tokens/token-model';
import { compatibleToken, resolvePropertyToken, resolveTokenValue, tokenColorHex } from '../core/tokens/token-resolution';
import { createPanelStore } from '../app/panel-store';
import type { ControlDefinition, PropertyModel, RawValue, TokenControlOptions } from './property-control-contract';
import { rawArray, rawText } from './property-control-contract';

const labels:Record<string,string> = {
  editorLocked:translate("Заблокирован"), aspectRatioLocked:translate("Сохранять пропорции"),
  x: 'X', y: 'Y', width: translate("Ширина"), height: translate("Высота"),
  minWidth: translate("Мин. ширина"), maxWidth: translate("Макс. ширина"), minHeight: translate("Мин. высота"), maxHeight: translate("Макс. высота"),
  widthWeight: translate("Вес ширины"), heightWeight: translate("Вес высоты"),
  positionMode: translate("Позиционирование"), horizontalConstraint: translate("Горизонтальная привязка"), verticalConstraint: translate("Вертикальная привязка"), rightOffset: translate("Отступ справа"), bottomOffset: translate("Отступ снизу"),
  stickyHorizontal: translate("Закрепление при прокрутке по горизонтали"), stickyVertical: translate("Закрепление при прокрутке по вертикали"),
  stickyOffsetX: translate("Отступ закрепления по горизонтали"), stickyOffsetY: translate("Отступ закрепления по вертикали"), controlSlot: translate("Слот контрола"),
  widthMode: translate("Режим ширины"), heightMode: translate("Режим высоты"), visible: translate("Видимость"), opacity: translate("Непрозрачность"),
  layout: translate("Компоновка"), paddingTop: translate("Отступ сверху"), paddingRight: translate("Отступ справа"),
  paddingBottom: translate("Отступ снизу"), paddingLeft: translate("Отступ слева"), gap: translate("Между элементами"), layoutWrap: translate("Перенос элементов"), lineGap: translate("Между рядами"),
  headerSize: translate("Размер панели вкладок"), headerSizeMode: translate("Режим размера панели"), headerGap: translate("Интервал заголовков"),
  headerPaddingTop: translate("Отступ панели сверху"), headerPaddingRight: translate("Отступ панели справа"),
  headerPaddingBottom: translate("Отступ панели снизу"), headerPaddingLeft: translate("Отступ панели слева"),
  headerAlignment: translate("Выравнивание заголовков"), headerCrossAlignment: translate("Поперечное выравнивание"),
  headerOverflow: translate("Переполнение панели"), headerScrollbarVisibility: translate("Прокрутка панели"),
  headerBackgroundColor: translate("Фон панели"), headerBorderColor: translate("Цвет рамки панели"), headerBorderWidth: translate("Толщина рамки панели"),
  splitOrientation: translate("Ориентация Split"), splitRatio: translate("Пропорция панелей"), splitterThickness: translate("Толщина разделителя"), splitterColor: translate("Цвет разделителя"),
  gridColumns: translate("Столбцы Grid"), gridRows: translate("Строки Grid"), gridColumnGap: translate("Между столбцами"), gridRowGap: translate("Между строками"),
  gridRow: translate("Строка (0 — авто)"), gridColumn: translate("Столбец (0 — авто)"),
  gridRowSpan: translate("Занимаемые строки"), gridColumnSpan: translate("Занимаемые столбцы"),
  gridHorizontalAlignment: translate("По горизонтали в ячейке"), gridVerticalAlignment: translate("По вертикали в ячейке"),
  mainAlignment: translate("Выравнивание вдоль оси"), crossAlignment: translate("Выравнивание поперёк оси"),
  overflow: translate("Переполнение"), scrollbarVisibility: translate("Полосы прокрутки"), text: translate("Текст"), textColor: translate("Цвет текста"), textAlignment: translate("Выравнивание текста"),
  fontSize: translate("Размер шрифта"), fontFamily: translate("Семейство шрифта"), fontFallback: translate("Запасное семейство шрифта"),
  fontWeight: translate("Толщина шрифта"), fontStyle: translate("Начертание"), underline: translate("Подчёркнутый"), strikethrough: translate("Зачёркнутый"), lineHeight: translate("Межстрочный интервал"),
  letterSpacing: translate("Межбуквенный интервал"), wrap: translate("Перенос строк"), breakLongWords: translate("Разрывать длинные слова"),
  textDirection: translate("Направление текста"), digitWidth: translate("Ширина цифр"),
  maxLines: translate("Макс. строк (0 — без ограничения)"), textOverflow: translate("Усечение текста"),
  enabled: translate("Доступность"), placeholder: translate("Подсказка"), value: translate("Демонстрационное значение"), multiline: translate("Многострочный режим"),
  placeholderColor: translate("Цвет подсказки"), focusBorderColor: translate("Цвет рамки при фокусе"), focusBorderWidth: translate("Толщина рамки при фокусе"),
  focusBorderStyle: translate("Стиль границы при фокусе"), disabledOpacity: translate("Непрозрачность недоступного контрола"),
  validationPattern: translate("Шаблон проверки (regex)"), inputType: translate("Тип ввода"), textStyle: translate("Стиль текста"), borderStyle: translate("Стиль рамки"),
  fills:translate("Fill layers"), effects:translate("Effect layers"),
  typography: translate("Типографика"), shadow: translate("Drop shadow"), innerShadow: translate("Внутренняя тень"),
  layerBlur: translate("Размытие слоя"), backgroundBlur: translate("Размытие фона"), blendMode: translate("Режим смешивания"),
  focalX: translate("Фокус X (0–1)"), focalY: translate("Фокус Y (0–1)"),
  backgroundColor: translate("Цвет фона"), borderColor: translate("Цвет рамки"), borderWidth: translate("Толщина рамки"), cornerRadius: translate("Радиус углов"),
  rotation: translate("Поворот (°)"), transformScale: translate("Масштаб"), iconName: translate("Иконка Lucide"), strokeColor: translate("Цвет линии"), strokeWidth: translate("Толщина линии"),
  lineDirection: translate("Направление линии"), startArrow: translate("Начальный наконечник"), endArrow: translate("Конечный наконечник"),
  borderPattern: translate("Тип линии"), pathStrokeAlignment: translate("Расположение обводки"), imageClip: translate("Форма обрезки"), linearGradient: translate("Линейный градиент"),
  borderTopWidth: translate("Толщина верхней стороны"), borderTopColor: translate("Цвет верхней стороны"),
  borderRightWidth: translate("Толщина правой стороны"), borderRightColor: translate("Цвет правой стороны"),
  borderBottomWidth: translate("Толщина нижней стороны"), borderBottomColor: translate("Цвет нижней стороны"),
  borderLeftWidth: translate("Толщина левой стороны"), borderLeftColor: translate("Цвет левой стороны"),
  radiusTopLeft: translate("Верхний левый радиус"), radiusTopRight: translate("Верхний правый радиус"),
  radiusBottomRight: translate("Нижний правый радиус"), radiusBottomLeft: translate("Нижний левый радиус"),
  asset: translate("Ассет"), tintColor: translate("Цвет SVG"), altText: translate("Альтернативное описание"), fit: translate("Режим отображения"),
  checked: translate("Выбран"), allowIndeterminate: translate("Разрешить неопределённое состояние"), indeterminate: translate("Неопределённое состояние"),
  group: translate("Группа выбора"), options: translate("Варианты (id=подпись)"), allowEmpty: translate("Разрешить отсутствие выбора"), allowCustom: translate("Разрешить произвольный ввод"),
  minimum: translate("Минимум"), maximum: translate("Максимум"), step: translate("Шаг"), orientation: translate("Ориентация"),
  minimumDate: translate("Минимальная дата"), maximumDate: translate("Максимальная дата"), weekStartsOn: translate("Первый день недели"), dateFormat: translate("Формат даты"),
  minimumTime: translate("Минимальное время"), maximumTime: translate("Максимальное время"), minuteStep: translate("Шаг в минутах"), hourCycle: translate("Формат времени"),
  trackColor: translate("Цвет дорожки"), activeColor: translate("Активный цвет"), invalid: translate("Некорректное состояние"), designState: translate("Состояние в Design"),
  hoverTextColor: translate("Цвет текста при наведении"), pressedTextColor: translate("Цвет текста при нажатии"), focusTextColor: translate("Цвет текста при фокусе"),
  hoverBackgroundColor: translate("Фон при наведении"), pressedBackgroundColor: translate("Фон при нажатии"), invalidBorderColor: translate("Цвет рамки ошибки"),
  showAlpha: translate("Редактировать прозрачность"), swatches: translate("Образцы цветов")
};

export const propertyLabel = (name:string) => labels[name] ?? name;
const geometryProperties = new Set(['x', 'y', 'width', 'height']);
const compactGeometryLabel = (name:string) => name === 'width' ? 'W' : name === 'height' ? 'H' : propertyLabel(name);


export type EditKind = 'input' | 'commit' | 'discrete' | 'color-preview';
export interface ValueValidation {value?:ResolvableValue;error?:string;index?:number}
type Choice = readonly [string,string];
interface BaseSpec {
  label:string;
  initial:RawValue;
  count:number;
  validate(raw:RawValue):ValueValidation;
  resolvedRaw?(result:Resolution):RawValue;
}
export interface ScalarSpec extends BaseSpec {
  kind:'scalar'; type:'text'|'textarea'|'number'|'checkbox'|'select'|'catalog'|'image'; choices?:Choice[];
  manageStyle?:boolean;fontFamily?:boolean;placeholder?:string;required?:boolean;minimum?:number;maximum?:number;maxLength?:number;round?:boolean;
}
export interface ColorSpec extends BaseSpec {kind:'color';compact:boolean}
export interface WeightSpec extends BaseSpec {kind:'weight'}
export interface GradientSpec extends BaseSpec {kind:'gradient';tokens:Choice[]}
export interface ShadowSpec extends BaseSpec {kind:'shadow';color:ValueSpec;nestedColor?:boolean}
export interface TokenScalarSpec extends BaseSpec {kind:'token-scalar';color:boolean;weight:boolean;inputId:string;fontFamily?:boolean}
export interface CompositeSpec extends BaseSpec {kind:'composite';children:ValueSpec[];id:string}
export interface ReferenceSpec extends BaseSpec {
  kind:'reference';direct:ValueSpec;displayLabel:string;mode:string;theme:Theme;customDirect:boolean;
  getCompatible():DesignToken[];getToken(id:string):DesignToken|undefined;resolve(id:string):Resolution;validateChoices:boolean;
}
export interface RichTextSpec extends BaseSpec { kind:"rich-text"; tokens:Choice[] }
export type ValueSpec=RichTextSpec|ReturnType<typeof createAppearanceSpec>|ScalarSpec|ColorSpec|WeightSpec|ShadowSpec|TokenScalarSpec|CompositeSpec|ReferenceSpec|GradientSpec;
const invalid=(error:string,index=0):ValueValidation=>({error,index});
const finite=(raw:RawValue|undefined,min=-Infinity,max=Infinity,integer=false):number|null=>{
  if(raw==null||typeof raw==='boolean'||Array.isArray(raw)||!String(raw).trim())return null;
  const n=Number(raw);return Number.isFinite(n)&&n>=min&&n<=max&&(!integer||Number.isInteger(n))?n:null;
};
const rgb=(c:ColorChannels|null|undefined)=>'#'+[c?.red,c?.green,c?.blue].map(v=>(v??0).toString(16).padStart(2,'0')).join('');
export const weightPresets:Record<string,number>={Normal:400,Medium:500,Semibold:600,Bold:700};
export const gradientPreset:LinearGradientValue={type:'linearGradient',angle:90,stops:[
  {position:0,color:{red:47,green:87,blue:191,alpha:255}},
  {position:1,color:{red:122,green:130,blue:142,alpha:255}}
]};
function gradientSpec(initial:LinearGradientValue,model:PropertyModel):GradientSpec {
  const tokens:Choice[]=[...model.tokens.values()].filter(t=>compatibleToken(t,{type:'Color',tokenType:'Color'})).map(t=>[t.id,t.name]);
  return {kind:'gradient',label:propertyLabel('linearGradient'),count:1,tokens,
    initial:[String(initial.angle),...initial.stops.map(stop=>[String(stop.position),stop.tokenId??'',rgb(stop.color),String(stop.color?.alpha??255)])],
    validate(raw){
      const [a,...rows]=rawArray(raw),angle=finite(a);
      if(angle===null||rows.length<2)return invalid(translate("Укажите угол и минимум две цветовые точки."));
      const stops:GradientStop[]=[];
      for(const row of rows){
        const [p,id,hex,alpha]=rawArray(row),position=finite(p,0,1),tokenId=rawText(id);
        if(position===null)return invalid(translate("Позиция точки должна быть от 0 до 1."));
        if(tokenId){
          if(!tokens.some(([id])=>id===tokenId)||resolveTokenValue({type:'token',tokenId},model.tokens,model.theme??'Light','Color').error)
            return invalid(translate("Выберите действительный цветовой токен."));
          stops.push({position,tokenId});
        }else{
          const result=colorSpec('',null).validate([hex??'',alpha??'']);
          if(result.value?.type!=='color')return invalid(result.error??translate("Некорректный цвет."));
          const {red,green,blue,alpha:a}=result.value;
          stops.push({position,color:{red,green,blue,alpha:a}});
        }
      }
      return {value:{type:'linearGradient',angle,stops}};
    }
  };
}
export const shadowPreset:ShadowValue={type:'shadow',offsetX:0,offsetY:4,blurRadius:8,spreadRadius:0,color:{red:0,green:0,blue:0,alpha:38}};
export const shadowDimensions=[['offsetX','X',-1024,1024],['offsetY','Y',-1024,1024],['blurRadius','Blur',0,256],['spreadRadius','Spread',-256,256]] as const;

function colorSpec(label:string,initial:ColorChannels|null|undefined,compact=false):ColorSpec {
  return {kind:'color',label,compact,count:compact?4:2,initial:[rgb(initial),String(initial?.alpha??255)],
    validate(raw){
      const [hex,a]=rawArray(raw),alpha=finite(a,0,255,true);
      if(!/^#[0-9a-f]{6}$/i.test(rawText(hex)))return invalid(translate("Введите цвет в формате #RRGGBB."),compact?1:0);
      if(alpha===null)return invalid(compact?translate("Введите целое значение Alpha от 0 до 255."):translate("Введите целое значение от 0 до 255."),compact?2:1);
      const [red=0,green=0,blue=0]=[1,3,5].map(i=>parseInt(rawText(hex).slice(i,i+2),16));
      return {value:{type:'color',red,green,blue,alpha}};
    },
    resolvedRaw(result){return result.error||result.value?.type!=='color'?['','255']:[tokenColorHex(result.value),String(result.value.alpha)];}
  };
}
export function createShadowSpec(initial:Pick<ShadowValue,'offsetX'|'offsetY'|'blurRadius'|'spreadRadius'> & {color?:ColorChannels}|null|undefined, colorEditor?:ReferenceSpec, label=propertyLabel('shadow')):ShadowSpec {
  const value=initial??shadowPreset,color=colorEditor??colorSpec(label,value.color,true);
  return {kind:'shadow',label,color,nestedColor:!!colorEditor,count:4+color.count,
    initial:[...shadowDimensions.map(([key])=>String(value[key])),...(colorEditor?[color.initial]:rawArray(color.initial))],
    validate(raw){
      const values=rawArray(raw);
      const geometry=shadowDimensions.map(([, ,min,max],i)=>finite(values[i],min,max));
      const bad=geometry.findIndex(v=>v===null);
      if(bad>=0)return invalid(translate("Enter a finite value in the indicated range."),bad);
      const result=color.validate(colorEditor?values[4]??null:values.slice(4));
      if(result.error)return {...result,index:4+(result.index??0)};
      const [offsetX=0,offsetY=0,blurRadius=0,spreadRadius=0]=geometry.map(v=>v??0);
      if(colorEditor&&result.value?.type==='token')return {value:{type:'shadowFields',offsetX,offsetY,blurRadius,spreadRadius,color:{expression:'alias',tokenId:result.value.tokenId}}};
      if(result.value?.type!=='color')return invalid(translate("Некорректный цвет."),4);
      const {type,...channels}=result.value;
      return {value:{type:'shadow',offsetX,offsetY,blurRadius,spreadRadius,color:channels}};
    },
    resolvedRaw(result){
      const v=result.value;
      return result.error||v?.type!=='shadow'?['','','','','','']:
        [...shadowDimensions.map(([key])=>String(v[key])),...(colorEditor?[[colorEditor.mode,colorEditor.direct.resolvedRaw?.({value:{type:'color',...v.color},error:null})??'','']]:[rgb(v.color),String(v.color.alpha)])];
    }
  };
}
function weightSpec(label:string,initial:NodePropertyValue|null|undefined):WeightSpec {
  const mode=initial?.type==='number'?'Custom':initial?.type==='enum'?initial.value:'Normal';
  return {kind:'weight',label,count:2,initial:[mode,initial?.type==='number'?String(initial.value):String(weightPresets[mode]??400)],
    validate(raw){
      const [mode,value]=rawArray(raw);
      if(mode!=='Custom')return {value:{type:'enum',value:rawText(mode)}};
      const n=finite(value,1,1000,true);
      return n===null?invalid(translate("Введите целую толщину шрифта от 1 до 1000."),1):{value:{type:'number',value:n}};
    },
    resolvedRaw(result){return ['Custom',result.error||!result.value||!('value' in result.value)?'':String(result.value.value)];}
  };
}
export function styleReferenceChoices(model:Pick<PropertyModel,'styles'>,styleType:ControlDefinition['styleType']):Choice[]{
  return [...(model.styles?.values()??[])].filter(style=>style.type===styleType).map(style=>[style.id,style.name]);
}
function scalarSpec(name:string,definition:ControlDefinition,model:PropertyModel,initial:NodePropertyValue|null|undefined,compactGeometry:boolean):ValueSpec {
  const label=propertyLabel(name);
  if(definition.richTextAllowed){
    const tokens:Choice[]=[...model.tokens.values()].filter(t=>compatibleToken(t,{type:'Color',tokenType:'Color'})).map(t=>[t.id,t.name]);
    return {kind:'rich-text',label,count:1,tokens,initial:initial?.type==='richText'?initial.runs.map(r=>[r.text,r.bold??null,r.italic??null,r.underline??null,r.fontSize==null?'':String(r.fontSize),r.color??'',r.colorTokenId??'']):initial?.type==='string'?initial.value:'',
      validate(raw){
        if(!Array.isArray(raw))return {value:{type:'string',value:rawText(raw)}};
        const runs=raw.map(row=>{const [text,bold,italic,underline,size,color,token]=rawArray(row);return {text:rawText(text),bold:bold===true?true:bold===false?false:null,italic:italic===true?true:italic===false?false:null,underline:underline===true?true:underline===false?false:null,fontSize:rawText(size)?Number(rawText(size)):null,color:rawText(color)||null,colorTokenId:rawText(token)||null};}).filter(r=>r.text.length);
        if(!runs.length)return {value:{type:'string',value:''}};
        if(runs.length>128||runs.some(r=>r.fontSize!==null&&(!Number.isFinite(r.fontSize)||r.fontSize<1||r.fontSize>512)||r.color&&!/^#[0-9a-f]{6}([0-9a-f]{2})?$/i.test(r.color)))return invalid(translate("Invalid rich text run."));
        return {value:{type:'richText',runs}};
      }};
  }
  if(definition.numericFontWeight)return weightSpec(label,initial);
  const type=definition.type,assets=[...model.assets.values()].filter(a=>!a.contentType||a.contentType.startsWith('image/'));
  let choices:Choice[]|undefined,placeholder:string|undefined;
  switch(type){
    case 'Asset':choices=assets.map(a=>[a.id,`${a.contentType?.split('/')[1]?.replace('+xml','').toUpperCase() ?? 'Image'} ${a.width} × ${a.height} · ${a.id}`]);placeholder=assets.length?translate("Выберите ассет"):translate("В документе нет ассетов");break;
    case 'TokenReference':choices=[...model.tokens.values()].filter(t=>definition.tokenType==null||t.type===definition.tokenType).map(t=>[t.id,t.name]);placeholder=choices.length?translate("Выберите токен"):translate("Нет доступных токенов");break;
    case 'StyleReference':choices=styleReferenceChoices(model,definition.styleType);placeholder=choices.length?translate("Выберите стиль"):translate("Нет стилей данного типа");break;
    case 'Enum':choices=(definition.enumValues??[]).map(v=>[v,translate(v)]);break;
  }
  if (name === 'validationPattern') placeholder = '[0-9]{5}';
  if (name === 'iconName') choices = Object.keys(catalog).sort().map(name => [name, name]);
  const reference=['Asset','TokenReference','StyleReference'].includes(type);
  const raw=initial?.type==='asset'?initial.assetId:initial?.type==='token'?initial.tokenId:initial?.type==='style'?initial.styleId:
    initial&&'value' in initial&&['string','number','boolean'].includes(typeof initial.value)?String(initial.value):'';
  const initialRaw=type==='Boolean'?initial?.type==='boolean'&&initial.value:
    compactGeometry&&raw&&Number.isFinite(Number(raw))?String(Number(Number(raw).toFixed(2))):raw;
  const pattern=definition.pattern?new RegExp(definition.pattern,'u'):null;
  return {kind:'scalar',type:type==='Asset'?'image':name==='iconName'?'catalog':choices?'select':type==='Number'?'number':type==='Boolean'?'checkbox':type==='String'&&!pattern&&name!=='validationPattern'?'textarea':'text',
    label,count:1,initial:initialRaw,choices,placeholder,required:type==='Number'||Boolean(reference&&definition.required),minimum:definition.minimum??undefined,maximum:definition.maximum??undefined,maxLength:definition.maxLength??undefined,round:compactGeometry,
    validate(raw){
      if(type==='Number'){
        const n=finite(raw,definition.minimum??undefined,definition.maximum??undefined);
        if(n!==null&&(['gridRow','gridColumn','gridRowSpan','gridColumnSpan','maxLines'].includes(name))&&!Number.isInteger(n))return invalid(translate("Введите целое число."));
        return n===null?invalid(translate("Введите число от {0} до {1}.",definition.minimum??'−∞',definition.maximum??'∞')):{value:{type:'number',value:compactGeometry?Number(n.toFixed(2)):n}};
      }
      const v=rawText(raw);
      if(type==='String'&&definition.maxLength!=null&&v.length>definition.maxLength)return invalid(translate("Максимальная длина — {0}.",definition.maxLength));
      if(pattern&&pattern.exec(v)?.[0]!==v)return invalid(translate("Проверьте формат значения."));
      if(choices&&!choices.some(([value])=>value===v)){
        if(reference&&!definition.required&&!v)return {};
        return invalid(placeholder??translate("Выберите допустимое значение."));
      }
      switch(type){
        case 'Boolean':return{value:{type:'boolean',value:raw===true}};
        case 'String':return{value:{type:'string',value:v}};
        case 'Enum':return{value:{type:'enum',value:v}};
        case 'Asset':return{value:{type:'asset',assetId:v}};
        case 'TokenReference':return{value:{type:'token',tokenId:v}};
        case 'StyleReference':return{value:{type:'style',styleId:v}};
        default:return invalid(translate("Неподдерживаемый тип свойства: ")+type);
      }
    },
    resolvedRaw(result){
      if(result.error||!result.value)return '';
      return result.value.type==='geometry'?String(result.value.radius):'value' in result.value?String(result.value.value):'';
    }
  };
}

export function createReferenceSpec(definition:ControlDefinition,model:{tokens:TokenMap},initial:ResolvableValue|null|undefined,direct:ValueSpec,label:string,displayLabel=label,options:TokenControlOptions={}):ReferenceSpec {
  const mode=definition.type.toLowerCase(),theme=options.theme??'Light';
  const resolve=(id:string)=>options.resolve?options.resolve(id):resolvePropertyToken({type:'token',tokenId:id},model.tokens,theme,definition);
  return {kind:'reference',label,displayLabel,direct,mode,theme,count:direct.count+1,customDirect:options.customDirect===true,
    initial:[initial?.type==='token'?'token':mode,direct.initial,initial?.type==='token'?initial.tokenId:''],
    getCompatible:options.getCompatible??(()=>[...model.tokens.values()].filter(t=>compatibleToken(t,definition))),
    getToken:options.getToken??(id=>model.tokens.get(id)),resolve,validateChoices:options.validateChoices===true,
    validate(raw){
      const [source,literal,id]=rawArray(raw);
      if(source!=='token')return direct.validate(literal??null);
      const tokenId=rawText(id),result=resolve(tokenId);
      return result.error?invalid(result.error,direct.count):{value:{type:'token',tokenId}};
    }
  };
}

export function createNodeValueSpec(name:string,definition:ControlDefinition,model:PropertyModel,value:NodePropertyValue|null|undefined,prefix:string,legacy?:LegacyProperty):ValueSpec {
  const initial=value??definition.defaultValue;
  if(definition.type==='Fills'||definition.type==='Effects')return createAppearanceSpec(definition.type==='Fills'?'fills':'effects',model,initial,legacy);
  if(definition.type==='LinearGradient')return gradientSpec(initial?.type==='linearGradient'?initial:gradientPreset,model);
  const hasTokenChoice=definition.tokenType!=null&&definition.type!=='TokenReference';
  const directValue=hasTokenChoice&&initial?.type==='token'?definition.defaultValue:initial;
  const compactGeometry=prefix==='visual-property'&&geometryProperties.has(name)&&definition.type==='Number';
  const direct=definition.type==='Shadow'?createShadowSpec(directValue?.type==='shadow'?directValue:null,undefined,propertyLabel(name)):
    definition.type==='Color'?colorSpec(propertyLabel(name),directValue?.type==='color'?directValue:null,hasTokenChoice):
      scalarSpec(name,definition,model,directValue,compactGeometry);
  if(name==='fontFamily'&&direct.kind==='scalar'&&direct.type==='text')direct.fontFamily=true;
  return hasTokenChoice?createReferenceSpec(definition,model,initial,direct,propertyLabel(name),
    compactGeometry?compactGeometryLabel(name):propertyLabel(name),{theme:model.theme??'Light',customDirect:definition.type==='Shadow'}):direct;
}
export function isGeometryField(name:string,spec:ValueSpec){return geometryProperties.has(name)&&((spec.kind==='scalar'&&spec.round===true)||(spec.kind==='reference'&&spec.direct.kind==='scalar'&&spec.direct.round===true));}
export interface ValueSnapshot {raw:RawValue;baseline:RawValue;disabled:boolean;actionsDisabled:boolean;validation:ValueValidation;version:number}
export function createValueField(spec:ValueSpec,id:string,options:{onEdit?(kind:EditKind):void;disabled?:boolean;validateInitial?:boolean}={}){
  const store=createPanelStore<ValueSnapshot>({raw:spec.initial,baseline:spec.initial,disabled:options.disabled??false,actionsDisabled:false,validation:options.validateInitial?spec.validate(spec.initial):{},version:0});
  const read=()=>store.getSnapshot().raw;
  const update=(patch:Partial<ValueSnapshot>)=>{const state=store.getSnapshot();store.publish({...state,...patch});};
  const inputId=(index:number)=>id+(index?'-'+index:'');
  return {spec,id,store,initial:spec.initial,read,
    readBaseline:()=>store.getSnapshot().baseline,
    setBaseline(baseline:RawValue){if(JSON.stringify(store.getSnapshot().baseline)!==JSON.stringify(baseline))update({baseline});},
    write(raw:RawValue){if(JSON.stringify(read())===JSON.stringify(raw))return;update({raw,version:store.getSnapshot().version+1});},
    edit(raw:RawValue,kind:EditKind){update({raw});options.onEdit?.(kind);},
    validate(show=true){const result=spec.validate(read());if(show)update({validation:result});return result;},
    setDisabled(disabled:boolean){if(store.getSnapshot().disabled!==disabled)update({disabled});},
    setActionsDisabled(actionsDisabled:boolean){if(store.getSnapshot().actionsDisabled!==actionsDisabled)update({actionsDisabled});},
    refresh(){update({version:store.getSnapshot().version+1});},
    focus(index=0){document.getElementById(inputId(index))?.focus();},
    inputId
  };
}
export type ValueField=ReturnType<typeof createValueField>;
