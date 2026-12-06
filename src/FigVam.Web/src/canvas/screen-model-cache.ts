import type { ScreenSourceNode } from './screen-source-nodes';

interface ModelEntry<Model> {
  model: Model;
  weight: number;
}

interface ScreenEntry<Model> {
  nodes: ScreenSourceNode[];
  models: Map<string, ModelEntry<Model>>;
  weight: number;
}

export class ScreenModelCache<Model> {
  private readonly screens = new Map<string, ScreenEntry<Model>>();
  private weight = 0;

  constructor(private readonly maxScreens = 8, private readonly maxWeight = 8 * 1024 * 1024) {}

  private touch(screen: string, entry: ScreenEntry<Model>) {
    this.screens.delete(screen);
    this.screens.set(screen, entry);
  }

  private remove(screen: string, entry: ScreenEntry<Model>) {
    this.screens.delete(screen);
    this.weight -= entry.weight;
  }

  private evict() {
    for (const [screen, entry] of this.screens) {
      if (this.screens.size <= this.maxScreens && this.weight <= this.maxWeight) break;
      this.remove(screen, entry);
    }
  }

  getNodes(screen: string) {
    const entry = this.screens.get(screen);
    if (entry) this.touch(screen, entry);
    return entry?.nodes;
  }

  setNodes(screen: string, nodes: ScreenSourceNode[]) {
    const previous = this.screens.get(screen);
    if (previous?.nodes === nodes) return;
    if (previous) this.remove(screen, previous);

    const weight = JSON.stringify(nodes).length * 2;
    if (weight > this.maxWeight) return;
    this.screens.set(screen, { nodes, models: new Map(), weight });
    this.weight += weight;
    this.evict();
  }

  getModel(screen: string, parameters: string) {
    const entry = this.screens.get(screen);
    const model = entry?.models.get(parameters);
    if (entry && model) {
      entry.models.delete(parameters);
      entry.models.set(parameters, model);
      this.touch(screen, entry);
    }
    return model?.model;
  }

  setModel(screen: string, parameters: string, nodes: readonly ScreenSourceNode[], model: Model, modelWeight: number) {
    const entry = this.screens.get(screen);
    if (!entry || entry.nodes !== nodes) return;
    const weight = modelWeight + 2 * parameters.length;
    const difference = weight - (entry.models.get(parameters)?.weight ?? 0);
    if (weight > this.maxWeight) return;

    entry.models.delete(parameters);
    entry.models.set(parameters, { model, weight });
    entry.weight += difference;
    this.weight += difference;
    for (const [key, previous] of entry.models) {
      if (entry.models.size <= 4 && entry.weight <= this.maxWeight) break;
      entry.models.delete(key);
      entry.weight -= previous.weight;
      this.weight -= previous.weight;
    }
    this.touch(screen, entry);
    this.evict();
  }

  advanceRevision(affected: ReadonlySet<string>, rebase: (model: Model) => Model) {
    for (const [screen, entry] of this.screens) {
      if (affected.has(screen.toLowerCase())) {
        this.remove(screen, entry);
      } else {
        for (const model of entry.models.values()) model.model = rebase(model.model);
      }
    }
  }

  clear() {
    this.screens.clear();
    this.weight = 0;
  }
}
