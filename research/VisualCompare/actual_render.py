"""Use unmodified FigVam renderer PNG as target; perturb a copy, not the document."""
from pathlib import Path
import math, os, sys, json, subprocess
from PIL import Image,ImageDraw,ImageFont
import numpy as np
root=Path(sys.argv[1])
reference=Image.open(root/'field-reference.png').convert('RGB')
actual=reference.copy()
def shift(rect,dx,dy):
    # Crop includes a margin around the object. These two fixture locations
    # are on a flat background in the real renderer PNG.
    x,y,r,b=rect; patch=reference.crop(rect)
    actual.paste(reference.getpixel((x,y)),rect)
    actual.paste(patch,(x+dx,y+dy))
shift((15,55,230,83),0,8)
shift((173,743,375,811),-20,0)
w,h=reference.size
actual.save(root/'field-actual.png')
a=root/'field-a.rgb';b=root/'field-b.rgb'
a.write_bytes(actual.tobytes());b.write_bytes(reference.tobytes())
prefix=root/'field'
subprocess.run([os.environ.get('DOTNET','dotnet'),str(Path(__file__).parent/'VisualCompare.Experiment/bin/Release/net10.0/VisualCompare.Experiment.dll'),str(w),str(h),str(a),str(b),str(prefix)],check=True)
s=json.loads(prefix.with_suffix('.json').read_text())
raw=np.frombuffer(prefix.with_suffix('.mask').read_bytes(),dtype=np.uint8).reshape(h,w)
pixels=np.asarray(actual).astype(float)*.42+255*.58
for val,color in [(1,[235,80,40]),(2,[32,131,231])]:pixels[raw==val]=.28*pixels[raw==val]+.72*np.array(color)
map_image=Image.fromarray(pixels.astype('uint8'));d=ImageDraw.Draw(map_image)
font=lambda n:ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',n)
for m in s['motions']:
    r=m['bounds']; x,y,ww,hh=[r[k] for k in ('x','y','width','height')]
    dx,dy=m['dx'],m['dy']; d.rectangle((x,y,x+ww-1,y+hh-1),outline='#006bdd',width=2)
    cx=x+ww//2;cy=y+hh//2;end=(cx+dx,cy+dy);d.line((cx,cy,*end),fill='#006bdd',width=3)
    angle=math.atan2(dy,dx);d.polygon([end,(end[0]-7*math.cos(angle-.6),end[1]-7*math.sin(angle-.6)),(end[0]-7*math.cos(angle+.6),end[1]-7*math.sin(angle+.6))],fill='#006bdd')
    ly=max(0,y-23);lx=min(max(x,0),w-122);d.rectangle((lx,ly,lx+120,ly+21),fill='#0060be');d.text((lx+5,ly+2),f'{dx:+}, {dy:+} px',font=font(14),fill='white')
map_image.save(root/'field-map.png')
sheet=Image.new('RGB',(3*w+56,h+102),'#e9edf0');d=ImageDraw.Draw(sheet)
d.text((14,8),'FigVam renderer: controlled raster shift',font=font(21),fill='#182e3c')
for i,(label,img) in enumerate([('ACTUAL',actual),('REFERENCE',reference),('MOTION + RESIDUAL',map_image)]):
    x=14+i*(w+14); d.text((x,39),label,font=font(16),fill='#182e3c');sheet.paste(img,(x,64))
d.text((14,h+74),f"{s['changedPixels']} changed; {s['motionExplainedPixels']} motion-supported; {s['residualPixels']} residual (orange)",font=font(15),fill='#182e3c')
sheet.save(root/'field-comparison.png')
a.unlink();b.unlink();prefix.with_suffix('.mask').unlink()
print(s['motions'])
