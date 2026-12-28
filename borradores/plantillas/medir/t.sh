#!/bin/bash
# corre las pruebas en 8 partes, 4 a la vez; uso: t.sh <salida> [clase...]
out=$1; shift; mkdir -p $out; rm -f $out/*; export out T=~/w/texsync/artifacts/bin/TeXSync.Tests/release/TeXSync.Tests
cd ~/w/texsync; if [ $# -gt 0 ]; then C=("${@/#/TeXSync.Tests.}"); else mapfile -t C < <($T -list classes 2>/dev/null | grep TeXSync.Tests | sed 's/\x1b\[[0-9;]*m//g' | tr -d ' '); fi
N=${#C[@]}; for i in 0 1 2 3 4 5 6 7; do a=""; for ((j=i;j<N;j+=8)); do a+=" -class ${C[j]}"; done; [ -n "$a" ] && echo "$i$a"; done | xargs -P4 -L1 bash -c 'i=$0; timeout 400 $T "$@" -parallel none > $out/$i.log 2>&1; echo "exit $?" >> $out/$i.log'
cat $out/*.log | sed 's/\x1b\[[0-9;]*m//g' > $out/all.txt; grep -hE "\[FAIL\]" $out/all.txt | sed 's/^ *//' | sort > $out/fails.txt; grep -hE "Total:" $out/all.txt | grep -o "Total: [0-9]*\|Failed: [0-9]*" | awk '{s[$1]+=$2} END{for(k in s) printf k" "s[k]"  "; print ""}'; grep -hE "^exit" $out/all.txt | sort | uniq -c | tr '\n' ' '; [ $# = 0 ] && diff /tmp/base/fails.txt $out/fails.txt && echo "igual que la base"
