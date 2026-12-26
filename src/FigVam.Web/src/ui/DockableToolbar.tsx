import { t as translate } from "../i18n/language";
import { useLayoutEffect, useRef, useState, type ReactNode, type CSSProperties } from 'react';
import { DndContext, PointerSensor, KeyboardSensor, useSensor, useSensors, useDraggable, useDroppable,
  pointerWithin, rectIntersection, type DragEndEvent } from '@dnd-kit/core';
import { Menu } from '@base-ui/react/menu';
import { Grip, ChevronDown, Check } from 'lucide-react';
import { dockEdges, isDockEdge, defaultToolbarPlacement, parseToolbarPlacement,
  floatingOffset, floatingPlacement, dockedPlacement, dockingGrid, type DockEdge, type ToolbarPlacement } from './toolbar-placement';

const edgeNames: Record<DockEdge, string> = { top: translate("Сверху"), bottom: translate("Снизу"), left: translate("Слева"), right: translate("Справа") };
function DockTarget({ edge, active }: { edge: DockEdge; active: boolean }) {
  const { setNodeRef, isOver } = useDroppable({ id: edge });
  return <div ref={setNodeRef} className="toolbar-dock-target" data-edge={edge}
    data-active={active} data-over={isOver} aria-hidden="true"/>;
}

function DockableToolbar({ id, label, placement, defaultPlacement, offset, gridPosition, onPlace, children }: {
  id: string; label: string; placement: ToolbarPlacement; defaultPlacement: ToolbarPlacement;
  offset: { x: number; y: number }; gridPosition: CSSProperties;
  onPlace: (placement: ToolbarPlacement) => void; children: ReactNode;
}) {
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, isDragging } = useDraggable({ id });
  const position = placement.mode === 'floating' ? 'floating' : placement.edge;
  const style: CSSProperties = {
    ...gridPosition,
    ...(placement.mode === 'floating' ? { left: offset.x, top: offset.y } : {}),
    transform: transform ? `translate3d(${transform.x}px, ${transform.y}px, 0)` : undefined
  };
  return <div ref={setNodeRef} className="dockable-toolbar" data-toolbar-id={id} role="group" aria-label={label} data-placement={position} data-dragging={isDragging} style={style}>
    <div className="dockable-toolbar-handle">
      <button type="button" className="toolbar-grip" ref={setActivatorNodeRef} {...attributes} {...listeners}
        aria-label={translate("Переместить панель инструментов")} title={translate("Перетащите панель к границе холста или в свободное место")}>
        <Grip size={16} aria-hidden="true"/>
      </button>
      <Menu.Root modal={false}>
        <Menu.Trigger className="toolbar-placement-trigger" aria-label={translate("Положение панели инструментов")} title={translate("Положение панели инструментов")}>
          <ChevronDown size={14} aria-hidden="true"/>
        </Menu.Trigger>
        <Menu.Portal>
          <Menu.Positioner className="file-command-positioner" sideOffset={6} align="start">
            <Menu.Popup className="file-command-menu">
              {dockEdges.map(edge => <Menu.Item key={edge} onClick={() => onPlace({ mode: 'docked', edge, position: placement.mode==='docked'&&placement.edge===edge ? placement.position : defaultPlacement.mode==='docked' ? defaultPlacement.position : 0 })}>
                {position === edge && <Check size={14} aria-hidden="true"/>}{edgeNames[edge]}
              </Menu.Item>)}
              <Menu.Item onClick={() => onPlace(defaultPlacement.mode === 'floating' ? defaultPlacement : { mode: 'floating', x: 0.5, y: 0 })}>
                {position === 'floating' && <Check size={14} aria-hidden="true"/>}{translate("Плавающая")}</Menu.Item>
              <Menu.Item onClick={() => onPlace(defaultPlacement)}>{translate("Сбросить положение")}</Menu.Item>
            </Menu.Popup>
          </Menu.Positioner>
        </Menu.Portal>
      </Menu.Root>
    </div>
    {children}
  </div>;
}

type ToolbarDefinition = { id: string; label: string; toolbar: ReactNode; initialPlacement?: ToolbarPlacement };
const storageKey = (id: string) => `figvam.toolbar.${id}.v1`;
function loadPlacement(tool: ToolbarDefinition): ToolbarPlacement {
  const fallback = tool.initialPlacement ?? defaultToolbarPlacement;
  try { return parseToolbarPlacement(localStorage.getItem(storageKey(tool.id)), fallback); }
  catch { return fallback; }
}
type Size = { width: number; height: number };
const sizeOf = (element: HTMLElement): Size => ({ width: element.clientWidth, height: element.clientHeight });
const zeroSize: Size = { width: 0, height: 0 };

/** Multiple independent toolbars share one DndContext and stable canvas subtree. */
export function DockingSurface({ toolbars, children }: { toolbars: readonly ToolbarDefinition[]; children: ReactNode }) {
  const [placements, setPlacements] = useState<Record<string, ToolbarPlacement>>(() =>
    Object.fromEntries(toolbars.map(tool => [tool.id, loadPlacement(tool)])));
  const [draggingId, setDraggingId] = useState<string | null>(null);
  const surfaceRef = useRef<HTMLDivElement>(null);
  const contentRef = useRef<HTMLDivElement>(null);
  const [sizes, setSizes] = useState<{ content: Size; panels: Record<string, Size> }>({ content: zeroSize, panels: {} });
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 5 } }), useSensor(KeyboardSensor));
  const tools = toolbars.map(tool => ({ ...tool, placement: placements[tool.id] ?? tool.initialPlacement ?? defaultToolbarPlacement }));
  const grid = dockingGrid(tools, sizes.content.width,
    Object.fromEntries(Object.entries(sizes.panels).map(([id, size]) => [id, size.width])),
    sizes.content.height, Object.fromEntries(Object.entries(sizes.panels).map(([id,size])=>[id,size.height])));
  const isVertical = (placement: ToolbarPlacement) =>
    placement.mode === 'docked' && (placement.edge === 'left' || placement.edge === 'right');
  const dockThickness = (vertical: boolean): number | undefined => {
    const active = tools.find(tool => tool.id === draggingId);
    const dimension = vertical ? 'width' : 'height';
    const activeThickness = active ? sizes.panels[active.id]?.[dimension] : undefined;
    if (active && isVertical(active.placement) === vertical && activeThickness)
      return activeThickness;
    // Use the thickest measured toolbar of the destination orientation when available.
    return Math.max(0, ...tools.filter(tool => isVertical(tool.placement) === vertical)
      .map(tool => sizes.panels[tool.id]?.[dimension] ?? 0)) || undefined;
  };
  const horizontalThickness = dockThickness(false), verticalThickness = dockThickness(true);
  const surfaceStyle: CSSProperties = {
    gridTemplateRows: grid.rows, gridTemplateColumns: grid.columns,
    ...(horizontalThickness ? { '--toolbar-dock-horizontal-size': `${horizontalThickness}px` } : {}),
    ...(verticalThickness ? { '--toolbar-dock-vertical-size': `${verticalThickness}px` } : {})
  };
  useLayoutEffect(() => {
    const surface = surfaceRef.current, content = contentRef.current;
    if (!surface || !content) return;
    const panels = Array.from(surface.querySelectorAll<HTMLElement>(':scope > [data-toolbar-id]'));
    const measure = () => {
      const next = { content: sizeOf(content), panels: Object.fromEntries(panels.map(panel =>
        [panel.dataset.toolbarId ?? '', { width: panel.offsetWidth, height: panel.offsetHeight }])) };
      setSizes(current => current.content.width === next.content.width && current.content.height === next.content.height &&
        Object.keys(current.panels).length === panels.length && Object.entries(next.panels).every(([id, size]) =>
          current.panels[id]?.width === size.width && current.panels[id]?.height === size.height) ? current : next);
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(content);
    panels.forEach(panel => observer.observe(panel));
    return () => observer.disconnect();
  }, []);
  const place = (id: string, next: ToolbarPlacement) => {
    setPlacements(current => ({ ...current, [id]: next }));
    try { localStorage.setItem(storageKey(id), JSON.stringify(next)); } catch { /* Storage can be disabled. */ }
  };
  const finish = (event: DragEndEvent) => {
    setDraggingId(null);
    const id = String(event.active.id);
    if (!tools.some(tool => tool.id === id)) return;
    const content = contentRef.current, rect = event.active.rect.current.translated;
    if (!content || !rect) return;
    const bounds = content.getBoundingClientRect();
    const offset={x:rect.left-bounds.left,y:rect.top-bounds.top};
    const panel={width:rect.width,height:rect.height};
    place(id,isDockEdge(event.over?.id)
      ? dockedPlacement(event.over.id,offset,sizeOf(content),panel)
      : floatingPlacement(offset,sizeOf(content),panel));
  };
  return <DndContext sensors={sensors}
    collisionDetection={args => args.pointerCoordinates ? pointerWithin(args) : rectIntersection(args)}
    onDragStart={event => setDraggingId(String(event.active.id))} onDragCancel={() => setDraggingId(null)} onDragEnd={finish}>
    <div ref={surfaceRef} className="toolbar-docking-surface" style={surfaceStyle}>
      <div ref={contentRef} className="toolbar-docking-content" style={grid.content}>{children}</div>
      {tools.map(tool => <DockableToolbar key={tool.id} id={tool.id} label={tool.label} placement={tool.placement}
        defaultPlacement={tool.initialPlacement ?? defaultToolbarPlacement}
        gridPosition={grid.positions.get(tool.id) ?? { ...grid.content, gridRowEnd: grid.content.gridRow + 1, gridColumnEnd: grid.content.gridColumn + 1 }}
        offset={tool.placement.mode === 'floating' ? floatingOffset(tool.placement, sizes.content, sizes.panels[tool.id] ?? zeroSize) : { x: 0, y: 0 }}
        onPlace={next => place(tool.id, next)}>{tool.toolbar}</DockableToolbar>)}
      {dockEdges.map(edge => <DockTarget key={edge} edge={edge} active={draggingId !== null}/>)}
    </div>
  </DndContext>;
}
