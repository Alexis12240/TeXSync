"""Compara dos PDF palabra por palabra: qué falta, qué sobra y cuánto se movió lo demás (en mm)."""
import subprocess, re, sys, difflib, statistics as st, html, unicodedata
def words(pdf):
    """Palabras con su origen: x del borde izquierdo e y de la línea base, que no depende de lo que cada PDF diga que mide la letra."""
    import pymupdf as fitz
    out=[]; pages=[]
    for n,page in enumerate(fitz.open(pdf)):
        pages.append((page.rect.width,page.rect.height)); lines=[]
        for block in page.get_text("rawdict",flags=0)["blocks"]:
            for l in block.get("lines",[]):
                cur=None; last=None
                for sp in l["spans"]:
                    for c in sp["chars"]:
                        x,y=c["origin"]; ch=unicodedata.normalize("NFKC",c["c"]).replace("\u00ad","")
                        if not ch.strip() or (last and (c["bbox"][0]-last[0]>0.2*sp["size"] or abs(y-last[1])>0.5*sp["size"] or c["bbox"][0]<last[0]-sp["size"])):
                            if cur: lines.append(cur)
                            cur=None
                        if ch.strip():
                            if cur: cur[0]+=ch
                            else: cur=[ch,n,c["bbox"][0],y]
                            last=(c["bbox"][2],y)
                if cur: lines.append(cur)
        lines.sort(key=lambda w:(round(w[3]/4),w[2])); out+=[tuple(w) for w in lines]
    return out,pages
def key(ws): return [re.sub(r'\W','',w[0]).lower() or w[0] for w in ws]
def compare(a,b):
    A,pa=words(a); B,pb=words(b); C=[]
    ka,kb=key(A),key(B)
    s=difflib.SequenceMatcher(None,ka,kb,autojunk=False)
    pairs=[(A[m.a+i],B[m.b+i]) for m in s.get_matching_blocks() for i in range(m.size)]
    usedA=set(m.a+i for m in s.get_matching_blocks() for i in range(m.size)); usedB=set(m.b+i for m in s.get_matching_blocks() for i in range(m.size))
    from collections import Counter
    la=Counter(ka[i] for i in range(len(ka)) if i not in usedA); lb=Counter(kb[i] for i in range(len(kb)) if i not in usedB)
    # lo que está en ambos pero en otro orden no se perdió
    joinB="".join(kb); lost=[w for w in (la-lb).elements() if not (len(w)>3 and w in joinB)]; joinA="".join(ka); extra=[w for w in (lb-la).elements() if not (len(w)>3 and w in joinA)]
    same=[(p,q) for p,q in pairs if p[1]==q[1]]
    d=[max(abs(p[2]-q[2]),abs(p[3]-q[3]))*25.4/72 for p,q in same]
    dy=[abs(p[3]-q[3])*25.4/72 for p,q in same]
    return dict(n=len(A),pages=(len(pa),len(pb)),lost=lost,extra=extra,samepage=len(same)/max(1,len(A)),med=st.median(d) if d else -1,p95=sorted(d)[int(.95*(len(d)-1))] if d else -1,near=sum(x<1 for x in d)/max(1,len(A)),dy=max(dy) if dy else -1,size=(pa[0],pb[0]) if pa and pb else None)
def line(name,r): return f"{name:<46} pág {r['pages'][0]}→{r['pages'][1]}  palabras {r['n']:>4}  misma pág {r['samepage']*100:3.0f}%  <1mm {r['near']*100:3.0f}%  mediana {r['med']:5.1f}  p95 {r['p95']:5.1f} mm  faltan {len(r['lost'])} {' '.join(r['lost'][:8])}  sobran {len(r['extra'])} {' '.join(r['extra'][:8])}"
if __name__=="__main__":
    import pathlib
    root=pathlib.Path(sys.argv[1]); from concurrent.futures import ProcessPoolExecutor as ThreadPoolExecutor
    jobs=[]
    for d in sorted(p for p in root.iterdir() if p.is_dir()):
        src=next((x for x in ("docx","tex","pptx") if (d/f"{x}.pdf").exists()),"docx"); ref=d/f"{src}.pdf"
        if src=="tex" and (d/"tex"/"orig.pdf").exists(): jobs.append((f"{d.name}: LaTeX real vs visto",d/"tex"/"orig.pdf",ref))
        for p in sorted([*d.glob("*.pdf"),*(d/"tex").glob("*.pdf")]):
            if p==ref or p.name=="orig.pdf": continue
            t=p.stem+(" (LaTeX)" if p.parent.name=="tex" else "")
            jobs.append((f"{d.name[:26]}: {t}",ref,p))
    with ThreadPoolExecutor(4) as ex:
        for (n,_,_),r in zip(jobs,ex.map(compare,[str(j[1]) for j in jobs],[str(j[2]) for j in jobs])): print(line(n,r))
