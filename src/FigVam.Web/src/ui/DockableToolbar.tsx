import { useLayoutEffect, useRef, useState, type ReactNode, type CSSProperties } from 'react';
import { DndContext, PointerSensor, KeyboardSensor, useSensor, useSensors, useDraggable, useDroppable,
  pointerWithin, rectIntersection, type DragEndEvent } from '@dnd-kit/core';
import { Menu } from '@base-ui/react/menu';
import { Grip, ChevronDown, Check } from 'lucide-react';
import { dockEdges, isDockEdge, defaultToolbarPlacement, parseToolbarPlacement,
  floatingOffset, floatingPlacement, type DockEdge, type ToolbarPlacement } from './toolbar-placement';

const edgeNames: Record<DockEdge, string> = { top: 'Сверху', bottom: 'Снизу', left: 'Слева', right: 'Справа' };
function DockTarget({ edge, active }: { edge: DockEdge; active: boolean }) {
  const { setNodeRef, isOver } = useDroppable({ id: edge });
  return <div ref={setNodeRef} className="toolbar-dock-target" data-edge={edge}
    data-active={active} data-over={isOver} aria-hidden="true"/>;
}

function DockableToolbar({ id, placement, offset, onPlace, children }: {
  id: string; placement: ToolbarPlacement; offset: { x: number; y: number };
  onPlace: (placement: ToolbarPlacement) => void; children: ReactNode;
}) {
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, isDragging } = useDraggable({ id });
  const position = placement.mode === 'floating' ? 'floating' : placement.edge;
  const style: CSSProperties = {
    ...(placement.mode === 'floating' ? { left: offset.x, top: offset.y } : {}),
    transform: transform ? `translate3d(${transform.x}px, ${transform.y}px, 0)` : undefined
  };
  return <div ref={setNodeRef} className="dockable-toolbar" data-placement={position} data-dragging={isDragging} style={style}>
    <div className="dockable-toolbar-handle">
      <button type="button" className="toolbar-grip" ref={setActivatorNodeRef} {...attributes} {...listeners}
        aria-label="Переместить панель инструментов" title="Перетащите панель к границе холста или в свободное место">
        <Grip size={16} aria-hidden="true"/>
      </button>
      <Menu.Root modal={false}>
        <Menu.Trigger className="toolbar-placement-trigger" aria-label="Положение панели инструментов" title="Положение панели инструментов">
          <ChevronDown size={14} aria-hidden="true"/>
        </Menu.Trigger>
        <Menu.Portal>
          <Menu.Positioner className="file-command-positioner" sideOffset={6} align="start">
            <Menu.Popup className="file-command-menu">
              {dockEdges.map(edge => <Menu.Item key={edge} onClick={() => onPlace({ mode: 'docked', edge })}>
                {position === edge && <Check size={14} aria-hidden="true"/>}{edgeNames[edge]}
              </Menu.Item>)}
              <Menu.Item onClick={() => onPlace(defaultToolbarPlacement)}>
                {position === 'floating' && <Check size={14} aria-hidden="true"/>}Плавающая
              </Menu.Item>
              <Menu.Item onClick={() => onPlace(defaultToolbarPlacement)}>Сбросить положение</Menu.Item>
            </Menu.Popup>
          </Menu.Positioner>
        </Menu.Portal>
      </Menu.Root>
    </div>
    {children}
  </div>;
}

/** A stable content host with a single independently movable toolbar.
 * Docking changes the grid tracks, never the identity of the content subtree.
 */
export function DockingSurface({ id, toolbar, children }: { id: string; toolbar: ReactNode; children: ReactNode }) {
  const key = `figvam.toolbar.${id}.v1`;
  const [placement, setPlacement] = useState<ToolbarPlacement>(() => {
    try { return parseToolbarPlacement(localStorage.getItem(key)); }
    catch { return defaultToolbarPlacement; }
  });
  const [dragging, setDragging] = useState(false);
  const surfaceRef = useRef<HTMLDivElement>(null);
  const [sizes, setSizes] = useState({ surface: { width: 0, height: 0 }, panel: { width: 0, height: 0 } });
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor));
  useLayoutEffect(() => {
    const surface = surfaceRef.current;
    const panel = surface?.querySelector<HTMLElement>(':scope > .dockable-toolbar');
    if (!surface || !panel) return;
    const measure = () => {
      const next = { surface: { width: surface.clientWidth, height: surface.clientHeight },
        panel: { width: panel.offsetWidth, height: panel.offsetHeight } };
      setSizes(current => current.surface.width === next.surface.width && current.surface.height === next.surface.height &&
        current.panel.width === next.panel.width && current.panel.height === next.panel.height ? current : next);
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(surface);
    observer.observe(panel);
    return () => observer.disconnect();
  }, []);
  const place = (next: ToolbarPlacement) => {
    setPlacement(next);
    try { localStorage.setItem(key, JSON.stringify(next)); } catch { /* Storage can be disabled. */ }
  };
  const finish = (event: DragEndEvent) => {
    setDragging(false);
    if (isDockEdge(event.over?.id)) {
      place({ mode: 'docked', edge: event.over.id });
      return;
    }
    const surface = surfaceRef.current;
    const rect = event.active.rect.current.translated;
    if (!surface || !rect) return;
    const bounds = surface.getBoundingClientRect();
    place(floatingPlacement({ x: rect.left - bounds.left, y: rect.top - bounds.top },
      { width: surface.clientWidth, height: surface.clientHeight }, { width: rect.width, height: rect.height }));
  };
  const offset = placement.mode === 'floating' ? floatingOffset(placement, sizes.surface, sizes.panel) : { x: 0, y: 0 };
  return <DndContext sensors={sensors}
    collisionDetection={args => args.pointerCoordinates ? pointerWithin(args) : rectIntersection(args)}
    onDragStart={() => setDragging(true)} onDragCancel={() => setDragging(false)} onDragEnd={finish}>
    <div ref={surfaceRef} className="toolbar-docking-surface" data-placement={placement.mode === 'floating' ? 'floating' : placement.edge}>
      <div className="toolbar-docking-content">{children}</div>
      <DockableToolbar id={id} placement={placement} offset={offset} onPlace={place}>{toolbar}</DockableToolbar>
      {dockEdges.map(edge => <DockTarget key={edge} edge={edge} active={dragging}/>)}
    </div>
  </DndContext>;
}
