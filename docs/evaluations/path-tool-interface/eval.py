import os,json,time,re,urllib.request,sys,math,statistics
from pathlib import Path
F=Path(__file__).parent
P=lambda x,y:dict(x=x,y=y)
num={"type":"number"}
xy={"type":"object","properties":{"x":num,"y":num},"required":["x","y"],"additionalProperties":False}
def obj(p,r):return {"type":"object","properties":p,"required":r,"additionalProperties":False}
forms={
"svg":("Replace the entire path. An absolute SVG path string: M x y moves to the start, L x y draws a straight line, C x1 y1 x2 y2 x y draws a cubic Bezier, Z closes. Exactly one continuous contour; no other commands. Coordinates normalized 0..1, y down.",obj({"path":{"type":"string","description":"M/L/C/Z path data, e.g. M 0 0 L 1 0 C 1 .3 .7 1 0 1 Z"}},["path"])),
"segments":("Replace the entire path as a sequence of segments. M begins at x,y; L draws a straight line to x,y; C draws a cubic to x,y with control points x1,y1,x2,y2; Z closes. Exactly one continuous contour. Coordinates normalized 0..1, y down.",obj({"segments":{"type":"array","items":obj({"op":{"type":"string","enum":["M","L","C","Z"]},"x":num,"y":num,"x1":num,"y1":num,"x2":num,"y2":num},["op"])}},["segments"])),
"anchors":("Replace the entire path as ordered anchors. Each anchor has x,y and optional incoming/outgoing absolute control positions. Adjacent anchors are joined by a straight segment if both controls are absent; otherwise cubic Bezier from previous outgoing (or previous anchor) to next incoming (or next anchor). closed joins last to first. Coordinates normalized 0..1, y down.",obj({"closed":{"type":"boolean"},"points":{"type":"array","items":obj({"x":num,"y":num,"incoming":xy,"outgoing":xy},["x","y"])}},["closed","points"]))
}
tasks=[
("triangle","Create a closed triangle with straight sides. Start at (0.1,0.8), then (0.5,0.1), then (0.9,0.8), close.",[["M",.1,.8],["L",.5,.1],["L",.9,.8],["Z"]]),
("arch","Create an open cubic Bezier from (0.1,0.8) to (0.9,0.8), with control points (0.1,0.1) and (0.9,0.1), in that order.",[["M",.1,.8],["C",.1,.1,.9,.1,.9,.8]]),
("mixed","Make an open contour: start (0,0.8), straight to (0.2,0.8), then cubic to (0.8,0.2) with controls (0.3,0.8) and (0.5,0.2), then straight to (1,0.2).",[["M",0,.8],["L",.2,.8],["C",.3,.8,.5,.2,.8,.2],["L",1,.2]]),
("edit_endpoint","Move only the final anchor from (0.9,0.8) to (0.9,0.6); keep all control point coordinates and the rest of the open contour unchanged.",[["M",.1,.8],["C",.1,.1,.9,.1,.9,.6]]),
("edit_handles","Make both control points of the single cubic curve lower: change their y coordinates from 0.1 to 0.4. Keep endpoints and open/closed state unchanged.",[["M",.1,.8],["C",.1,.4,.9,.4,.9,.8]]),
("edit_close","Close the existing path with a straight last-to-first segment. Keep all existing anchors and controls unchanged.",[["M",0,.8],["L",.2,.8],["C",.3,.8,.5,.2,.8,.2],["L",1,.2],["Z"]]),
("natural_arch","Draw an open upside-down U-shaped arch, starting at bottom left and ending at bottom right, using one cubic Bezier. Keep within a normalized square.",None),
("natural_arrow","Draw a closed filled right-pointing arrow silhouette made only of straight segments, with a shaft and triangular arrow head; keep inside the normalized square.",None),
]
def toform(f,commands):
 if f=="svg":return {"path":" ".join(" ".join(str(x) for x in c) for c in commands)}
 if f=="segments":
  return {"segments":[dict(zip(["op"]+({"M":["x","y"],"L":["x","y"],"C":["x1","y1","x2","y2","x","y"],"Z":[]}[c[0]]),c)) for c in commands]}
 pts=[]
 for c in commands:
  if c[0] in ("M","L"):pts.append(P(*c[1:]))
  elif c[0]=="C":
   pts[-1]["outgoing"]=P(*c[1:3])
   pts.append({**P(*c[5:7]),"incoming":P(*c[3:5])})
 return {"closed":commands[-1][0]=="Z","points":pts}
def parse(f,args):
 if f=="svg":
  raw=args["path"]; items=re.findall(r"[MLCZ]|[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?",raw)
  if re.sub(r"[MLCZ]|[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?|[\s,]","",raw): raise ValueError("unexpected path syntax")
  q=[];i=0
  while i<len(items):
   name=items[i];n={"M":2,"L":2,"C":6,"Z":0}[name]
   a=items[i+1:i+1+n]
   if len(a)!=n:raise ValueError("wrong arity")
   q.append([name,*map(float,a)]);i+=n+1
 elif f=="segments":
  q=[[s["op"],*[s[k] for k in {"M":["x","y"],"L":["x","y"],"C":["x1","y1","x2","y2","x","y"],"Z":[]}[s["op"]]]] for s in args["segments"]]
 elif f=="anchors":
  p=args["points"]; q=[["M",p[0]["x"],p[0]["y"]]]
  def seg(a,b):
   if "outgoing" not in a and "incoming" not in b:return ["L",b["x"],b["y"]]
   u=a.get("outgoing",a);v=b.get("incoming",b)
   return ["C",u["x"],u["y"],v["x"],v["y"],b["x"],b["y"]]
  q += [seg(a,b) for a,b in zip(p,p[1:])]
  if args["closed"]:
   c=seg(p[-1],p[0])
   if c[0]=="C":q.append(c)
   q.append(["Z"])
 else:raise ValueError(f)
 if not q or len(q)<2 or q[0][0]!="M" or any(c[0]=="M" for c in q[1:]) or any(c[0]=="Z" for c in q[:-1]):raise ValueError("invalid subpath")
 if q[-1][0]=="Z" and q[-2][0]=="L" and q[-2][1:]==q[0][1:]:q.pop(-2)
 for c in q:
  if any(not isinstance(n,(int,float)) or not math.isfinite(n) for n in c[1:]):raise ValueError("bad number")
 return q
def exact(q,e):
 return len(q)==len(e) and all(a[0]==b[0] and len(a)==len(b) and all(abs(x-y)<1e-6 for x,y in zip(a[1:],b[1:])) for a,b in zip(q,e))
def semantic(task,q):
 if task=="natural_arch":
  if len(q)!=2 or q[1][0]!="C":return False
  a,b=q[0][1:],q[1][1:];return a[0]<.35 and b[4]>.65 and a[1]>.6 and b[5]>.6 and b[1]<a[1]-.3 and b[3]<b[5]-.3 and all(0<=x<=1 for x in a+b)
 if task=="natural_arrow":
  if q[-1][0]!="Z" or len(q)<7 or any(c[0]!="L" for c in q[1:-1]):return False
  pts=[c[1:] for c in q[:-1]]
  # rightmost point near vertical middle, left shaft lower height than arrowhead
  xmin=min(p[0] for p in pts); xmax=max(p[0] for p in pts); ys=[p[1] for p in pts if p[0]==xmin]; yall=[p[1] for p in pts]
  tip=[p for p in pts if p[0]==xmax]
  return len(tip)==1 and len(ys)>=2 and xmax-xmin>.45 and abs(tip[0][1]-(min(yall)+max(yall))/2)<.15 and max(ys)-min(ys)<(max(yall)-min(yall))*.8 and all(0<=n<=1 for p in pts for n in p)
 raise ValueError(task)
def run(form,task,prompt,expected):
 desc,schema=forms[form]
 msgs=[{"role":"system","content":"You are a vector drawing assistant. Use the set_path tool exactly once to fulfill the requested geometry. Do not output prose before the call."}]
 if task.startswith("edit_"):
  prior=tasks[2 if task=="edit_close" else 1][2]
  prompt="Current path data (same format as tool): "+json.dumps(toform(form,prior),separators=(",",":"))+"\n"+prompt
 msgs.append({"role":"user","content":prompt})
 req={"model":"local","messages":msgs,"tools":[{"type":"function","function":{"name":"set_path","description":desc,"parameters":schema}}],"temperature":0,"max_tokens":500,"seed":123,"chat_template_kwargs":{"enable_thinking":False}}
 start=time.monotonic()
 data=json.loads(urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:18088/v1/chat/completions",data=json.dumps(req).encode(),headers={"Content-Type":"application/json"}),timeout=180).read())
 elapsed=round(time.monotonic()-start,2)
 msg=data["choices"][0]["message"]; r={"form":form,"task":task,"seconds":elapsed,"usage":data.get("usage"),"message":msg,"valid":False,"pass":False}
 try:
  calls=msg["tool_calls"]
  if len(calls)!=1 or calls[0]["function"]["name"]!="set_path":raise ValueError("wrong tool")
  a=json.loads(calls[0]["function"]["arguments"]);q=parse(form,a)
  r.update(valid=True,canonical=q,**{"pass":exact(q,expected) if expected is not None else semantic(task,q)})
 except(Exception) as e:r["error"]=str(e)
 return r
if __name__=="__main__":
 selections=sys.argv[1:] or list(forms)
 out=F/"results.jsonl"
 done={(j["form"],j["task"]) for j in map(json.loads,out.read_text().splitlines())} if out.exists() else set()
 for name,query,exp in tasks:
  for form in selections:
   if (form,name) in done:continue
   try:r=run(form,name,query,exp)
   except Exception as e:
    print("REQUEST FAILED",form,name,str(e),flush=True);raise
   with out.open("a") as f:f.write(json.dumps(r)+"\n")
   print(form,name,"VALID",r["valid"],"PASS",r["pass"],"sec",r["seconds"],"arg",str(r.get("canonical",r.get("error")))[:500],flush=True)
 for form in selections:
  rs=[j for j in map(json.loads,out.read_text().splitlines()) if j["form"]==form]
  print(form,"valid",sum(r["valid"] for r in rs),"/",len(rs),"pass",sum(r["pass"] for r in rs),"/",len(rs),"avg generated tokens",round(statistics.mean(r["usage"]["completion_tokens"] for r in rs),1),"avg sec",round(statistics.mean(r["seconds"] for r in rs),1),flush=True)
