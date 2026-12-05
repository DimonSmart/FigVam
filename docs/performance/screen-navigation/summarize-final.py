import json
import math
from pathlib import Path
from statistics import median

import matplotlib

matplotlib.use('Agg')
import matplotlib.pyplot as plt


ROOT = Path(__file__).parent
FINAL = ROOT / 'final'
SHAPES = ('small', 'medium', 'large')
SCENARIOS = {'02': 'samePage', '03': 'crossPage', '05': 'repeatB'}
TIMING_METRICS = (
    'readyMs', 'screenDisplayedMs', 'canvasHitTestableMs', 'canvasInteractionVerifiedMs', 'layersReadyMs',
    'mainDataReadyMs', 'httpRequestCount', 'transferBytes', 'longTaskCount', 'rendererTaskCpuMs',
    'rendererJsHeapUsedBytes',
)
BACKEND_METRICS = ('processCpuMs', 'workingSetBytes', 'privateBytes')
ENVIRONMENT_KEYS = (
    'browser', 'playwright', 'node', 'dotnetRuntimes', 'os', 'osRelease', 'arch', 'cpu', 'logicalCPUs',
    'ramBytes', 'viewport', 'build', 'hostEnvironment', 'readPermitLimit', 'headless', 'seed', 'warmups', 'profile',
)


def load(name):
    return json.loads((ROOT / f'{name}.json').read_text(encoding='utf-8-sig'))


def stats(values):
    ordered = sorted(value for value in values if value is not None)
    n = len(ordered)
    if not n:
        return None
    return dict(n=n, min=ordered[0], mean=sum(ordered) / n, p50=median(ordered),
                p95=ordered[math.ceil(0.95 * n) - 1], p99=ordered[math.ceil(0.99 * n) - 1], max=ordered[-1])


def steps(series, role):
    return [step for sample in series['samples'] for step in sample['steps'] if step['role'] == role]


def summarize(series, role):
    measured = steps(series, role)
    prefix = f"/api/v1/documents/{series['fixture']['documentId']}"
    paths = [[request['path'].removeprefix(prefix) for request in step['requests']
              if request['path'].startswith(prefix)] for step in measured]
    layout = [sorted((r for r in step['resources'] if r['path'].startswith(prefix) and r['path'].endswith('/layout')),
                     key=lambda r: r['startMs']) for step in measured]
    nodes = [[r for r in step['resources'] if r['path'] == f'{prefix}/nodes'] for step in measured]
    return {
        'timing': {key: stats([step.get(key) for step in measured]) for key in TIMING_METRICS},
        'backendPerIteration': {key: stats([(sample.get('backend') or {}).get(key) for sample in series['samples']])
                                for key in BACKEND_METRICS},
        'requestPaths': {
            'layersChildren': stats([sum(path.startswith('/children/') for path in group) for group in paths]),
            'sourceNodes': stats([group.count('/nodes') for group in paths]),
            'screenLayout': stats([sum(path.endswith('/layout') for path in group) for group in paths]),
            'pageList': stats([group.count('/pages') for group in paths]),
            'documentMetadata': stats([sum(path in ('', '/profile', '/tokens', '/styles', '/components', '/datasets',
                                                      '/assets') for path in group) for group in paths]),
        },
        'resourceTiming': {
            'firstLayoutResponseMs': stats([requests[0]['endMs'] - requests[0]['startMs']
                                            for requests in layout if requests]),
            'lastLayoutResponseFromClickMs': stats([max(r['endMs'] for r in requests) for requests in layout if requests]),
            'lastSourceNodesResponseFromClickMs': stats([max(r['endMs'] for r in requests) for requests in nodes if requests]),
            'readyAfterLastLayoutResponseMs': stats([step['readyMs'] - max(r['endMs'] for r in requests)
                                                     for step, requests in zip(measured, layout) if requests]),
        },
    }


def find_series(run, scenario, mode, shape=None):
    return next(s for s in run['series'] if s['scenario'] == scenario and s['mode'] == mode
                and (shape is None or s['fixture']['shape']['name'] == shape))


def comparison(shape, scenario, mode, final):
    role = SCENARIOS[scenario]
    after = find_series(final, scenario, mode)
    after_targets = [step['target'] for step in steps(after, role)]
    if len(after_targets) != 30 or len(after['samples']) != 30:
        raise ValueError(f'Need 30 observations for {shape} {scenario} {mode}')
    row = dict(shape=shape, scenario=scenario, mode=mode, role=role, after=summarize(after, role),
               before=None, speedup=None)
    row['targetP95Ms'] = 300 if mode == 'cold' else 100
    row['meetsTargetP95'] = row['after']['timing']['readyMs']['p95'] <= row['targetP95Ms']
    if scenario == '05':
        row['otherSteps'] = {extra: summarize(after, extra) for extra in ('firstB', 'returnA')}
    if shape == 'small':
        baseline = load(f'baseline/small-{scenario}')
        before = find_series(baseline, scenario, mode)
        for key in ENVIRONMENT_KEYS:
            default = False if key == 'profile' else None
            if baseline['environment'].get(key, default) != final['environment'].get(key, default):
                raise ValueError(f'Cannot compare Small {scenario} {mode}: environment.{key} differs')
        if before['fixture'] != after['fixture']:
            raise ValueError(f'Cannot compare Small {scenario} {mode}: fixture differs')
        before_targets = [step['target'] for step in steps(before, role)]
        if before_targets != after_targets:
            raise ValueError(f'Cannot compare Small {scenario} {mode}: need 30 observations of matching targets')
        row['before'] = summarize(before, role)
        b, a = (row[stage]['timing']['readyMs'] for stage in ('before', 'after'))
        row['speedup'] = {key: b[key] / a[key] for key in ('p50', 'p95')}
    return row


def summarize_large_first_transitions():
    sources = (
        'layout-concurrency/large-cold',
        'final/large-first-current',
    )
    builds = []
    for source in sources:
        run = load(source)
        if run['status'] != 'complete':
            raise ValueError(f'Incomplete Large first-transition source: {source}')
        environment = run['environment']
        series_rows = []
        for scenario in ('02', '03'):
            series = find_series(run, scenario, 'cold', 'large')
            role = SCENARIOS[scenario]
            if len(series['samples']) != 30 or len(steps(series, role)) != 30:
                raise ValueError(f'Need 30 Large first-transition observations in {source} scenario {scenario}')
            metrics = summarize(series, role)
            p95 = metrics['timing']['readyMs']['p95']
            series_rows.append({
                'scenario': scenario,
                'mode': 'cold',
                'role': role,
                'fixture': series['fixture'],
                'measurements': metrics,
                'targetP95Ms': 300,
                'meetsTargetP95': p95 <= 300,
            })
        builds.append({
            'source': f'{source}.json',
            'status': run['status'],
            'environment': {
                key: environment.get(key)
                for key in ('revision', 'serverHash', 'assemblyHashes', 'frontendHashes', 'build')
            },
            'series': series_rows,
        })

    fixtures = [row['fixture'] for build in builds for row in build['series']]
    if any(fixture != fixtures[0] for fixture in fixtures[1:]):
        raise ValueError('Large first-transition sources must use the same saved fixture')

    fingerprints = [
        (build['environment']['serverHash'], build['environment']['assemblyHashes'],
         build['environment']['frontendHashes'])
        for build in builds
    ]
    if len(set(json.dumps(fingerprint, sort_keys=True) for fingerprint in fingerprints)) != len(fingerprints):
        raise ValueError('Large first-transition runs must retain distinct build fingerprints')
    return builds


def save_chart(figure, name):
    figure.savefig(FINAL / f'{name}.png', dpi=160, bbox_inches='tight')
    plt.close(figure)


def timing_chart(rows, scaling):
    figure, axes = plt.subplots(2, 2, figsize=(12, 8), layout='constrained')
    cold = [row for row in rows if row['scenario'] == '03' and row['mode'] == 'cold']
    warm = [row for row in rows if row['scenario'] == '03' and row['mode'] == 'warm']
    def p95(group):
        return [row['after']['timing']['readyMs']['p95'] for row in group]

    for ax, sizes, xlabel in zip(axes[0], ([1000, 10000, 50000], [100, 250, 500]),
                                 ('Исходные узлы документа', 'Исходные узлы на экране')):
        ax.plot(sizes, p95(cold), marker='o', label='Первый переход')
        ax.plot(sizes, p95(warm), marker='o', label='Прогретый переход')
        ax.set(xlabel=xlabel, ylabel='Готовность P95, мс', xticks=sizes, ylim=(0, None))
        if sizes[0] == 1000:
            ax.set_xscale('log')
            ax.set_xticks(sizes, [f'{size:,}'.replace(',', ' ') for size in sizes])
        ax.legend()
    small = [row for row in rows if row['shape'] == 'small']
    labels = {'02': 'Экран', '03': 'Страница', '05': 'Повтор B'}
    modes = {'cold': 'холод.', 'warm': 'прогр.'}
    ax = axes[1, 0]
    for offset, series, label in ((-0.18, 'before', 'До'), (0.18, 'after', 'После')):
        ax.bar([i + offset for i in range(len(small))],
               [row[series]['timing']['readyMs']['p95'] for row in small], width=0.36, label=label)
    ax.set(yscale='log', ylabel='Готовность P95, мс (лог. шкала)', title='Small · парные сценарии')
    ax.set_xticks(range(len(small)), [f"{labels[r['scenario']]}\n{modes[r['mode']]}" for r in small])
    ax.legend()
    ax = axes[1, 1]
    for offset, key in ((-0.18, 'p50'), (0.18, 'p95')):
        ax.bar([i + offset for i in range(len(scaling))],
               [row['transition']['timing']['readyMs'][key] for row in scaling], width=0.36, label=key.upper())
    ax.set(ylabel='Готовность, мс', xlabel='Узлы на прочих экранах', title='Прогретый переход · цель 100 узлов')
    ax.set_xticks(range(len(scaling)), [f"{row['otherNodes']:,}".replace(',', ' ') for row in scaling])
    ax.legend()
    for ax in axes.flat:
        ax.grid(axis='y', alpha=.2)
    figure.suptitle('FigVam · переключение экранов в Chromium')
    save_chart(figure, 'navigation')


def stages_chart():
    stages = [
        ('Кеш восстановления', 'baseline/small-02', 'document-state-cache/small-02-warm-reconnect', 'small', '02', 'warm', None),
        ('Модель Canvas и Layers', 'document-state-cache/small-02-warm-reconnect', 'shared-source-nodes/small-02-warm', 'small', '02', 'warm', None),
        ('Навигация Workspace', 'workspace-navigation/previous-small-03-warm', 'workspace-navigation/small-03-warm', 'small', '03', 'warm', None),
        ('Пагинация Layout', 'layout-pagination/previous-warm', 'layout-pagination/cached-warm', 'medium', '02', 'warm', None),
        ('Кеш модели экрана', 'frontend-screen-cache/before-medium-isolated', 'frontend-screen-cache/after-warm', 'medium', '05', 'warm', None),
        ('Структурный индекс', 'indexed-read-model/before', 'indexed-read-model/after', 'custom', '03', 'cold', 51),
        ('Кеш диагностики', 'diagnostics-cache/before-warm', 'diagnostics-cache/after-warm', 'large', '05', 'warm', None),
        ('Отрисовка кеша', 'warm-renderer/before', 'warm-renderer/after', 'large', '05', 'warm', None),
        ('Переиспользование DOM', 'warm-renderer/after', 'design-drawing/after', 'large', '05', 'warm', None),
    ]
    figure, ax = plt.subplots(figsize=(11, 6), layout='constrained')
    labels = []
    for idx, (name, before, after, shape, scenario, mode, pages) in enumerate(stages):
        values = []
        for filename in (before, after):
            series = next(s for s in load(filename)['series'] if s['scenario'] == scenario and s['mode'] == mode
                          and s['fixture']['shape']['name'] == shape and (pages is None or s['fixture']['shape']['pages'] == pages))
            values.append(stats([step['readyMs'] for step in steps(series, SCENARIOS[scenario])]))
        workload = shape.title() if pages is None else f'{pages} стр.'
        labels.append(f"{name} · {workload} / {scenario} · n={values[0]['n']}/{values[1]['n']}")
        ax.plot([v['p50'] for v in values], [idx, idx], color='#999999', zorder=1)
        for value, color, label in zip(values, ('#cc6677', '#117733'), ('До этапа', 'После этапа')):
            ax.scatter(value['p50'], idx, color=color, label=label if idx == 0 else None, zorder=2)
    ax.set_yticks(range(len(labels)), labels)
    ax.set(xscale='log', xlabel='Готовность P50, мс (лог. шкала)', title='Отдельные промежуточные пары')
    ax.invert_yaxis()
    ax.grid(axis='x', alpha=.2)
    ax.legend()
    save_chart(figure, 'stages')


def memory_chart(points):
    figure, axes = plt.subplots(1, 2, figsize=(11, 4), layout='constrained')
    mib = 1024 ** 2
    rounds = [p['completedIterations'] for p in points]
    axes[0].plot(rounds, [p['backend']['privateBytes'] / mib for p in points], marker='o', label='Сервер')
    axes[0].plot(rounds, [p['chromium']['privateBytes'] / mib for p in points], marker='o', label='Процессы Chromium')
    axes[0].set(ylabel='Частная память процессов, МиБ')
    axes[1].plot(rounds, [p['rendererHeap']['usedSize'] / mib for p in points], marker='o', label='JS-куча после GC')
    axes[1].plot(rounds, [p['rendererHeap']['embedderHeapUsedSize'] / mib for p in points], marker='o', label='Куча окружения CDP')
    axes[1].set(ylabel='Занятая память куч, МиБ')
    for ax in axes:
        ax.set(xlabel='Измеряемые обходы 50 экранов', xticks=rounds)
        ax.grid(alpha=.2)
        ax.legend()
    figure.suptitle('Large · одна сессия сервера и браузера')
    save_chart(figure, 'memory')


def main():
    rows = []
    for shape in SHAPES:
        for mode, scenarios in (('cold', ('02', '03')), ('warm', ('02', '03', '05'))):
            run = load(f'final/{shape}-{mode}')
            if run['status'] != 'complete':
                raise ValueError(f'Incomplete {shape} {mode} run')
            rows.extend(comparison(shape, scenario, mode, run) for scenario in scenarios)
    memory = load('final/large-memory')
    scaling_run = load('final/scaling-warm')
    if memory['status'] != 'complete' or scaling_run['status'] != 'complete':
        raise ValueError('Incomplete memory or controlled scaling run')
    memory_series = find_series(memory, '11', 'warm')
    points = memory_series['memoryCheckpoints']
    if [point['completedIterations'] for point in points] != list(range(len(memory_series['samples']) + 1)):
        raise ValueError('Missing a memory checkpoint before or after a round')
    scaling = []
    for series in scaling_run['series']:
        shape = series['fixture']['shape']
        if shape['nodesPerScreen'] != 100 or len(steps(series, 'crossPage')) != 30:
            raise ValueError('Controlled scaling needs 30 observations on a 100-node target')
        scaling.append({'otherNodes': (shape['pages'] - 1) * shape['nodesPerScreen'], 'fixture': series['fixture'],
                        'transition': summarize(series, 'crossPage')})
    report = {
        'navigation': rows,
        'controlledScaling': scaling,
        'largeMemory': points,
        'largeFirstTransitionBuilds': summarize_large_first_transitions(),
    }
    (FINAL / 'summary.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    timing_chart(rows, scaling)
    stages_chart()
    memory_chart(points)


if __name__ == '__main__':
    main()
