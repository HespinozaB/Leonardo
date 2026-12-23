# EMASY · Parámetros compartidos (Revit 2027)

Addin hermano de *EMASY Parámetros*: pestaña **EMASY**, panel **Parámetros**, botón **Parámetros Compartidos**.

Muestra **todos los parámetros compartidos** (los del archivo `.txt` configurado en Revit y los ya vinculados al proyecto) en
**una tabla tipo Excel**. Cada fila es un parámetro; marcar **Activo** lo vincula al proyecto. Nada toca el modelo hasta
pulsar **Aplicar cambios** (una sola transacción, se deshace con Ctrl+Z en Revit).

| Activo | Estado | Nombre | Grupo (archivo) | Tipo de dato | Tipo / Ejemplar | Agrupar en | Categorías | Varía entre grupos | Visible | Editable por usuario | Descripción | GUID |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| ☑ | ✚ Nuevo + activar | EMASY_Código | EMASY | Texto | Ejemplar | Datos de identidad | Muros; Puertas | ☐ | ☑ | ☑ | Código de partida | |

* **Activo ☑** → al aplicar: si no existe en el archivo, se crea; luego se vincula a las categorías de la fila.
* **Activo ☐** en uno que estaba vinculado → se quita del proyecto (pide confirmación: se pierden sus valores).
* En los ya vinculados se puede cambiar **Tipo/Ejemplar**, **Agrupar en**, **Categorías** y **Varía entre grupos**.
* **Nombre, tipo de dato, GUID, visible, editable y descripción** quedan fijos (gris) una vez creados en el archivo: la API
  de Revit no permite cambiarlos.
* Una fila nueva **inactiva** solo se crea en el archivo (queda lista para activarla después).

Columna **Estado**: verde = activo · azul = nuevo · amarillo = con cambios · rojo = con error (pasa el ratón para ver el
motivo: falta nombre, nombre repetido, sin categorías, categoría desconocida…).

## Trabajar como en Excel

| Atajo | Acción |
|---|---|
| Ctrl+V | Pegar desde Excel desde la celda actual (crea filas si faltan). Si lo copiado trae encabezados, pega por nombre de columna. Un valor sobre varias celdas seleccionadas las rellena todas. |
| Ctrl+C | Copiar celdas (casillas como Sí/No) |
| Ctrl+D | Rellenar hacia abajo la selección |
| Supr | Borrar el texto de las celdas seleccionadas |
| Ctrl+Z | Deshacer (pegar, rellenar, editar…) |
| Espacio | Alternar todas las casillas seleccionadas de esa columna |
| Ctrl+Espacio | Activar / desactivar las filas seleccionadas |
| Ctrl+Shift+D | Duplicar filas como parámetros nuevos |
| Ctrl+F / Ctrl+S | Buscar / Aplicar cambios |
| Doble clic en Categorías | Elegir categorías (con búsqueda y filtro Modelo/Anotación) |

* El botón **Categorías…** asigna categorías a **todas las filas seleccionadas** (Reemplazar / Añadir / Quitar).
* **Categorías** se pueden escribir o pegar separadas por `;` (`Muros; Puertas; Ventanas`); también acepta el nombre
  de la API (`OST_Walls`). Se normalizan al escribirlas.
* **Tipo de dato** acepta español o inglés: `Texto`, `Longitud`, `Sí/No`, `Integer`, `Area`, `Caudal [Mecánica]`…
* **Agrupar en** acepta la etiqueta (`Datos de identidad`) o el identificador (`PG_IDENTITY_DATA`).
* Clic en un encabezado ordena; el buscador y el filtro (Activos, Nuevos, Con cambios, Con errores…) acotan la tabla.

## Importar / exportar

* **Exportar…** guarda la tabla visible como `.xlsx` (encabezado con filtro y fila fija) o `.csv` (`;`, UTF-8). Sirve de plantilla.
* **Importar Excel/CSV…** lee la primera hoja de un `.xlsx` o un `.csv` con encabezados (los mismos de la tabla; también
  en inglés: Name, Data type, Categories…). Cada fila se empareja por **GUID** o **Nombre**; si no existe se añade como
  nueva. Las celdas vacías no cambian nada, así que se puede importar solo `Nombre + Categorías`, por ejemplo.

## Archivo de parámetros compartidos

Arriba se muestra el archivo que usa Revit. **Abrir…** elige otro y **Nuevo…** crea uno vacío (es el mismo ajuste que
*Gestionar → Parámetros compartidos*). Si se van a crear parámetros y no hay archivo, al aplicar ofrece crearlo o elegirlo.
Los parámetros vinculados al proyecto que no están en el archivo actual aparecen en el grupo `(solo en el proyecto)`.

## Compilar

```bash
./build-zip.sh      # dist/EMASY-ParamCompartidos-2027.zip y dist/EMASY-ParamCompartidos-2027-Setup.exe
```

Requiere el SDK de .NET 10 (Revit 2027 corre sobre .NET 10; referencias `Nice3point.Revit.Api.*` 2027). El instalador
copia `EMASY-ParamCompartidos.addin` y `EMASY-ParamCompartidos-2027/` a `%AppData%\Autodesk\Revit\Addins\2027` y no toca
los demás addins de EMASY.
