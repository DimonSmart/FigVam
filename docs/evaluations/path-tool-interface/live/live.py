import os,json,urllib.request,urllib.error,uuid,sys,re,time,base64
from pathlib import Path
import eval as e
BASE='http://127.0.0.1:5097'
TOKEN='path-eval-local-only-not-production-00001'
F=Path(__file__).parent
def http(method,url,payload=None,headers=None):
 h={'Content-Type':'application/json','Authorization':'Bearer '+TOKEN,**(headers or {})}
 req=urllib.request.Request(url,method=method,headers=h,data=json.dumps(payload).encode() if payload is not None else None)
 try:
  with urllib.request.urlopen(req,timeout=60) as r:
   b=r.read().decode();return r.status,dict(r.headers),b
 except urllib.error.HTTPError as ex:
  raise RuntimeError(f'{method} {url}: {ex.code} {ex.read().decode()[:1500]}') from ex
def api(method,path,data=None):
 status,head,body=http(method,BASE+path,data)
 return json.loads(body) if body else {}
class MCP:
 def __init__(self,url,token):
  self.url=url;self.token=token;self.session=None;self.i=0
  r=self.request('initialize',{'protocolVersion':'2025-03-26','capabilities':{},'clientInfo':{'name':'path-evaluation','version':'1.0'}})
  self.version=r.get('protocolVersion','2025-03-26')
  self.request('notifications/initialized',{},notification=True)
 def request(self,method,params,notification=False):
  self.i+=1
  h={'Authorization':'Bearer '+self.token,'Accept':'application/json, text/event-stream'}
  if self.session:h['Mcp-Session-Id']=self.session
  if hasattr(self,'version'):h['MCP-Protocol-Version']=self.version
  p={'jsonrpc':'2.0','method':method,'params':params}
  if not notification:p['id']=self.i
  status,heads,b=http('POST',self.url,p,h)
  self.session=next((v for k,v in heads.items() if k.lower()=='mcp-session-id'),self.session)
  if notification:return {}
  if b.strip().startswith('{'):v=json.loads(b)
  else:
   items=[json.loads(l[5:].strip()) for l in b.splitlines() if l.startswith('data:') and l[5:].strip().startswith('{')]
   v=next(x for x in items if x.get('id')==self.i)
  if 'error' in v:raise RuntimeError('RPC '+json.dumps(v['error']))
  return v['result']
 def call(self,name,args=None,allow_error=False):
  r=self.request('tools/call',{'name':name,'arguments':args or {}})
  structured=r.get('structuredContent')
  if structured is None:
   try:structured=json.loads(next(c['text'] for c in r['content'] if c['type']=='text'))
   except:structured=r
  if r.get('isError') and not allow_error:raise RuntimeError(name+': '+json.dumps(structured))
  return structured,r
def setup():
 doc=str(uuid.uuid4());api('POST','/api/v1/documents',{'documentId':doc,'name':'Path model experiment'})
 api('PUT','/api/v1/account/mcp-access',{'enabled':True})
 api('PUT','/api/v1/account/mcp-access/documents',{'documentIds':[doc]})
 a=api('POST','/api/v1/account/mcp-access/tokens',{'name':'Path evaluation'})
 url=a['endpoint'];print('Connected document',doc,'endpoint',url,flush=True)
 m=MCP(url,a['token'])
 tl=m.request('tools/list',{})['tools']; print('tool count',len(tl),flush=True)
 tools={t['name']:t for t in tl}
 for name in ['create_node','set_node_properties','get_node','get_node_schema','create_page','create_screen','render_screen','convert_shape_to_path']:
  print(name,json.dumps(tools.get(name,{}))[:2000],flush=True)
 schema,_=m.call('get_node_schema',{'kind':'Path','properties':['pathData'],'detail':'full'})
 print('path schema',json.dumps(schema)[:4000],flush=True)
 (F/'live-schemas.json').write_text(json.dumps({'tools':{k:tools[k] for k in ['create_node','set_node_properties','get_node','get_node_schema','create_page','create_screen','render_screen','convert_shape_to_path']},'pathData':schema},indent=2))
 page,_=m.call('create_page',{'name':'Evaluation'}); print('page',page,flush=True)
 screen,_=m.call('create_screen',{'pageId':page['pageId'],'width':600,'height':420,'name':'Path examples'}); print('screen',screen,flush=True)
 return m,tools,screen,schema
if __name__=='__main__':
 m,tools,screen,schema=setup()
 if '--inspect' in sys.argv:
  node,_=m.call('create_node',{'parentId':screen['screenId'],'kind':'Path','properties':{'x':20,'y':20,'width':180,'height':180,'pathData':'M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 1','borderWidth':3}})
  print('node',node,flush=True)
  got,_=m.call('get_node',{'nodeId':node['nodeId'],'propertyNames':['pathData'],'depth':0,'includeResolvedProperties':True});print('get_node',json.dumps(got)[:4000],flush=True)
