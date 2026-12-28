"""Escribe un .docx limpio, con sus estilos, para las plantillas."""
import zipfile, html
from xml.sax.saxutils import escape
W='xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:m="http://schemas.openxmlformats.org/officeDocument/2006/math" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"'
H='<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n'
tw=lambda pt:str(round(pt*20)); cm=lambda x:x*72/2.54
def ppr(style=None,align=None,before=None,after=None,line=None,exact=None,left=None,right=None,first=None,hanging=None,keep=False,page=False,num=None,tabs=None,border=None,shade=None,context=None,outline=None,widow=None,nohyph=False,numpr=None):
    x=''
    if style: x+=f'<w:pStyle w:val="{style}"/>'
    if keep: x+='<w:keepNext/>'
    if page: x+='<w:pageBreakBefore/>'
    if num is not None: x+=f'<w:numPr><w:ilvl w:val="{num[1]}"/><w:numId w:val="{num[0]}"/></w:numPr>'
    if border: x+='<w:pBdr>'+''.join(f'<w:{s} w:val="single" w:sz="{round(z*8)}" w:space="{sp}" w:color="{c}"/>' for s,z,sp,c in sorted(border,key=lambda b:['top','left','bottom','right'].index(b[0])))+'</w:pBdr>'
    if shade: x+=f'<w:shd w:val="clear" w:color="auto" w:fill="{shade}"/>'
    if tabs: x+='<w:tabs>'+''.join(f'<w:tab w:val="{k}"'+(f' w:leader="{l}"' if l else '')+f' w:pos="{tw(p)}"/>' for k,p,l in tabs)+'</w:tabs>'
    if nohyph: x+='<w:suppressAutoHyphens/>'
    if before is not None or after is not None or line or exact:
        x+='<w:spacing'+(f' w:before="{tw(before)}"' if before is not None else '')+(f' w:after="{tw(after)}"' if after is not None else '')+(f' w:line="{round(line*240)}" w:lineRule="auto"' if line else f' w:line="{tw(exact)}" w:lineRule="exact"' if exact else '')+'/>'
    if left is not None or right is not None or first is not None or hanging is not None:
        x+='<w:ind'+(f' w:left="{tw(left)}"' if left is not None else '')+(f' w:right="{tw(right)}"' if right is not None else '')+(f' w:hanging="{tw(hanging)}"' if hanging is not None else f' w:firstLine="{tw(first)}"' if first is not None else '')+'/>'
    if context: x+='<w:contextualSpacing/>'
    if align: x+=f'<w:jc w:val="{ {"justify":"both"}.get(align,align)}"/>'
    if outline is not None: x+=f'<w:outlineLvl w:val="{outline}"/>'
    return x
def rpr(font=None,size=None,b=None,i=None,color=None,caps=None,smallcaps=None,spacing=None,u=None,sup=None,sub=None,style=None):
    x=''
    if style: x+=f'<w:rStyle w:val="{style}"/>'
    if font: x+=f'<w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:eastAsia="{font}" w:cs="{font}"/>'
    if b is not None: x+='<w:b/><w:bCs/>' if b else '<w:b w:val="0"/><w:bCs w:val="0"/>'
    if i is not None: x+='<w:i/><w:iCs/>' if i else '<w:i w:val="0"/><w:iCs w:val="0"/>'
    if caps: x+='<w:caps/>'
    if smallcaps: x+='<w:smallCaps/>'
    if color: x+=f'<w:color w:val="{color}"/>'
    if spacing: x+=f'<w:spacing w:val="{tw(spacing)}"/>'
    if size: x+=f'<w:sz w:val="{round(size*2)}"/><w:szCs w:val="{round(size*2)}"/>'
    if u: x+='<w:u w:val="single"/>'
    if sup or sub: x+=f'<w:vertAlign w:val="{"superscript" if sup else "subscript"}"/>'
    return x
def t(text,**f):
    r=rpr(**f); r=f'<w:rPr>{r}</w:rPr>' if r else ''
    return ''.join(f'<w:r>{r}{part}</w:r>' for part in ['<w:br/>'.join('<w:tab/>'.join(f'<w:t xml:space="preserve">{escape(s)}</w:t>' if s else '' for s in l.split('\t')) for l in text.split('\n'))])
def rich(text,**f):
    """**negrita** y *cursiva*."""
    import re
    if text.startswith('<w:') or text.startswith('<m:'):
        r=rpr(**f); return text.replace('<w:r><w:fldChar',f'<w:r><w:rPr>{r}</w:rPr><w:fldChar').replace('<w:r><w:instr',f'<w:r><w:rPr>{r}</w:rPr><w:instr').replace('<w:r><w:t>',f'<w:r><w:rPr>{r}</w:rPr><w:t>') if r else text
    out=''
    for m in re.finditer(r'\*\*(.+?)\*\*|\*(.+?)\*|([^*]+)',text): out+=t(m[1],**{**f,'b':True}) if m[1] else t(m[2],**{**f,'i':True}) if m[2] else t(m[3],**f)
    return out
def field(instr,result='1',**f):
    r=rpr(**f); r=f'<w:rPr>{r}</w:rPr>' if r else ''
    return f'<w:r>{r}<w:fldChar w:fldCharType="begin"/></w:r><w:r>{r}<w:instrText xml:space="preserve"> {instr} </w:instrText></w:r><w:r>{r}<w:fldChar w:fldCharType="separate"/></w:r><w:r>{r}<w:t>{result}</w:t></w:r><w:r>{r}<w:fldChar w:fldCharType="end"/></w:r>'
class Doc:
    def __init__(s,font,size,page=(612,792),margins=(72,72,72,72),head=36,foot=36,lang='es-MX',normal=None,title='[Título]',subject='',keywords=''):
        s.page,s.margins,s.head,s.foot=page,margins,head,foot; s.body=[]; s.parts={}; s.rels=[]; s.lang=lang; s.font=font; s.size=size
        s.meta=(title,subject,keywords); s.nums=[]; s.absnums=[]; s.styles={}; s.seq={}; s.bm=0; s.imgs=0
        s.normal=normal or dict(after=8,line=1.08); s.tstyles=[]; s.even=False; s.hyph=False
        s.style('Normal','Normal',None,p=s.normal)
        s.width=page[0]-margins[1]-margins[3]
    def style(s,id,name,based='Normal',next=None,p={},r={},q=True,pr=9,type='paragraph',num=None):
        pp=dict(p); 
        x=f'<w:style w:type="{type}"'+(' w:default="1"' if id=='Normal' else '')+f' w:styleId="{id}"><w:name w:val="{name}"/>'
        if based: x+=f'<w:basedOn w:val="{based}"/>'
        if next: x+=f'<w:next w:val="{next}"/>'
        if id!='Normal': x+=f'<w:uiPriority w:val="{pr}"/>'
        if q: x+='<w:qFormat/>'
        P=ppr(**pp); R=rpr(**r)
        s.styles[id]=x+(f'<w:pPr>{P}</w:pPr>' if P else '')+(f'<w:rPr>{R}</w:rPr>' if R else '')+'</w:style>'
    def headings(s,specs):
        for l,(p,r) in enumerate(specs,1): s.style(f'Heading{l}',f'heading {l}',next='Normal',p={'keep':True,**p,'outline':l-1},r=r)
    def numbering(s,levels):
        """levels: (fmt,text,left,hanging,estilo|None,rpr)"""
        n=len(s.absnums); x=f'<w:abstractNum w:abstractNumId="{n}"><w:multiLevelType w:val="multilevel"/>'
        for i,(fmt,text,left,hang,st,rp) in enumerate(levels):
            suff=''
            if hang is None: suff='<w:suff w:val="space"/>'; hang=0
            x+=f'<w:lvl w:ilvl="{i}"><w:start w:val="1"/><w:numFmt w:val="{fmt}"/>'+(f'<w:pStyle w:val="{st}"/>' if st else '')+suff+f'<w:lvlText w:val="{text}"/><w:lvlJc w:val="left"/><w:pPr><w:ind w:left="{tw(left)}" w:hanging="{tw(hang)}"/></w:pPr>'+(f'<w:rPr>{rpr(**rp)}</w:rPr>' if rp else '')+'</w:lvl>'
        s.absnums.append(x+'</w:abstractNum>'); return s.newnum(n)
    def newnum(s,a,restart=False):
        n=len(s.nums)+1; s.nums.append(f'<w:num w:numId="{n}"><w:abstractNumId w:val="{a}"/>'+('<w:lvlOverride w:ilvl="0"><w:startOverride w:val="1"/></w:lvlOverride>' if restart else '')+'</w:num>'); return n
    def bullets(s,left=18,hang=18):
        if not hasattr(s,'_b'): s._b=s.numbering([('bullet','•',left,hang,None,{}),('bullet','–',left+18,18,None,{})])
        return s._b
    def steps(s,left=18,hang=18):
        if not hasattr(s,'_n'): s._n=len(s.absnums); return s.numbering([('decimal','%1.',left,hang,None,{}),('lowerLetter','%2)',left+18,18,None,{})])
        return s.newnum(s._n,True)
    def raw(s,x): s.body.append(x); return s
    def p(s,text='',style=None,r={},bookmark=None,**f):
        inner=rich(text,**r) if isinstance(text,str) else ''.join(rich(x,**r) for x in text)
        if bookmark: s.bm+=1; inner=f'<w:bookmarkStart w:id="{s.bm}" w:name="{bookmark}"/>'+inner+f'<w:bookmarkEnd w:id="{s.bm}"/>'
        P=ppr(style=style,**f); return s.raw(f'<w:p>'+(f'<w:pPr>{P}</w:pPr>' if P else '')+inner+'</w:p>')
    def h(s,l,text,**f): return s.p(text,style=f'Heading{l}',**f)
    def items(s,*lines,style='ListParagraph',**f):
        n=s.bullets()
        for l in lines: s.p(l,style=style,num=(n,0),**f)
        return s
    def list(s,*lines,style='ListParagraph',**f):
        n=s.steps()
        for l in lines: s.p(l,style=style,num=(n,0),**f)
        return s
    def caption(s,label,text,name=None,style='Caption',sep='. ',**f):
        s.seq[label]=s.seq.get(label,0)+1; s.bm+=1
        num=t(label+' ')+field(f'SEQ {label} \\* ARABIC',s.seq[label])
        if name: num=f'<w:bookmarkStart w:id="{s.bm}" w:name="{name}"/>{num}<w:bookmarkEnd w:id="{s.bm}"/>'
        P=ppr(style=style,**f); return s.raw(f'<w:p><w:pPr>{P}</w:pPr>{num}{rich(sep+text)}</w:p>')
    def ref(s,name,text): return field(f'REF {name} \\h',text)
    def toc(s,levels='1-3',entries=()):
        return s.raw(f'<w:p><w:pPr><w:pStyle w:val="TOC1"/></w:pPr>'+field(f'TOC \\o "{levels}" \\h \\z \\u','Índice')+'</w:p>')
    def tof(s,label): return s.raw(f'<w:p><w:pPr><w:pStyle w:val="TableofFigures"/></w:pPr>'+field(f'TOC \\h \\z \\c "{label}"','Índice')+'</w:p>')
    def tocstyles(s,r={},after=4,first=20,step=12,**k):
        for i in range(1,4): s.style(f'TOC{i}',f'toc {i}',next='Normal',p=dict(before=0,after=after,left=(i-1)*14,hanging=0,tabs=[("right",s.width,"dot")],**k),r=r,q=False,pr=39)
        s.style('TableofFigures','table of figures',next='Normal',p=dict(before=0,after=after,hanging=0,tabs=[('right',s.width,'dot')],**k),r=r,q=False,pr=99)
    def table(s,rows,widths,head=1,align=None,style='TableGrid',cell='TableText',borders=None,shade=None,headr=dict(b=True),pad=(3,5.4),jc=None,valign='center',merges={},cellp={},rowshade={},cellshade={},cellborders={}):
        """borders: dict lado→(grosor,color)|None; shade: fondo del encabezado."""
        x=f'<w:tbl><w:tblPr><w:tblStyle w:val="{style}"/><w:tblW w:w="{tw(sum(widths))}" w:type="dxa"/>'+(f'<w:jc w:val="{jc}"/>' if jc else '')
        if borders is not None: x+='<w:tblBorders>'+''.join(f'<w:{k} w:val="single" w:sz="{round(borders[k][0]*8)}" w:space="0" w:color="{borders[k][1]}"/>' if borders.get(k) else f'<w:{k} w:val="nil"/>' for k in ('top','left','bottom','right','insideH','insideV'))+'</w:tblBorders>'
        x+=f'<w:tblLayout w:type="fixed"/><w:tblCellMar><w:top w:w="{tw(pad[0])}" w:type="dxa"/><w:left w:w="{tw(pad[1])}" w:type="dxa"/><w:bottom w:w="{tw(pad[0])}" w:type="dxa"/><w:right w:w="{tw(pad[1])}" w:type="dxa"/></w:tblCellMar><w:tblLook w:val="04A0" w:firstRow="1" w:lastRow="0" w:firstColumn="1" w:lastColumn="0" w:noHBand="0" w:noVBand="1"/></w:tblPr><w:tblGrid>'+''.join(f'<w:gridCol w:w="{tw(w)}"/>' for w in widths)+'</w:tblGrid>'
        for i,row in enumerate(rows):
            x+='<w:tr>'+('<w:trPr><w:cantSplit/>'+('<w:tblHeader/>' if i<head else '')+'</w:trPr>')
            j=0
            for c in row:
                span=1
                if isinstance(c,tuple): c,span=c
                fill=cellshade.get((i,j)) or (shade if i<head else rowshade.get(i)); bd=cellborders.get((i,j)) or cellborders.get((i,None))
                x+=f'<w:tc><w:tcPr><w:tcW w:w="{tw(sum(widths[j:j+span]))}" w:type="dxa"/>'+(f'<w:gridSpan w:val="{span}"/>' if span>1 else '')
                if bd: x+='<w:tcBorders>'+''.join(f'<w:{k} w:val="single" w:sz="{round(bd[k][0]*8)}" w:space="0" w:color="{bd[k][1]}"/>' for k in ('top','left','bottom','right') if k in bd)+'</w:tcBorders>'
                x+=(f'<w:shd w:val="clear" w:color="auto" w:fill="{fill}"/>' if fill else '')+(f'<w:vAlign w:val="{valign}"/>' if valign else '')+'</w:tcPr>'
                a=align[j] if align else None
                paras=c if isinstance(c,list) else [c]
                for q in paras:
                    st=cell; rr=headr if i<head else {}; pp=dict(cellp)
                    if isinstance(q,dict): st=q.get('style',st); rr=q.get('r',rr); pp.update(q.get('p',{})); q=q['t']
                    P=ppr(style=st,**{**({'align':a} if a else {}),**({'keep':True} if i<len(rows)-1 else {}),**pp}); x+=f'<w:p><w:pPr>{P}</w:pPr>{rich(q,**rr) if q else ""}</w:p>'
                x+='</w:tc>'; j+=span
            x+='</w:tr>'
        return s.raw(x+'</w:tbl>')
    def image(s,path,width,height,alt,style=None,**f):
        s.imgs+=1; n=f'media/image{s.imgs}.'+path.rsplit('.',1)[1]; s.parts['word/'+n]=open(path,'rb').read(); rid=s.rel('image',n); e=lambda v:round(v*12700)
        d=f'<w:r><w:drawing><wp:inline distT="0" distB="0" distL="0" distR="0"><wp:extent cx="{e(width)}" cy="{e(height)}"/><wp:docPr id="{s.imgs}" name="Imagen {s.imgs}" descr="{escape(alt)}"/><wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect="1"/></wp:cNvGraphicFramePr><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture"><pic:pic><pic:nvPicPr><pic:cNvPr id="{s.imgs}" name="Imagen {s.imgs}" descr="{escape(alt)}"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed="{rid}"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{e(width)}" cy="{e(height)}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>'
        return s.p(d,style=style,**f)
    def rel(s,kind,target): s.rels.append((kind,target)); return f'rId{len(s.rels)+10}'
    def story(s,kind,paras):
        n=sum(1 for k in s.parts if k.startswith('word/'+kind))+1; name=f'{kind}{n}.xml'; tag={'header':'hdr','footer':'ftr'}[kind]
        keep=s.body; s.body=[]; paras(s); x=''.join(s.body); s.body=keep
        s.parts['word/'+name]=(H+f'<w:{tag} {W}>{x}</w:{tag}>').encode(); return (kind,s.rel(kind,name))
    def sect(s,refs=(),title=False,fmt=None,start=None,kind='nextPage',cols=None,last=False,valign=None,margins=None):
        m=margins or s.margins
        x='<w:sectPr>'+''.join(f'<w:{k}Reference w:type="{ty}" r:id="{rid}"/>' for ty,(k,rid) in refs)+f'<w:type w:val="{kind}"/><w:pgSz w:w="{tw(s.page[0])}" w:h="{tw(s.page[1])}"/><w:pgMar w:top="{tw(m[0])}" w:right="{tw(m[1])}" w:bottom="{tw(m[2])}" w:left="{tw(m[3])}" w:header="{tw(s.head)}" w:footer="{tw(s.foot)}" w:gutter="0"/>'
        if fmt or start is not None: x+='<w:pgNumType'+(f' w:fmt="{fmt}"' if fmt else '')+(f' w:start="{start}"' if start is not None else '')+'/>'
        x+=(f'<w:cols w:num="{cols[0]}" w:space="{tw(cols[1])}"/>' if cols else '<w:cols w:space="720"/>')+(f'<w:vAlign w:val="{valign}"/>' if valign else '')+('<w:titlePg/>' if title else '')+'</w:sectPr>'
        if last: s.final=x
        else:
            # va en el último párrafo de la sección
            b=s.body[-1]
            if b.startswith('<w:p>') and '<w:sectPr>' not in b:
                s.body[-1]=b.replace('</w:pPr>',x+'</w:pPr>',1) if '<w:pPr>' in b else b.replace('<w:p>',f'<w:p><w:pPr>{x}</w:pPr>',1)
            else: s.raw(f'<w:p><w:pPr>{x}</w:pPr></w:p>')
        return s
    def save(s,path):
        ct='application/vnd.openxmlformats-officedocument.wordprocessingml.'
        for id,name,p in (('ListParagraph','List Paragraph',dict(left=36,context=True)),('Caption','caption',{}),('Header','header',dict(after=0,line=1)),('Footer','footer',dict(after=0,line=1)),('TableText','Texto de tabla',dict(before=0,after=0,line=1,first=0))):
            if id not in s.styles: s.style(id,name,p=p)
        if 'TOC1' not in s.styles: s.tocstyles()
        g='<w:style w:type="table" w:default="1" w:styleId="TableNormal"><w:name w:val="Normal Table"/><w:uiPriority w:val="99"/><w:semiHidden/><w:unhideWhenUsed/><w:tblPr><w:tblInd w:w="0" w:type="dxa"/><w:tblCellMar><w:top w:w="0" w:type="dxa"/><w:left w:w="108" w:type="dxa"/><w:bottom w:w="0" w:type="dxa"/><w:right w:w="108" w:type="dxa"/></w:tblCellMar></w:tblPr></w:style>'
        g+='<w:style w:type="table" w:styleId="TableGrid"><w:name w:val="Table Grid"/><w:basedOn w:val="TableNormal"/><w:uiPriority w:val="39"/><w:tblPr><w:tblBorders>'+''.join(f'<w:{k} w:val="single" w:sz="4" w:space="0" w:color="auto"/>' for k in ('top','left','bottom','right','insideH','insideV'))+'</w:tblBorders></w:tblPr></w:style>'
        st=H+f'<w:styles {W}><w:docDefaults><w:rPrDefault><w:rPr>{rpr(font=s.font,size=s.size)}<w:lang w:val="{s.lang}" w:eastAsia="en-US" w:bidi="ar-SA"/></w:rPr></w:rPrDefault><w:pPrDefault/></w:docDefaults>'+''.join(s.styles.values())+'<w:style w:type="character" w:default="1" w:styleId="DefaultParagraphFont"><w:name w:val="Default Paragraph Font"/><w:uiPriority w:val="1"/><w:semiHidden/><w:unhideWhenUsed/></w:style>'+g+'<w:style w:type="numbering" w:default="1" w:styleId="NoList"><w:name w:val="No List"/><w:uiPriority w:val="99"/><w:semiHidden/><w:unhideWhenUsed/></w:style></w:styles>'
        files={'word/document.xml':(H+f'<w:document {W}><w:body>{"".join(s.body)}{s.final}</w:body></w:document>').encode(),'word/styles.xml':st.encode(),
          'word/settings.xml':(H+f'<w:settings {W}><w:zoom w:percent="100"/>'+('<w:autoHyphenation/>' if s.hyph else '')+'<w:defaultTabStop w:val="720"/><w:characterSpacingControl w:val="doNotCompress"/><w:compat><w:compatSetting w:name="compatibilityMode" w:uri="http://schemas.microsoft.com/office/word" w:val="15"/></w:compat></w:settings>').encode(),**s.parts}
        base=[('styles','styles.xml'),('settings','settings.xml')]; ov=''
        if s.nums: files['word/numbering.xml']=(H+f'<w:numbering {W}>{"".join(s.absnums)}{"".join(s.nums)}</w:numbering>').encode(); base.append(('numbering','numbering.xml')); ov+=f'<Override PartName="/word/numbering.xml" ContentType="{ct}numbering+xml"/>'
        R='http://schemas.openxmlformats.org/officeDocument/2006/relationships/'
        files['word/_rels/document.xml.rels']=(H+'<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'+''.join(f'<Relationship Id="rId{i+1}" Type="{R}{k}" Target="{v}"/>' for i,(k,v) in enumerate(base))+''.join(f'<Relationship Id="rId{i+11}" Type="{R}{k}" Target="{v}"/>' for i,(k,v) in enumerate(s.rels))+'</Relationships>').encode()
        for k in s.parts:
            for kind in ('header','footer'):
                if k.startswith('word/'+kind): ov+=f'<Override PartName="/{k}" ContentType="{ct}{kind}+xml"/>'
        files['[Content_Types].xml']=(H+'<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/>'+f'<Override PartName="/word/document.xml" ContentType="{ct}document.main+xml"/><Override PartName="/word/styles.xml" ContentType="{ct}styles+xml"/><Override PartName="/word/settings.xml" ContentType="{ct}settings+xml"/>{ov}<Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/></Types>').encode()
        files['_rels/.rels']=(H+f'<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{R}officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>').encode()
        ti,su,ke=s.meta
        files['docProps/core.xml']=(H+f'<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title>{escape(ti)}</dc:title><dc:subject>{escape(su)}</dc:subject><dc:creator>[Autor]</dc:creator><cp:keywords>{escape(ke)}</cp:keywords></cp:coreProperties>').encode()
        order=['[Content_Types].xml','_rels/.rels','word/document.xml']; 
        with zipfile.ZipFile(path,'w',zipfile.ZIP_DEFLATED) as z:
            for k in order+[k for k in files if k not in order]:
                i=zipfile.ZipInfo(k,(2026,12,28,0,0,0)); i.compress_type=zipfile.ZIP_DEFLATED; z.writestr(i,files[k])
# Ecuaciones de Word
def mr(x): return f'<m:r><w:rPr><w:rFonts w:ascii="Cambria Math" w:hAnsi="Cambria Math"/></w:rPr><m:t xml:space="preserve">{escape(x)}</m:t></m:r>'
def frac(a,b): return f'<m:f><m:num>{a}</m:num><m:den>{b}</m:den></m:f>'
def supp(a,b): return f'<m:sSup><m:e>{a}</m:e><m:sup>{b}</m:sup></m:sSup>'
def subs(a,b): return f'<m:sSub><m:e>{a}</m:e><m:sub>{b}</m:sub></m:sSub>'
def paren(a): return f'<m:d><m:e>{a}</m:e></m:d>'
def omath(x): return f'<m:oMath>{x}</m:oMath>'
STEP=omath(mr('y')+paren(mr('t'))+mr('=K')+paren(mr('1−')+supp(mr('e'),mr('−t/τ'))))
