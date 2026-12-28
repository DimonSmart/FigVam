import os,json,time,urllib.request,base64,statistics
from pathlib import Path
import eval as e
from live import setup
F=Path(__file__).parent
m,tools,screen,schema=setup()
actual_hint=schema['properties']['pathData']['hint']
def typed_tool(name):
    fields = {"pathData":{"type":"string","description":actual_hint}}
    if name=="create_path":
        fields.update({"parentId":{"type":"string","format":"uuid"},"x":{"type":"number"},"y":{"type":"number"},"width":{"type":"number"},"height":{"type":"number"},"borderWidth":{"type":"number"},"borderColor":{"type":"string"}})
        desc="Create an editable Path with the full required pathData. x/y/width/height in screen units, pathData normalized local coordinates."
        req=["parentId","pathData"]
    else:
        fields.update({"nodeId":{"type":"string","format":"uuid"},"expectedRevision":{"type":"integer"}})
        desc="Replace an existing Path's entire pathData. Other properties stay unchanged. Preserve all unrequested coordinates and commands. Open paths must not use Z."
        req=["nodeId","pathData"]
    return {"name":name,"description":desc,"inputSchema":{"type":"object","properties":fields,"required":req,"additionalProperties":False}}
def dispatch(name,args):
    args=dict(args)
    if name=="create_path":
        parent=args.pop("parentId")
        return m.call("create_node",{"parentId":parent,"kind":"Path","properties":args},allow_error=True)
    node=args.pop("nodeId");rev=args.pop("expectedRevision",None)
    return m.call("set_node_properties",{"nodeId":node,"expectedRevision":rev,"properties":args},allow_error=True)
sid=screen['screenId']
tasks=e.tasks
results=[]
def ask_model(name,prompt):
 t=tools[name]
 req={"model":"local","messages":[{"role":"system","content":"You are a FigVam drawing assistant. Call the exposed tool exactly once with the parameters needed for the request. Do not output prose before the call. Keep unrequested coordinates unchanged."},{"role":"user","content":prompt}],"tools":[{"type":"function","function":{"name":t['name'],"description":t['description'],"parameters":t['inputSchema']}}],"temperature":0,"max_tokens":500,"seed":123,"chat_template_kwargs":{"enable_thinking":False}}
 start=time.monotonic()
 data=json.loads(urllib.request.urlopen(urllib.request.Request('http://127.0.0.1:18088/v1/chat/completions',data=json.dumps(req).encode(),headers={'Content-Type':'application/json'}),timeout=180).read())
 return data['choices'][0]['message'],data.get('usage'),round(time.monotonic()-start,2)
def get_path(nid):
 r,_=m.call('get_node',{'nodeId':nid,'depth':0,'propertyNames':['pathData','x','y','width','height'],'includeResolvedProperties':True})
 return r['revision'],r['items'][0]['properties']
for i,(task,prompt,expected) in enumerate(tasks[:6]):
 name='set_path' if task.startswith('edit_') else 'create_path'
 x=20+(i%3)*190;y=20+(i//3)*190
 if name=='set_path':
  old=e.tasks[2 if task=='edit_close' else 1][2]
  c,_=m.call('create_node',{'parentId':sid,'kind':'Path','name':'Edit fixture '+task,'properties':{'x':x,'y':y,'width':160,'height':160,'borderWidth':3,'borderColor':'#2563eb','pathData':e.toform('svg',old)['path']}})
  nid=c['nodeId']
  rev,props=get_path(nid)
  prompt=f"Update Path nodeId {nid} with top-level expectedRevision {rev}. Current pathData from get_node is {props['pathData']}. Only replace pathData; keep other properties. "+prompt
 else:
  prompt=f"Create a Path in parentId {sid}, with screen placement x={x}, y={y}, width=160, height=160. Use borderWidth=3 and borderColor=#2563eb. Supply pathData in normalized local coordinates. "+prompt
 msg,usage,elapsed=ask_model(name,prompt)
 r={'task':task,'expected':expected,'tool':name,'message':msg,'usage':usage,'seconds':elapsed,'accepted':False,'correct':False}
 try:
  calls=msg['tool_calls']
  if len(calls)!=1 or calls[0]['function']['name']!=name:raise ValueError('wrong call')
  args=json.loads(calls[0]['function']['arguments']);r['arguments']=args
  out,raw=m.call(name,args,allow_error=True);r['receipt']=out
  if raw.get('isError') or out.get('status')!='ACCEPTED':raise ValueError(f"server rejected: {out.get('code')} {out.get('message')}")
  r['accepted']=True
  rev,props=get_path(out['nodeId'] if name=='create_path' else nid);r['readback']=props;r['revision']=rev
  rendered=e.parse('svg',{'path':props['pathData']});r['canonical']=rendered;r['correct']=e.exact(rendered,expected)
  r['placement_correct']=all((props.get(k,{}).get('value') if isinstance(props.get(k),dict) else props.get(k))==v for k,v in {'x':x,'y':y,'width':160,'height':160}.items())
 except Exception as ex:r['error']=str(ex)
 results.append(r)
 with (F/'live-results-published.jsonl').open('a') as f:f.write(json.dumps(r,ensure_ascii=False)+'\n')
 print(task,'accepted',r['accepted'],'correct',r['correct'],'placement',r.get('placement_correct'),'sec',elapsed,'geometry',r.get('canonical'),'error',r.get('error'),flush=True)
# Actual server conversion and read-back, deterministic API smoke, not counted as model trial.
try:
 ellipse,_=m.call('create_node',{'parentId':sid,'kind':'Ellipse','name':'Conversion test','properties':{'x':430,'y':20,'width':100,'height':100}})
 cv,_=m.call('convert_shape_to_path',{'nodeId':ellipse['nodeId'],'expectedRevision':ellipse['revision']})
 rev,props=get_path(ellipse['nodeId']); converted=e.parse('svg',{'path':props['pathData']})
 print('conversion',cv.get('status'),len([i for i in converted if i[0]=='C']),converted,flush=True)
 (F/'live-conversion-published.json').write_text(json.dumps({'receipt':cv,'properties':props,'canonical':converted},indent=2))
except Exception as ex:print('conversion fail',ex,flush=True)
try:
 rs,raw=m.call('render_screen',{'screenId':sid})
 for b in raw.get('content',[]):
  if b.get('type')=='image' and b.get('mimeType')=='image/png':
   (F/'live-render-published.png').write_bytes(base64.b64decode(b['data']))
 print('render',json.dumps(rs)[:1000],(F/'live-render-published.png').exists(),flush=True)
except Exception as ex:print('render fail',ex,flush=True)
print('SUMMARY',sum(r['accepted'] for r in results),'accepted',sum(r['correct'] for r in results),'exact',len(results),'total',flush=True)
