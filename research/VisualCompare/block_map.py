"""Show actual accepted block vectors alongside compact grouped evidence."""
from pathlib import Path
import math, json, os, sys, subprocess
from PIL import Image,ImageDraw,ImageFont
root=Path(sys.argv[1])
p=root/'09-mixed'
a=Image.open(root/'09-mixed-actual.png').convert('RGB');r=Image.open(root/'reference.png').convert('RGB')
w,h=a.size
rawa=root/'blocks-a.rgb';rawr=root/'blocks-r.rgb'
rawa.write_bytes(a.tobytes());rawr.write_bytes(r.tobytes())
subprocess.run([os.environ.get('DOTNET','dotnet'),str(Path(__file__).parent/'VisualCompare.Experiment/bin/Release/net10.0/VisualCompare.Experiment.dll'),str(w),str(h),str(rawa),str(rawr),str(p)],check=True)
vectors=json.loads(p.with_suffix('.vectors.json').read_text())
raw=Image.blend(a,Image.new('RGB',(w,h),'white'),.68);d=ImageDraw.Draw(raw)
for v in vectors:
    b=v['bounds']; x=b['x']+b['width']//2; y=b['y']+b['height']//2
    dx=v['dx'];dy=v['dy'];end=(x+dx,y+dy)
    d.line((x,y,*end),fill='#006bdd',width=2)
    angle=math.atan2(dy,dx);length=min(6,math.hypot(dx,dy)*.65)
    d.polygon([end,(end[0]-length*math.cos(angle-.6),end[1]-length*math.sin(angle-.6)),(end[0]-length*math.cos(angle+.6),end[1]-length*math.sin(angle+.6))],fill='#006bdd')
out=Image.new('RGB',(w*2+42,h+85),'#e9edf0');d=ImageDraw.Draw(out)
font=lambda n:ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',n)
d.text((14,8),f'From {len(vectors)} verified block vectors to 2 grouped corrections',font=font(24),fill='#182e3c')
d.text((14,45),'LOCAL BLOCK VECTORS (actual pixel length)',font=font(16),fill='#182e3c')
d.text((w+28,45),'COMPACT MAP (arrows enlarged)',font=font(16),fill='#182e3c')
out.paste(raw,(14,72));out.paste(Image.open(root/'09-mixed-map.png'),(w+28,72))
out.save(root/'block-vectors.png')
rawa.unlink();rawr.unlink();p.with_suffix('.mask').unlink()
print(len(vectors),'accepted block vectors')
