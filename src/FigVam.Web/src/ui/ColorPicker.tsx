import { Popover } from '@base-ui/react/popover';
import { HexColorPicker } from 'react-colorful';
import { useRef, useState } from 'react';
import { TextInput } from './Inputs';

const rgbHex = /^#[0-9a-f]{6}$/i;

interface ColorPickerProps {
  id?: string;
  label: string;
  value: string;
  disabled?: boolean;
  className?: string;
  scope?: object;
  ownerMenu?: string;
  'aria-invalid'?: boolean;
  'aria-describedby'?: string;
  onCommit(value: string): void;
}

/** Palette for the application chrome, not the prototyped ColorPicker control. */
export function ColorPicker({ label, value, disabled, className, scope, ownerMenu, onCommit, ...trigger }: ColorPickerProps) {
  const color = rgbHex.test(value) ? value.toLowerCase() : '#000000';
  const [openedFor, setOpenedFor] = useState<{ scope?: object } | null>(null);
  const open = openedFor !== null && openedFor.scope === scope;
  const [draft, setDraft] = useState(color);
  const committed = useRef(color);
  const cancelled = useRef(false);
  const valid = rgbHex.test(draft);
  function commit(typed: string) {
    if (!open || disabled || cancelled.current || !rgbHex.test(typed)) return;
    const next = typed.toLowerCase();
    if (committed.current === next) return;
    committed.current = next;
    onCommit(next);
  }
  return <Popover.Root open={open} onOpenChange={next => {
    if (next) { committed.current = color; cancelled.current = false; setDraft(color); }
    setOpenedFor(next ? { scope } : null);
  }}>
    <Popover.Trigger {...trigger} type="button" className={'editor-color-trigger' + (className ? ' ' + className : '')}
      aria-label={label} title={label} disabled={disabled}>
      <span className="editor-color-swatch" aria-hidden="true" style={{ backgroundColor: color }} />
    </Popover.Trigger>
    <Popover.Portal>
      <Popover.Positioner positionMethod="fixed" side="bottom" align="end" sideOffset={6} collisionPadding={8}
        className="editor-color-positioner" data-editor-menu={ownerMenu}>
        <Popover.Popup aria-label={label} className="editor-color-popup"
          onKeyDownCapture={event => { if (event.key === 'Escape') cancelled.current = true; }}>
          <HexColorPicker className="editor-color-wheel" color={valid ? draft : committed.current}
            onChange={setDraft} onChangeEnd={commit} />
          <label className="editor-color-hex">HEX
            <TextInput value={draft} aria-invalid={!valid || undefined} maxLength={7} spellCheck={false}
              onChange={event => setDraft(event.currentTarget.value)}
              onBlur={event => commit(event.currentTarget.value)}
              onKeyDown={event => {
                if (event.key !== 'Enter' || event.nativeEvent.isComposing) return;
                event.preventDefault();
                event.stopPropagation();
                commit(event.currentTarget.value);
                if (rgbHex.test(event.currentTarget.value)) setOpenedFor(null);
              }} />
          </label>
        </Popover.Popup>
      </Popover.Positioner>
    </Popover.Portal>
  </Popover.Root>;
}
