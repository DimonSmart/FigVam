import { t as translate } from "../../i18n/language";
import { MousePointer2, Frame, Type, RectangleHorizontal, TextCursorInput, Image, Circle, Minus, Shapes } from 'lucide-react';
import { Button } from '../../ui/Button';

const tools = [
  ['Frame', translate("Контейнер"), Frame],
  ['Text', translate("Текст"), Type],
  ['Button', translate("Кнопка"), RectangleHorizontal],
  ['TextInput', translate("Поле ввода"), TextCursorInput],
  ['Image', translate("Изображение"), Image],
  ['Ellipse', translate("Эллипс"), Circle],
  ['Line', translate("Линия"), Minus],
  ['Icon', translate("Иконка"), Shapes],
  ['TabControl', translate("Вкладки"), RectangleHorizontal],
] as const;
export type DrawingToolKind = typeof tools[number][0];

export function DrawingTools({ available, onSelect, onAdd }: {
  available: readonly string[];
  onSelect(): void;
  onAdd(kind: DrawingToolKind): void;
}) {
  return <>
    <Button type="button" className="drawing-tool selected" title={translate("Выбор и перемещение")}
      aria-label={translate("Выбор и перемещение")} onClick={onSelect}>
      <MousePointer2 size={16} strokeWidth={1.7} aria-hidden="true"/>
    </Button>
    {tools.map(([kind, label, Icon]) => <Button key={kind} type="button" className="drawing-tool"
      title={translate("Добавить: ") + label} aria-label={translate("Добавить ") + label.toLowerCase()}
      disabled={!available.includes(kind)} onClick={() => onAdd(kind)}>
      <Icon size={16} strokeWidth={1.7} aria-hidden="true"/>
    </Button>)}
  </>;
}
