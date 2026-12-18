#!/usr/bin/env bash
# Compila el plugin para cada versión de Navisworks y el puente stdio, y los empaqueta:
#   dist/EMASY-NavisworksMcp.zip        una carpeta por año (2023/ ... 2027/) con el contenido de Plugins\NavisworksMcp\
#   dist/EMASY-NavisworksMcp-Setup.exe  instalador único: detecta las versiones instaladas e instala la que toca
set -euo pipefail
cd "$(dirname "$0")"
YEARS="2023 2024 2025 2026 2027"
rm -rf dist bin obj bridge/bin installer/bin installer/obj
dotnet build bridge/NavisworksMcp.Bridge.csproj -c Release
for y in $YEARS; do
  rm -rf obj
  dotnet build -c Release -p:NavisworksYear=$y
  mkdir -p dist/pkg/$y
  cp bin/Release/$y/NavisworksMcp/NavisworksMcp.dll dist/pkg/$y/
  cp bridge/bin/Release/NavisworksMcp.Bridge.exe bridge/bin/Release/NavisworksMcp.Bridge.exe.config dist/pkg/$y/
done
(cd dist/pkg && zip -qr ../EMASY-NavisworksMcp.zip .)
echo "Generado: dist/EMASY-NavisworksMcp.zip"

dotnet build installer/EMASY.Installer.csproj -c Release -o dist/installer-build
cp dist/installer-build/EMASY-NavisworksMcp-Setup.exe dist/
rm -rf dist/installer-build
echo "Generado: dist/EMASY-NavisworksMcp-Setup.exe"
