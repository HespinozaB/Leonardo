#!/usr/bin/env bash
# Compila en Release y empaqueta el addin:
#   EMASY-ParamCompartidos.addin + EMASY-ParamCompartidos-2027/
set -euo pipefail
cd "$(dirname "$0")"
rm -rf dist bin/Release installer/bin installer/obj
dotnet build -c Release
mkdir -p dist/pkg
cp EMASY-ParamCompartidos.addin dist/pkg/
cp -r bin/Release/EMASY-ParamCompartidos-2027 dist/pkg/
rm -f dist/pkg/EMASY-ParamCompartidos-2027/*.pdb
(cd dist/pkg && zip -qr ../EMASY-ParamCompartidos-2027.zip .)
echo "Generado: dist/EMASY-ParamCompartidos-2027.zip"

# Instalador .exe (lleva el ZIP dentro; instala, desbloquea y desinstala).
dotnet build installer/EMASY.Installer.csproj -c Release -o dist/installer-build
cp dist/installer-build/EMASY-ParamCompartidos-2027-Setup.exe dist/
rm -rf dist/installer-build
echo "Generado: dist/EMASY-ParamCompartidos-2027-Setup.exe"
