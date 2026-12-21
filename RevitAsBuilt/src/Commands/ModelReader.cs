using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Autodesk.Revit.DB;
using Color = System.Drawing.Color;

namespace RevitAsBuilt.Commands;

/// <summary>Lee del modelo las hojas, los parámetros de sus membretes y los datos para el texto AS-BUILT.</summary>
internal static class ModelReader
{
	/// <summary>Parámetros que nunca se ofrecen (cambiarlos rompería el modelo o no tiene sentido aquí).</summary>
	private static readonly HashSet<BuiltInParameter> Excluded = new HashSet<BuiltInParameter>
	{
		BuiltInParameter.ELEM_PARTITION_PARAM,
		BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
		BuiltInParameter.ELEM_FAMILY_PARAM,
		BuiltInParameter.ELEM_TYPE_PARAM,
		BuiltInParameter.SYMBOL_NAME_PARAM,
		BuiltInParameter.ALL_MODEL_TYPE_NAME,
		BuiltInParameter.ALL_MODEL_FAMILY_NAME,
		BuiltInParameter.VIEW_NAME,
		BuiltInParameter.VIEW_TEMPLATE,
		BuiltInParameter.SHEET_CURRENT_REVISION,
		BuiltInParameter.SHEET_CURRENT_REVISION_DATE,
		BuiltInParameter.SHEET_CURRENT_REVISION_DESCRIPTION,
		BuiltInParameter.SHEET_CURRENT_REVISION_ISSUED,
		BuiltInParameter.SHEET_CURRENT_REVISION_ISSUED_BY,
		BuiltInParameter.SHEET_CURRENT_REVISION_ISSUED_TO
	};

	public static ModelInfo Read(Document doc, View activeView)
	{
		var info = new ModelInfo { DocumentTitle = doc.Title };
		ResetIndex(doc);
		if (activeView is ViewSheet active)
		{
			info.ActiveSheetId = active.Id;
		}

		List<ViewSheet> sheets = new FilteredElementCollector(doc)
			.OfClass(typeof(ViewSheet))
			.Cast<ViewSheet>()
			.Where(s => !s.IsTemplate && !s.IsPlaceholder)
			.OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase)
			.ToList();

		var parameters = new Dictionary<string, ParamInfo>();
		var typesSeen = new HashSet<ElementId>();
		foreach (ViewSheet sheet in sheets)
		{
			FamilyInstance tb = GetTitleBlock(doc, sheet);
			info.Sheets.Add(new SheetInfo
			{
				Id = sheet.Id,
				Number = sheet.SheetNumber,
				Name = sheet.Name,
				TitleBlock = tb == null ? "(sin membrete)" : tb.Symbol.FamilyName + " : " + tb.Symbol.Name,
				RevNumber = sheet.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION)?.AsString(),
				RevDate = sheet.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION_DATE)?.AsString(),
				RevDescription = sheet.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION_DESCRIPTION)?.AsString()
			});
			// Solo la revisión vigente (consultar todas las revisiones de cada hoja es lento en modelos grandes).
			AddValue(info.RevNumbers, info.Sheets[info.Sheets.Count - 1].RevNumber);

			var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			Collect(sheet, ParamScope.Hoja, parameters, sheetNames, null);
			if (tb != null)
			{
				Collect(tb, ParamScope.MembreteEjemplar, parameters, null, sheetNames);
				if (typesSeen.Add(tb.Symbol.Id))
				{
					Collect(tb.Symbol, ParamScope.MembreteTipo, parameters, null, null);
				}
			}
		}

		foreach (ParamInfo p in parameters.Values.OrderBy(p => p.Scope).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
		{
			(p.IsYesNo ? info.YesNoParams : info.Params).Add(p);
		}

		// Las puntas de flecha se cargan al entrar al paso Etiqueta (recorrer todos los tipos es lento).

		foreach (ElementId id in Revision.GetAllRevisionIds(doc))
		{
			if (doc.GetElement(id) is Revision r)
			{
				AddValue(info.RevDates, r.RevisionDate);
				AddValue(info.RevDescriptions, r.Description);
			}
		}

		TextNoteType existing = FindTextType(doc, "AS-BUILT");
		if (existing != null)
		{
			info.ExistingStyle = ReadStyle(doc, existing);
		}

		return info;
	}

	private static Document _indexDoc;
	private static Dictionary<ElementId, FamilyInstance> _titleBlocks;

	/// <summary>
	/// Membrete de la hoja. Se usa un índice de todos los membretes por hoja (un solo recorrido del modelo): un colector
	/// "por vista" en cada hoja es muy lento en modelos con muchos planos.
	/// </summary>
	public static FamilyInstance GetTitleBlock(Document doc, ViewSheet sheet)
	{
		if (_titleBlocks == null || !ReferenceEquals(_indexDoc, doc))
		{
			ResetIndex(doc);
		}

		if (_titleBlocks.TryGetValue(sheet.Id, out FamilyInstance tb) && tb.IsValidObject)
		{
			return tb;
		}

		return null;
	}

	public static void ResetIndex(Document doc)
	{
		_indexDoc = doc;
		_titleBlocks = new Dictionary<ElementId, FamilyInstance>();
		foreach (FamilyInstance tb in new FilteredElementCollector(doc)
			.OfCategory(BuiltInCategory.OST_TitleBlocks)
			.WhereElementIsNotElementType()
			.OfType<FamilyInstance>())
		{
			if (!_titleBlocks.ContainsKey(tb.OwnerViewId))
			{
				_titleBlocks.Add(tb.OwnerViewId, tb);
			}
		}
	}

	/// <summary>
	/// Elementos de una clase que están en las hojas indicadas, agrupados por hoja, en un solo recorrido. Se filtra por
	/// "vista propietaria" (rápido) y no con un colector por vista (lento: calcula la visibilidad de cada hoja).
	/// </summary>
	public static Dictionary<ElementId, List<T>> ByOwnerView<T>(Document doc, ICollection<ElementId> sheetIds) where T : Element
	{
		var map = new Dictionary<ElementId, List<T>>();
		if (sheetIds.Count == 0)
		{
			return map;
		}

		ElementFilter owner = sheetIds.Count == 1
			? new ElementOwnerViewFilter(sheetIds.First())
			: new LogicalOrFilter(sheetIds.Select(id => (ElementFilter)new ElementOwnerViewFilter(id)).ToList());
		foreach (T e in new FilteredElementCollector(doc).OfClass(typeof(T)).WherePasses(owner).Cast<T>())
		{
			if (!map.TryGetValue(e.OwnerViewId, out List<T> list))
			{
				map[e.OwnerViewId] = list = new List<T>();
			}

			list.Add(e);
		}

		return map;
	}

	private static Document _arrowDoc;
	private static List<ElementType> _arrows;

	/// <summary>Puntas de flecha del modelo (se buscan una sola vez: recorrer todos los tipos es lento).</summary>
	public static IEnumerable<ElementType> GetArrowheads(Document doc)
	{
		if (_arrows == null || !ReferenceEquals(_arrowDoc, doc))
		{
			_arrowDoc = doc;
			_arrows = new FilteredElementCollector(doc)
				.OfClass(typeof(ElementType))
				.Cast<ElementType>()
				.Where(t => t.get_Parameter(BuiltInParameter.ARROW_TYPE) != null)
				.ToList();
		}

		return _arrows.Where(a => a.IsValidObject);
	}

	public static TextNoteType FindTextType(Document doc, string name)
	{
		return new FilteredElementCollector(doc)
			.OfClass(typeof(TextNoteType))
			.Cast<TextNoteType>()
			.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>Parámetro editable que el addin puede mostrar y escribir (texto, entero o número; no Id de elemento).</summary>
	public static bool IsCandidate(Parameter p)
	{
		if (p?.Definition == null || p.IsReadOnly || p.StorageType == StorageType.None || p.StorageType == StorageType.ElementId)
		{
			return false;
		}

		return !(p.Definition is InternalDefinition d && Excluded.Contains(d.BuiltInParameter));
	}

	public static bool IsBuiltIn(Parameter p) =>
		p.Definition is InternalDefinition d && d.BuiltInParameter != BuiltInParameter.INVALID;

	public static bool IsYesNo(Parameter p)
	{
		try
		{
			return p.StorageType == StorageType.Integer && p.Definition.GetDataType() == SpecTypeId.Boolean.YesNo;
		}
		catch (Exception)
		{
			return false;
		}
	}

	public static string ValueText(Parameter p)
	{
		if (p.StorageType == StorageType.String)
		{
			return p.AsString() ?? string.Empty;
		}

		string text = p.AsValueString();
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}

		return p.StorageType == StorageType.Integer ? p.AsInteger().ToString() : p.AsDouble().ToString("0.####");
	}

	private static void Collect(Element element, ParamScope scope, Dictionary<string, ParamInfo> into,
		HashSet<string> namesOut, HashSet<string> skipNames)
	{
		foreach (Parameter p in element.Parameters)
		{
			if (!IsCandidate(p))
			{
				continue;
			}

			string name = p.Definition.Name;
			namesOut?.Add(name);

			// Los parámetros de la hoja también aparecen en el membrete: se muestran una sola vez (como "Hoja").
			if (skipNames != null && skipNames.Contains(name))
			{
				continue;
			}

			bool yesNo = IsYesNo(p);

			// En "Ocultar" solo interesan los Sí/No de la familia (visibilidad), no los internos de Revit.
			if (yesNo && IsBuiltIn(p))
			{
				continue;
			}

			string key = scope + "|" + name;
			if (!into.TryGetValue(key, out ParamInfo info))
			{
				info = new ParamInfo { Name = name, Scope = scope, IsYesNo = yesNo, IsText = p.StorageType == StorageType.String };
				into.Add(key, info);
			}

			info.Values.Add(yesNo ? (p.AsInteger() == 1 ? "Sí" : "No") : ValueText(p));
		}
	}

	private static TextStyleSettings ReadStyle(Document doc, TextNoteType type)
	{
		var s = new TextStyleSettings { TypeName = type.Name };
		int color = type.get_Parameter(BuiltInParameter.LINE_COLOR)?.AsInteger() ?? 255;
		s.Color = Color.FromArgb(color & 0xFF, (color >> 8) & 0xFF, (color >> 16) & 0xFF);
		s.LineWeight = type.get_Parameter(BuiltInParameter.LINE_PEN)?.AsInteger() ?? s.LineWeight;
		s.Transparent = (type.get_Parameter(BuiltInParameter.TEXT_BACKGROUND)?.AsInteger() ?? 1) == 1;
		s.ShowBorder = (type.get_Parameter(BuiltInParameter.TEXT_BOX_VISIBILITY)?.AsInteger() ?? 1) == 1;
		s.LeaderOffsetMm = Mm(type.get_Parameter(BuiltInParameter.LEADER_OFFSET_SHEET), s.LeaderOffsetMm);
		ElementId arrow = type.get_Parameter(BuiltInParameter.LEADER_ARROWHEAD)?.AsElementId();
		if (arrow != null && doc.GetElement(arrow) is ElementType arrowType)
		{
			s.ArrowheadName = arrowType.Name;
		}

		s.Font = type.get_Parameter(BuiltInParameter.TEXT_FONT)?.AsString() ?? s.Font;
		s.SizeMm = Mm(type.get_Parameter(BuiltInParameter.TEXT_SIZE), s.SizeMm);
		s.TabMm = Mm(type.get_Parameter(BuiltInParameter.TEXT_TAB_SIZE), s.TabMm);
		s.Bold = (type.get_Parameter(BuiltInParameter.TEXT_STYLE_BOLD)?.AsInteger() ?? 1) == 1;
		s.Italic = (type.get_Parameter(BuiltInParameter.TEXT_STYLE_ITALIC)?.AsInteger() ?? 0) == 1;
		s.Underline = (type.get_Parameter(BuiltInParameter.TEXT_STYLE_UNDERLINE)?.AsInteger() ?? 0) == 1;
		s.WidthFactor = type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.AsDouble() ?? s.WidthFactor;
		return s;
	}

	private static void AddValue(SortedSet<string> set, string value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			set.Add(value.Trim());
		}
	}

	private static double Mm(Parameter p, double fallback) => p == null ? fallback : Math.Round(p.AsDouble() * 304.8, 4);
}
