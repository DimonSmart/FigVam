import json
from pathlib import Path
import eval as e
description=("Replace the full editable vector path using absolute SVG path commands, coordinates normalized 0..1, y down. "
 "M x y = first anchor; L x y = straight to next anchor; C x1 y1 x2 y2 x y = cubic (first two pairs are control points, last pair is next anchor); Z = close to first anchor. "
 "Open paths must not use Z. During an edit, keep all unrequested coordinates and commands unchanged. "
 "Examples: open mixed path M 0 0 L 0.3 0 C 0.5 0 0.7 0.8 1 0.8; closed triangle M 0 0 L 1 0 L 0.5 1 Z.")
e.forms['svg']=(description,e.obj({"path":{"type":"string","description":"M/L/C/Z path data. One contour."}},["path"]))
prompts_ru=[
 ('triangle','Создай замкнутый треугольник из прямых отрезков: (0.1,0.8), (0.5,0.1), (0.9,0.8), замкни.'),
 ('arch','Создай открытую кубическую кривую Безье от (0.1,0.8) до (0.9,0.8), управляющие точки (0.1,0.1) и (0.9,0.1) в указанном порядке.'),
 ('edit_endpoint','Передвинь только конечную опорную точку с (0.9,0.8) на (0.9,0.6). Все управляющие точки и остальную геометрию оставь без изменений, контур открытый.'),
 ('edit_handles','Опусти обе управляющие точки единственной кубической кривой: замени их координаты y с 0.1 на 0.4. Не меняй концы кривой и признак замыкания.')
]
out=Path(__file__).parent/'results-refined.jsonl'
for lang,cases in [('en',[(a,b) for a,b,_ in e.tasks]),('ru',prompts_ru)]:
 for task,query in cases:
  exp=next(t[2] for t in e.tasks if t[0]==task)
  r=e.run('svg',task,query,exp);r['language']=lang;r['description']='refined'
  with out.open('a') as f:f.write(json.dumps(r,ensure_ascii=False)+'\n')
  print(lang,task,r['valid'],r['pass'],r.get('canonical'),flush=True)
