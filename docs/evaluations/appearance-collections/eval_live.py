"""Run exact tool calls from a small model through the real local MCP server.
Requires the compiled FigVam server and llama-server as in path-tool-interface.
No argument repair, retries or test credentials saved with the raw results.
"""
import json, os, sys, time, urllib.request, uuid
from pathlib import Path
root=Path(__file__).parent
sys.path[:0]=[str(root.parent/'path-tool-interface'/'live'),str(root.parent/'path-tool-interface')]
# Import the unchanged Streamable HTTP client used by the earlier Path evaluation.
import importlib.util
spec=importlib.util.spec_from_file_location('path_evaluation_client',root.parent/'path-tool-interface'/'live'/'live.py')
live=importlib.util.module_from_spec(spec);spec.loader.exec_module(live)
live.BASE=os.environ.get('FIGVAM_EVAL_URL','http://127.0.0.1:5097')
live.TOKEN=os.environ['FIGVAM_EVAL_TOKEN']
api=live.api
uid=lambda:str(uuid.uuid4())
doc=uid();api('POST','/api/v1/documents',{'documentId':doc,'name':'Appearance model evaluation'})
api('PUT','/api/v1/account/mcp-access',{'enabled':True});api('PUT','/api/v1/account/mcp-access/documents',{'documentIds':[doc]})
access=api('POST','/api/v1/account/mcp-access/tokens',{'name':'Appearance evaluation'})
m=live.MCP(access['endpoint'],access['token']);tools={t['name']:t for t in m.request('tools/list',{})['tools']}
call=lambda name,args={}:m.call(name,args)[0]
page=call('create_page',{'name':'Test'})['pageId'];screen=call('create_screen',{'pageId':page,'width':600,'height':420})['screenId']
fill_id=call('create_token',{'name':'Shared paint','type':'Fill','light':{'kind':'solid','color':'#FF0000'},'dark':{'kind':'solid','color':'#00FF00'}})['tokenId']
node=call('create_node',{'parentId':screen,'kind':'Frame','properties':{'width':100,'height':100}})['nodeId']
fixtures=[
 ('solid','set_node_properties',f'Set Frame nodeId {node} to a single solid blue fill #2266AA. Replace fills; keep other properties.',lambda p:len(p['fills']['layers'])==1 and p['fills']['layers'][0]['paint']['color']['blue']==170 and p['fills']['layers'][0]['paint']['color']['red']==34),
 ('shared','set_node_properties',f'Set Frame nodeId {node} to use the existing shared Fill token {fill_id} as its only fill.',lambda p:len(p['fills']['layers'])==1 and p['fills']['layers'][0]['tokenId']==fill_id),
 ('gradient','set_node_properties',f'Set Frame nodeId {node} to one linear gradient fill, angle 90 degrees, from #000000 at position 0 to #FFFFFF at position 1.',lambda p:len(p['fills']['layers'])==1 and p['fills']['layers'][0]['paint']['kind']=='linear' and p['fills']['layers'][0]['paint']['angle']==90 and len(p['fills']['layers'][0]['paint']['stops'])==2 and p['fills']['layers'][0]['paint']['stops'][0]['position']==0 and p['fills']['layers'][0]['paint']['stops'][1]['position']==1 and p['fills']['layers'][0]['paint']['stops'][1]['color']['red']==255),
 ('effect','set_node_properties',f'Set Frame nodeId {node} to one outer shadow, x 0, y 4, blur 8, spread 0, color #00000040. Do not edit fills.',lambda p:len(p['effects']['layers'])==1 and p['effects']['layers'][0]['effect']['kind']=='shadow' and not p['effects']['layers'][0]['effect']['inner'] and p['effects']['layers'][0]['effect']['shadow']['offsetY']==4 and p['effects']['layers'][0]['effect']['shadow']['blurRadius']==8 and p['effects']['layers'][0]['effect']['shadow']['color']['alpha']==64),
]
schema=call('get_node_schema',{'kind':'Frame','properties':['fills','effects'],'detail':'full'})
for task,name,prompt,judge in fixtures:
 t=tools[name]; hint=schema['properties']['effects' if task=='effect' else 'fills']
 # Only a single actual registered tool is presented, with the exact discovered relevant property contract.
 system='You are a FigVam editor assistant. Call the exposed tool exactly once. Use compact property values. Replace only the named property. '+(hint['hint'] if os.environ.get('FIGVAM_EVAL_COMPACT')=='1' else 'Here is the live property schema: '+json.dumps(hint,separators=(',',':')))
 req={'model':'local','messages':[{'role':'system','content':system},{'role':'user','content':prompt}], 'tools':[{'type':'function','function':{'name':name,'description':t['description'],'parameters':t['inputSchema']}}], 'temperature':0,'max_tokens':500,'seed':123,'chat_template_kwargs':{'enable_thinking':False}}
 start=time.monotonic();data=json.loads(urllib.request.urlopen(urllib.request.Request('http://127.0.0.1:18088/v1/chat/completions',data=json.dumps(req).encode(),headers={'Content-Type':'application/json'}),timeout=180).read());msg=data['choices'][0]['message']
 result={'task':task,'message':msg,'usage':data.get('usage'),'seconds':round(time.monotonic()-start,2),'accepted':False,'correct':False}
 try:
  calls=msg['tool_calls'];assert len(calls)==1 and calls[0]['function']['name']==name
  args=json.loads(calls[0]['function']['arguments']);result['arguments']=args
  receipt,raw=m.call(name,args,allow_error=True);result['receipt']=receipt
  if not raw.get('isError') and receipt.get('status')=='ACCEPTED':
   result['accepted']=True;props=call('get_node',{'nodeId':node,'propertyNames':['fills','effects']})['items'][0]['properties'];result['readback']=props;result['correct']=judge(props)
 except Exception as ex: result['error']=str(ex)
 print(json.dumps(result,ensure_ascii=False),flush=True)
