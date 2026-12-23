using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace RevitSharedParams.Core;

/// <summary>Opción de una lista desplegable: texto visible + identificador de Revit.</summary>
internal sealed class Option
{
	public Option(string label, ForgeTypeId id, string discipline = "")
	{
		Label = label;
		Id = id;
		Discipline = discipline;
	}

	public string Label { get; }

	public ForgeTypeId Id { get; }

	public string Discipline { get; }

	public override string ToString() => Label;
}

/// <summary>
/// Listas de la versión de Revit en curso (tipos de dato, grupos de propiedades y categorías vinculables), con
/// búsqueda tolerante para lo que se pega desde Excel: no distingue mayúsculas ni tildes y acepta el nombre en
/// inglés de la API (p. ej. "length", "PG_TEXT", "OST_Walls").
/// </summary>
internal sealed class Catalog
{
	private readonly Dictionary<string, Option> _specByKey = new();

	private readonly Dictionary<string, Option> _specByText = new();

	private readonly Dictionary<string, Option> _groupByText = new();

	private readonly Dictionary<string, Category> _categoryByText = new();

	public Catalog(Document doc)
	{
		LoadSpecs();
		LoadGroups();
		LoadCategories(doc);
	}

	public List<Option> Specs { get; } = new();

	public List<Option> Groups { get; } = new();

	public List<Category> Categories { get; } = new();

	public Option DefaultSpec => FindSpecById(SpecTypeId.String.Text) ?? Specs.FirstOrDefault();

	public Option DefaultGroup => FindGroupById(GroupTypeId.Data) ?? Groups.FirstOrDefault();

	/// <summary>Clave estable de un ForgeTypeId: sin la versión final ("-2.0.0").</summary>
	public static string Key(ForgeTypeId id) =>
		id == null ? string.Empty : Regex.Replace(id.TypeId ?? string.Empty, @"-\d+(\.\d+)*$", string.Empty);

	public Option FindSpecById(ForgeTypeId id) => id != null && _specByKey.TryGetValue(Key(id), out Option o) ? o : null;

	public Option FindGroupById(ForgeTypeId id) => Groups.FirstOrDefault(g => Key(g.Id) == Key(id ?? new ForgeTypeId(string.Empty)));

	public Option FindSpec(string text)
	{
		string n = Normalize(text);
		if (n.Length == 0)
		{
			return null;
		}

		return _specByText.TryGetValue(n, out Option o) ? o : null;
	}

	public Option FindGroup(string text)
	{
		string n = Normalize(text);
		if (n.Length == 0)
		{
			return null;
		}

		return _groupByText.TryGetValue(n, out Option o) ? o : null;
	}

	public Category FindCategory(string text)
	{
		string n = Normalize(text);
		return n.Length > 0 && _categoryByText.TryGetValue(n, out Category c) ? c : null;
	}

	public Category FindCategory(ElementId id) => Categories.FirstOrDefault(c => c.Id == id);

	/// <summary>Texto de una lista de categorías: "Muros; Puertas; Ventanas".</summary>
	public string CategoriesText(IEnumerable<ElementId> ids) =>
		string.Join("; ", ids.Select(FindCategory).Where(c => c != null).Select(c => c.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase));

	/// <summary>Convierte "Muros; Puertas, Ventanas" en categorías. Devuelve los nombres que no reconoce.</summary>
	public List<ElementId> ParseCategories(string text, out List<string> unknown)
	{
		unknown = new List<string>();
		var ids = new List<ElementId>();
		foreach (string part in SplitList(text))
		{
			Category c = FindCategory(part);
			if (c == null)
			{
				unknown.Add(part);
			}
			else if (!ids.Contains(c.Id))
			{
				ids.Add(c.Id);
			}
		}

		return ids;
	}

	public static IEnumerable<string> SplitList(string text) =>
		(text ?? string.Empty).Split(new[] { ';', '|', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
			.Select(s => s.Trim())
			.Where(s => s.Length > 0);

	/// <summary>Minúsculas, sin tildes y sin espacios/guiones repetidos: "Número entero" → "numero entero".</summary>
	public static string Normalize(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return string.Empty;
		}

		string decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
		var sb = new StringBuilder(decomposed.Length);
		foreach (char ch in decomposed)
		{
			if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
			{
				sb.Append(ch == '_' || ch == '-' ? ' ' : ch);
			}
		}

		return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
	}

	private void LoadSpecs()
	{
		var ids = new List<ForgeTypeId>();
		try
		{
			ids.AddRange(SpecUtils.GetAllSpecs());
		}
		catch (Exception)
		{
		}

		// Los no medibles más usados, por si GetAllSpecs no los incluye.
		ids.AddRange(new[]
		{
			SpecTypeId.String.Text, SpecTypeId.String.MultilineText, SpecTypeId.String.Url, SpecTypeId.Boolean.YesNo,
			SpecTypeId.Int.Integer, SpecTypeId.Number, SpecTypeId.Length, SpecTypeId.Area, SpecTypeId.Volume,
			SpecTypeId.Angle, SpecTypeId.Currency, SpecTypeId.Reference.Material, SpecTypeId.Reference.Image
		});

		string common = SafeDisciplineLabel(DisciplineTypeId.Common, "Común");
		var raw = new List<Option>();
		foreach (ForgeTypeId id in ids)
		{
			string key = Key(id);
			if (key.Length == 0 || raw.Any(o => Key(o.Id) == key))
			{
				continue;
			}

			string label;
			try
			{
				label = LabelUtils.GetLabelForSpec(id);
			}
			catch (Exception)
			{
				continue;
			}

			if (string.IsNullOrWhiteSpace(label))
			{
				continue;
			}

			string discipline = common;
			try
			{
				if (UnitUtils.IsMeasurableSpec(id))
				{
					discipline = SafeDisciplineLabel(UnitUtils.GetDiscipline(id), common);
				}
			}
			catch (Exception)
			{
			}

			raw.Add(new Option(label, id, discipline));
		}

		// Visible: "Texto" para Común y "Caudal [Mecánica]" para el resto; único aunque se repitan etiquetas.
		var used = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
		foreach (Option o in raw.OrderBy(o => o.Discipline == common ? 0 : 1)
			.ThenBy(o => o.Discipline, StringComparer.CurrentCultureIgnoreCase)
			.ThenBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase))
		{
			string text = o.Discipline == common ? o.Label : $"{o.Label} [{o.Discipline}]";
			if (!used.Add(text))
			{
				text = $"{o.Label} [{o.Discipline} · {Key(o.Id).Split(':').Last()}]";
				used.Add(text);
			}

			var option = new Option(text, o.Id, o.Discipline);
			Specs.Add(option);
			_specByKey[Key(o.Id)] = option;
		}

		foreach (Option o in Specs)
		{
			string tail = Key(o.Id).Split(':').Last();
			AddAlias(_specByText, o.Label, o);
			AddAlias(_specByText, Key(o.Id), o);
			AddAlias(_specByText, tail, o);
			AddAlias(_specByText, o.Discipline + ": " + raw.First(r => Key(r.Id) == Key(o.Id)).Label, o);
		}

		// La etiqueta sola ("Longitud") apunta a la de Común si existe, si no a la primera.
		foreach (Option o in Specs)
		{
			string label = raw.First(r => Key(r.Id) == Key(o.Id)).Label;
			AddAlias(_specByText, label, o);
		}

		// Alias en inglés/español habituales en hojas de cálculo.
		AliasSpec("text", SpecTypeId.String.Text);
		AliasSpec("texto", SpecTypeId.String.Text);
		AliasSpec("string", SpecTypeId.String.Text);
		AliasSpec("yes/no", SpecTypeId.Boolean.YesNo);
		AliasSpec("yesno", SpecTypeId.Boolean.YesNo);
		AliasSpec("si/no", SpecTypeId.Boolean.YesNo);
		AliasSpec("boolean", SpecTypeId.Boolean.YesNo);
		AliasSpec("integer", SpecTypeId.Int.Integer);
		AliasSpec("entero", SpecTypeId.Int.Integer);
		AliasSpec("number", SpecTypeId.Number);
		AliasSpec("numero", SpecTypeId.Number);
		AliasSpec("length", SpecTypeId.Length);
		AliasSpec("longitud", SpecTypeId.Length);
		AliasSpec("area", SpecTypeId.Area);
		AliasSpec("volume", SpecTypeId.Volume);
		AliasSpec("volumen", SpecTypeId.Volume);
		AliasSpec("angle", SpecTypeId.Angle);
		AliasSpec("angulo", SpecTypeId.Angle);
		AliasSpec("url", SpecTypeId.String.Url);
		AliasSpec("material", SpecTypeId.Reference.Material);
		AliasSpec("multiline text", SpecTypeId.String.MultilineText);
		AliasSpec("texto multilinea", SpecTypeId.String.MultilineText);
		AliasSpec("currency", SpecTypeId.Currency);
		AliasSpec("moneda", SpecTypeId.Currency);
	}

	private void AliasSpec(string alias, ForgeTypeId id)
	{
		Option o = FindSpecById(id);
		if (o != null)
		{
			AddAlias(_specByText, alias, o);
		}
	}

	private void LoadGroups()
	{
		var ids = new List<ForgeTypeId>();
		try
		{
			ids.AddRange(ParameterUtils.GetAllBuiltInGroups());
		}
		catch (Exception)
		{
		}

		var options = new List<Option>();
		foreach (ForgeTypeId id in ids)
		{
			try
			{
				string label = LabelUtils.GetLabelForGroup(id);
				if (!string.IsNullOrWhiteSpace(label) && options.All(o => Key(o.Id) != Key(id)))
				{
					options.Add(new Option(label, id));
				}
			}
			catch (Exception)
			{
			}
		}

		// "Otros" es el ForgeTypeId vacío.
		if (options.All(o => Key(o.Id).Length > 0))
		{
			string other = "Otros";
			try
			{
				other = LabelUtils.GetLabelForGroup(new ForgeTypeId(string.Empty));
			}
			catch (Exception)
			{
			}

			options.Add(new Option(string.IsNullOrWhiteSpace(other) ? "Otros" : other, new ForgeTypeId(string.Empty)));
		}

		Groups.AddRange(options.OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase));
		foreach (Option o in Groups)
		{
			AddAlias(_groupByText, o.Label, o);
			AddAlias(_groupByText, Key(o.Id), o);
			AddAlias(_groupByText, Key(o.Id).Split(':').Last(), o);
		}

		Option others = FindGroupById(new ForgeTypeId(string.Empty));
		if (others != null)
		{
			AddAlias(_groupByText, "otros", others);
			AddAlias(_groupByText, "other", others);
			AddAlias(_groupByText, "pg invalid", others);
		}
	}

	private void LoadCategories(Document doc)
	{
		foreach (Category c in doc.Settings.Categories)
		{
			try
			{
				if (c != null && c.AllowsBoundParameters && c.CategoryType != CategoryType.Internal)
				{
					Categories.Add(c);
				}
			}
			catch (Exception)
			{
			}
		}

		Categories.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
		foreach (Category c in Categories)
		{
			_categoryByText.TryAdd(Normalize(c.Name), c);
			try
			{
				if (c.BuiltInCategory != BuiltInCategory.INVALID)
				{
					string bic = c.BuiltInCategory.ToString();
					_categoryByText.TryAdd(Normalize(bic), c);
					if (bic.StartsWith("OST_", StringComparison.Ordinal))
					{
						_categoryByText.TryAdd(Normalize(bic.Substring(4)), c);
					}
				}
			}
			catch (Exception)
			{
			}
		}
	}

	private static void AddAlias(Dictionary<string, Option> map, string text, Option o)
	{
		string n = Normalize(text);
		if (n.Length > 0)
		{
			map.TryAdd(n, o);
		}
	}

	private static string SafeDisciplineLabel(ForgeTypeId discipline, string fallback)
	{
		try
		{
			string label = LabelUtils.GetLabelForDiscipline(discipline);
			return string.IsNullOrWhiteSpace(label) ? fallback : label;
		}
		catch (Exception)
		{
			return fallback;
		}
	}
}
