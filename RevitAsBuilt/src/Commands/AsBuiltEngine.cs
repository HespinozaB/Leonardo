using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Autodesk.Revit.DB;
using Color = System.Drawing.Color;
using Image = System.Drawing.Image;
using Rectangle = System.Drawing.Rectangle;

namespace RevitAsBuilt.Commands;

/// <summary>Aplica los cambios As-Built al modelo, genera la vista previa (calca) y ubica los parámetros en el plano.</summary>
internal static class AsBuiltEngine
{
	private const double MmToFeet = 1.0 / 304.8;

	private const string SequencePrefix = "EMASY As-Built ";

	/// <summary>Aplica todo en una sola transacción (Ctrl+Z lo deshace). Devuelve el resumen.</summary>
	public static List<string> Apply(Document doc, AsBuiltSettings s, out BoundingBoxXYZ firstTextBox)
	{
		var report = new List<string>();
		firstTextBox = null;
		var createdNotes = new List<TextNote>();

		using (var t = new Transaction(doc, "EMASY: Membrete As-Built"))
		{
			FailureHandlingOptions options = t.GetFailureHandlingOptions();
			options.SetFailuresPreprocessor(new SilentWarnings());
			t.SetFailureHandlingOptions(options);
			t.Start();

			List<ViewSheet> sheets = s.SheetIds.Select(id => doc.GetElement(id)).OfType<ViewSheet>().ToList();

			// La revisión se procesa antes que los parámetros: se busca por el número que la hoja muestra ahora (R01).
			ApplyRevisions(doc, s, sheets, report);
			ApplyParameters(doc, s, sheets, report);
			ApplyYesNo(doc, s, sheets, report);
			ApplyClouds(doc, s, sheets, report);
			if (s.HideTables)
			{
				ApplyTables(doc, s, sheets, report);
			}

			if (s.PlaceText && !string.IsNullOrWhiteSpace(s.Text))
			{
				TextNoteType type = EnsureTextType(doc, s.Style, report);
				createdNotes = PlaceText(doc, s, sheets, type, report);
			}

			t.Commit();
		}

		if (createdNotes.Count > 0 && createdNotes[0].IsValidObject)
		{
			firstTextBox = createdNotes[0].get_BoundingBox(doc.GetElement(createdNotes[0].OwnerViewId) as View);
		}

		return report;
	}

	// ───────────────────────────── Parámetros del membrete ─────────────────────────────

	private static void ApplyParameters(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		List<Replacement> replacements = s.Replacements().ToList();
		int replaced = 0;
		int edited = 0;
		var failed = new HashSet<string>();
		var typesDone = new HashSet<ElementId>();

		foreach (ViewSheet sheet in sheets)
		{
			List<(Element Element, ParamScope Scope)> targets = Targets(doc, sheet, typesDone);

			// 1) Reemplazos por valor (R01 → AB, 22/06/2026 → 09/02/2027, EMITIDO PARA APROBACIÓN → As Built).
			foreach ((Element element, ParamScope _) in targets)
			{
				foreach (Parameter p in element.Parameters)
				{
					if (replacements.Count == 0 || !ModelReader.IsCandidate(p) || ModelReader.IsYesNo(p))
					{
						continue;
					}

					string current = Normalize(ModelReader.ValueText(p));
					Replacement match = replacements.FirstOrDefault(r => Normalize(r.OldValue) == current);
					if (match == null)
					{
						continue;
					}

					if (SetValue(p, match.NewValue ?? string.Empty))
					{
						replaced++;
					}
					else
					{
						failed.Add(p.Definition.Name);
					}
				}
			}

			// 2) Parámetros elegidos (tienen prioridad sobre los reemplazos).
			foreach (ParamEdit edit in s.Edits)
			{
				Element element = targets.Where(x => x.Scope == edit.Scope).Select(x => x.Element).FirstOrDefault();
				Parameter p = element?.LookupParameter(edit.Name);
				if (p == null || !ModelReader.IsCandidate(p))
				{
					continue;
				}

				if (SetValue(p, edit.Value ?? string.Empty))
				{
					edited++;
				}
				else
				{
					failed.Add(edit.Name);
				}
			}
		}

		if (replaced > 0)
		{
			report.Add($"Valores reemplazados en el membrete: {replaced}.");
		}

		if (edited > 0)
		{
			report.Add($"Parámetros elegidos cambiados: {edited}.");
		}

		if (failed.Count > 0)
		{
			report.Add("No se pudieron escribir (formato no válido): " + string.Join(", ", failed) + ".");
		}
	}

	/// <summary>Hoja, membrete y tipo de membrete (el tipo solo la primera vez que aparece).</summary>
	private static List<(Element Element, ParamScope Scope)> Targets(Document doc, ViewSheet sheet, HashSet<ElementId> typesDone)
	{
		var targets = new List<(Element, ParamScope)> { (sheet, ParamScope.Hoja) };
		FamilyInstance tb = ModelReader.GetTitleBlock(doc, sheet);
		if (tb != null)
		{
			targets.Add((tb, ParamScope.MembreteEjemplar));
			if (typesDone == null || typesDone.Add(tb.Symbol.Id))
			{
				targets.Add((tb.Symbol, ParamScope.MembreteTipo));
			}
		}

		return targets;
	}

	public static bool SetValue(Parameter p, string value)
	{
		try
		{
			switch (p.StorageType)
			{
				case StorageType.String:
					return p.Set(value);
				case StorageType.Integer:
					return int.TryParse(value.Trim(), out int i) ? p.Set(i) : p.SetValueString(value);
				case StorageType.Double:
					if (p.SetValueString(value))
					{
						return true;
					}

					return double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && p.Set(d);
				default:
					return false;
			}
		}
		catch (Exception)
		{
			return false;
		}
	}

	// ───────────────────────────── Revisiones (tabla Rev N° / Fecha / Descripción) ─────────────────────────────

	/// <summary>
	/// En cada hoja cambia UNA revisión: la que hoy tiene el número actual (o, si no, la descripción o la fecha actual).
	/// Cada revisión cambiada recibe su propia secuencia con un único valor ("AB"), así no aparecen "ABAB".
	/// </summary>
	private static void ApplyRevisions(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (!s.Replacements().Any())
		{
			return;
		}

		var matched = new HashSet<ElementId>();
		foreach (ViewSheet sheet in sheets)
		{
			List<Revision> revisions = sheet.GetAllRevisionIds().Select(id => doc.GetElement(id)).OfType<Revision>().ToList();
			Revision pick =
				(IsActive(s.RevNumber) ? revisions.FirstOrDefault(r => Normalize(sheet.GetRevisionNumberOnSheet(r.Id)) == Normalize(s.RevNumber.OldValue)) : null)
				?? (IsActive(s.RevDescription) ? revisions.FirstOrDefault(r => Normalize(r.Description) == Normalize(s.RevDescription.OldValue)) : null)
				?? (IsActive(s.RevDate) ? revisions.FirstOrDefault(r => Normalize(r.RevisionDate) == Normalize(s.RevDate.OldValue)) : null);
			if (pick != null)
			{
				matched.Add(pick.Id);
			}
		}

		foreach (ElementId id in matched)
		{
			var rev = (Revision)doc.GetElement(id);
			bool issued = rev.Issued;
			if (issued)
			{
				rev.Issued = false;
			}

			if (IsActive(s.RevDate))
			{
				rev.RevisionDate = s.RevDate.NewValue ?? string.Empty;
			}

			if (IsActive(s.RevDescription))
			{
				rev.Description = s.RevDescription.NewValue ?? string.Empty;
			}

			if (IsActive(s.RevNumber) && !string.IsNullOrWhiteSpace(s.RevNumber.NewValue))
			{
				rev.RevisionNumberingSequenceId = GetOrCreateSequence(doc, s.RevNumber.NewValue.Trim(), rev.Id).Id;
			}

			rev.Issued = issued;
		}

		report.Add(matched.Count == 0
			? "Revisiones: ninguna tiene los valores actuales elegidos (no se cambió ninguna)."
			: $"Revisiones cambiadas: {matched.Count} (número, fecha y descripción).");
	}

	private static bool IsActive(Replacement r) => r != null && !string.IsNullOrWhiteSpace(r.OldValue);

	/// <summary>Secuencia alfanumérica propia de la revisión con un único valor (por ejemplo "AB").</summary>
	private static RevisionNumberingSequence GetOrCreateSequence(Document doc, string number, ElementId revisionId)
	{
		string name = SequencePrefix + number + " #" + revisionId.Value;
		var settings = new AlphanumericRevisionSettings();
		settings.SetSequence(new List<string> { number });
		settings.Prefix = string.Empty;
		settings.Suffix = string.Empty;

		RevisionNumberingSequence existing = new FilteredElementCollector(doc)
			.OfClass(typeof(RevisionNumberingSequence))
			.Cast<RevisionNumberingSequence>()
			.FirstOrDefault(q => q.SequenceName == name);
		if (existing != null && existing.NumberType == RevisionNumberType.Alphanumeric)
		{
			existing.SetAlphanumericRevisionSettings(settings);
			return existing;
		}

		return RevisionNumberingSequence.CreateAlphanumericSequence(doc, existing == null ? name : name + "b", settings);
	}

	// ───────────────────────────── Ocultar ─────────────────────────────

	private static void ApplyYesNo(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (s.YesNo.Count == 0)
		{
			return;
		}

		int count = 0;
		var typesDone = new HashSet<ElementId>();
		foreach (ViewSheet sheet in sheets)
		{
			List<(Element Element, ParamScope Scope)> targets = Targets(doc, sheet, typesDone);
			foreach (YesNoEdit edit in s.YesNo)
			{
				Element element = targets.Where(x => x.Scope == edit.Scope).Select(x => x.Element).FirstOrDefault();
				Parameter p = element?.LookupParameter(edit.Name);
				if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Integer && p.Set(edit.Value ? 1 : 0))
				{
					count++;
				}
			}
		}

		report.Add($"Visibilidad del membrete (Sí/No) cambiada: {count}.");
	}

	/// <summary>Nubes y etiquetas de revisión: por la propiedad "Mostrar" de cada revisión y por categoría en las vistas.</summary>
	private static void ApplyClouds(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (!s.HideClouds && !s.HideCloudTags)
		{
			return;
		}

		// Mostrar: Ninguno (sin nubes ni etiquetas) o Etiquetas (solo sin nubes).
		RevisionVisibility? target = s.HideClouds && s.HideCloudTags ? RevisionVisibility.Hidden
			: s.HideClouds ? RevisionVisibility.TagVisible
			: (RevisionVisibility?)null;
		int revisions = 0;
		if (target != null)
		{
			foreach (Revision rev in Revision.GetAllRevisionIds(doc).Select(id => doc.GetElement(id)).OfType<Revision>())
			{
				if (rev.Visibility == target.Value || (target == RevisionVisibility.TagVisible && rev.Visibility == RevisionVisibility.Hidden))
				{
					continue;
				}

				bool issued = rev.Issued;
				try
				{
					if (issued)
					{
						rev.Issued = false;
					}

					rev.Visibility = target.Value;
					revisions++;
				}
				catch (Exception)
				{
				}
				finally
				{
					if (issued)
					{
						rev.Issued = true;
					}
				}
			}
		}

		var categories = new List<ElementId>();
		if (s.HideClouds)
		{
			categories.Add(Category.GetCategory(doc, BuiltInCategory.OST_RevisionClouds)?.Id);
		}

		if (s.HideCloudTags)
		{
			categories.Add(Category.GetCategory(doc, BuiltInCategory.OST_RevisionCloudTags)?.Id);
		}

		categories.RemoveAll(c => c == null);
		var viewsDone = new HashSet<ElementId>();
		int views = 0;
		foreach (ViewSheet sheet in sheets)
		{
			var viewIds = new List<ElementId> { sheet.Id };
			viewIds.AddRange(sheet.GetAllPlacedViews());
			foreach (View view in viewIds.Select(id => doc.GetElement(id)).OfType<View>())
			{
				// Si la vista usa plantilla, la visibilidad la controla la plantilla.
				View targetView = view.ViewTemplateId != ElementId.InvalidElementId && doc.GetElement(view.ViewTemplateId) is View template ? template : view;
				if (!viewsDone.Add(targetView.Id))
				{
					continue;
				}

				bool any = false;
				foreach (ElementId cat in categories)
				{
					try
					{
						if (targetView.CanCategoryBeHidden(cat))
						{
							targetView.SetCategoryHidden(cat, true);
							any = true;
						}
					}
					catch (Exception)
					{
					}
				}

				if (any)
				{
					views++;
				}
			}
		}

		string what = s.HideClouds && s.HideCloudTags ? "Nubes y etiquetas de revisión" : s.HideClouds ? "Nubes de revisión" : "Etiquetas de revisión";
		report.Add($"{what} ocultas ({revisions} revisión(es), {views} vista(s)/plantilla(s)).");
	}

	/// <summary>Tablas de la hoja (también la tabla de revisiones del membrete).</summary>
	public static List<(ScheduleSheetInstance Instance, SheetTable Info)> GetTables(Document doc, ViewSheet sheet)
	{
		var list = new List<(ScheduleSheetInstance, SheetTable)>();
		foreach (ScheduleSheetInstance inst in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
		{
			BoundingBoxXYZ box = inst.get_BoundingBox(sheet);
			if (box == null)
			{
				continue;
			}

			string name = inst.Name;
			if (string.IsNullOrWhiteSpace(name) && doc.GetElement(inst.ScheduleId) is ViewSchedule vs)
			{
				name = vs.Name;
			}

			list.Add((inst, new SheetTable
			{
				Name = name ?? "(tabla)",
				IsTitleBlockRevision = inst.IsTitleblockRevisionSchedule,
				MinX = box.Min.X,
				MinY = box.Min.Y,
				MaxX = box.Max.X,
				MaxY = box.Max.Y
			}));
		}

		return list;
	}

	public static bool MatchesCriterion(string tableName, string criterion) =>
		!string.IsNullOrWhiteSpace(criterion) && Normalize(tableName).Contains(Normalize(criterion));

	/// <summary>
	/// Oculta en las hojas las tablas cuyo nombre contiene el criterio. La tabla de revisiones que vive dentro del membrete
	/// no se puede ocultar sola: se vacía (sin título, encabezados ni filas), lo que afecta a todas las hojas con ese membrete.
	/// </summary>
	private static void ApplyTables(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (string.IsNullOrWhiteSpace(s.TableCriterion))
		{
			return;
		}

		int hidden = 0;
		var emptied = new HashSet<ElementId>();
		var failed = new HashSet<string>();
		foreach (ViewSheet sheet in sheets)
		{
			var toHide = new List<ElementId>();
			foreach ((ScheduleSheetInstance inst, SheetTable info) in GetTables(doc, sheet))
			{
				if (!MatchesCriterion(info.Name, s.TableCriterion))
				{
					continue;
				}

				if (inst.CanBeHidden(sheet))
				{
					toHide.Add(inst.Id);
				}
				else if (doc.GetElement(inst.ScheduleId) is ViewSchedule schedule && (emptied.Contains(schedule.Id) || EmptySchedule(schedule)))
				{
					emptied.Add(schedule.Id);
				}
				else
				{
					failed.Add(info.Name);
				}
			}

			if (toHide.Count > 0)
			{
				sheet.HideElements(toHide);
				hidden += toHide.Count;
			}
		}

		report.Add($"Tablas con \"{s.TableCriterion}\" ocultas: {hidden}" + (emptied.Count > 0 ? $", vaciadas (tabla del membrete): {emptied.Count}" : string.Empty) + "." +
			(failed.Count > 0 ? " No se pudieron ocultar: " + string.Join(", ", failed) + "." : string.Empty));
	}

	/// <summary>Deja la tabla sin título, encabezados, líneas ni filas (un filtro que no cumple ninguna fila).</summary>
	private static bool EmptySchedule(ViewSchedule schedule)
	{
		try
		{
			ScheduleDefinition def = schedule.Definition;
			def.ShowTitle = false;
			def.ShowHeaders = false;
			def.ShowGridLines = false;
			for (int i = 0; i < def.GetFieldCount(); i++)
			{
				try
				{
					def.AddFilter(new ScheduleFilter(def.GetField(i).FieldId, ScheduleFilterType.Equal, "~EMASY-OCULTO~"));
					return true;
				}
				catch (Exception)
				{
					// Ese campo no admite filtro de texto: se prueba con el siguiente.
				}
			}
		}
		catch (Exception)
		{
		}

		return false;
	}

	// ───────────────────────────── Texto AS-BUILT ─────────────────────────────

	public static TextNoteType EnsureTextType(Document doc, TextStyleSettings st, List<string> report)
	{
		string name = string.IsNullOrWhiteSpace(st.TypeName) ? "AS-BUILT" : st.TypeName.Trim();
		TextNoteType type = ModelReader.FindTextType(doc, name);
		bool created = false;
		if (type == null)
		{
			var baseType = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)) as TextNoteType
				?? new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().First();
			type = (TextNoteType)baseType.Duplicate(name);
			created = true;
		}

		Set(type, BuiltInParameter.LINE_COLOR, st.ColorR | (st.ColorG << 8) | (st.ColorB << 16));
		Set(type, BuiltInParameter.LINE_PEN, st.LineWeight);
		Set(type, BuiltInParameter.TEXT_BACKGROUND, st.Transparent ? 1 : 0);
		Set(type, BuiltInParameter.TEXT_BOX_VISIBILITY, st.ShowBorder ? 1 : 0);
		Set(type, BuiltInParameter.LEADER_OFFSET_SHEET, st.LeaderOffsetMm * MmToFeet);
		if (!string.IsNullOrWhiteSpace(st.ArrowheadName))
		{
			ElementType arrow = ModelReader.GetArrowheads(doc).FirstOrDefault(a => string.Equals(a.Name, st.ArrowheadName, StringComparison.OrdinalIgnoreCase));
			if (arrow != null)
			{
				type.get_Parameter(BuiltInParameter.LEADER_ARROWHEAD)?.Set(arrow.Id);
			}
		}

		if (!string.IsNullOrWhiteSpace(st.Font))
		{
			type.get_Parameter(BuiltInParameter.TEXT_FONT)?.Set(st.Font.Trim());
		}

		Set(type, BuiltInParameter.TEXT_SIZE, st.SizeMm * MmToFeet);
		Set(type, BuiltInParameter.TEXT_TAB_SIZE, st.TabMm * MmToFeet);
		Set(type, BuiltInParameter.TEXT_STYLE_BOLD, st.Bold ? 1 : 0);
		Set(type, BuiltInParameter.TEXT_STYLE_ITALIC, st.Italic ? 1 : 0);
		Set(type, BuiltInParameter.TEXT_STYLE_UNDERLINE, st.Underline ? 1 : 0);
		Set(type, BuiltInParameter.TEXT_WIDTH_SCALE, st.WidthFactor);

		report.Add($"Tipo de texto \"{name}\" {(created ? "creado" : "actualizado")} ({st.SizeMm:0.##} mm).");
		return type;
	}

	private static void Set(Element e, BuiltInParameter bip, int value)
	{
		Parameter p = e.get_Parameter(bip);
		if (p != null && !p.IsReadOnly)
		{
			p.Set(value);
		}
	}

	private static void Set(Element e, BuiltInParameter bip, double value)
	{
		Parameter p = e.get_Parameter(bip);
		if (p != null && !p.IsReadOnly)
		{
			p.Set(value);
		}
	}

	private static List<TextNote> PlaceText(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, TextNoteType type, List<string> report)
	{
		var notes = new List<TextNote>();
		int removed = 0;
		foreach (ViewSheet sheet in sheets)
		{
			if (s.ReplaceExistingText)
			{
				var old = new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(TextNote)).Where(n => n.GetTypeId() == type.Id).Select(n => n.Id).ToList();
				if (old.Count > 0)
				{
					doc.Delete(old);
					removed += old.Count;
				}
			}

			GetAnchor(doc, sheet, s, out XYZ point, out HorizontalTextAlignment h, out VerticalTextAlignment v);
			var options = new TextNoteOptions(type.Id) { HorizontalAlignment = h, VerticalAlignment = v, KeepRotatedTextReadable = true };
			notes.Add(TextNote.Create(doc, sheet.Id, point, s.Text.Trim(), options));
		}

		report.Add($"Etiqueta \"{s.Text.Trim()}\" colocada en {notes.Count} hoja(s)" + (removed > 0 ? $" (reemplazó {removed})." : "."));
		return notes;
	}

	/// <summary>Punto de inserción: libre (desde la esquina inferior izquierda del membrete) o arriba a la derecha.</summary>
	public static void GetAnchor(Document doc, ViewSheet sheet, AsBuiltSettings s, out XYZ point, out HorizontalTextAlignment h, out VerticalTextAlignment v)
	{
		GetExtents(doc, sheet, out double minX, out double minY, out double maxX, out double maxY);
		if (s.Anchor == TextAnchor.Libre)
		{
			point = new XYZ(minX + s.XMm * MmToFeet, minY + s.YMm * MmToFeet, 0);
			h = HorizontalTextAlignment.Left;
			v = VerticalTextAlignment.Top;
			return;
		}

		point = new XYZ(maxX - 15 * MmToFeet, maxY - 15 * MmToFeet, 0);
		h = HorizontalTextAlignment.Right;
		v = VerticalTextAlignment.Top;
	}

	/// <summary>Extensión del membrete en la hoja (si no hay membrete, la de la hoja).</summary>
	public static void GetExtents(Document doc, ViewSheet sheet, out double minX, out double minY, out double maxX, out double maxY)
	{
		BoundingBoxXYZ box = ModelReader.GetTitleBlock(doc, sheet)?.get_BoundingBox(sheet);
		if (box != null)
		{
			minX = box.Min.X;
			minY = box.Min.Y;
			maxX = box.Max.X;
			maxY = box.Max.Y;
			return;
		}

		BoundingBoxUV outline = sheet.Outline;
		minX = outline.Min.U;
		minY = outline.Min.V;
		maxX = outline.Max.U;
		maxY = outline.Max.V;
	}

	// ───────────────────────────── Vista previa (calca) ─────────────────────────────

	/// <summary>
	/// Aplica los cambios a una hoja dentro de un grupo de transacciones, exporta la hoja como imagen y deshace todo.
	/// Así la vista previa muestra exactamente cómo quedará (sin tocar el modelo).
	/// </summary>
	public static PreviewResult Preview(Document doc, AsBuiltSettings settings, ElementId sheetId)
	{
		var result = new PreviewResult();
		if (!(doc.GetElement(sheetId) is ViewSheet sheet))
		{
			result.Message = "Elige una hoja.";
			return result;
		}

		GetAnchor(doc, sheet, settings, out XYZ anchor, out _, out _);
		result.AnchorX = anchor.X;
		result.AnchorY = anchor.Y;
		GetExtents(doc, sheet, out result.TbMinX, out result.TbMinY, out _, out _);
		result.Tables = GetTables(doc, sheet).Select(t => t.Info).ToList();

		using (var group = new TransactionGroup(doc, "EMASY: vista previa As-Built"))
		{
			group.Start();
			try
			{
				Apply(doc, settings.ForSheet(sheetId), out BoundingBoxXYZ box);
				result.Real = true;
				if (box != null)
				{
					result.HasTextBox = true;
					result.TextMinX = box.Min.X;
					result.TextMinY = box.Min.Y;
					result.TextMaxX = box.Max.X;
					result.TextMaxY = box.Max.Y;
				}
			}
			catch (Exception ex)
			{
				result.Message = "No se pudo simular los cambios: " + ex.Message;
			}

			try
			{
				ReadOutline(sheet, result);
				result.Image = ExportSheet(doc, sheet, 3600);
			}
			catch (Exception ex)
			{
				result.Message = "No se pudo exportar la imagen de la hoja: " + ex.Message;
			}
			finally
			{
				group.RollBack();
			}
		}

		return result;
	}

	private static void ReadOutline(ViewSheet sheet, PreviewResult result)
	{
		BoundingBoxUV outline = sheet.Outline;
		result.MinX = outline.Min.U;
		result.MinY = outline.Min.V;
		result.MaxX = outline.Max.U;
		result.MaxY = outline.Max.V;
	}

	// ───────────────────────────── Ubicar parámetros en el plano ─────────────────────────────

	/// <summary>
	/// Encuentra dónde se ve cada parámetro de texto: lo vacía temporalmente, exporta la hoja y compara con la original.
	/// Todo se deshace; el modelo no cambia. <paramref name="progress"/> recibe (hechos, total).
	/// </summary>
	public static List<ParamLocation> LocateParameters(Document doc, ElementId sheetId, IList<ParamInfo> candidates, Action<int, int> progress)
	{
		var found = new List<ParamLocation>();
		if (!(doc.GetElement(sheetId) is ViewSheet sheet))
		{
			return found;
		}

		var bounds = new PreviewResult();
		ReadOutline(sheet, bounds);
		List<(Element Element, ParamScope Scope)> targets = Targets(doc, sheet, null);
		var work = candidates
			.Select(c => (Param: c, Parameter: targets.Where(t => t.Scope == c.Scope).Select(t => t.Element.LookupParameter(c.Name)).FirstOrDefault()))
			.Where(x => x.Parameter != null && x.Parameter.StorageType == StorageType.String && !x.Parameter.IsReadOnly && !string.IsNullOrWhiteSpace(x.Parameter.AsString()))
			.ToList();

		const int size = 2000;
		using (Bitmap baseline = ExportSheet(doc, sheet, size))
		{
			for (int i = 0; i < work.Count; i++)
			{
				progress?.Invoke(i, work.Count);
				using (var group = new TransactionGroup(doc, "EMASY: ubicar parámetro"))
				{
					group.Start();
					try
					{
						using (var t = new Transaction(doc, "EMASY: ubicar"))
						{
							t.Start();
							work[i].Parameter.Set(string.Empty);
							t.Commit();
						}

						using Bitmap changed = ExportSheet(doc, sheet, size);
						RectangleF? diff = Difference(baseline, changed);
						if (diff is RectangleF r)
						{
							double fx = (bounds.MaxX - bounds.MinX) / baseline.Width;
							double fy = (bounds.MaxY - bounds.MinY) / baseline.Height;
							found.Add(new ParamLocation
							{
								Param = work[i].Param,
								MinX = bounds.MinX + r.Left * fx,
								MaxX = bounds.MinX + r.Right * fx,
								MaxY = bounds.MaxY - r.Top * fy,
								MinY = bounds.MaxY - r.Bottom * fy
							});
						}
					}
					catch (Exception)
					{
					}
					finally
					{
						group.RollBack();
					}
				}
			}
		}

		progress?.Invoke(work.Count, work.Count);
		return found;
	}

	/// <summary>Rectángulo (píxeles) donde las dos imágenes difieren, o null si son iguales.</summary>
	private static RectangleF? Difference(Bitmap a, Bitmap b)
	{
		if (a.Width != b.Width || a.Height != b.Height)
		{
			return null;
		}

		var rect = new Rectangle(0, 0, a.Width, a.Height);
		BitmapData da = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
		BitmapData db = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
		try
		{
			int bytes = Math.Abs(da.Stride) * a.Height;
			var pa = new byte[bytes];
			var pb = new byte[bytes];
			Marshal.Copy(da.Scan0, pa, 0, bytes);
			Marshal.Copy(db.Scan0, pb, 0, bytes);
			int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, count = 0;
			for (int y = 0; y < a.Height; y++)
			{
				int row = y * da.Stride;
				for (int x = 0; x < a.Width; x++)
				{
					int i = row + x * 4;
					int d = Math.Abs(pa[i] - pb[i]) + Math.Abs(pa[i + 1] - pb[i + 1]) + Math.Abs(pa[i + 2] - pb[i + 2]);
					if (d > 90)
					{
						count++;
						minX = Math.Min(minX, x);
						maxX = Math.Max(maxX, x);
						minY = Math.Min(minY, y);
						maxY = Math.Max(maxY, y);
					}
				}
			}

			return count < 3 ? (RectangleF?)null : RectangleF.FromLTRB(minX - 2, minY - 2, maxX + 3, maxY + 3);
		}
		finally
		{
			a.UnlockBits(da);
			b.UnlockBits(db);
		}
	}

	private static Bitmap ExportSheet(Document doc, ViewSheet sheet, int pixels)
	{
		string folder = Path.Combine(Path.GetTempPath(), "EMASY-AsBuilt", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try
		{
			var options = new ImageExportOptions
			{
				ExportRange = ExportRange.SetOfViews,
				FilePath = Path.Combine(folder, "preview"),
				FitDirection = FitDirectionType.Horizontal,
				HLRandWFViewsFileType = ImageFileType.PNG,
				ShadowViewsFileType = ImageFileType.PNG,
				ImageResolution = ImageResolution.DPI_300,
				ZoomType = ZoomFitType.FitToPage,
				PixelSize = pixels
			};
			options.SetViewsAndSheets(new List<ElementId> { sheet.Id });
			doc.ExportImage(options);

			string file = Directory.GetFiles(folder, "*.png").FirstOrDefault() ?? throw new InvalidOperationException("Revit no generó la imagen.");
			using (FileStream stream = File.OpenRead(file))
			using (var image = Image.FromStream(stream))
			{
				var bmp = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
				using (Graphics g = Graphics.FromImage(bmp))
				{
					g.Clear(Color.White);
					g.DrawImage(image, 0, 0, image.Width, image.Height);
				}

				return bmp;
			}
		}
		finally
		{
			try
			{
				Directory.Delete(folder, true);
			}
			catch (Exception)
			{
			}
		}
	}

	// ───────────────────────────── Utilidades ─────────────────────────────

	/// <summary>Compara sin mayúsculas, tildes ni espacios sobrantes ("Aprobación" = "APROBACION").</summary>
	public static string Normalize(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return string.Empty;
		}

		string decomposed = string.Join(" ", text.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).Normalize(NormalizationForm.FormD);
		var sb = new StringBuilder(decomposed.Length);
		foreach (char c in decomposed)
		{
			if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
			{
				sb.Append(char.ToUpperInvariant(c));
			}
		}

		return sb.ToString();
	}
}

/// <summary>Descarta las advertencias para que no aparezcan diálogos en mitad del proceso.</summary>
internal sealed class SilentWarnings : IFailuresPreprocessor
{
	public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
	{
		foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
		{
			if (failure.GetSeverity() == FailureSeverity.Warning)
			{
				accessor.DeleteWarning(failure);
			}
		}

		return FailureProcessingResult.Continue;
	}
}
