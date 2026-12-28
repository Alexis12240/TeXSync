cd ~/w/conv && dotnet build -c Release -nologo -v q -p:NETCoreSdkRuntimeIdentifier=linux-x64 -o ~/w/conv/out 2>&1 | grep -E "error|Elapsed" | sort -u | head
