# solo Word -> LaTeX: m2.sh entrada salida [solo]  (rápido)
cd ~/w/run; rm -rf $2; F=($1/${3:-*}); printf '%s\0' "${F[@]}" | ONLY=tex xargs -0 -P4 -n4 ~/w/conv/out/TeXSync.Tests to $2 ; ~/w/tex.sh ~/w/run/$2; python3 -I ~/w/cmp.py $2 > $2.txt; cut -c1-${W:-200} $2.txt
