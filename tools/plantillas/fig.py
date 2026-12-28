import matplotlib; matplotlib.use('Agg'); import matplotlib.pyplot as p, numpy as n
p.rcParams.update({'font.family':'Liberation Sans','font.size':11,'axes.spines.top':False,'axes.spines.right':False})
t=n.linspace(0,60,300); r=n.random.default_rng(3); tm=n.arange(0,61,5); y=25+55*(1-n.exp(-t/12)); ym=25+55*(1-n.exp(-tm/12))+r.normal(0,1.1,len(tm))
f,a=p.subplots(figsize=(6.0,3.0)); a.plot(t,y,color='#1D4ED8',lw=2,label='Modelo'); a.plot(tm,ym,'o',color='#C2410C',ms=5,label='Medición'); a.axhline(80,color='#6B7280',lw=1,ls='--'); a.set_xlabel('Tiempo (min)'); a.set_ylabel('Temperatura (°C)'); a.set_xlim(0,60); a.set_ylim(20,90); a.grid(alpha=.25); a.legend(frameon=False,loc='lower right'); f.tight_layout(); f.savefig('img/grafica.png',dpi=200,metadata={'Software':None}); 
