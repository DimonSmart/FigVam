"""Focused compact-output control. Use evidence from DLL, not planted edits."""
from pathlib import Path
import json, os, sys, urllib.request, time
root=Path(sys.argv[1])
url=os.environ.get('VLM_URL','http://127.0.0.1:8890/v1/chat/completions')
prompt=("Report the proposed corrections to actual UI based only on the comparison data below. "
        "List every correction as (x,y) and direction plus pixels. If none, say NO MOTION. "
        "If changed pixels are zero, say SAME instead. "
        "If separate unresolved regions exist, say recheck them; never invent their cause. "
        "Residual near a confirmed motion may be caused by that same movement. "
        "At most three short bullet points.")
def overlaps(a,b):
    return (a['x']<b['x']+b['width'] and a['x']+a['width']>b['x'] and 
            a['y']<b['y']+b['height'] and a['y']+a['height']>b['y'])
cases=['01-identical','03-title-7px','04-button-24px','05-badge-90px','07-font','09-mixed']
with (root/'qwen-compact.jsonl').open('w') as f:
    for case in cases:
        s=json.loads((root/(case+'.json')).read_text())
        lines=[f"Changed pixels: {s['changedPixels']}."]
        near=[]
        for m in s['motions']:
            b=m['bounds'];dx,dy=m['dx'],m['dy']
            direction=', '.join(([f"{abs(dx)} px {'left' if dx<0 else 'right'}"] if dx else [])+([f"{abs(dy)} px {'up' if dy<0 else 'down'}"] if dy else []))
            lines.append(f"Confirmed local translation at actual ({b['x']},{b['y']}): {direction}.")
            # Evidence region enlarged to include both positions and block-edge uncertainty.
            near.append({'x':min(b['x'],b['x']+dx)-12,'y':min(b['y'],b['y']+dy)-12,
                         'width':b['width']+abs(dx)+24,'height':b['height']+abs(dy)+24})
        if not s['motions']:lines.append("No reliable local translations.")
        for r in s['residuals'][:4]:
            b=r['bounds'];related=any(overlaps(a,b) for a in near)
            if not related:lines.append(f"Separate unresolved region ({b['x']},{b['y']},{b['width']},{b['height']}).")
        if s['residualPixels'] and s['motions']:lines.append("Some difference pixels may remain around translated content; render again after correction.")
        req={'model':'local','messages':[{'role':'user','content':prompt+'\n'+'\n'.join(lines)}],
             'temperature':0,'seed':42,'max_tokens':96,'stream':False}
        t=time.monotonic()
        r=json.load(urllib.request.urlopen(urllib.request.Request(url,json.dumps(req).encode(),{'Content-Type':'application/json'}),timeout=120))
        result={'case':case,'input':lines,'answer':r['choices'][0]['message']['content'],'usage':r['usage'],'seconds':round(time.monotonic()-t,2)}
        print(json.dumps(result),flush=True);f.write(json.dumps(result)+'\n');f.flush()
