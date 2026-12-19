# EMASY · Membrete As-Built (Revit 2024)

Addin hermano de *EMASY DWG Tools* y *EMASY Parámetros*: aparece en la pestaña **EMASY**, panel **As-Built**, botón **Membrete As-Built**.

Pasa los planos a As-Built en un solo paso. Todo se aplica en **una sola operación** (Ctrl+Z la deshace) y antes puedes ver una **vista previa real (calca)** de la hoja.

## Pestañas

## Novedades 1.1
* **Texto libre**: en la vista previa el texto AS-BUILT se **arrastra con el ratón** al lugar que quieras; al soltarlo se regenera la vista previa y la posición queda en X/Y (mm desde la esquina inferior izquierda del membrete), igual para todas las hojas.
* **Valor actual elegible**: Rev N°, Fecha y Descripción se eligen de una lista con los valores del modelo (revisiones y parámetros) y arrancan con la revisión vigente de la hoja.
* Ventana más ordenada y con menos texto (las explicaciones están en los globos de ayuda).
* Opción para **quitar las demás revisiones de las hojas** (tabla de control de cambios).

### 1. Hojas
Marca los planos que pasan a As-Built (buscar, todas, ninguna, solo la activa). Al seleccionar uno se usa para la vista previa.

### 2. Membrete
* **Reemplazar valores** (como en la imagen de referencia), cada fila se puede activar o desactivar:

  | Campo | Valor actual | Valor nuevo |
  |---|---|---|
  | Rev N° | R01 | AB |
  | Fecha | 22/06/2026 | 09/02/2027 |
  | Descripción | EMITIDO PARA APROBACIÓN | As Built |

  Se reemplaza en los parámetros de la hoja y del membrete que tengan ese valor (no distingue mayúsculas ni tildes). Los que coinciden se ven en **amarillo** en la tabla de parámetros.
* **Revisiones de Revit**: la tabla *Rev N° / Fecha / Descripción* suele salir de las revisiones del proyecto. Opciones:
  * **Modificar la revisión que coincide** (la que en la hoja se numera R01, o tiene esa fecha o descripción): cambia su fecha y descripción, y para que se numere **AB** le asigna una secuencia alfanumérica `EMASY As-Built AB`. Si estaba emitida se libera, se edita y se vuelve a emitir.
  * **Agregar una revisión nueva** con los valores nuevos y añadirla a las hojas marcadas.
  * **No modificar** las revisiones.
* **Parámetros del membrete (por elegir)**: todos los parámetros editables de la hoja, del membrete (ejemplar) y del tipo de membrete, con su valor actual. Escribe el valor nuevo (se marca solo) y se aplica a todas las hojas marcadas. Los de **tipo** cambian en todas las hojas que usan ese tipo.

### 3. Texto AS-BUILT
Crea o actualiza el tipo de texto **AS-BUILT** con las propiedades de la imagen (si el tipo ya existe en el modelo, la ventana carga sus valores):

| Propiedad | Valor por defecto |
|---|---|
| Color | Rojo (255,0,0) |
| Grosor de línea | 2 |
| Fondo | Transparente |
| Mostrar borde | Sí |
| Desfase de línea directriz/borde | 0.05 mm |
| Punta de flecha de directriz | eBIM - Flecha Llena 30 Grados |
| Tipo de letra | @Arial Unicode MS |
| Tamaño de texto | **3.5 mm** |
| Distancia de tabulación | 6 mm |
| Negrita / Cursiva / Subrayado | Sí / No / No |
| Factor de anchura | 0.9 |

Coloca el texto en cada hoja desde una esquina del membrete (o el centro) con márgenes hacia dentro en mm, y puede borrar los textos AS-BUILT anteriores de la hoja para no duplicarlos. Una **muestra a tamaño real** ayuda a confirmar el tamaño.

> Nota: en Windows las fuentes que empiezan por `@` son las de escritura vertical. Se deja `@Arial Unicode MS` porque es lo que tiene el tipo de referencia; si en la vista previa el texto sale girado, elige `Arial Unicode MS` o `Arial`.

### 4. Ocultar (por elegir)
* **Parámetros Sí/No del membrete** (visibilidad): marcado = Sí, desmarcado = No. Para ocultar la tabla de control de cambios desmarca su parámetro (p. ej. *Mostrar tabla de revisiones*). Solo se cambian los que toques.
* **Subcategorías del membrete**: se ocultan en la Visibilidad/Gráficos de las hojas (útil si la tabla u otra parte del membrete está en su propia subcategoría).
* **Nubes de revisión**: oculta nubes y etiquetas de todas las revisiones (*Mostrar: Ninguno*) y, además, las categorías *Nubes de revisión* y *Etiquetas de nube de revisión* en las hojas y sus vistas (si una vista usa plantilla se cambia la plantilla).

## Vista previa (calca)
Panel derecho, botón **Vista previa (calca)**: aplica todos los cambios a la hoja elegida dentro de un grupo de transacciones, exporta la hoja como imagen y **deshace todo** (el modelo no cambia). Rueda = zoom, arrastrar = mover, doble clic = ajustar, **Ir al texto** encuadra el AS-BUILT. Si Revit no puede simular los cambios, muestra la hoja actual con el texto dibujado encima (aproximado).

## Instalar
Ejecuta `EMASY-AsBuilt-2024-Setup.exe` con Revit cerrado (no necesita administrador). Copia `EMASY-AsBuilt.addin` y `EMASY-AsBuilt-2024/` a `%AppData%\Autodesk\Revit\Addins\2024`, quita el bloqueo de Windows y no toca los demás addins EMASY.

## Compilar
```bash
./build-zip.sh      # dist/EMASY-AsBuilt-2024.zip y dist/EMASY-AsBuilt-2024-Setup.exe
```
Requiere el SDK de .NET (net48 / Revit 2024).
