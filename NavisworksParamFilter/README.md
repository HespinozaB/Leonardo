# EMASY · Parámetros para Navisworks 2023-2027

Panel acoplable para **Navisworks Manage / Simulate 2023, 2024, 2025, 2026 y 2027** que:

1. **Muestra solo los parámetros de tu lista** para lo que tengas seleccionado (como la ventana Propiedades, pero
   sin buscar entre pestañas). La lista se lee de una **tabla (CSV/TXT)** o del **archivo de parámetros compartidos
   de Revit** (.txt).
2. **Crea conjuntos automáticamente**: elige un parámetro y genera un conjunto por cada valor distinto
   (p. ej. `Sistema = Agua fría`, `Sistema = Desagüe`…), listos para usar como Selección A / B en **Clash Detective**.

## Instalación

Cierra Navisworks y ejecuta `EMASY-NavisParametros-Setup.exe` (pide permisos de administrador). Detecta las
versiones instaladas e instala en cada una su plugin en
`C:\Program Files\Autodesk\Navisworks <Manage|Simulate> <año>\Plugins\EmasyNavisParams\`.

En Navisworks: pestaña **Complementos de herramientas → Parámetros EMASY** muestra u oculta el panel (se puede
acoplar donde quieras, como cualquier ventana de Navisworks).

## La lista de parámetros

Botón **Cargar lista…**. Formatos admitidos (se detecta solo):

* **Parámetros compartidos de Revit** (`.txt` con líneas `*PARAM` / `PARAM`, normalmente UTF-16): se usan los
  nombres y, para ordenar, los grupos.
* **Tabla CSV/TXT** separada por `;`, `,` o tabulador (se puede guardar desde Excel como *CSV*). Cabecera opcional:

  | Parametro | Pestaña | Grupo |
  |---|---|---|
  | Nivel | Elemento | General |
  | Tipo de sistema | | MEP |

  *Pestaña* es opcional: limita la búsqueda a esa pestaña de Propiedades (`Elemento`, `Tipo de Revit`…). Vacía =
  cualquier pestaña. Sin cabecera: 1.ª columna parámetro, 2.ª pestaña, 3.ª grupo.
* **TXT** con un parámetro por línea.

Ejemplo: [`ejemplos/lista-ejemplo.csv`](ejemplos/lista-ejemplo.csv).

La lista se copia a `%AppData%\EMASY\NavisworksParametros\` y se recuerda al abrir Navisworks. En la pestaña
**Lista** del panel marcas cuáles quieres ver.

## Pestañas del panel

* **Propiedades**: parámetro, valor y pestaña donde se encontró, para la selección actual. Con varios elementos
  muestra el valor común o "‹n valores distintos›". **Exportar CSV** saca una tabla elemento × parámetro.
  Si lo seleccionado no tiene un parámetro (p. ej. la geometría), se toma del nivel superior más cercano del árbol
  que sí lo tenga.
* **Lista**: buscar y marcar/desmarcar parámetros.
* **Conjuntos**:
  1. Elige el parámetro, el ámbito (todo el modelo o la selección actual) y el nombre de la carpeta.
  2. **Analizar valores**: lista cada valor con el número de elementos (doble clic = seleccionarlos).
  3. Marca los valores que quieras y **Crear conjuntos**.

  Por defecto se crean **conjuntos de búsqueda** (condición *pestaña / parámetro = valor*), que se actualizan
  solos cuando cambia el modelo. Si se desmarca, se guardan los elementos actuales. Si la carpeta ya existe, se
  reemplaza.

## Notas

* Navisworks no conserva el GUID de los parámetros compartidos de Revit: se busca por **nombre**.
* Longitudes, áreas y volúmenes se muestran en las unidades del documento de Navisworks.

## Compilar

```bash
./build-zip.sh   # compila 2023-2027: dist/EMASY-NavisParametros.zip y dist/EMASY-NavisParametros-Setup.exe
```
