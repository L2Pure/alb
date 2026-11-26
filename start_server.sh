#!/bin/bash
# Запуск скомпилированного сервера
if [ -f "./build/AlbionLocal.Server.dll" ]; then
    dotnet ./build/AlbionLocal.Server.dll -v --Paths:ClientGameData="/home/albion/GameData"
elif [ -f "./src/AlbionLocal.Server/bin/Release/net10.0/AlbionLocal.Server.dll" ]; then
    dotnet ./src/AlbionLocal.Server/bin/Release/net10.0/AlbionLocal.Server.dll -v --Paths:ClientGameData="/home/albion/GameData"
else
    dotnet ./src/AlbionLocal.Server/bin/Debug/net10.0/AlbionLocal.Server.dll -v --Paths:ClientGameData="/home/albion/GameData"
fi
