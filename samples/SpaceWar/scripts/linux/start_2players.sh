#!/bin/bash
dotnet build -c Release "$(dirname "$0")/../.."
pushd "$(dirname "$0")/../../bin/Release/net10.0" || exit
rm ./*.log
rm ./logs/*.log
dotnet SpaceWar.dll 9000 2 local 127.0.0.1:9001 &
dotnet SpaceWar.dll 9001 2 127.0.0.1:9000 local &
popd || exit
