#!/usr/bin/env bash
# Compila en Release el plugin y el puente stdio, y los empaqueta:
#   dist/EMASY-NavisworksMcp-2027.zip        contenido de Plugins\NavisworksMcp\
#   dist/EMASY-NavisworksMcp-2027-Setup.exe  instalador (lleva el ZIP dentro)
set -euo pipefail
cd "$(dirname "$0")"
rm -rf dist bin/Release bridge/bin installer/bin installer/obj
dotnet build -c Release
dotnet build bridge/NavisworksMcp.Bridge.csproj -c Release
mkdir -p dist/pkg
cp bin/Release/NavisworksMcp/NavisworksMcp.dll dist/pkg/
cp bridge/bin/Release/NavisworksMcp.Bridge.exe dist/pkg/
cp bridge/bin/Release/NavisworksMcp.Bridge.exe.config dist/pkg/ 2>/dev/null || true
(cd dist/pkg && zip -qr ../EMASY-NavisworksMcp-2027.zip .)
echo "Generado: dist/EMASY-NavisworksMcp-2027.zip"

dotnet build installer/EMASY.Installer.csproj -c Release -o dist/installer-build
cp dist/installer-build/EMASY-NavisworksMcp-2027-Setup.exe dist/
rm -rf dist/installer-build
echo "Generado: dist/EMASY-NavisworksMcp-2027-Setup.exe"
