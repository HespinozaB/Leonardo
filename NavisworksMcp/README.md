# EMASY · MCP para Navisworks 2023-2027

Servidor **MCP (Model Context Protocol)** que conecta Claude (Claude Desktop, Claude Code u otro cliente MCP) con
**Autodesk Navisworks Manage / Simulate 2023, 2024, 2025, 2026 y 2027**. Claude puede consultar el modelo abierto, buscar elementos, leer
propiedades, hacer mediciones, colorear/ocultar/aislar, moverse por la vista, capturar imágenes y trabajar con
Clash Detective.

## Cómo funciona

```
Claude Desktop ──stdio──► NavisworksMcp.Bridge.exe ──HTTP──┐
                                                          ├──► http://127.0.0.1:2027/mcp  (plugin dentro de Navisworks)
Claude Code ─────────────── HTTP (Streamable HTTP) ───────┘
```

* **NavisworksMcp.dll**: plugin de Navisworks. Al abrir Navisworks arranca un servidor MCP local (solo `127.0.0.1`,
  no necesita permisos de administrador) y ejecuta cada herramienta en el hilo principal de Navisworks, que es
  el único desde el que se puede usar su API.
* **NavisworksMcp.Bridge.exe**: puente stdio ⇄ HTTP para Claude Desktop, que lanza servidores locales como procesos.
* Sin dependencias externas: todo es .NET Framework 4.8, igual que Navisworks 2023-2027. El plugin se compila
  aparte para cada versión (cada una usa su propia API).

## Instalación

1. Cierra Navisworks y ejecuta `EMASY-NavisworksMcp-Setup.exe` (pide permisos de administrador).
   * Detecta las versiones instaladas (Manage y Simulate, 2023 a 2027) y copia a cada una su plugin en la carpeta
     de plugins del programa: `C:\Program Files\Autodesk\Navisworks <Manage|Simulate> <año>\Plugins\NavisworksMcp\`
     (si el programa no está ahí, en `%AppData%\Autodesk Navisworks <Manage|Simulate> <año>\Plugins\`).
   * Con la casilla marcada, añade el servidor `navisworks` a `claude_desktop_config.json`
     (guarda una copia `.bak` y conserva el resto de la configuración).
2. Abre Navisworks y un modelo. En la pestaña **Complementos de herramientas → MCP Claude** verás el estado del servidor.
3. Reinicia Claude Desktop. Aparecerán las herramientas de `navisworks`.

Navisworks debe estar abierto mientras usas Claude con él.

### Claude Code

```bash
claude mcp add --transport http navisworks http://127.0.0.1:2027/mcp
```

### Configuración manual de Claude Desktop

```json
{
  "mcpServers": {
    "navisworks": {
      "command": "C:\\Program Files\\Autodesk\\Navisworks Manage 2027\\Plugins\\NavisworksMcp\\NavisworksMcp.Bridge.exe"
    }
  }
}
```

### Instalación silenciosa

```bat
EMASY-NavisworksMcp-Setup.exe /silent            :: instala y registra en Claude Desktop
EMASY-NavisworksMcp-Setup.exe /silent /noclaude  :: solo el plugin
EMASY-NavisworksMcp-Setup.exe /silent /uninstall
```

### Puerto

Por defecto `2027`. Para cambiarlo, define la variable de entorno `NAVISWORKS_MCP_PORT` (la leen el plugin y el
puente). Solo un Navisworks a la vez puede tener el servidor abierto en un puerto.

## Herramientas

| Grupo | Herramienta | Qué hace |
|---|---|---|
| Documento | `get_document_info` | Archivo, unidades, modelos cargados, selección, caja envolvente |
| | `get_model_tree` | Recorre el árbol de selección |
| | `get_selection` | Elementos seleccionados (con propiedades opcionalmente) |
| | `get_item_properties` | Todas las propiedades por categoría |
| | `list_property_names` | Categorías y propiedades disponibles (nombre visible e interno) |
| | `search_items` | Búsqueda por propiedades (contiene, igual, comodines, existe, mayor/menor que...) |
| | `summarize_property` | Agrupa y cuenta por valor; suma longitudes/áreas/volúmenes por grupo |
| Selección y apariencia | `select_items` | Reemplazar, añadir, quitar, limpiar o seleccionar todo |
| | `set_visibility` | Ocultar, mostrar, aislar, mostrar todo |
| | `set_appearance` | Color y transparencia, o restablecer |
| Vista | `zoom_to_items`, `view_home` | Encuadrar elementos / vista isométrica |
| | `capture_view` | Imagen PNG de la vista actual (Claude la "ve") |
| | `list_viewpoints`, `apply_viewpoint`, `save_viewpoint` | Puntos de vista guardados |
| Conjuntos | `list_selection_sets`, `use_selection_set`, `create_selection_set` | Conjuntos de selección y de búsqueda |
| Clash Detective | `list_clash_tests`, `run_clash_tests` | Pruebas, estado y ejecución |
| | `get_clash_results`, `focus_clash_result`, `update_clash_result` | Conflictos, ir a uno, cambiar estado/responsable |
| Archivos | `open_file`, `save_file` | Abrir/anexar archivos; guardar .nwd/.nwf (no sobrescribe sin permiso) |

Los elementos se identifican con un `id` como `0/3/1` (modelo 0, hijo 3, hijo 1 del árbol de selección). Son
válidos mientras no cambien los modelos cargados. Casi todas las acciones aceptan `item_ids`, `search` o, si no
se indica nada, la selección actual.

Clash Detective solo existe en **Navisworks Manage**; en Simulate esas herramientas responden con un aviso.

### Ejemplos de peticiones a Claude

* "¿Qué modelos hay cargados y cuántos muros tiene el modelo de arquitectura?"
* "Aísla las tuberías del nivel 2 y colorea en rojo las de diámetro mayor que 100 mm."
* "Haz una medición de los muros por tipo con la suma de áreas."
* "Ejecuta las pruebas de conflictos y llévame a los 5 conflictos nuevos más graves. Asígnalos a Juan."
* "Guarda un punto de vista de esto y hazme una captura."

## Seguridad

* El instalador necesita permisos de administrador para escribir en la carpeta del programa.
* El servidor solo escucha en `127.0.0.1`: no es accesible desde otros equipos.
* Rechaza peticiones con cabecera `Origin` que no sea local (protección contra *DNS rebinding* desde páginas web).
* No hay herramientas que borren elementos del modelo. `save_file` no sobrescribe salvo `overwrite=true`.

## Problemas

* **Claude dice que no puede conectar con Navisworks**: abre Navisworks antes; mira **Complementos de herramientas → MCP Claude**.
* **No aparece la pestaña Complementos de herramientas**: comprueba la versión en el título de Navisworks y vuelve a
  ejecutar el instalador; solo instala en las versiones 2023-2027 que encuentra.
* **"No se pudo abrir el puerto"**: otro Navisworks ya lo usa, o cambia `NAVISWORKS_MCP_PORT`.
* **Registro**: `%LocalAppData%\NavisworksMcp\navisworks-mcp.log` (botón *Ver registro*).
* **Comprobar el servidor**: abre `http://127.0.0.1:2027/health` en el navegador.

## Compilar

```bash
./build-zip.sh   # compila 2023-2027: dist/EMASY-NavisworksMcp.zip y dist/EMASY-NavisworksMcp-Setup.exe
```

Requiere el SDK de .NET (compila net48 también en Linux). Las referencias de la API de cada versión vienen del
paquete NuGet `Speckle.Navisworks.API` <año>.0.0 (`dotnet build -p:NavisworksYear=2024`; para 2023, `Chuongmep.Navis.Api.*` 2023.0.0, la versión base) (solo para compilar; no se copian a la salida).
