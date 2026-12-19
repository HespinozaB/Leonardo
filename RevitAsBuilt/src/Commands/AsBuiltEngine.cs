using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Image = System.Drawing.Image;

namespace RevitAsBuilt.Commands;

/// <summary>Aplica los cambios As-Built al modelo y genera la vista previa (calca).</summary>
internal static class AsBuiltEngine
{
	private const double MmToFeet = 1.0 / 304.8;

	private const string SequencePrefix = "EMASY As-Built ";

	/// <summary>Aplica todo en una sola transacción. Devuelve el resumen y, si se creó, la caja del texto de la primera hoja.</summary>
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

			// La revisión se procesa antes de los parámetros: se busca por el número que la hoja muestra ahora (R01).
			HashSet<ElementId> asBuiltRevisions = ApplyRevisions(doc, s, sheets, report);
			if (s.RemoveOtherRevisions)
			{
				RemoveOtherRevisions(doc, sheets, asBuiltRevisions, report);
			}

			ApplyParameters(doc, s, sheets, report);
			ApplyYesNo(doc, s, sheets, report);
			ApplySubcategories(doc, s, sheets, report);
			ApplyClouds(doc, s, sheets, report);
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
		var replacements = s.ReplaceInParameters ? s.Replacements().ToList() : new List<Replacement>();
		int replaced = 0;
		int edited = 0;
		var failed = new HashSet<string>();
		var typesDone = new HashSet<ElementId>();

		foreach (ViewSheet sheet in sheets)
		{
			FamilyInstance tb = ModelReader.GetTitleBlock(doc, sheet);
			var targets = new List<(Element Element, ParamScope Scope)> { (sheet, ParamScope.Hoja) };
			if (tb != null)
			{
				targets.Add((tb, ParamScope.MembreteEjemplar));
				if (typesDone.Add(tb.Symbol.Id))
				{
					targets.Add((tb.Symbol, ParamScope.MembreteTipo));
				}
			}

			// 1) Reemplazos por valor (R01 → AB, 22/06/2026 → 09/02/2027, EMITIDO PARA APROBACIÓN → As Built).
			if (replacements.Count > 0)
			{
				foreach ((Element element, ParamScope _) in targets)
				{
					foreach (Parameter p in element.Parameters)
					{
						if (!ModelReader.IsCandidate(p) || ModelReader.IsYesNo(p))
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
			}

			// 2) Cambios elegidos uno a uno (tienen prioridad sobre los reemplazos).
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

	/// <summary>Devuelve las revisiones As-Built (creada o modificadas).</summary>
	private static HashSet<ElementId> ApplyRevisions(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (s.RevisionMode == RevisionMode.NoTocar)
		{
			return new HashSet<ElementId>();
		}

		string newNumber = s.RevNumber?.NewValue?.Trim();
		string newDate = s.RevDate?.NewValue?.Trim();
		string newDescription = s.RevDescription?.NewValue?.Trim();

		if (s.RevisionMode == RevisionMode.AgregarNueva)
		{
			Revision rev = Revision.Create(doc);
			FillRevision(doc, rev, newNumber, newDate, newDescription, s.RevisionIssued);
			foreach (ViewSheet sheet in sheets)
			{
				var ids = sheet.GetAdditionalRevisionIds().ToList();
				ids.Add(rev.Id);
				sheet.SetAdditionalRevisionIds(ids);
			}

			report.Add($"Revisión nueva creada ({newNumber}, {newDate}, {newDescription}) y agregada a {sheets.Count} hoja(s).");
			return new HashSet<ElementId> { rev.Id };
		}

		// Modificar la(s) revisión(es) de las hojas cuyo número, fecha o descripción coincide con el "valor actual".
		var matched = new HashSet<ElementId>();
		foreach (ViewSheet sheet in sheets)
		{
			foreach (ElementId id in sheet.GetAllRevisionIds())
			{
				if (matched.Contains(id) || !(doc.GetElement(id) is Revision rev))
				{
					continue;
				}

				bool byNumber = IsActive(s.RevNumber) && Normalize(sheet.GetRevisionNumberOnSheet(id)) == Normalize(s.RevNumber.OldValue);
				bool byDate = IsActive(s.RevDate) && Normalize(rev.RevisionDate) == Normalize(s.RevDate.OldValue);
				bool byDescription = IsActive(s.RevDescription) && Normalize(rev.Description) == Normalize(s.RevDescription.OldValue);
				if (byNumber || byDate || byDescription)
				{
					matched.Add(id);
				}
			}
		}

		foreach (ElementId id in matched)
		{
			var rev = (Revision)doc.GetElement(id);
			FillRevision(doc, rev, IsActive(s.RevNumber) ? newNumber : null, IsActive(s.RevDate) ? newDate : null,
				IsActive(s.RevDescription) ? newDescription : null, s.RevisionIssued || rev.Issued);
		}

		report.Add(matched.Count == 0
			? "Revisiones: ninguna coincide con los valores actuales (no se modificó ninguna)."
			: $"Revisiones modificadas: {matched.Count} (número, fecha y descripción de la tabla de revisiones).");
		return matched;
	}

	/// <summary>
	/// Quita de las hojas las revisiones agregadas a mano (las que llenan la tabla de control de cambios), menos la As-Built.
	/// Las que vienen de nubes dibujadas en las vistas de la hoja no se pueden quitar sin borrar las nubes: se informan.
	/// </summary>
	private static void RemoveOtherRevisions(Document doc, List<ViewSheet> sheets, HashSet<ElementId> keep, List<string> report)
	{
		int removed = 0;
		int fromClouds = 0;
		foreach (ViewSheet sheet in sheets)
		{
			ICollection<ElementId> additional = sheet.GetAdditionalRevisionIds();
			var kept = additional.Where(keep.Contains).ToList();
			if (kept.Count != additional.Count)
			{
				removed += additional.Count - kept.Count;
				sheet.SetAdditionalRevisionIds(kept);
			}

			fromClouds += sheet.GetAllRevisionIds().Count(id => !keep.Contains(id));
		}

		report.Add($"Revisiones quitadas de las hojas (tabla de control de cambios): {removed}." +
			(fromClouds > 0 ? $" Quedan {fromClouds} porque tienen nubes en las vistas de la hoja." : string.Empty));
	}

	private static bool IsActive(Replacement r) => r != null && !string.IsNullOrWhiteSpace(r.OldValue);

	private static void FillRevision(Document doc, Revision rev, string number, string date, string description, bool issued)
	{
		// Una revisión emitida está bloqueada: se libera, se edita y se vuelve a emitir.
		if (rev.Issued)
		{
			rev.Issued = false;
		}

		if (date != null)
		{
			rev.RevisionDate = date;
		}

		if (description != null)
		{
			rev.Description = description;
		}

		if (!string.IsNullOrEmpty(number))
		{
			rev.RevisionNumberingSequenceId = GetOrCreateSequence(doc, number).Id;
		}

		rev.Issued = issued;
	}

	/// <summary>Secuencia alfanumérica con un único valor (por ejemplo "AB") para que la revisión se numere así.</summary>
	private static RevisionNumberingSequence GetOrCreateSequence(Document doc, string number)
	{
		string name = SequencePrefix + number;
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

		if (existing != null)
		{
			name += " " + DateTime.Now.ToString("HHmmss");
		}

		return RevisionNumberingSequence.CreateAlphanumericSequence(doc, name, settings);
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
			FamilyInstance tb = ModelReader.GetTitleBlock(doc, sheet);
			foreach (YesNoEdit edit in s.YesNo)
			{
				Element element = edit.Scope switch
				{
					ParamScope.Hoja => sheet,
					ParamScope.MembreteEjemplar => tb,
					_ => tb != null && !typesDone.Contains(tb.Symbol.Id) ? tb.Symbol : null
				};
				Parameter p = element?.LookupParameter(edit.Name);
				if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Integer && p.Set(edit.Value ? 1 : 0))
				{
					count++;
				}
			}

			if (tb != null)
			{
				typesDone.Add(tb.Symbol.Id);
			}
		}

		report.Add($"Parámetros de visibilidad (Sí/No) del membrete cambiados: {count}.");
	}

	private static void ApplySubcategories(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (s.HideSubcategories.Count == 0)
		{
			return;
		}

		int count = 0;
		foreach (ViewSheet sheet in sheets)
		{
			foreach (ElementId id in s.HideSubcategories)
			{
				try
				{
					if (sheet.CanCategoryBeHidden(id))
					{
						sheet.SetCategoryHidden(id, true);
						count++;
					}
				}
				catch (Exception)
				{
					// La hoja tiene una plantilla que controla la visibilidad: se omite.
				}
			}
		}

		report.Add($"Subcategorías del membrete ocultadas en las hojas: {count}.");
	}

	private static void ApplyClouds(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		if (s.HideCloudsByRevision)
		{
			int count = 0;
			foreach (ElementId id in Revision.GetAllRevisionIds(doc))
			{
				if (!(doc.GetElement(id) is Revision rev) || rev.Visibility == RevisionVisibility.Hidden)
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

					rev.Visibility = RevisionVisibility.Hidden;
					count++;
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

			report.Add($"Revisiones con nubes y etiquetas ocultas (Mostrar: Ninguno): {count}.");
		}

		if (s.HideCloudsInViews)
		{
			var categories = new[] { BuiltInCategory.OST_RevisionClouds, BuiltInCategory.OST_RevisionCloudTags }
				.Select(c => Category.GetCategory(doc, c)?.Id)
				.Where(id => id != null)
				.ToList();
			var viewsDone = new HashSet<ElementId>();
			int views = 0;
			int skipped = 0;
			foreach (ViewSheet sheet in sheets)
			{
				var viewIds = new List<ElementId> { sheet.Id };
				viewIds.AddRange(sheet.GetAllPlacedViews());
				foreach (ElementId viewId in viewIds)
				{
					if (!(doc.GetElement(viewId) is View view))
					{
						continue;
					}

					// Si la vista usa plantilla, la visibilidad la controla la plantilla.
					View target = view.ViewTemplateId != ElementId.InvalidElementId && doc.GetElement(view.ViewTemplateId) is View template
						? template
						: view;
					if (!viewsDone.Add(target.Id))
					{
						continue;
					}

					bool any = false;
					foreach (ElementId cat in categories)
					{
						try
						{
							if (target.CanCategoryBeHidden(cat))
							{
								target.SetCategoryHidden(cat, true);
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
					else
					{
						skipped++;
					}
				}
			}

			report.Add($"Nubes de revisión ocultas por Visibilidad/Gráficos en {views} vista(s)/plantilla(s)" +
				(skipped > 0 ? $" ({skipped} no lo permiten)." : "."));
		}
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

		Set(type, BuiltInParameter.LINE_COLOR, st.Color.R | (st.Color.G << 8) | (st.Color.B << 16));
		Set(type, BuiltInParameter.LINE_PEN, st.LineWeight);
		Set(type, BuiltInParameter.TEXT_BACKGROUND, st.Transparent ? 1 : 0);
		Set(type, BuiltInParameter.TEXT_BOX_VISIBILITY, st.ShowBorder ? 1 : 0);
		Set(type, BuiltInParameter.LEADER_OFFSET_SHEET, st.LeaderOffsetMm * MmToFeet);
		if (!string.IsNullOrWhiteSpace(st.ArrowheadName))
		{
			ElementType arrow = ModelReader.GetArrowheads(doc)
				.FirstOrDefault(a => string.Equals(a.Name, st.ArrowheadName, StringComparison.OrdinalIgnoreCase));
			if (arrow != null)
			{
				type.get_Parameter(BuiltInParameter.LEADER_ARROWHEAD)?.Set(arrow.Id);
			}
			else
			{
				report.Add($"No existe la punta de flecha \"{st.ArrowheadName}\" en el modelo: se dejó la del tipo.");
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

		report.Add($"Tipo de texto \"{name}\" {(created ? "creado" : "actualizado")}: {st.SizeMm:0.##} mm, {st.Font}, " +
			$"color {st.Color.R},{st.Color.G},{st.Color.B}, grosor {st.LineWeight}, factor {st.WidthFactor:0.###}.");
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
				var old = new FilteredElementCollector(doc, sheet.Id)
					.OfClass(typeof(TextNote))
					.Where(n => n.GetTypeId() == type.Id)
					.Select(n => n.Id)
					.ToList();
				if (old.Count > 0)
				{
					doc.Delete(old);
					removed += old.Count;
				}
			}

			GetAnchor(doc, sheet, s, out XYZ point, out HorizontalTextAlignment h, out VerticalTextAlignment v);
			var options = new TextNoteOptions(type.Id)
			{
				HorizontalAlignment = h,
				VerticalAlignment = v,
				KeepRotatedTextReadable = true
			};
			notes.Add(TextNote.Create(doc, sheet.Id, point, s.Text.Trim(), options));
		}

		report.Add($"Texto \"{s.Text.Trim()}\" colocado en {notes.Count} hoja(s)" + (removed > 0 ? $" (reemplazó {removed} anterior(es))." : "."));
		return notes;
	}

	/// <summary>Punto de inserción del texto según la esquina del membrete y los márgenes (hacia dentro).</summary>
	public static void GetAnchor(Document doc, ViewSheet sheet, AsBuiltSettings s, out XYZ point,
		out HorizontalTextAlignment h, out VerticalTextAlignment v)
	{
		GetExtents(doc, sheet, out double minX, out double minY, out double maxX, out double maxY);
		double mx = s.XMm * MmToFeet;
		double my = s.YMm * MmToFeet;
		switch (s.Anchor)
		{
			case TextAnchor.Libre:
				point = new XYZ(minX + mx, minY + my, 0);
				h = HorizontalTextAlignment.Left;
				v = VerticalTextAlignment.Top;
				break;
			case TextAnchor.SuperiorIzquierda:
				point = new XYZ(minX + mx, maxY - my, 0);
				h = HorizontalTextAlignment.Left;
				v = VerticalTextAlignment.Top;
				break;
			case TextAnchor.InferiorDerecha:
				point = new XYZ(maxX - mx, minY + my, 0);
				h = HorizontalTextAlignment.Right;
				v = VerticalTextAlignment.Bottom;
				break;
			case TextAnchor.InferiorIzquierda:
				point = new XYZ(minX + mx, minY + my, 0);
				h = HorizontalTextAlignment.Left;
				v = VerticalTextAlignment.Bottom;
				break;
			case TextAnchor.Centro:
				point = new XYZ((minX + maxX) / 2 + mx, (minY + maxY) / 2 + my, 0);
				h = HorizontalTextAlignment.Center;
				v = VerticalTextAlignment.Middle;
				break;
			default:
				point = new XYZ(maxX - mx, maxY - my, 0);
				h = HorizontalTextAlignment.Right;
				v = VerticalTextAlignment.Top;
				break;
		}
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
		var result = new PreviewResult { Anchor = settings.Anchor };
		if (!(doc.GetElement(sheetId) is ViewSheet sheet))
		{
			result.Message = "Elige una hoja para la vista previa.";
			return result;
		}

		GetAnchor(doc, sheet, settings, out XYZ anchor, out _, out _);
		GetExtents(doc, sheet, out result.TbMinX, out result.TbMinY, out _, out _);
		result.AnchorX = anchor.X;
		result.AnchorY = anchor.Y;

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
				result.Message = "No se pudo simular los cambios (" + ex.Message + "): se muestra un dibujo aproximado.";
			}

			try
			{
				BoundingBoxUV outline = sheet.Outline;
				result.MinX = outline.Min.U;
				result.MinY = outline.Min.V;
				result.MaxX = outline.Max.U;
				result.MaxY = outline.Max.V;
				result.Image = ExportSheet(doc, sheet);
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

	private static Bitmap ExportSheet(Document doc, ViewSheet sheet)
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
				PixelSize = 3600
			};
			options.SetViewsAndSheets(new List<ElementId> { sheet.Id });
			doc.ExportImage(options);

			string file = Directory.GetFiles(folder, "*.png").FirstOrDefault();
			if (file == null)
			{
				throw new InvalidOperationException("Revit no generó la imagen.");
			}

			using (FileStream stream = File.OpenRead(file))
			using (var image = Image.FromStream(stream))
			{
				return new Bitmap(image);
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
