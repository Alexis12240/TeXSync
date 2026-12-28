"""side.py salida.png ancho a.pdf b.pdf [paginas]: a la izquierda uno, a la derecha el otro y, en medio, uno sobre otro (rojo/azul)."""
import sys,subprocess,glob,tempfile
from PIL import Image,ImageChops
out,w,a,b=sys.argv[1:5]; w=int(w); pg=sys.argv[5] if len(sys.argv)>5 else None
def im(p):
    d=tempfile.mkdtemp(); f,l=(pg.split('-')+[pg])[:2] if pg else ('1','99'); l=pg.split('-')[-1] if pg else l
    subprocess.run(['pdftoppm','-png','-f',f,'-l',l,'-scale-to-x',str(w),'-scale-to-y','-1',p,d+'/p'],check=True); return [Image.open(x).convert('RGB') for x in sorted(glob.glob(d+'/*.png'))]
A,B=im(a),im(b); n=max(len(A),len(B)); h=max(i.height for i in A+B); o=Image.new('RGB',(3*w+40,n*(h+10)),'#888')
for i in range(n):
    x=A[i] if i<len(A) else Image.new('RGB',(w,h),'#ccc'); y=B[i] if i<len(B) else Image.new('RGB',(w,h),'#ccc')
    y=y.resize(x.size); o.paste(x,(10,i*(h+10))); o.paste(y,(30+2*w,i*(h+10)))
    gx,gy=x.convert('L'),y.convert('L'); o.paste(Image.merge('RGB',(gy,ImageChops.darker(gx,gy).point(lambda v:v),gx)),(20+w,i*(h+10)))
o.save(out)
