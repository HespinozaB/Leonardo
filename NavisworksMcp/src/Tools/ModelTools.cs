using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace NavisworksMcp.Tools;

internal static class ModelTools
{
	public static object DocumentInfo(Args a)
	{
		Document doc = NwApp.ActiveDocument;
		var o = new JObj().Set("application", NwApp.Title);
		if (doc == null)
		{
			return o.Set("document", null);
		}

		o.Set("file", string.IsNullOrEmpty(doc.FileName) ? null : doc.FileName)
			.Set("title", doc.Title)
			.Set("is_empty", doc.IsClear)
			.Set("units", doc.Units.ToString());

		var models = new List<object>();
		for (int i = 0; i < doc.Models.Count; i++)
		{
			Model m = doc.Models[i];
			models.Add(new JObj()
				.Set("id", i.ToString(CultureInfo.InvariantCulture))
				.Set("name", m.RootItem?.DisplayName)
				.Set("file", m.FileName)
				.Set("source_file", m.SourceFileName)
				.Set("units", m.Units.ToString())
				.Set("creator", m.Creator));
		}

		o.Set("models", models);
		if (!doc.IsClear)
		{
			o.Set("selected_items", doc.CurrentSelection.SelectedItems.Count);
			o.Set("bounding_box", Items.Box(doc.GetBoundingBox(false)));
		}

		return o.Set("saved_viewpoints", CountSaved(doc.SavedViewpoints.RootItem))
			.Set("selection_sets", CountSaved(doc.SelectionSets.RootItem));
	}

	private static int CountSaved(GroupItem group) =>
		group == null ? 0 : group.Children.Sum(c => c is GroupItem g ? CountSaved(g) : 1);

	public static object ModelTree(Args a)
	{
		Items items = Items.ForModel();
		int depth = a.Int("depth", 1, 0, 6);
		int maxChildren = a.Int("max_children", 100, 1, 2000);
		string id = a.Str("item_id");

		IEnumerable<ModelItem> roots;
		if (id == null)
		{
			roots = items.Doc.Models.Select(m => m.RootItem);
		}
		else
		{
			ModelItem item = items.Resolve(id) ?? throw new ToolException("Id no encontrado: " + id);
			roots = new[] { item };
		}

		int budget = 5000;
		return new JObj().Set("tree", roots.Select(r => Node(items, r, depth, maxChildren, ref budget)).ToList());
	}

	private static JObj Node(Items items, ModelItem item, int depth, int maxChildren, ref int budget)
	{
		JObj node = items.Describe(item);
		budget--;
		if (depth <= 0 || budget <= 0)
		{
			return node;
		}

		var children = new List<object>();
		int total = 0;
		foreach (ModelItem child in item.Children)
		{
			total++;
			if (children.Count < maxChildren && budget > 0)
			{
				children.Add(Node(items, child, depth - 1, maxChildren, ref budget));
			}
		}

		node.Set("child_count", total).Set("children", children);
		if (children.Count < total)
		{
			node.Set("children_truncated", true);
		}

		return node;
	}

	public static object Selection(Args a)
	{
		Items items = Items.ForModel();
		ModelItemCollection selected = items.Doc.CurrentSelection.SelectedItems;
		JObj o = items.List(selected, a.Int("max_results", 100, 1, 2000), a.Bool("include_properties", false), a.StrList("categories"));
		return o.Set("bounding_box", selected.Count > 0 ? Items.Box(selected.BoundingBox()) : null);
	}

	public static object ItemProperties(Args a)
	{
		Items items = Items.ForModel();
		ModelItemCollection targets = items.Targets(a);
		JObj o = items.List(targets, a.Int("max_results", 20, 1, 500), true, a.StrList("categories"));
		if (a.Bool("include_bounding_box", false))
		{
			foreach (JObj item in (List<object>)o["items"])
			{
				item.Set("bounding_box", Items.Box(items.Resolve((string)item["id"]).BoundingBox()));
			}
		}

		return o;
	}

	public static object SearchItems(Args a)
	{
		Items items = Items.ForModel();
		ModelItemCollection found = items.Search(a);
		if (a.Bool("select", false))
		{
			items.Doc.CurrentSelection.CopyFrom(found);
		}

		JObj o = items.List(found, a.Int("max_results", 100, 1, 5000), a.Bool("include_properties", false), a.StrList("categories"));
		return a.Bool("select", false) ? o.Set("selected", true) : o;
	}

	public static object PropertyNames(Args a)
	{
		Items items = Items.ForModel();
		ModelItemCollection targets = items.Targets(a);
		int sample = a.Int("sample_size", 50, 1, 2000);
		var categories = new Dictionary<string, (string Internal, Dictionary<string, (string Internal, object Example, int Count)> Props)>();
		foreach (ModelItem item in targets.Take(sample))
		{
			foreach (PropertyCategory category in item.PropertyCategories)
			{
				if (!categories.TryGetValue(category.DisplayName, out var entry))
				{
					entry = (category.Name, new Dictionary<string, (string, object, int)>());
					categories[category.DisplayName] = entry;
				}

				foreach (DataProperty property in category.Properties)
				{
					string key = property.DisplayName ?? property.Name;
					entry.Props.TryGetValue(key, out var prev);
					entry.Props[key] = (property.Name, prev.Example ?? Items.Value(property.Value), prev.Count + 1);
				}
			}
		}

		return new JObj()
			.Set("items_examined", Math.Min(sample, targets.Count))
			.Set("categories", categories.Select(c => new JObj()
				.Set("category", c.Key)
				.Set("internal_name", c.Value.Internal)
				.Set("properties", c.Value.Props.Select(p => new JObj()
					.Set("name", p.Key)
					.Set("internal_name", p.Value.Internal)
					.Set("items_with_it", p.Value.Count)
					.Set("example", p.Value.Example)).ToList())).ToList());
	}

	public static object SummarizeProperty(Args a)
	{
		Items items = Items.ForModel();
		string category = a.Required("category");
		string property = a.Required("property");
		ModelItemCollection targets;
		if (a.Bool("all_items", false))
		{
			targets = new ModelItemCollection();
			targets.AddRange(items.Doc.Models.RootItemDescendantsAndSelf.Where(i => i.HasGeometry));
		}
		else
		{
			targets = items.Targets(a);
		}

		string sumCategory = a.Str("sum_category") ?? category;
		string sumProperty = a.Str("sum_property");

		var groups = new Dictionary<string, (int Count, double Sum, int Summed)>();
		int scanned = 0;
		int withoutValue = 0;
		foreach (ModelItem item in targets)
		{
			scanned++;
			DataProperty p = Find(item, category, property);
			if (p == null)
			{
				withoutValue++;
				continue;
			}

			string key = Convert.ToString(Items.Value(p.Value), CultureInfo.InvariantCulture) ?? "(vacío)";
			groups.TryGetValue(key, out var g);
			g.Count++;
			DataProperty s = sumProperty == null ? null : Find(item, sumCategory, sumProperty);
			if (s != null && s.Value != null && s.Value.IsAnyDouble)
			{
				g.Sum += s.Value.ToAnyDouble();
				g.Summed++;
			}

			groups[key] = g;
		}

		int maxGroups = a.Int("max_groups", 100, 1, 5000);
		var ordered = groups.OrderByDescending(g => g.Value.Count).ToList();
		return new JObj()
			.Set("items_scanned", scanned)
			.Set("items_without_property", withoutValue)
			.Set("distinct_values", groups.Count)
			.Set("groups", ordered.Take(maxGroups).Select(g =>
			{
				var o = new JObj().Set("value", g.Key).Set("count", g.Value.Count);
				if (sumProperty != null)
				{
					o.Set("sum_" + sumProperty, Math.Round(g.Value.Sum, 6)).Set("summed_items", g.Value.Summed);
				}

				return (object)o;
			}).ToList())
			.Set("groups_truncated", ordered.Count > maxGroups);
	}

	private static DataProperty Find(ModelItem item, string category, string property)
	{
		foreach (PropertyCategory c in item.PropertyCategories)
		{
			if (!string.Equals(c.DisplayName, category, StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(c.Name, category, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			foreach (DataProperty p in c.Properties)
			{
				if (string.Equals(p.DisplayName, property, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase))
				{
					return p;
				}
			}
		}

		return null;
	}

	public static object Select(Args a)
	{
		Items items = Items.ForModel();
		string mode = (a.Str("mode") ?? "replace").ToLowerInvariant();
		var current = items.Doc.CurrentSelection;
		if (mode == "clear")
		{
			current.Clear();
			return new JObj().Set("selected_items", 0);
		}

		if (mode == "all")
		{
			current.SelectAll();
			return new JObj().Set("selected_items", current.SelectedItems.Count);
		}

		ModelItemCollection targets = items.ResolveTargetsStrict(a);
		switch (mode)
		{
			case "replace":
				current.CopyFrom(targets);
				break;
			case "add":
				current.AddRange(targets);
				break;
			case "remove":
				foreach (ModelItem item in targets)
				{
					current.Remove(item);
				}

				break;
			default:
				throw new ToolException("mode debe ser replace, add, remove, clear o all.");
		}

		return new JObj().Set("affected_items", targets.Count).Set("selected_items", current.SelectedItems.Count);
	}

	public static object Visibility(Args a)
	{
		Items items = Items.ForModel();
		string action = a.Required("action").ToLowerInvariant();
		var models = items.Doc.Models;
		if (action == "unhide_all")
		{
			models.ResetAllHidden();
			return new JObj().Set("action", action);
		}

		ModelItemCollection targets = items.Targets(a);
		switch (action)
		{
			case "hide":
				models.SetHidden(targets, true);
				break;
			case "unhide":
				// Para que se vea, también deben estar visibles sus padres.
				var withAncestors = new ModelItemCollection();
				withAncestors.AddRange(targets.SelectMany(i => i.AncestorsAndSelf).Distinct());
				models.SetHidden(withAncestors, false);
				break;
			case "isolate":
				Isolate(items.Doc, targets);
				break;
			default:
				throw new ToolException("action debe ser hide, unhide, isolate o unhide_all.");
		}

		return new JObj().Set("action", action).Set("items", targets.Count);
	}

	/// <summary>Oculta todo lo que no sea los elementos dados, sus descendientes o sus antepasados.</summary>
	private static void Isolate(Document doc, ModelItemCollection targets)
	{
		var keep = new HashSet<ModelItem>(targets);
		var path = new HashSet<ModelItem>(targets.SelectMany(i => i.Ancestors));
		var hide = new ModelItemCollection();
		var stack = new Stack<ModelItem>(doc.Models.RootItems);
		while (stack.Count > 0)
		{
			ModelItem item = stack.Pop();
			if (keep.Contains(item))
			{
				continue;
			}

			if (path.Contains(item))
			{
				foreach (ModelItem child in item.Children)
				{
					stack.Push(child);
				}
			}
			else
			{
				hide.Add(item);
			}
		}

		doc.Models.ResetAllHidden();
		doc.Models.SetHidden(hide, true);
	}

	public static object Appearance(Args a)
	{
		Items items = Items.ForModel();
		var models = items.Doc.Models;
		if (a.Bool("reset_all", false))
		{
			models.ResetAllPermanentMaterials();
			return new JObj().Set("reset", "all");
		}

		ModelItemCollection targets = items.Targets(a);
		if (a.Bool("reset", false))
		{
			models.ResetPermanentMaterials(targets);
			return new JObj().Set("reset", targets.Count);
		}

		string colorText = a.Str("color");
		double? transparency = a.Double("transparency");
		if (colorText == null && transparency == null)
		{
			throw new ToolException("Indica color, transparency, reset o reset_all.");
		}

		if (colorText != null)
		{
			models.OverridePermanentColor(targets, ParseColor(colorText));
		}

		if (transparency != null)
		{
			models.OverridePermanentTransparency(targets, Math.Max(0, Math.Min(100, transparency.Value)) / 100.0);
		}

		return new JObj().Set("items", targets.Count).Set("color", colorText).Set("transparency", transparency);
	}

	private static readonly Dictionary<string, string> NamedColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		["red"] = "#FF0000", ["rojo"] = "#FF0000",
		["green"] = "#00B050", ["verde"] = "#00B050",
		["blue"] = "#0070C0", ["azul"] = "#0070C0",
		["yellow"] = "#FFD700", ["amarillo"] = "#FFD700",
		["orange"] = "#FF8C00", ["naranja"] = "#FF8C00",
		["purple"] = "#7030A0", ["morado"] = "#7030A0", ["violeta"] = "#7030A0",
		["cyan"] = "#00FFFF", ["cian"] = "#00FFFF",
		["magenta"] = "#FF00FF",
		["white"] = "#FFFFFF", ["blanco"] = "#FFFFFF",
		["gray"] = "#808080", ["grey"] = "#808080", ["gris"] = "#808080",
		["black"] = "#000000", ["negro"] = "#000000",
		["brown"] = "#8B4513", ["marron"] = "#8B4513", ["marrón"] = "#8B4513",
		["pink"] = "#FF69B4", ["rosa"] = "#FF69B4",
	};

	public static Color ParseColor(string text)
	{
		string hex = NamedColors.TryGetValue(text.Trim(), out string named) ? named : text.Trim();
		hex = hex.TrimStart('#');
		if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
		{
			return Color.FromByteRGB((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
		}

		string[] parts = text.Split(',');
		if (parts.Length == 3 && parts.All(p => byte.TryParse(p.Trim(), out _)))
		{
			return Color.FromByteRGB(byte.Parse(parts[0].Trim()), byte.Parse(parts[1].Trim()), byte.Parse(parts[2].Trim()));
		}

		throw new ToolException($"Color no reconocido: '{text}'. Usa #RRGGBB, \"R,G,B\" o un nombre (rojo, verde, azul...).");
	}
}

internal static class ItemsExtensions
{
	/// <summary>Como Targets, pero sin caer en la selección actual (para modificar la selección).</summary>
	public static ModelItemCollection ResolveTargetsStrict(this Items items, Args a)
	{
		if (a.StrList("item_ids").Count == 0 && a.Obj("search") == null)
		{
			throw new ToolException("Indica item_ids o search.");
		}

		return items.Targets(a);
	}
}
