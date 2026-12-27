"""Blind paired evaluation: no case names or planted edits in prompts."""
from pathlib import Path
import base64, json, os, sys, urllib.request, time
root=Path(sys.argv[1])
url=os.environ.get('VLM_URL','http://127.0.0.1:8890/v1/chat/completions')
prompt=("These are screenshots of a UI. Actual is the image to fix, reference is the target. "
        "Identify reliable local translations as element position and correction direction in pixels if possible. "
        "Do not invent a translation when the difference could be size, font, color, or too far away. "
        "If there is no difference say SAME. Report remaining differences separately. Be brief.")
cases=['01-identical','03-title-7px','04-button-24px','05-badge-90px','07-font','09-mixed']
with (root/'vlm-results.jsonl').open('w') as f:
    for case in cases:
        for mode in ('pixels','motion','structured'):
            content=[{'type':'text','text':prompt}]
            if mode=='structured':
                s=json.loads((root/(case+'.json')).read_text())
                # This is the compact data the actual DLL gives the agent.
                content.append({'type':'text','text':'Structured comparison (coordinates belong to actual screenshot; dx/dy are correction in pixels). '+json.dumps({k:s[k] for k in ('changedPixels','residualPixels','motions','residuals')},separators=(',',':'))})
            else:
                p=root/f'{case}-{mode}-vlm.png'
                content.append({'type':'image_url','image_url':{'url':'data:image/png;base64,'+base64.b64encode(p.read_bytes()).decode()}})
                content.append({'type':'text','text':'Blue labels on a motion map, if present, give (dx,dy) correction. Orange means unexplained difference. Negative dy is up; negative dx is left.'})
            req={'model':'local','messages':[{'role':'user','content':content}],'temperature':0,'seed':42,'max_tokens':120,'stream':False}
            t=time.monotonic()
            try:
                r=json.load(urllib.request.urlopen(urllib.request.Request(url,json.dumps(req).encode(),{'Content-Type':'application/json'}),timeout=180))
                result={'case':case,'mode':mode,'answer':r['choices'][0]['message']['content'],'usage':r.get('usage'),'seconds':round(time.monotonic()-t,2)}
            except Exception as e:result={'case':case,'mode':mode,'error':str(e)}
            print(json.dumps(result,ensure_ascii=False),flush=True);f.write(json.dumps(result,ensure_ascii=False)+'\n');f.flush()
