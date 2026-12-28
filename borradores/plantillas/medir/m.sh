# mide: m.sh carpeta-entrada salida
cd ~/w/run; rm -rf $2; F=($1/*); printf '%s\0' "${F[@]}" | xargs -0 -P4 -n4 ~/w/conv/out/TeXSync.Tests to $2; ~/w/tex.sh ~/w/run/$2; python3 -I ~/w/cmp.py $2 > $2.txt
