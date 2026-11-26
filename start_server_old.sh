#!/bin/bash

# Запуск скомпилированного сервера в режиме Release напрямую через .dll
dotnet ./build/AlbionLocal.Server.dll -v --Paths:ClientGameData="/home/Albion/game/Albion-Online_Data/StreamingAssets/GameData"