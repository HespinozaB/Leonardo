# EMASY · Membrete As-Built (Revit 2024)

Addin hermano de *EMASY DWG Tools* y *EMASY Parámetros*: aparece en la pestaña **EMASY**, panel **As-Built**, botón **Membrete As-Built**.

Pasa los planos a As-Built en un solo paso. Todo se aplica en **una sola operación** (Ctrl+Z la deshace) y antes puedes ver una **vista previa real (calca)** de la hoja.

## Pestañas

## Novedades 1.8 (sin vistas previas automáticas)
* Ya no se genera ninguna vista previa al pasar de un paso a otro: Membrete, Ocultar y Revisar ocupan toda la ventana y son instantáneos.
* Etiqueta: se elige un **criterio de ubicación** ("Arriba a la derecha del membrete, a 15 mm del borde" o "Posición libre X, Y desde la esquina inferior izquierda del membrete").
* **"Ubicar en el plano (opcional)"**: solo si lo activas se genera UNA imagen de la hoja (una vez por hoja, sin aplicar nada) para arrastrar la etiqueta; moverla o cambiar su tamaño ya no vuelve a generar nada.
* Ocultar: la lista de tablas sale de todas las hojas marcadas sin exportar imágenes (clic en un nombre para tomarlo).
* Se quitó "Seleccionar en el plano" del paso Membrete (usa "Elegir más parámetros").

## Novedades 1.7 (vista previa rápida)
* La vista previa y "Seleccionar en el plano" ya no dibujan las vistas de modelo de la hoja (plantas, cortes, detalles): se muestran como recuadros grises con su nombre. Es lo que más tiempo tomaba. Marca **"Ver dibujos (lento)"** si quieres verlas.
* La ventana se pinta completa antes de generar la vista previa (ya no queda a medio dibujar).
* El título de la ventana muestra la versión (por ejemplo "Membrete As-Built 1.7") para confirmar que la instalación se actualizó.
* Solo AB en la tabla de revisiones: si la tabla del membrete no se puede filtrar, las nubes de revisiones anteriores de la hoja pasan a la revisión nueva (quedan ocultas), así R01, R02… dejan de aparecer.

## Novedades 1.6
* **Ocultar revisiones anteriores (solo dejar la nueva)** reemplaza a "Ocultar nubes" y "Ocultar etiquetas": quita R01, R02… de las hojas marcadas para que la tabla de revisiones muestre solo AB, y oculta nubes y etiquetas de revisión. Si una revisión anterior sigue en la hoja porque tiene nubes, se filtra la tabla de revisiones del membrete para mostrar solo AB (afecta a las hojas con ese membrete).
* Tablas: el criterio es **"contiene"** (sin importar mayúsculas ni tildes). Se reconocen también leyendas y vistas de dibujo colocadas, y las tablas que Revit no sabe medir aparecen en la lista igualmente.
* Para elegir una tabla: clic en el plano (gana el recuadro más pequeño bajo el cursor) o clic en la lista "En la hoja". Si haces clic donde no hay tabla de Revit, se avisa (suele ser dibujo del membrete).

## Novedades 1.5
* **Nueva revisión en lugar de reemplazar**: el paso Membrete crea una revisión nueva (Rev N° AB · Fecha · Descripción As Built) y la agrega a las hojas marcadas. R01 y las revisiones anteriores se mantienen en la tabla.
* Si ya existe una revisión con la misma fecha y descripción (por haber aplicado antes), se reutiliza: no se duplica.
* Ya no se reemplazan valores en los parámetros por coincidencia; otros datos del membrete se cambian con "Elegir más parámetros" o "Seleccionar en el plano".

## Novedades 1.4 (velocidad con muchos planos)
* Las posiciones del membrete y las tablas a ocultar se calculan **antes** de cambiar nada. Antes se medía cada hoja después de modificarla, lo que obligaba a Revit a regenerar el modelo una vez por plano (el tiempo crecía muchísimo con varios planos).
* Etiquetas y tablas se buscan solo en las hojas marcadas (filtro por hoja propietaria), y las etiquetas anteriores se borran de una sola vez.
* Las puntas de flecha se leen del modelo solo al abrir su lista.
* Al abrir solo se lee la revisión vigente de cada hoja.
* Mientras aplica, abajo se ve en qué fase va, y el resumen final incluye los **tiempos** de cada fase.

## Novedades 1.3
* **Más rápido con muchos planos**: los membretes, tablas y textos se buscan una sola vez en todo el modelo (antes se recorría cada hoja varias veces, lo que en modelos grandes tardaba muchísimo). Si una hoja falla, las demás se aplican igual y el resumen lo indica.
* **Seleccionar en el plano** usa pocas exportaciones (búsqueda binaria): 30 parámetros → 6 exportaciones en lugar de 30.
* Vista previa más nítida (~4,5 px por mm de papel, suavizada al hacer zoom) y guardada en memoria: ir y volver entre pasos no vuelve a generarla.
* En el paso Membrete la vista previa no muestra la etiqueta AS-BUILT; "Ir a la etiqueta" solo aparece en el paso Etiqueta.
* Plantilla, Importar y Exportar están en la barra de abajo (paso 1).

## Asistente en 5 pasos
Abajo siempre: **◀ Atrás · Siguiente ▶ · Cerrar**. Desde el paso 2 la hoja se ve a la derecha (vista previa real: los cambios se aplican en memoria, se exporta la imagen y se deshacen).

1. **Hojas**: marca los planos. Abajo: **Plantilla** (las guardadas), **Importar…** y **Exportar…** la configuración (`.asbuilt.xml`).
2. **Membrete – Nueva revisión**: Rev N°, Fecha y Descripción de la revisión que se **agrega** a las hojas (las anteriores se mantienen).
   * **+ Elegir más parámetros**: agrega otros parámetros del membrete a la lista (se quitan con ✕).
   * **Seleccionar en el plano**: ubica en la hoja dónde se ve cada parámetro (los vacía uno a uno en memoria y compara imágenes; el modelo no cambia) y los dibuja en azul. Encierra con un recuadro o haz clic en los que quieras cambiar: se agregan a la lista (en naranja).
   * La revisión nueva recibe su propia secuencia con un solo valor ("AB"), así se numera exactamente AB.
3. **Etiqueta AS-BUILT**: se coloca y se **arrastra libremente** en la hoja; desde la **esquina rosa** se cambia su tamaño (o escribe Tamaño, X, Y). Debajo, el formato del tipo de texto (fuente, color, N/K/S, factor de anchura, borde, fondo, grosor, desfase, flecha, tabulación).
4. **Ocultar elementos**: nubes de revisión · etiquetas de revisión · **tablas cuyo nombre contenga…** (escribe el criterio o **Elegir en el plano** y haz clic en una tabla; en rojo las que se ocultan y la lista dice cuáles). La tabla de revisiones que vive dentro del membrete no se puede ocultar sola: se vacía (sin título, encabezados ni filas), lo que afecta a las hojas con ese membrete.
5. **Revisar y aplicar**: resumen + vista previa de todo. **Aplicar** (sigue abierto), **Aplicar y cerrar**, **Cerrar** y **Exportar plantilla…** (queda en `%AppData%\EMASY\AsBuilt\Plantillas` y aparece en el paso 1).

## Vista previa (calca)
Panel derecho, botón **Vista previa (calca)**: aplica todos los cambios a la hoja elegida dentro de un grupo de transacciones, exporta la hoja como imagen y **deshace todo** (el modelo no cambia). Rueda = zoom, arrastrar = mover, doble clic = ajustar, **Ir al texto** encuadra el AS-BUILT. Si Revit no puede simular los cambios, muestra la hoja actual con el texto dibujado encima (aproximado).

## Instalar
Ejecuta `EMASY-AsBuilt-2024-Setup.exe` con Revit cerrado (no necesita administrador). Copia `EMASY-AsBuilt.addin` y `EMASY-AsBuilt-2024/` a `%AppData%\Autodesk\Revit\Addins\2024`, quita el bloqueo de Windows y no toca los demás addins EMASY.

## Compilar
```bash
./build-zip.sh      # dist/EMASY-AsBuilt-2024.zip y dist/EMASY-AsBuilt-2024-Setup.exe
```
Requiere el SDK de .NET (net48 / Revit 2024).
