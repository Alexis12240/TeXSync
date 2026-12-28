#!/bin/bash
# compila todos los .tex bajo una carpeta (lualatex si usa fontspec) en paralelo; 2 pasadas
one(){ f="$1"; cd "$(dirname "$f")"; b=$(basename "$f" .tex); e=pdflatex; grep -q "fontspec\|unicode-math" "$b.tex" && e=lualatex; for i in 1 2; do timeout 150 $e -interaction=nonstopmode "$b.tex" >/dev/null 2>&1; done; n=$(grep -c "^!" "$b.log"); if [ -f "$b.pdf" ]; then [ "$n" != 0 ] && echo "errores=$n $f: $(grep -m1 -A1 "^!" "$b.log"|tr '\n' ' ')"; else echo "NO COMPILA $f: $(grep -m2 -A2 "^!" "$b.log" | tr '\n' ' ')"; fi; }
export -f one; export LC_ALL=C.UTF-8
find "$1" -name "*.tex" -print0 | xargs -0 -P4 -I{} bash -c 'one "$1"' _ {}; echo listo
