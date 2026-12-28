import sys; import os; sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); import warnings; warnings.simplefilter('ignore'); import cmp,difflib
A,_=cmp.words(sys.argv[1]); B,_=cmp.words(sys.argv[2]); pg=int(sys.argv[3])-1 if len(sys.argv)>3 else 0
s=difflib.SequenceMatcher(None,cmp.key(A),cmp.key(B),autojunk=False); last=None
for m in s.get_matching_blocks():
    for i in range(m.size):
        a,b=A[m.a+i],B[m.b+i]
        if a[1]==pg and (last is None or abs(a[3]-last)>3): print(f"{a[0][:14]:<15} y {a[3]:7.1f} → {b[3]:7.1f} ({b[3]-a[3]:+5.1f})  x {a[2]:6.1f} ({b[2]-a[2]:+5.1f})  p{b[1]+1}"); last=a[3]
