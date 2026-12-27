"""Adversarial fixtures: repetition, tiny control, changed width + movement."""
from pathlib import Path
import json, os, subprocess, sys
from PIL import Image, ImageDraw, ImageFont
root=Path(sys.argv[1]);root.mkdir(exist_ok=True,parents=True)
dll=Path(__file__).parent/'VisualCompare.Experiment/bin/Release/net10.0/VisualCompare.Experiment.dll'
dotnet=os.environ.get('DOTNET','dotnet')
W,H=400,240
font=ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',16)
def repeated(dx=0):
    im=Image.new('RGB',(W,H),'white');d=ImageDraw.Draw(im)
    for row in range(5):
        for col in range(6):
            x=25+col*58+(dx if row==2 and col==2 else 0);y=25+row*40
            d.rounded_rectangle((x,y,x+29,y+24),4,outline='#293a4a',width=2)
            d.text((x+5,y+2),'OK',font=font,fill='#293a4a')
    return im
def tiny(dx=0):
    im=Image.new('RGB',(W,H),'white');d=ImageDraw.Draw(im)
    d.rectangle((95+dx,95,101+dx,101),fill='#335599')
    return im
def resized(dx=0,extra=0):
    im=Image.new('RGB',(W,H),'white');d=ImageDraw.Draw(im)
    x=80+dx
    d.rounded_rectangle((x,100,x+130+extra,141),6,fill='#286c8d')
    d.text((x+12,111),'Create project',font=font,fill='white')
    return im
cases={'repeated':(repeated(9),repeated()),'tiny':(tiny(4),tiny()),'resize-and-shift':(resized(12,40),resized())}
results={}
for name,(actual,reference) in cases.items():
    a=root/'stress-a.rgb';b=root/'stress-b.rgb';p=root/name
    a.write_bytes(actual.tobytes());b.write_bytes(reference.tobytes())
    subprocess.run([dotnet,str(dll),str(W),str(H),str(a),str(b),str(p)],check=True)
    s=json.loads(p.with_suffix('.json').read_text());results[name]=s
    print(name, [(m['dx'],m['dy']) for m in s['motions']])
    a.unlink();b.unlink();p.with_suffix('.mask').unlink()
(root/'stress.json').write_text(json.dumps(results,indent=2))
