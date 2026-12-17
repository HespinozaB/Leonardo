using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace NavisworksMcp.Tools;

/// <summary>
/// Identificadores de elementos ("modelo/hijo/hijo...") y utilidades comunes: resolver destinos, búsquedas y
/// conversión de propiedades a JSON.
/// </summary>
internal sealed class Items
{
	private readonly Dictionary<ModelItem, Dictionary<ModelItem, int>> _siblingIndex = new Dictionary<ModelItem, Dictionary<ModelItem, int>>();

	private Dictionary<ModelItem, int> _rootIndex;

	public Items(Document doc)
	{
		Doc = doc;
	}

	public Document Doc { get; }

	/// <summary>Documento activo con al menos un modelo cargado.</summary>
	public static Items ForModel()
	{
		Document doc = NwApp.ActiveDocument;
		if (doc == null || doc.IsClear || doc.Models.Count == 0)
		{
			throw new ToolException("No hay ningún modelo abierto en Navisworks. Abre un archivo (open_file) primero.");
		}

		return new Items(doc);
	}

	// ----------------------------------------------------------------- ids

	public string IdOf(ModelItem item)
	{
		var chain = new List<int>();
		ModelItem current = item;
		while (current.Parent != null)
		{
			ModelItem parent = current.Parent;
			if (!_siblingIndex.TryGetValue(parent, out Dictionary<ModelItem, int> map))
			{
				map = new Dictionary<ModelItem, int>();
				int i = 0;
				foreach (ModelItem child in parent.Children)
				{
					map[child] = i++;
				}

				_siblingIndex[parent] = map;
			}

			chain.Add(map.TryGetValue(current, out int index) ? index : -1);
			current = parent;
		}

		if (_rootIndex == null)
		{
			_rootIndex = new Dictionary<ModelItem, int>();
			for (int m = 0; m < Doc.Models.Count; m++)
			{
				_rootIndex[Doc.Models[m].RootItem] = m;
			}
		}

		chain.Add(_rootIndex.TryGetValue(current, out int modelIndex) ? modelIndex : -1);
		chain.Reverse();
		return string.Join("/", chain);
	}

	public ModelItem Resolve(string id)
	{
		string[] parts = (id ?? "").Trim().Trim('/').Split('/');
		if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int modelIndex) ||
			modelIndex < 0 || modelIndex >= Doc.Models.Count)
		{
			return null;
		}

		ModelItem item = Doc.Models[modelIndex].RootItem;
		for (int i = 1; i < parts.Length && item != null; i++)
		{
			if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int childIndex) || childIndex < 0)
			{
				return null;
			}

			item = item.Children.Skip(childIndex).FirstOrDefault();
		}

		return item;
	}

	public ModelItemCollection ResolveAll(IEnumerable<string> ids)
	{
		var result = new ModelItemCollection();
		var missing = new List<string>();
		foreach (string id in ids)
		{
			ModelItem item = Resolve(id);
			if (item == null)
			{
				missing.Add(id);
			}
			else
			{
				result.Add(item);
			}
		}

		if (missing.Count > 0)
		{
			throw new ToolException("Ids no encontrados: " + string.Join(", ", missing.Take(20)) +
				". Los ids cambian si se cargan o quitan modelos; vuelve a obtenerlos con get_model_tree o search_items.");
		}

		return result;
	}

	// ----------------------------------------------------------------- destinos

	/// <summary>item_ids, search o, si no se indica nada, la selección actual.</summary>
	public ModelItemCollection Targets(Args args, bool allowEmpty = false)
	{
		ModelItemCollection items;
		if (args.StrList("item_ids").Count > 0)
		{
			items = ResolveAll(args.StrList("item_ids"));
		}
		else if (args.Obj("search") != null)
		{
			items = Search(args.Obj("search"));
		}
		else
		{
			items = new ModelItemCollection();
			items.CopyFrom(Doc.CurrentSelection.SelectedItems);
		}

		if (items.Count == 0 && !allowEmpty)
		{
			throw new ToolException("No hay elementos: indica item_ids o search, o selecciona algo en Navisworks.");
		}

		return items;
	}

	public ModelItemCollection Search(Args spec) => BuildSearch(spec).FindAll(Doc, false);

	public Search BuildSearch(Args spec)
	{
		var search = new Search();
		List<string> scope = spec.StrList("within_item_ids");
		if (scope.Count > 0)
		{
			search.Selection.CopyFrom(ResolveAll(scope));
		}
		else
		{
			search.Selection.SelectAll();
		}

		search.Locations = SearchLocations.DescendantsAndSelf;
		search.PruneBelowMatch = spec.Bool("prune_below_match", true);

		string name = spec.Str("name_contains");
		if (name != null)
		{
			search.SearchConditions.Add(SearchCondition.HasPropertyByName("LcOaNode", "LcOaSceneBaseUserName")
				.DisplayStringContains(name).IgnoreStringValueCase());
		}

		foreach (Args c in spec.ObjList("conditions"))
		{
			search.SearchConditions.Add(BuildCondition(c));
		}

		if (search.SearchConditions.Count == 0)
		{
			throw new ToolException("La búsqueda no tiene condiciones: indica name_contains o conditions.");
		}

		return search;
	}

	private static SearchCondition BuildCondition(Args c)
	{
		string category = c.Required("category");
		string property = c.Str("property");
		string value = c.Str("value");
		string op = (c.Str("operator") ?? (value != null ? "contains" : "exists")).ToLowerInvariant();
		bool byInternal = string.Equals(c.Str("match_by"), "internal", StringComparison.OrdinalIgnoreCase);

		SearchCondition condition;
		if (property == null)
		{
			condition = byInternal ? SearchCondition.HasCategoryByName(category) : SearchCondition.HasCategoryByDisplayName(category);
			if (op == "exists")
			{
				return condition;
			}

			if (op == "not_exists")
			{
				return condition.Negate();
			}

			throw new ToolException($"El operador '{op}' necesita 'property'.");
		}

		condition = byInternal ? SearchCondition.HasPropertyByName(category, property) : SearchCondition.HasPropertyByDisplayName(category, property);

		string NeedValue() => value ?? throw new ToolException($"El operador '{op}' necesita 'value'.");

		double NeedNumber()
		{
			string v = NeedValue().Replace(',', '.');
			if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
			{
				throw new ToolException($"'{value}' no es un número válido para '{op}'.");
			}

			return d;
		}

		switch (op)
		{
			case "exists":
				return condition;
			case "not_exists":
				return condition.Negate();
			case "contains":
				condition = condition.DisplayStringContains(NeedValue());
				break;
			case "wildcard":
				condition = condition.DisplayStringWildcard(NeedValue());
				break;
			case "equals":
				condition = condition.EqualValue(VariantData.FromDisplayString(NeedValue()));
				break;
			case "not_equals":
				condition = condition.EqualValue(VariantData.FromDisplayString(NeedValue())).Negate();
				break;
			case "greater_than":
				return condition.CompareWith(SearchConditionComparison.NumericGreaterThan, VariantData.FromDouble(NeedNumber()));
			case "greater_or_equal":
				return condition.CompareWith(SearchConditionComparison.NumericGreaterThanOrEqual, VariantData.FromDouble(NeedNumber()));
			case "less_than":
				return condition.CompareWith(SearchConditionComparison.NumericLessThan, VariantData.FromDouble(NeedNumber()));
			case "less_or_equal":
				return condition.CompareWith(SearchConditionComparison.NumericLessThanOrEqual, VariantData.FromDouble(NeedNumber()));
			default:
				throw new ToolException("Operador desconocido: " + op);
		}

		return c.Bool("ignore_case", true) ? condition.IgnoreStringValueCase() : condition;
	}

	// ----------------------------------------------------------------- JSON

	public JObj Describe(ModelItem item, bool withProperties = false, IList<string> categories = null)
	{
		var o = new JObj()
			.Set("id", IdOf(item))
			.Set("name", item.DisplayName)
			.Set("type", item.ClassDisplayName)
			.Set("has_geometry", item.HasGeometry)
			.Set("hidden", item.IsHidden)
			.Set("has_children", item.Children.Any());
		if (item.InstanceGuid != Guid.Empty)
		{
			o.Set("guid", item.InstanceGuid.ToString());
		}

		if (withProperties)
		{
			o.Set("properties", Properties(item, categories));
		}

		return o;
	}

	public JObj List(IEnumerable<ModelItem> items, int max, bool withProperties = false, IList<string> categories = null)
	{
		var list = new List<object>();
		int total = 0;
		foreach (ModelItem item in items)
		{
			if (total++ < max)
			{
				list.Add(Describe(item, withProperties, categories));
			}
		}

		var o = new JObj().Set("count", total).Set("returned", list.Count);
		if (total > list.Count)
		{
			o.Set("truncated", true).Set("note", $"Solo se devuelven {list.Count} de {total}; sube max_results o afina la búsqueda.");
		}

		return o.Set("items", list);
	}

	public static List<object> Properties(ModelItem item, IList<string> categories)
	{
		var result = new List<object>();
		foreach (PropertyCategory category in item.PropertyCategories)
		{
			if (categories != null && categories.Count > 0 &&
				!categories.Any(c => string.Equals(c, category.DisplayName, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(c, category.Name, StringComparison.OrdinalIgnoreCase)))
			{
				continue;
			}

			var props = new JObj();
			foreach (DataProperty property in category.Properties)
			{
				string key = string.IsNullOrEmpty(property.DisplayName) ? property.Name : property.DisplayName;
				props[key] = Value(property.Value);
			}

			result.Add(new JObj().Set("category", category.DisplayName).Set("internal_name", category.Name).Set("properties", props));
		}

		return result;
	}

	/// <summary>Texto legible del valor (el número va aparte cuando es numérico, en unidades internas).</summary>
	public static object Value(VariantData v)
	{
		if (v == null || v.IsNone)
		{
			return null;
		}

		try
		{
			if (v.IsDisplayString)
			{
				return v.ToDisplayString();
			}

			if (v.IsIdentifierString)
			{
				return v.ToIdentifierString();
			}

			if (v.IsNamedConstant)
			{
				return v.ToNamedConstant().DisplayName;
			}

			if (v.IsBoolean)
			{
				return v.ToBoolean();
			}

			if (v.IsInt32)
			{
				return v.ToInt32();
			}

			if (v.IsDateTime)
			{
				return v.ToDateTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
			}

			if (v.IsAnyDouble)
			{
				return Math.Round(v.ToAnyDouble(), 6);
			}
		}
		catch (Exception)
		{
		}

		string s = v.ToString();
		int colon = s.IndexOf(':');
		return colon > 0 && colon < 24 ? s.Substring(colon + 1) : s;
	}

	public static JObj Point(Point3D p) => new JObj().Set("x", Math.Round(p.X, 4)).Set("y", Math.Round(p.Y, 4)).Set("z", Math.Round(p.Z, 4));

	public static JObj Box(BoundingBox3D box) => box == null || box.IsEmpty
		? null
		: new JObj().Set("min", Point(box.Min)).Set("max", Point(box.Max)).Set("size", new JObj()
			.Set("x", Math.Round(box.Max.X - box.Min.X, 4))
			.Set("y", Math.Round(box.Max.Y - box.Min.Y, 4))
			.Set("z", Math.Round(box.Max.Z - box.Min.Z, 4)));
}
