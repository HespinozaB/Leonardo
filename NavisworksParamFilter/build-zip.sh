#!/usr/bin/env bash
# Compila el plugin para cada versión de Navisworks y lo empaqueta:
#   dist/EMASY-NavisParametros.zip        una carpeta por año (2023/ ... 2027/) con el contenido de Plugins\EmasyNavisParams\
#   dist/EMASY-NavisParametros-Setup.exe  instalador único: detecta las versiones instaladas e instala la que toca
set -euo pipefail
cd "$(dirname "$0")"
YEARS="2023 2024 2025 2026 2027"
rm -rf dist bin obj installer/bin installer/obj
for y in $YEARS; do
  rm -rf obj
  dotnet build -c Release -p:NavisworksYear=$y
  mkdir -p dist/pkg/$y
  cp bin/Release/$y/EmasyNavisParams/EmasyNavisParams.dll dist/pkg/$y/
done
(cd dist/pkg && zip -qr ../EMASY-NavisParametros.zip .)
echo "Generado: dist/EMASY-NavisParametros.zip"

dotnet build installer/EMASY.Installer.csproj -c Release -o dist/installer-build
cp dist/installer-build/EMASY-NavisParametros-Setup.exe dist/
rm -rf dist/installer-build
echo "Generado: dist/EMASY-NavisParametros-Setup.exe"
