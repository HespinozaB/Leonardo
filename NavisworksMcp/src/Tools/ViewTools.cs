using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace NavisworksMcp.Tools;

internal static class ViewTools
{
	public static object ZoomTo(Args a)
	{
		Items items = Items.ForModel();
		ModelItemCollection targets = items.Targets(a);
		if (a.Bool("select", true))
		{
			items.Doc.CurrentSelection.CopyFrom(targets);
		}

		ZoomToBox(items.Doc, targets.BoundingBox());
		return new JObj().Set("items", targets.Count).Set("bounding_box", Items.Box(targets.BoundingBox()));
	}

	public static void ZoomToBox(Document doc, BoundingBox3D box)
	{
		if (box == null || box.IsEmpty)
		{
			throw new ToolException("Los elementos no tienen geometría a la que acercarse.");
		}

		Viewpoint viewpoint = doc.CurrentViewpoint.CreateCopy();
		viewpoint.ZoomBox(box);
		doc.CurrentViewpoint.CopyFrom(viewpoint);
	}

	public static object ViewHome(Args a)
	{
		Items items = Items.ForModel();
		items.Doc.ActiveView.LookFromFrontRightTop();
		return new JObj().Set("view", "front-right-top");
	}

	public static object CaptureView(Args a)
	{
		Items items = Items.ForModel();
		int width = a.Int("width", 1024, 64, 4096);
		int height = a.Int("height", 768, 64, 4096);
#if NW2023
		using (System.Drawing.Bitmap bitmap = items.Doc.ActiveView.GenerateImage(ImageGenerationStyle.ScenePlusOverlay, width, height))
#else
		using (System.Drawing.Bitmap bitmap = items.Doc.ActiveView.GenerateImage(ImageGenerationStyle.ScenePlusOverlay, width, height, true))
#endif
		{
			if (bitmap == null)
			{
				throw new ToolException("Navisworks no pudo generar la imagen de la vista.");
			}

			string savePath = a.Str("save_path");
			if (savePath != null)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(savePath)));
				bitmap.Save(savePath, System.Drawing.Imaging.ImageFormat.Png);
			}

			using (var png = new MemoryStream())
			{
				bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
				Viewpoint vp = items.Doc.CurrentViewpoint.CreateCopy();
				string info = Json.Write(new JObj()
					.Set("width", width)
					.Set("height", height)
					.Set("camera_position", Items.Point(vp.Position))
					.Set("saved_to", savePath));
				return ToolResult.Text(info).AddImage(png.ToArray());
			}
		}
	}

	// ----------------------------------------------------------------- puntos de vista

	public static object ListViewpoints(Args a)
	{
		Document doc = NwApp.ActiveDocument ?? throw new ToolException("No hay documento abierto.");
		var list = new List<object>();
		Walk(doc.SavedViewpoints.RootItem, "", (path, item) =>
		{
			list.Add(new JObj()
				.Set("path", path)
				.Set("name", item.DisplayName)
				.Set("type", item is SavedViewpoint ? "viewpoint" : item is GroupItem ? "folder" : item.GetType().Name)
				.Set("guid", item.Guid.ToString()));
		});
		return new JObj().Set("count", list.Count).Set("viewpoints", list);
	}

	public static object ApplyViewpoint(Args a)
	{
		Document doc = NwApp.ActiveDocument ?? throw new ToolException("No hay documento abierto.");
		SavedItem item = FindSaved(doc.SavedViewpoints.RootItem, a.Required("name"));
		if (!(item is SavedViewpoint viewpoint))
		{
			throw new ToolException("No se encontró el punto de vista: " + a.Str("name") + ". Usa list_viewpoints.");
		}

		doc.SavedViewpoints.CurrentSavedViewpoint = viewpoint;
		return new JObj().Set("applied", viewpoint.DisplayName);
	}

	public static object SaveViewpoint(Args a)
	{
		Document doc = NwApp.ActiveDocument ?? throw new ToolException("No hay documento abierto.");
		string name = a.Required("name");
		var viewpoint = new SavedViewpoint(doc.CurrentViewpoint.CreateCopy()) { DisplayName = name };
		doc.SavedViewpoints.AddCopy(viewpoint);
		return new JObj().Set("saved", name);
	}

	// ----------------------------------------------------------------- conjuntos de selección

	public static object ListSelectionSets(Args a)
	{
		Document doc = NwApp.ActiveDocument ?? throw new ToolException("No hay documento abierto.");
		var list = new List<object>();
		Walk(doc.SelectionSets.RootItem, "", (path, item) =>
		{
			var o = new JObj().Set("path", path).Set("name", item.DisplayName);
			if (item is SelectionSet set)
			{
				o.Set("type", set.HasSearch ? "search_set" : "selection_set");
			}
			else
			{
				o.Set("type", "folder");
			}

			list.Add(o);
		});
		return new JObj().Set("count", list.Count).Set("selection_sets", list);
	}

	public static object UseSelectionSet(Args a)
	{
		Items items = Items.ForModel();
		SavedItem saved = FindSaved(items.Doc.SelectionSets.RootItem, a.Required("name"));
		if (!(saved is SelectionSet set))
		{
			throw new ToolException("No se encontró el conjunto: " + a.Str("name") + ". Usa list_selection_sets.");
		}

		ModelItemCollection found = set.GetSelectedItems(items.Doc);
		if (a.Bool("select", true))
		{
			items.Doc.CurrentSelection.CopyFrom(found);
		}

		return items.List(found, a.Int("max_results", 100, 0, 5000));
	}

	public static object CreateSelectionSet(Args a)
	{
		Items items = Items.ForModel();
		string name = a.Required("name");
		SelectionSet set;
		Args searchSpec = a.Obj("search");
		if (searchSpec != null && a.Bool("as_search_set", false))
		{
			// Conjunto de búsqueda: se reevalúa cuando cambia el modelo.
			set = new SelectionSet(items.BuildSearch(searchSpec));
		}
		else
		{
			set = new SelectionSet(items.Targets(a));
		}

		set.DisplayName = name;
		items.Doc.SelectionSets.AddCopy(set);
		return new JObj().Set("created", name).Set("type", set.HasSearch ? "search_set" : "selection_set");
	}

	// ----------------------------------------------------------------- archivos

	public static object OpenFile(Args a)
	{
		string path = a.Required("path");
		if (!File.Exists(path))
		{
			throw new ToolException("No existe el archivo: " + path);
		}

		Document doc = NwApp.ActiveDocument;
		bool ok = a.Bool("append", false) ? doc.TryAppendFile(path) : doc.TryOpenFile(path);
		if (!ok)
		{
			throw new ToolException("Navisworks no pudo abrir el archivo: " + path);
		}

		return ModelTools.DocumentInfo(a);
	}

	public static object SaveFile(Args a)
	{
		Document doc = NwApp.ActiveDocument ?? throw new ToolException("No hay documento abierto.");
		string path = a.Required("path");
		string ext = Path.GetExtension(path).ToLowerInvariant();
		if (ext != ".nwd" && ext != ".nwf")
		{
			throw new ToolException("La ruta debe terminar en .nwd o .nwf.");
		}

		if (File.Exists(path) && !a.Bool("overwrite", false))
		{
			throw new ToolException("El archivo ya existe; pasa overwrite=true para reemplazarlo.");
		}

		doc.SaveFile(path);
		return new JObj().Set("saved", path);
	}

	// ----------------------------------------------------------------- utilidades

	private static void Walk(GroupItem group, string prefix, Action<string, SavedItem> visit)
	{
		if (group == null)
		{
			return;
		}

		foreach (SavedItem child in group.Children)
		{
			string path = prefix.Length == 0 ? child.DisplayName : prefix + "/" + child.DisplayName;
			visit(path, child);
			if (child is GroupItem sub)
			{
				Walk(sub, path, visit);
			}
		}
	}

	/// <summary>Busca por ruta ("Carpeta/Nombre"), por nombre exacto o por GUID.</summary>
	private static SavedItem FindSaved(GroupItem root, string name)
	{
		var all = new List<(string Path, SavedItem Item)>();
		Walk(root, "", (path, item) => all.Add((path, item)));
		return all.FirstOrDefault(x => string.Equals(x.Path, name, StringComparison.OrdinalIgnoreCase)).Item
			?? all.FirstOrDefault(x => string.Equals(x.Item.DisplayName, name, StringComparison.OrdinalIgnoreCase)).Item
			?? all.FirstOrDefault(x => string.Equals(x.Item.Guid.ToString(), name, StringComparison.OrdinalIgnoreCase)).Item;
	}
}
