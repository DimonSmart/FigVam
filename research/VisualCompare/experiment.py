"""Generate controlled screenshots, run the actual managed DLL, and render its masks/regions."""
from pathlib import Path
import math, json, os, subprocess, sys
from PIL import Image, ImageDraw, ImageFont
import numpy as np

HERE = Path(__file__).parent
OUT = Path(sys.argv[1]) if len(sys.argv)>1 else HERE/'results'
OUT.mkdir(parents=True, exist_ok=True)
DOTNET = os.environ.get('DOTNET','dotnet')
DLL=HERE/'VisualCompare.Experiment/bin/Release/net10.0/VisualCompare.Experiment.dll'
W,H=720,480
FONT='/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf'
BOLD='/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf'
SERIF='/usr/share/fonts/truetype/dejavu/DejaVuSerif.ttf'
def font(size,bold=False,path=None):
    return ImageFont.truetype(path or (BOLD if bold else FONT),size)
def text(draw,pos,s,size=16,fill='#172c3c',bold=False,path=None):
    draw.text(pos,s,font=font(size,bold,path),fill=fill,anchor='lt')
def screen(title=(0,0), button=(0,0), width=0, typeface=False, badge=(0,0), recolor=False):
    im=Image.new('RGB',(W,H),'#f2f5f8');d=ImageDraw.Draw(im)
    d.rectangle((0,0,719,56),fill='#142b3c')
    text(d,(24,18),'WORKSPACE',20,'white',True)
    text(d,(576,20),'D. Morgan',16,'#d7e5ef')
    d.rectangle((0,57,168,479),fill='#e8eef3')
    for i,label in enumerate(['Overview','Documents','Activity','Settings']):
        y=87+49*i
        if i==0:d.rounded_rectangle((12,y-8,157,y+27),6,fill='#cbdce8')
        text(d,(25,y),label,15,bold=i==0)
    d.rounded_rectangle((184,72,703,455),10,fill='white',outline='#d5dee6')
    text(d,(207+title[0],95+title[1]),'Project overview',25,bold=True)
    text(d,(207,144),'Recent changes in your workspace',15,'#657787',path=SERIF if typeface else FONT)
    d.line((207,179,677,179),fill='#dae3e9',width=1)
    text(d,(207,204),'Documents',16,bold=True)
    for i,(name,detail) in enumerate([('Mobile application','Updated today'),('Design system','Updated yesterday'),('Release notes','Updated 4 days ago')]):
        y=242+i*48
        d.rounded_rectangle((207,y-5,234,y+23),5,fill='#dceaf2')
        d.rectangle((216,y+1,225,y+15),outline='#42667a',width=2)
        text(d,(246,y),name,14)
        text(d,(486,y),detail,12,'#657787')
    x=207+button[0];y=399+button[1]
    d.rounded_rectangle((x,y,x+151+width,y+34),6,fill='#a04570' if recolor else '#286c8d')
    text(d,(x+13,y+8),'Create project',15,'white',True)
    x=556+badge[0];y=394+badge[1]
    d.rounded_rectangle((x,y,x+100,y+36),18,fill='#e2f1e7')
    d.ellipse((x+10,y+11,x+23,y+24),fill='#47986a')
    text(d,(x+30,y+10),'Online',14,'#28754b',True)
    return im

def arrow(d,x,y,dx,dy):
    # Enlarge only the arrow glyph for readability, never the numerical correction.
    scale=max(1,28/math.hypot(dx,dy)); dx*=scale;dy*=scale
    end=(x+dx,y+dy)
    d.line((x,y,*end),fill='#006bdd',width=3)
    angle=math.atan2(dy,dx)
    head=min(9,max(3,math.hypot(dx,dy)*.7))
    d.polygon([end,(end[0]-head*math.cos(angle-.55),end[1]-head*math.sin(angle-.55)),(end[0]-head*math.cos(angle+.55),end[1]-head*math.sin(angle+.55))],fill='#006bdd')

def annotate(actual,summary,mask):
    a=np.asarray(actual).astype(float); raw=mask.reshape(H,W)
    # Muted image for context; orange = residual, cyan = supported motion.
    a=.42*a+.58*255
    for value,color in [(1,[235,80,40]),(2,[32,131,231])]:
        a[raw==value]=.28*a[raw==value]+.72*np.array(color)
    im=Image.fromarray(a.astype('uint8'))
    d=ImageDraw.Draw(im)
    for region in summary['motions']:
        b=region['bounds']; x,y,w,h=[b[k] for k in ['x','y','width','height']]
        dx,dy=region['dx'],region['dy']
        d.rectangle((x,y,x+w-1,y+h-1),outline='#006bdd',width=2)
        cx=min(W-35,x+w+12) if abs(dy)>=abs(dx) else x+w//2;cy=y+h//2 if abs(dy)>=abs(dx) else min(H-16,y+h+12)
        arrow(d,cx,cy,dx,dy)
        lab=' '.join(([f'{abs(dx)} {"LEFT" if dx<0 else "RIGHT"}'] if dx else [])+([f'{abs(dy)} {"UP" if dy<0 else "DOWN"}'] if dy else []))+' px'
        ly=max(0,y-23);lx=min(max(x,0),W-155)
        d.rounded_rectangle((lx,ly,lx+151,ly+21),4,fill='#0060be')
        text(d,(lx+6,ly+3),lab,14,'white',True)
    return im

def sheet(name,actual,reference,summary,mask):
    im=Image.new('RGB',(1120,830),'#e9edf0');d=ImageDraw.Draw(im)
    text(d,(22,16),name,24,bold=True)
    text(d,(22,54),'ACTUAL (edit this)',16,bold=True)
    text(d,(572,54),'REFERENCE (target)',16,bold=True)
    dims=(526,351)
    im.paste(actual.resize(dims), (22,80));im.paste(reference.resize(dims),(572,80))
    text(d,(22,453),'MOTION + RESIDUAL',16,bold=True)
    im.paste(annotate(actual,summary,mask).resize(dims),(22,480))
    d.rounded_rectangle((572,480,1098,811),10,fill='white')
    d.rectangle((594,500,611,517),fill='#006bdd');text(d,(622,499),'Blue: supported translation (arrows enlarged)',15)
    d.rectangle((594,529,611,546),fill='#eb5028');text(d,(622,528),'Orange: unresolved pixel difference',15)
    y=570
    for s in [f"Changed: {summary['changedPixels']:,} pixels",f"Motion support: {summary['motionExplainedPixels']:,}",f"Residual: {summary['residualPixels']:,}"]:
        text(d,(594,y),s,17,bold=True);y+=25
    y+=12
    for r in summary['motions'][:4]:
        b=r['bounds'];text(d,(594,y),f"At ({b['x']}, {b['y']}): move {r['dx']:+}, {r['dy']:+} px",14,'#005bbb',True);y+=23
    if not summary['motions']:text(d,(594,y),'No reliable translation found.',15,'#586b79')
    return im.crop((0,0,1120,830))

cases={
 '01-identical': ('Identical',{}),
 '02-title-1px': ('Title shifted down 1 px',{'title':(0,1)}),
 '03-title-7px': ('Title shifted down 7 px',{'title':(0,7)}),
 '04-button-24px': ('Button shifted right 24 px',{'button':(24,0)}),
 '05-badge-90px': ('Badge shifted left 90 px',{'badge':(-90,0)}),
 '06-width': ('Button width increased 40 px',{'width':40}),
 '07-font': ('Subtitle font changed',{'typeface':True}),
 '08-color': ('Button color changed',{'recolor':True}),
 '09-mixed': ('Mixed: title +7, button +24, font',{'title':(0,7),'button':(24,0),'typeface':True}),
 '10-diagonal': ('Badge shifted diagonally',{'badge':(-17,11)}),
}
reference=screen()
reference.save(OUT/'reference.png')
reference_raw=OUT/'reference.rgb';reference_raw.write_bytes(reference.tobytes())
results={}
for key,(name,kw) in cases.items():
    actual=screen(**kw)
    actual.save(OUT/f'{key}-actual.png'); raw=OUT/f'{key}.rgb';raw.write_bytes(actual.tobytes())
    prefix=OUT/key
    subprocess.run([DOTNET,str(DLL),str(W),str(H),str(raw),str(reference_raw),str(prefix)],check=True)
    summary=json.loads(prefix.with_suffix('.json').read_text())
    mask=np.frombuffer(prefix.with_suffix('.mask').read_bytes(),dtype=np.uint8)
    annotated=annotate(actual,summary,mask)
    annotated.save(OUT/f'{key}-map.png')
    sheet(name,actual,reference,summary,mask).save(OUT/f'{key}-comparison.png')
    # No ground truth in the model inputs. Same actual and reference target, with plain diff or motion map.
    for mode in ('pixels','motion'):
        ai=Image.new('RGB',(W, H*3+85),'white');d=ImageDraw.Draw(ai)
        text(d,(10,6),'ACTUAL: needs correction',20,bold=True);ai.paste(actual,(0,30))
        text(d,(10,H+34),'REFERENCE: target',20,bold=True);ai.paste(reference,(0,H+58))
        text(d,(10,2*H+60),'Difference map',20,bold=True)
        if mode=='pixels':
            diff=np.asarray(actual).astype(float)*.32+255*.68
            diff[mask.reshape(H,W)!=0]=[236,80,50]
            panel=Image.fromarray(diff.astype('uint8'))
        else:panel=annotated
        ai.paste(panel,(0,2*H+85))
        ai.save(OUT/f'{key}-{mode}-vlm.png')
    results[key]=summary
    raw.unlink();prefix.with_suffix('.mask').unlink()
reference_raw.unlink()
(OUT/'summary.json').write_text(json.dumps(results,indent=2))

# Deliberately separate expected shifts from the comparison algorithm.
EXPECTED = {
 '01-identical': [], '02-title-1px': [(0,-1)], '03-title-7px': [(0,-7)],
 '04-button-24px': [(-24,0)], '05-badge-90px': [], '06-width': [],
 '07-font': [], '08-color': [], '09-mixed': [(-24,0),(0,-7)],
 '10-diagonal': [(17,-11)],
}
for case, expected in EXPECTED.items():
    r=results[case]
    assert sorted((m['dx'],m['dy']) for m in r['motions']) == sorted(expected), (case,r)
    assert r['changedPixels']==r['motionExplainedPixels']+r['residualPixels']
    assert bool(r['changedPixels']) == (case!='01-identical')
print('10/10 controlled comparison checks passed')

# Independent radius sweep; actual is moved right, target stays fixed.
sweep=[]
for dx in (1,2,4,8,16,24,32,33,48,90):
    actual=screen(title=(dx,0))
    a=OUT/'sweep-a.rgb';b=OUT/'sweep-b.rgb';p=OUT/'sweep'
    a.write_bytes(actual.tobytes());b.write_bytes(reference.tobytes())
    subprocess.run([DOTNET,str(DLL),str(W),str(H),str(a),str(b),str(p)],check=True)
    s=json.loads(p.with_suffix('.json').read_text())
    sweep.append({'plantedDx':dx,'detected':[(m['dx'],m['dy']) for m in s['motions']],
                  'changedPixels':s['changedPixels'],'motionSupported':s['motionExplainedPixels']})
    a.unlink();b.unlink();p.with_suffix('.mask').unlink()
(OUT/'radius-sweep.json').write_text(json.dumps(sweep,indent=2))
for row in sweep:
    expected=[(-row['plantedDx'],0)] if row['plantedDx']<=32 else []
    assert row['detected']==expected, row
    print(row)
print('10/10 radius sweep checks passed')
