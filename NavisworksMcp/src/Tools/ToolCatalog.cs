using System.Collections.Generic;
using static NavisworksMcp.Tools.S;

namespace NavisworksMcp.Tools;

internal static class ToolCatalog
{
	public static List<ToolDef> All() => new List<ToolDef>
	{
		// ------------------------------------------------------------- documento y modelo
		new ToolDef
		{
			Name = "get_document_info",
			Title = "Información del documento",
			Description = "Archivo abierto, unidades, modelos cargados (con su id), nº de elementos seleccionados, caja envolvente, puntos de vista y conjuntos guardados.",
			ReadOnly = true,
			InputSchema = Object(),
			Handler = ModelTools.DocumentInfo,
		},
		new ToolDef
		{
			Name = "get_model_tree",
			Title = "Árbol del modelo",
			Description = "Recorre el árbol de selección de Navisworks. Sin item_id empieza en la raíz de cada modelo. Devuelve id, nombre, tipo y si tiene geometría de cada nodo.",
			ReadOnly = true,
			InputSchema = Object(
				P("item_id", Str("Nodo desde el que empezar (p. ej. \"0/2\"). Por defecto, las raíces de los modelos.")),
				P("depth", Int("Niveles a bajar.", 1, 0, 6)),
				P("max_children", Int("Máximo de hijos por nodo.", 100, 1, 2000))),
			Handler = ModelTools.ModelTree,
		},
		new ToolDef
		{
			Name = "get_selection",
			Title = "Selección actual",
			Description = "Elementos seleccionados ahora mismo en Navisworks (opcionalmente con sus propiedades).",
			ReadOnly = true,
			InputSchema = Object(
				P("max_results", Int("Máximo de elementos a devolver.", 100, 1, 2000)),
				P("include_properties", Bool("Incluir las propiedades de cada elemento.", false)),
				P("categories", StrArray("Solo estas categorías de propiedades (nombre visible o interno)."))),
			Handler = ModelTools.Selection,
		},
		new ToolDef
		{
			Name = "get_item_properties",
			Title = "Propiedades de elementos",
			Description = "Todas las propiedades (por categoría) de los elementos indicados por item_ids, search o la selección actual.",
			ReadOnly = true,
			InputSchema = Object(With(Targets("consultar"),
				P("categories", StrArray("Solo estas categorías (p. ej. \"Elemento\", \"Revit Type\").")),
				P("include_bounding_box", Bool("Añadir la caja envolvente de cada elemento.", false)),
				P("max_results", Int("Máximo de elementos.", 20, 1, 500)))),
			Handler = ModelTools.ItemProperties,
		},
		new ToolDef
		{
			Name = "list_property_names",
			Title = "Categorías y propiedades disponibles",
			Description = "Lista las categorías y propiedades que tienen los elementos (nombre visible e interno, con un valor de ejemplo). Úsala antes de search_items o summarize_property para saber qué nombres usar.",
			ReadOnly = true,
			InputSchema = Object(With(Targets("examinar"),
				P("sample_size", Int("Elementos a examinar.", 50, 1, 2000)))),
			Handler = ModelTools.PropertyNames,
		},
		new ToolDef
		{
			Name = "search_items",
			Title = "Buscar elementos",
			Description = "Busca elementos por propiedades, como \"Buscar elementos\" de Navisworks. Todas las condiciones deben cumplirse (AND); para un OR haz varias búsquedas y usa select_items con mode=add.",
			ReadOnly = false,
			InputSchema = Object(
				P("name_contains", Str("Atajo: el nombre del elemento contiene este texto.")),
				P("conditions", ((JObj)((JObj)SearchSpec("")["properties"])["conditions"])),
				P("within_item_ids", StrArray("Buscar solo dentro de estos elementos.")),
				P("prune_below_match", Bool("Si un elemento coincide, no devolver además sus descendientes.", true)),
				P("select", Bool("Seleccionar en Navisworks los elementos encontrados.", false)),
				P("include_properties", Bool("Incluir propiedades de cada resultado.", false)),
				P("categories", StrArray("Con include_properties: solo estas categorías.")),
				P("max_results", Int("Máximo de resultados devueltos (el total se cuenta igualmente).", 100, 1, 5000))),
			Handler = ModelTools.SearchItems,
		},
		new ToolDef
		{
			Name = "summarize_property",
			Title = "Resumen / cuantificación por propiedad",
			Description = "Agrupa elementos por el valor de una propiedad y cuenta cuántos hay en cada grupo; opcionalmente suma otra propiedad numérica (longitud, área, volumen...) por grupo. Útil para mediciones.",
			ReadOnly = true,
			InputSchema = Object(With(Targets("resumir"),
				P("category", Str("Categoría de la propiedad para agrupar."), true),
				P("property", Str("Propiedad para agrupar."), true),
				P("sum_category", Str("Categoría de la propiedad a sumar (por defecto la misma).")),
				P("sum_property", Str("Propiedad numérica a sumar por grupo (en unidades internas).")),
				P("all_items", Bool("Usar todos los elementos con geometría del documento en vez de item_ids/search/selección.", false)),
				P("max_groups", Int("Máximo de grupos.", 100, 1, 5000)))),
			Handler = ModelTools.SummarizeProperty,
		},

		// ------------------------------------------------------------- selección, visibilidad y apariencia
		new ToolDef
		{
			Name = "select_items",
			Title = "Seleccionar elementos",
			Description = "Cambia la selección de Navisworks: replace (por defecto), add, remove, clear o all.",
			InputSchema = Object(With(Targets("seleccionar"),
				P("mode", Enum("Cómo aplicar la selección.", "replace", "add", "remove", "clear", "all")))),
			Handler = ModelTools.Select,
		},
		new ToolDef
		{
			Name = "set_visibility",
			Title = "Ocultar / mostrar / aislar",
			Description = "hide oculta, unhide muestra (también sus padres), isolate oculta todo lo demás, unhide_all muestra todo.",
			InputSchema = Object(With(Targets("ocultar o mostrar"),
				P("action", Enum("Acción.", "hide", "unhide", "isolate", "unhide_all"), true))),
			Handler = ModelTools.Visibility,
		},
		new ToolDef
		{
			Name = "set_appearance",
			Title = "Color y transparencia",
			Description = "Cambia el color y/o la transparencia de elementos (como \"Modificación de apariencia\"), o los restablece.",
			InputSchema = Object(With(Targets("colorear"),
				P("color", Str("#RRGGBB, \"R,G,B\" o un nombre: rojo, verde, azul, amarillo, naranja, morado, cian, magenta, gris, blanco, negro...")),
				P("transparency", Num("Transparencia 0-100.")),
				P("reset", Bool("Restablecer la apariencia de estos elementos.", false)),
				P("reset_all", Bool("Restablecer la apariencia de todo el modelo.", false)))),
			Handler = ModelTools.Appearance,
		},

		// ------------------------------------------------------------- vista
		new ToolDef
		{
			Name = "zoom_to_items",
			Title = "Encuadrar elementos",
			Description = "Ajusta la cámara para ver los elementos (y por defecto los selecciona).",
			InputSchema = Object(With(Targets("encuadrar"),
				P("select", Bool("Seleccionarlos también.", true)))),
			Handler = ViewTools.ZoomTo,
		},
		new ToolDef
		{
			Name = "view_home",
			Title = "Vista general",
			Description = "Vista isométrica desde frente-derecha-arriba.",
			InputSchema = Object(),
			Handler = ViewTools.ViewHome,
		},
		new ToolDef
		{
			Name = "capture_view",
			Title = "Captura de la vista",
			Description = "Devuelve una imagen PNG de la vista 3D actual (para ver el resultado de los cambios). Opcionalmente la guarda en disco.",
			ReadOnly = true,
			InputSchema = Object(
				P("width", Int("Ancho en píxeles.", 1024, 64, 4096)),
				P("height", Int("Alto en píxeles.", 768, 64, 4096)),
				P("save_path", Str("Ruta .png donde guardarla además (opcional)."))),
			Handler = ViewTools.CaptureView,
		},
		new ToolDef
		{
			Name = "list_viewpoints",
			Title = "Puntos de vista guardados",
			Description = "Lista los puntos de vista guardados (con su ruta de carpetas).",
			ReadOnly = true,
			InputSchema = Object(),
			Handler = ViewTools.ListViewpoints,
		},
		new ToolDef
		{
			Name = "apply_viewpoint",
			Title = "Ir a punto de vista",
			Description = "Activa un punto de vista guardado (por ruta, nombre o GUID).",
			InputSchema = Object(P("name", Str("Ruta, nombre o GUID del punto de vista."), true)),
			Handler = ViewTools.ApplyViewpoint,
		},
		new ToolDef
		{
			Name = "save_viewpoint",
			Title = "Guardar punto de vista",
			Description = "Guarda la vista actual como punto de vista.",
			InputSchema = Object(P("name", Str("Nombre del nuevo punto de vista."), true)),
			Handler = ViewTools.SaveViewpoint,
		},

		// ------------------------------------------------------------- conjuntos
		new ToolDef
		{
			Name = "list_selection_sets",
			Title = "Conjuntos de selección",
			Description = "Lista los conjuntos de selección y de búsqueda.",
			ReadOnly = true,
			InputSchema = Object(),
			Handler = ViewTools.ListSelectionSets,
		},
		new ToolDef
		{
			Name = "use_selection_set",
			Title = "Usar conjunto de selección",
			Description = "Obtiene los elementos de un conjunto (y por defecto los selecciona).",
			InputSchema = Object(
				P("name", Str("Ruta, nombre o GUID del conjunto."), true),
				P("select", Bool("Seleccionarlos en Navisworks.", true)),
				P("max_results", Int("Máximo de elementos devueltos.", 100, 0, 5000))),
			Handler = ViewTools.UseSelectionSet,
		},
		new ToolDef
		{
			Name = "create_selection_set",
			Title = "Crear conjunto",
			Description = "Crea un conjunto de selección con item_ids/search/selección actual, o un conjunto de búsqueda (as_search_set) a partir de search.",
			InputSchema = Object(With(Targets("guardar en el conjunto"),
				P("name", Str("Nombre del conjunto."), true),
				P("as_search_set", Bool("Con search: guardar la búsqueda (se actualiza con el modelo) en vez de los elementos.", false)))),
			Handler = ViewTools.CreateSelectionSet,
		},

		// ------------------------------------------------------------- Clash Detective
		new ToolDef
		{
			Name = "list_clash_tests",
			Title = "Pruebas de conflictos",
			Description = "Pruebas de Clash Detective con su estado, tolerancia, última ejecución y nº de conflictos por estado (Navisworks Manage).",
			ReadOnly = true,
			InputSchema = Object(),
			Handler = ClashTools.ListTests,
		},
		new ToolDef
		{
			Name = "run_clash_tests",
			Title = "Ejecutar pruebas de conflictos",
			Description = "Ejecuta una prueba (test_name) o todas. Puede tardar en modelos grandes.",
			InputSchema = Object(P("test_name", Str("Prueba a ejecutar; si se omite, todas."))),
			Handler = ClashTools.RunTests,
		},
		new ToolDef
		{
			Name = "get_clash_results",
			Title = "Resultados de conflictos",
			Description = "Conflictos de una prueba: nombre, estado, distancia, centro y los dos elementos implicados.",
			ReadOnly = true,
			InputSchema = Object(
				P("test_name", Str("Nombre de la prueba."), true),
				P("status", StrArray("Filtrar por estado: New, Active, Reviewed, Approved, Resolved.")),
				P("include_items", Bool("Incluir los elementos implicados.", true)),
				P("max_results", Int("Máximo de conflictos devueltos.", 50, 1, 2000))),
			Handler = ClashTools.Results,
		},
		new ToolDef
		{
			Name = "focus_clash_result",
			Title = "Ir a un conflicto",
			Description = "Selecciona los dos elementos de un conflicto y encuadra la vista en ellos.",
			InputSchema = Object(
				P("test_name", Str("Nombre de la prueba."), true),
				P("result_name", Str("Nombre o GUID del conflicto (p. ej. \"Conflicto1\")."), true)),
			Handler = ClashTools.Focus,
		},
		new ToolDef
		{
			Name = "update_clash_result",
			Title = "Actualizar conflicto",
			Description = "Cambia el estado, el responsable o la descripción de un conflicto.",
			InputSchema = Object(
				P("test_name", Str("Nombre de la prueba."), true),
				P("result_name", Str("Nombre o GUID del conflicto."), true),
				P("status", Enum("Nuevo estado.", "New", "Active", "Reviewed", "Approved", "Resolved")),
				P("assigned_to", Str("Responsable.")),
				P("description", Str("Descripción."))),
			Handler = ClashTools.UpdateResult,
		},

		// ------------------------------------------------------------- archivos
		new ToolDef
		{
			Name = "open_file",
			Title = "Abrir / anexar archivo",
			Description = "Abre un archivo (.nwd, .nwf, .nwc, .rvt, .ifc, .dwg...) o lo anexa al documento actual con append=true.",
			InputSchema = Object(
				P("path", Str("Ruta completa del archivo en este equipo."), true),
				P("append", Bool("Anexar en vez de abrir.", false))),
			Handler = ViewTools.OpenFile,
		},
		new ToolDef
		{
			Name = "save_file",
			Title = "Guardar documento",
			Description = "Guarda el documento como .nwd o .nwf. No sobrescribe salvo overwrite=true.",
			InputSchema = Object(
				P("path", Str("Ruta de destino (.nwd o .nwf)."), true),
				P("overwrite", Bool("Permitir sobrescribir.", false))),
			Handler = ViewTools.SaveFile,
		},
	};
}
