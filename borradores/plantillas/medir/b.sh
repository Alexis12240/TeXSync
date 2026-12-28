#!/bin/bash
# compila; uso: b.sh [proyecto]
cd ~/w/texsync && dotnet build -c Release -nologo -v q -p:NETCoreSdkRuntimeIdentifier=linux-x64 "$@" 2>&1 | grep -E "error|warning CS|warning CA|Elapsed|warning IL" | sort -u | head -40
