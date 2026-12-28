"""hoja de contacto: sheet.py salida.png ancho pdf...  (todas las páginas)"""
import sys,subprocess,glob,tempfile,os
from PIL import Image,ImageDraw,ImageFont
out,w,*pdfs=sys.argv[1:]; w=int(w); rows=[]
F=ImageFont.truetype('/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf',16)
for p in pdfs:
    d=tempfile.mkdtemp(); subprocess.run(['pdftoppm','-png','-scale-to-x',str(w),'-scale-to-y','-1',p,d+'/p'],check=True)
    ims=[Image.open(f) for f in sorted(glob.glob(d+'/*.png'))]; rows.append((os.path.relpath(p),ims))
per=max(1,int(os.environ.get('PER','6'))); H=0; lay=[]
for n,ims in rows:
    chunks=[ims[i:i+per] for i in range(0,len(ims),per)]
    for k,c in enumerate(chunks): lay.append((n if k==0 else '',c)); H+=max(i.height for i in c)+30
W=max(len(c) for _,c in lay)*(w+10)+10
o=Image.new('RGB',(W,H+10),'#9aa3b2'); D=ImageDraw.Draw(o); y=6
for n,c in lay:
    D.text((10,y),n,fill='black',font=F); y+=20; x=10
    for i in c: o.paste(i,(x,y)); x+=w+10
    y+=max(i.height for i in c)+10
o.save(out)
