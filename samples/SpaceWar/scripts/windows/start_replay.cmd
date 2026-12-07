dotnet build -c Release %~dp0\..\..
pushd %~dp0\..\..\bin\Release\net10.0
del *.log
del logs\*.log
start SpaceWar 9000 2 replay replay.inputs
popd
