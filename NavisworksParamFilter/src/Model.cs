using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace EmasyNavisParams;

/// <summary>Valor de un parámetro en un elemento: pestaña donde está, texto legible y el dato original.</summary>
internal sealed class FoundValue
{
	public string Tab;

	public string Text;

	public VariantData Data;

	/// <summary>Elemento del árbol que tiene el parámetro.</summary>
	public ModelItem Owner;
}

/// <summary>
/// Busca un parámetro en el elemento y, si no lo tiene, en sus niveles superiores del árbol (el más cercano primero):
/// al hacer clic en el modelo se suele seleccionar la geometría, y los parámetros de Revit están en el elemento.
/// Recuerda lo leído porque muchos elementos comparten los mismos niveles superiores; usar uno por operación.
/// </summary>
internal sealed class InheritedLookup
{
	private readonly Document _doc;

	private readonly ParamEntry _entry;

	private readonly Dictionary<ModelItem, FoundValue> _cache = new Dictionary<ModelItem, FoundValue>();

	public InheritedLookup(Document doc, ParamEntry entry)
	{
		_doc = doc;
		_entry = entry;
	}

	/// <summary>Null si no lo tienen ni el elemento ni sus niveles superiores.</summary>
	public FoundValue Find(ModelItem item)
	{
		if (item == null)
		{
			return null;
		}

		if (!_cache.TryGetValue(item, out FoundValue found))
		{
			found = Params.Find(item, _entry, _doc) ?? Find(item.Parent);
			_cache[item] = found;
		}

		return found;
	}
}

/// <summary>Lectura de parámetros de los elementos y búsquedas.</summary>
internal static class Params
{
	public static FoundValue Find(ModelItem item, ParamEntry entry, Document doc)
	{
		foreach (PropertyCategory category in item.PropertyCategories)
		{
			if (entry.Category != null &&
				!string.Equals(category.DisplayName, entry.Category, StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(category.Name, entry.Category, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			foreach (DataProperty property in category.Properties)
			{
				if (string.Equals(property.DisplayName, entry.Name, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(property.Name, entry.Name, StringComparison.OrdinalIgnoreCase))
				{
					return new FoundValue { Tab = category.DisplayName, Text = Display(property.Value, item, doc), Data = property.Value, Owner = item };
				}
			}
		}

		return null;
	}

	/// <summary>Texto como lo vería el usuario; longitudes, áreas y volúmenes en las unidades del documento.</summary>
	public static string Display(VariantData v, ModelItem item, Document doc)
	{
		if (v == null || v.IsNone)
		{
			return "";
		}

		try
		{
			if (v.IsDisplayString)
			{
				return v.ToDisplayString();
			}

			if (v.IsNamedConstant)
			{
				return v.ToNamedConstant().DisplayName;
			}

			if (v.IsBoolean)
			{
				return v.ToBoolean() ? "Sí" : "No";
			}

			if (v.IsInt32)
			{
				return v.ToInt32().ToString(CultureInfo.CurrentCulture);
			}

			if (v.IsDateTime)
			{
				return v.ToDateTime().ToString("g", CultureInfo.CurrentCulture);
			}

			if (v.IsDoubleAngle)
			{
				return Settings.Format(v.ToDoubleAngle() * 180.0 / Math.PI) + "°";
			}

			if (v.IsDoubleLength || v.IsDoubleArea || v.IsDoubleVolume)
			{
				double scale = LengthScale(item, doc);
				string unit = Abbreviation(doc.Units);
				if (v.IsDoubleLength)
				{
					return Settings.Format(v.ToDoubleLength() * scale) + " " + unit;
				}

				if (v.IsDoubleArea)
				{
					return Settings.Format(v.ToDoubleArea() * scale * scale) + " " + unit + "²";
				}

				return Settings.Format(v.ToDoubleVolume() * scale * scale * scale) + " " + unit + "³";
			}

			if (v.IsAnyDouble)
			{
				return Settings.Format(v.ToAnyDouble());
			}

			if (v.IsIdentifierString)
			{
				return v.ToIdentifierString();
			}
		}
		catch (Exception)
		{
		}

		string s = v.ToString();
		int colon = s.IndexOf(':');
		return colon > 0 && colon < 24 ? s.Substring(colon + 1) : s;
	}

	/// <summary>Los valores se guardan en las unidades del archivo de origen (p. ej. pies en Revit).</summary>
	private static double LengthScale(ModelItem item, Document doc)
	{
		try
		{
			ModelItem root = item.AncestorsAndSelf.Last();
			Model model = root.HasModel ? root.Model : null;
			return model == null ? 1.0 : UnitConversion.ScaleFactor(model.Units, doc.Units);
		}
		catch (Exception)
		{
			return 1.0;
		}
	}

	private static string Abbreviation(Units units)
	{
		switch (units)
		{
			case Units.Meters: return "m";
			case Units.Centimeters: return "cm";
			case Units.Millimeters: return "mm";
			case Units.Feet: return "ft";
			case Units.Inches: return "in";
			case Units.Yards: return "yd";
			case Units.Kilometers: return "km";
			case Units.Miles: return "mi";
			case Units.Micrometers: return "µm";
			default: return units.ToString();
		}
	}

	/// <summary>Condición "tiene la propiedad" en la pestaña indicada o, si no hay pestaña, en cualquiera.</summary>
	public static SearchCondition HasProperty(string tab, string name)
	{
		SearchCondition condition = SearchCondition.HasPropertyByDisplayName(tab ?? "", name);
		if (tab == null)
		{
			condition = new SearchCondition(condition.CategoryCombinedName, condition.PropertyCombinedName,
				condition.Options | SearchConditionOptions.IgnoreCategoryDisplayName | SearchConditionOptions.IgnoreCategoryName,
				condition.Comparison, condition.Value);
		}

		return condition;
	}

	/// <summary>Elementos (los de más arriba en el árbol) que tienen el parámetro, en todo el modelo o dentro de la selección.</summary>
	public static ModelItemCollection ItemsWith(Document doc, ParamEntry entry, ModelItemCollection scope)
	{
		var search = new Search();
		if (scope != null && scope.Count > 0)
		{
			search.Selection.CopyFrom(scope);
		}
		else
		{
			search.Selection.SelectAll();
		}

		search.Locations = SearchLocations.DescendantsAndSelf;
		search.PruneBelowMatch = true;
		search.SearchConditions.Add(HasProperty(entry.Category, entry.Name));
		return search.FindAll(doc, false);
	}
}

/// <summary>Un grupo de elementos con el mismo valor de un parámetro.</summary>
internal sealed class ValueGroup
{
	public string Tab;

	public string Text;

	public VariantData Sample;

	public readonly ModelItemCollection Items = new ModelItemCollection();

	public string SetName(string parameter) => $"{parameter} = {(Text.Length == 0 ? "(vacío)" : Text)}";
}

/// <summary>Agrupa por valor y crea conjuntos de selección o de búsqueda dentro de una carpeta.</summary>
internal static class SetBuilder
{
	public static List<ValueGroup> Analyze(Document doc, ParamEntry entry, ModelItemCollection scope)
	{
		var groups = new Dictionary<string, ValueGroup>(StringComparer.Ordinal);
		foreach (ModelItem item in Params.ItemsWith(doc, entry, scope))
		{
			FoundValue found = Params.Find(item, entry, doc);
			if (found == null)
			{
				continue;
			}

			string key = found.Tab + "\u0001" + found.Text;
			if (!groups.TryGetValue(key, out ValueGroup group))
			{
				group = new ValueGroup { Tab = found.Tab, Text = found.Text, Sample = found.Data };
				groups[key] = group;
			}

			group.Items.Add(item);
		}

		return groups.Values.OrderBy(g => g.Text, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Tab).ToList();
	}

	/// <summary>
	/// Crea (o reemplaza) la carpeta con un conjunto por grupo. Los conjuntos de búsqueda guardan la condición
	/// "pestaña / parámetro = valor" y se actualizan solos cuando cambia el modelo.
	/// </summary>
	public static int Create(Document doc, ParamEntry entry, IList<ValueGroup> groups, string folderName, bool searchSets, ModelItemCollection scope)
	{
		bool severalTabs = groups.Select(g => g.Tab).Distinct().Count() > 1;
		var folder = new FolderItem { DisplayName = folderName };
		foreach (ValueGroup group in groups)
		{
			SelectionSet set;
			if (searchSets)
			{
				var search = new Search();
				if (scope != null && scope.Count > 0)
				{
					search.Selection.CopyFrom(scope);
				}
				else
				{
					search.Selection.SelectAll();
				}

				search.Locations = SearchLocations.DescendantsAndSelf;
				search.PruneBelowMatch = true;
				search.SearchConditions.Add(SearchCondition.HasPropertyByDisplayName(group.Tab, entry.Name).EqualValue(group.Sample));
				set = new SelectionSet(search);
			}
			else
			{
				set = new SelectionSet(group.Items);
			}

			set.DisplayName = severalTabs ? $"{group.SetName(entry.Name)}  [{group.Tab}]" : group.SetName(entry.Name);
			folder.Children.Add(set);
		}

		var sets = doc.SelectionSets;
		GroupItem root = sets.RootItem;
		int existing = -1;
		for (int i = 0; i < root.Children.Count; i++)
		{
			if (root.Children[i] is GroupItem g && string.Equals(g.DisplayName, folderName, StringComparison.OrdinalIgnoreCase))
			{
				existing = i;
				break;
			}
		}

		if (existing >= 0)
		{
			sets.ReplaceWithCopy(existing, folder);
		}
		else
		{
			sets.AddCopy(folder);
		}

		return groups.Count;
	}
}
