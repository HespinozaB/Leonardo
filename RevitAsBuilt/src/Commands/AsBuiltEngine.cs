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
	public static List<string> Apply(Document doc, AsBuiltSettings s, out BoundingBoxXYZ firstTextBox, Action<string> progress = null)
	{
		var report = new List<string>();
		firstTextBox = null;
		var createdNotes = new List<TextNote>();
		var clock = System.Diagnostics.Stopwatch.StartNew();
		var times = new List<string>();
		void Lap(string name)
		{
			times.Add($"{name} {clock.Elapsed.TotalSeconds:0.0}s");
			clock.Restart();
		}

		void Step(string text) => progress?.Invoke(text);

		List<ViewSheet> sheets = s.SheetIds.Select(id => doc.GetElement(id)).OfType<ViewSheet>().ToList();

		// Todo lo que necesita "medir" la hoja se calcula ANTES de cambiar nada: medir después de un cambio obliga a
		// Revit a regenerar el modelo, y hacerlo hoja por hoja era lo que volvía lento el proceso con muchos planos.
		var anchors = new Dictionary<ElementId, (XYZ Point, HorizontalTextAlignment H, VerticalTextAlignment V)>();
		Step($"Midiendo {sheets.Count} hoja(s)…");
		if (s.PlaceText)
		{
			foreach (ViewSheet sheet in sheets)
			{
				GetAnchor(doc, sheet, s, out XYZ point, out HorizontalTextAlignment h, out VerticalTextAlignment v);
				anchors[sheet.Id] = (point, h, v);
			}
		}

		TablePlan tables = PlanTables(doc, s, sheets);
		RevisionPlan revisions = PlanRevisions(doc, s, sheets);
		Lap("medir");
		using (var t = new Transaction(doc, "EMASY: Membrete As-Built"))
		{
			FailureHandlingOptions options = t.GetFailureHandlingOptions();
			options.SetFailuresPreprocessor(new SilentWarnings());
			options.SetForcedModalHandling(false);
			t.SetFailureHandlingOptions(options);
			t.Start();

			// La revisión se procesa antes que los parámetros: se busca por el número que la hoja muestra ahora (R01).
			Step("Revisiones…");
			Revision newRevision = ApplyRevisions(doc, s, sheets, report);
			ApplyPreviousRevisions(doc, s, sheets, newRevision, revisions, report);
			Lap("revisiones");
			Step($"Parámetros del membrete en {sheets.Count} hoja(s)…");
			ApplyParameters(doc, s, sheets, report);
			Lap("parámetros");
			Step("Ocultando elementos…");
			ApplyYesNo(doc, s, sheets, report);
			ApplyClouds(doc, s, sheets, report);
			ApplyTables(doc, s, tables, report);

			Lap("ocultar");
			Step("Colocando la etiqueta…");
			if (s.PlaceText && !string.IsNullOrWhiteSpace(s.Text))
			{
				TextNoteType type = EnsureTextType(doc, s.Style, report);
				createdNotes = PlaceText(doc, s, sheets, type, anchors, report);
			}

			Lap("etiqueta");
			Step("Guardando y regenerando el modelo…");
			t.Commit();
			Lap("guardar");
		}

		report.Add("Tiempos: " + string.Join(" · ", times));

		if (createdNotes.Count > 0 && createdNotes[0].IsValidObject)
		{
			firstTextBox = createdNotes[0].get_BoundingBox(doc.GetElement(createdNotes[0].OwnerViewId) as View);
		}

		return report;
	}

	// ───────────────────────────── Parámetros del membrete ─────────────────────────────

	private static void ApplyParameters(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		int edited = 0;
		var failed = new HashSet<string>();
		var typesDone = new HashSet<ElementId>();

		foreach (ViewSheet sheet in sheets)
		{
			List<(Element Element, ParamScope Scope)> targets = Targets(doc, sheet, typesDone);

			// Parámetros elegidos (o seleccionados en el plano).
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
	/// Agrega a las hojas una revisión NUEVA (por ejemplo AB · 09/02/2027 · As Built); las anteriores (R01…) se mantienen.
	/// Si ya existe una revisión con la misma fecha y descripción (porque ya se aplicó antes) se reutiliza y no se duplica.
	/// El número sale de una secuencia propia con un único valor ("AB").
	/// </summary>
	private static Revision ApplyRevisions(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, List<string> report)
	{
		NewRevision n = s.Revision;
		if (n == null)
		{
			return null;
		}

		string date = n.Date?.Trim() ?? string.Empty;
		string description = n.Description?.Trim() ?? string.Empty;
		Revision rev = Revision.GetAllRevisionIds(doc)
			.Select(id => doc.GetElement(id))
			.OfType<Revision>()
			.FirstOrDefault(r => Normalize(r.RevisionDate) == Normalize(date) && Normalize(r.Description) == Normalize(description));
		bool created = rev == null;
		if (created)
		{
			rev = Revision.Create(doc);
			rev.RevisionDate = date;
			rev.Description = description;
		}

		if (!string.IsNullOrWhiteSpace(n.Number))
		{
			bool issued = rev.Issued;
			try
			{
				rev.Issued = false;
				rev.RevisionNumberingSequenceId = GetOrCreateSequence(doc, n.Number.Trim(), rev.Id).Id;
			}
			catch (Exception)
			{
				report.Add($"No se pudo numerar la revisión como \"{n.Number}\".");
			}
			finally
			{
				rev.Issued = issued;
			}
		}

		int added = 0;
		foreach (ViewSheet sheet in sheets)
		{
			ICollection<ElementId> ids = sheet.GetAdditionalRevisionIds();
			if (!ids.Contains(rev.Id))
			{
				var list = ids.ToList();
				list.Add(rev.Id);
				sheet.SetAdditionalRevisionIds(list);
				added++;
			}
		}

		report.Add($"Revisión {(created ? "nueva" : "existente")} {n.Number} · {date} · {description} agregada a {added} hoja(s).");
		return rev;
	}

	/// <summary>Lo que hay que saber de las revisiones de cada hoja, leído antes de cambiar nada.</summary>
	private sealed class RevisionPlan
	{
		/// <summary>Revisiones que la hoja muestra porque tiene nubes (en la hoja o en sus vistas): no se pueden quitar de la lista.</summary>
		public readonly Dictionary<ElementId, HashSet<ElementId>> FromClouds = new Dictionary<ElementId, HashSet<ElementId>>();
		public readonly Dictionary<ElementId, ElementId> Current = new Dictionary<ElementId, ElementId>();
		/// <summary>Tablas de revisiones del membrete de cada hoja.</summary>
		public readonly Dictionary<ElementId, List<ElementId>> Schedules = new Dictionary<ElementId, List<ElementId>>();
		/// <summary>Nubes de revisión en la hoja y en sus vistas.</summary>
		public readonly Dictionary<ElementId, List<ElementId>> Clouds = new Dictionary<ElementId, List<ElementId>>();
	}

	private static RevisionPlan PlanRevisions(Document doc, AsBuiltSettings s, List<ViewSheet> sheets)
	{
		var plan = new RevisionPlan();
		if (!s.HidePreviousRevisions)
		{
			return plan;
		}

		Dictionary<ElementId, List<ScheduleSheetInstance>> index = ModelReader.ByOwnerView<ScheduleSheetInstance>(doc, s.SheetIds);
		var sheetViews = sheets.ToDictionary(x => x.Id, x => new List<ElementId>(x.GetAllPlacedViews()) { x.Id });
		Dictionary<ElementId, List<RevisionCloud>> clouds = ModelReader.ByOwnerView<RevisionCloud>(doc,
			sheetViews.Values.SelectMany(v => v).Distinct().ToList());
		foreach (ViewSheet sheet in sheets)
		{
			plan.Clouds[sheet.Id] = sheetViews[sheet.Id]
				.SelectMany(v => clouds.TryGetValue(v, out List<RevisionCloud> list) ? list : new List<RevisionCloud>())
				.Select(c => c.Id).ToList();
			var additional = new HashSet<ElementId>(sheet.GetAdditionalRevisionIds());
			plan.FromClouds[sheet.Id] = new HashSet<ElementId>(sheet.GetAllRevisionIds().Where(id => !additional.Contains(id)));
			plan.Current[sheet.Id] = sheet.GetCurrentRevision();
			plan.Schedules[sheet.Id] = index.TryGetValue(sheet.Id, out List<ScheduleSheetInstance> list)
				? list.Where(x => x.IsTitleblockRevisionSchedule).Select(x => x.ScheduleId).Distinct().ToList()
				: new List<ElementId>();
		}

		return plan;
	}

	/// <summary>
	/// Deja en la tabla de revisiones de cada hoja solo la revisión nueva (AB). Las demás se quitan de la hoja; si alguna
	/// sigue apareciendo porque tiene nubes en la hoja o en sus vistas, la tabla de revisiones del membrete se filtra
	/// para mostrar solo esa revisión (eso vale para todas las hojas con ese membrete).
	/// </summary>
	private static void ApplyPreviousRevisions(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, Revision newRevision,
		RevisionPlan plan, List<string> report)
	{
		if (!s.HidePreviousRevisions)
		{
			return;
		}

		int removedFrom = 0;
		var needFilter = new List<(ViewSheet Sheet, ElementId Keep)>();
		var filterTargets = new Dictionary<ElementId, ElementId>();
		var conflicts = new HashSet<ElementId>();
		foreach (ViewSheet sheet in sheets)
		{
			ElementId keep = newRevision?.Id ?? (plan.Current.TryGetValue(sheet.Id, out ElementId c) ? c : ElementId.InvalidElementId);
			if (keep == ElementId.InvalidElementId)
			{
				continue;
			}

			ICollection<ElementId> ids = sheet.GetAdditionalRevisionIds();
			var only = ids.Where(id => id == keep).ToList();
			if (only.Count != ids.Count)
			{
				sheet.SetAdditionalRevisionIds(only);
				removedFrom++;
			}

			if (plan.FromClouds.TryGetValue(sheet.Id, out HashSet<ElementId> clouds) && clouds.Any(id => id != keep))
			{
				needFilter.Add((sheet, keep));
				foreach (ElementId schedule in plan.Schedules[sheet.Id])
				{
					if (filterTargets.TryGetValue(schedule, out ElementId other) && other != keep)
					{
						conflicts.Add(schedule);
					}

					filterTargets[schedule] = keep;
				}
			}
		}

		int filtered = 0;
		var filteredOk = new HashSet<ElementId>();
		foreach (KeyValuePair<ElementId, ElementId> entry in filterTargets)
		{
			if (!conflicts.Contains(entry.Key) && doc.GetElement(entry.Key) is ViewSchedule schedule
				&& doc.GetElement(entry.Value) is Revision rev && FilterToRevision(schedule, rev))
			{
				filtered++;
				filteredOk.Add(entry.Key);
			}
		}

		// Si la tabla del membrete no se pudo filtrar, las nubes de revisiones anteriores de esa hoja pasan a la revisión
		// nueva (quedan ocultas): así la hoja deja de "tener" R01, R02…
		int moved = 0;
		foreach ((ViewSheet sheet, ElementId keep) in needFilter)
		{
			List<ElementId> schedules = plan.Schedules[sheet.Id];
			if (schedules.Count > 0 && schedules.All(filteredOk.Contains))
			{
				continue;
			}

			foreach (RevisionCloud cloud in plan.Clouds[sheet.Id].Select(id => doc.GetElement(id)).OfType<RevisionCloud>())
			{
				if (cloud.RevisionId == keep || !(doc.GetElement(cloud.RevisionId) is Revision old))
				{
					continue;
				}

				bool issued = old.Issued;
				try
				{
					old.Issued = false;
					cloud.RevisionId = keep;
					moved++;
				}
				catch (Exception)
				{
				}
				finally
				{
					old.Issued = issued;
				}
			}
		}

		report.Add($"Revisiones anteriores quitadas de {removedFrom} hoja(s); queda solo la {(newRevision != null ? "nueva" : "actual")}." +
			(filtered > 0 ? $" {filtered} tabla(s) de revisiones del membrete filtrada(s) porque había nubes de revisiones anteriores (afecta a las hojas con ese membrete)." : string.Empty) +
			(moved > 0 ? $" {moved} nube(s) de revisiones anteriores pasadas a la revisión nueva." : string.Empty) +
			(conflicts.Count > 0 ? " Algunas hojas con el mismo membrete tienen revisiones actuales distintas: no se filtró su tabla." : string.Empty));
	}

	/// <summary>Filtra la tabla de revisiones para que muestre solo la revisión indicada (por fecha y descripción, o por número).</summary>
	private static bool FilterToRevision(ViewSchedule schedule, Revision rev)
	{
		try
		{
			ScheduleDefinition def = schedule.Definition;
			var wanted = new List<(BuiltInParameter Param, string Value)>
			{
				(BuiltInParameter.PROJECT_REVISION_REVISION_DESCRIPTION, rev.Description),
				(BuiltInParameter.PROJECT_REVISION_REVISION_DATE, rev.RevisionDate),
				(BuiltInParameter.PROJECT_REVISION_REVISION_NUM, rev.RevisionNumber)
			};
			bool any = false;
			foreach ((BuiltInParameter param, string value) in wanted)
			{
				if (string.IsNullOrEmpty(value) || (any && param == BuiltInParameter.PROJECT_REVISION_REVISION_NUM))
				{
					continue;
				}

				ScheduleField field = Enumerable.Range(0, def.GetFieldCount()).Select(def.GetField)
					.FirstOrDefault(f => f.ParameterId == new ElementId(param));
				if (field == null)
				{
					continue;
				}

				// Se reemplaza un filtro "igual a" anterior sobre el mismo campo (de una aplicación previa).
				IList<ScheduleFilter> filters = def.GetFilters();
				for (int i = filters.Count - 1; i >= 0; i--)
				{
					if (filters[i].FieldId == field.FieldId && filters[i].FilterType == ScheduleFilterType.Equal)
					{
						def.RemoveFilter(i);
					}
				}

				try
				{
					def.AddFilter(new ScheduleFilter(field.FieldId, ScheduleFilterType.Equal, value));
					any = true;
				}
				catch (Exception)
				{
				}
			}

			return any;
		}
		catch (Exception)
		{
			return false;
		}
	}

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

	/// <summary>
	/// Tablas de la hoja: tablas de planificación (también la de revisiones del membrete) y leyendas o vistas de dibujo
	/// colocadas, que a menudo hacen de tabla. Las que Revit no sabe medir se listan igual (sin recuadro en el plano).
	/// </summary>
	public static List<(Element Element, SheetTable Info)> GetTables(Document doc, ViewSheet sheet,
		Dictionary<ElementId, List<ScheduleSheetInstance>> schedules = null, Dictionary<ElementId, List<Viewport>> viewports = null,
		bool measure = true)
	{
		var list = new List<(Element, SheetTable)>();
		schedules ??= ModelReader.ByOwnerView<ScheduleSheetInstance>(doc, new[] { sheet.Id });
		viewports ??= ModelReader.ByOwnerView<Viewport>(doc, new[] { sheet.Id });

		if (schedules.TryGetValue(sheet.Id, out List<ScheduleSheetInstance> instances))
		{
			foreach (ScheduleSheetInstance inst in instances)
			{
				string name = inst.Name;
				if (string.IsNullOrWhiteSpace(name) && doc.GetElement(inst.ScheduleId) is ViewSchedule vs)
				{
					name = vs.Name;
				}

				// Medir solo para la vista previa: al aplicar no hace falta y obligaría a regenerar.
				BoundingBoxXYZ box = null;
				if (measure)
				{
					try
					{
						box = inst.get_BoundingBox(sheet);
					}
					catch (Exception)
					{
					}
				}

				var info = new SheetTable { Name = name ?? "(tabla)", IsTitleBlockRevision = inst.IsTitleblockRevisionSchedule };
				if (box != null)
				{
					SetBox(info, box.Min.X, box.Min.Y, box.Max.X, box.Max.Y);
				}

				list.Add((inst, info));
			}
		}

		if (viewports.TryGetValue(sheet.Id, out List<Viewport> vps))
		{
			foreach (Viewport vp in vps)
			{
				if (!(doc.GetElement(vp.ViewId) is View view) || (view.ViewType != ViewType.Legend && view.ViewType != ViewType.DraftingView))
				{
					continue;
				}

				var info = new SheetTable { Name = view.Name, Kind = view.ViewType == ViewType.Legend ? "leyenda" : "vista de dibujo" };
				if (measure)
				{
					try
					{
						Outline o = vp.GetBoxOutline();
						SetBox(info, o.MinimumPoint.X, o.MinimumPoint.Y, o.MaximumPoint.X, o.MaximumPoint.Y);
					}
					catch (Exception)
					{
					}
				}

				list.Add((vp, info));
			}
		}

		return list;
	}

	private static void SetBox(SheetTable t, double minX, double minY, double maxX, double maxY)
	{
		t.HasBox = maxX > minX && maxY > minY;
		t.MinX = minX;
		t.MinY = minY;
		t.MaxX = maxX;
		t.MaxY = maxY;
	}

	public static bool MatchesCriterion(string tableName, string criterion) =>
		!string.IsNullOrWhiteSpace(criterion) && Normalize(tableName).Contains(Normalize(criterion));

	/// <summary>Qué hacer con las tablas: se decide antes de cambiar nada (consultar después obligaría a regenerar).</summary>
	private sealed class TablePlan
	{
		public readonly Dictionary<ElementId, List<ElementId>> Hide = new Dictionary<ElementId, List<ElementId>>();
		public readonly HashSet<ElementId> Empty = new HashSet<ElementId>();
		public readonly HashSet<string> Names = new HashSet<string>();
	}

	private static TablePlan PlanTables(Document doc, AsBuiltSettings s, List<ViewSheet> sheets)
	{
		var plan = new TablePlan();
		if (!s.HideTables || string.IsNullOrWhiteSpace(s.TableCriterion))
		{
			return plan;
		}

		Dictionary<ElementId, List<ScheduleSheetInstance>> index = ModelReader.ByOwnerView<ScheduleSheetInstance>(doc, s.SheetIds);
		Dictionary<ElementId, List<Viewport>> viewports = ModelReader.ByOwnerView<Viewport>(doc, s.SheetIds);
		foreach (ViewSheet sheet in sheets)
		{
			foreach ((Element inst, SheetTable info) in GetTables(doc, sheet, index, viewports, measure: false))
			{
				if (!MatchesCriterion(info.Name, s.TableCriterion))
				{
					continue;
				}

				plan.Names.Add(info.Name);
				if (inst.CanBeHidden(sheet))
				{
					if (!plan.Hide.TryGetValue(sheet.Id, out List<ElementId> ids))
					{
						plan.Hide[sheet.Id] = ids = new List<ElementId>();
					}

					ids.Add(inst.Id);
				}
				else if (inst is ScheduleSheetInstance schedule)
				{
					plan.Empty.Add(schedule.ScheduleId);
				}
			}
		}

		return plan;
	}

	/// <summary>
	/// Oculta en las hojas las tablas cuyo nombre contiene el criterio. La tabla de revisiones que vive dentro del membrete
	/// no se puede ocultar sola: se vacía (sin título, encabezados ni filas), lo que afecta a todas las hojas con ese membrete.
	/// </summary>
	private static void ApplyTables(Document doc, AsBuiltSettings s, TablePlan plan, List<string> report)
	{
		if (!s.HideTables || string.IsNullOrWhiteSpace(s.TableCriterion))
		{
			return;
		}

		int hidden = 0;
		foreach (KeyValuePair<ElementId, List<ElementId>> entry in plan.Hide)
		{
			if (doc.GetElement(entry.Key) is ViewSheet sheet)
			{
				sheet.HideElements(entry.Value);
				hidden += entry.Value.Count;
			}
		}

		int emptied = plan.Empty.Count(id => doc.GetElement(id) is ViewSchedule schedule && EmptySchedule(schedule));
		report.Add($"Tablas con \"{s.TableCriterion}\" ocultas: {hidden}" + (emptied > 0 ? $", vaciadas (tabla del membrete): {emptied}" : string.Empty) +
			(plan.Names.Count == 0 ? " (ninguna coincide)." : "."));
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
		Parameter arrowParam = type.get_Parameter(BuiltInParameter.LEADER_ARROWHEAD);
		string currentArrow = arrowParam == null ? null : (doc.GetElement(arrowParam.AsElementId()) as ElementType)?.Name;
		if (!string.IsNullOrWhiteSpace(st.ArrowheadName) && !string.Equals(currentArrow, st.ArrowheadName, StringComparison.OrdinalIgnoreCase))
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

	private static List<TextNote> PlaceText(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, TextNoteType type,
		Dictionary<ElementId, (XYZ Point, HorizontalTextAlignment H, VerticalTextAlignment V)> anchors, List<string> report)
	{
		var notes = new List<TextNote>();
		int removed = 0;
		int failed = 0;
		if (s.ReplaceExistingText)
		{
			// Un solo borrado para todas las hojas.
			var old = ModelReader.ByOwnerView<TextNote>(doc, s.SheetIds).Values
				.SelectMany(l => l)
				.Where(n => n.GetTypeId() == type.Id)
				.Select(n => n.Id)
				.ToList();
			if (old.Count > 0)
			{
				doc.Delete(old);
				removed = old.Count;
			}
		}

		foreach (ViewSheet sheet in sheets)
		{
			try
			{
				(XYZ point, HorizontalTextAlignment h, VerticalTextAlignment v) = anchors[sheet.Id];
				var options = new TextNoteOptions(type.Id) { HorizontalAlignment = h, VerticalAlignment = v, KeepRotatedTextReadable = true };
				notes.Add(TextNote.Create(doc, sheet.Id, point, s.Text.Trim(), options));
			}
			catch (Exception)
			{
				failed++;
			}
		}

		report.Add($"Etiqueta \"{s.Text.Trim()}\" colocada en {notes.Count} hoja(s)" + (removed > 0 ? $" (reemplazó {removed})" : string.Empty) +
			(failed > 0 ? $"; no se pudo en {failed}." : "."));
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
		Dictionary<ElementId, Outline> boxes = settings.PreviewDrawings ? null : ModelViewBoxes(doc, sheet);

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
				List<(string Name, Outline Box)> hidden = settings.PreviewDrawings ? null : HideModelViews(doc, sheet, boxes);
				result.Image = ExportSheet(doc, sheet, PreviewPixels(sheet));
				if (hidden != null)
				{
					DrawPlaceholders(result, hidden);
				}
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

	// ───────────────────────────── Vista previa rápida ─────────────────────────────
	// Lo que hace lenta la vista previa es que Revit dibuje las vistas de modelo (plantas, detalles, 3D) al exportar la
	// imagen. El membrete, las tablas y la etiqueta no dependen de ellas: se ocultan durante la vista previa (se deshace)
	// y en su lugar se pinta un recuadro gris con el nombre de la vista.

	private static bool IsModelView(View view) =>
		view != null && view.ViewType != ViewType.Legend && view.ViewType != ViewType.DraftingView && view.ViewType != ViewType.Schedule;

	/// <summary>Vistas de modelo colocadas en la hoja y su recuadro (se mide antes de cambiar nada).</summary>
	private static Dictionary<ElementId, Outline> ModelViewBoxes(Document doc, ViewSheet sheet)
	{
		var map = new Dictionary<ElementId, Outline>();
		foreach (ElementId id in sheet.GetAllViewports())
		{
			if (doc.GetElement(id) is Viewport vp && IsModelView(doc.GetElement(vp.ViewId) as View))
			{
				try
				{
					map[id] = vp.GetBoxOutline();
				}
				catch (Exception)
				{
					map[id] = null;
				}
			}
		}

		return map;
	}

	/// <summary>Oculta en la hoja las vistas de modelo (dentro de un grupo que luego se deshace).</summary>
	private static List<(string Name, Outline Box)> HideModelViews(Document doc, ViewSheet sheet, Dictionary<ElementId, Outline> boxes)
	{
		var hidden = new List<(string, Outline)>();
		boxes ??= ModelViewBoxes(doc, sheet);
		var ids = boxes.Keys.Where(id => doc.GetElement(id) is Element e && e.CanBeHidden(sheet)).ToList();
		if (ids.Count == 0)
		{
			return hidden;
		}

		using (var t = new Transaction(doc, "EMASY: vista previa rápida"))
		{
			FailureHandlingOptions options = t.GetFailureHandlingOptions();
			options.SetFailuresPreprocessor(new SilentWarnings());
			t.SetFailureHandlingOptions(options);
			t.Start();
			sheet.HideElements(ids);
			t.Commit();
		}

		foreach (ElementId id in ids)
		{
			if (boxes[id] != null && doc.GetElement(id) is Viewport vp && doc.GetElement(vp.ViewId) is View view)
			{
				hidden.Add((view.Name, boxes[id]));
			}
		}

		return hidden;
	}

	private static void DrawPlaceholders(PreviewResult r, List<(string Name, Outline Box)> hidden)
	{
		if (r.Image == null || hidden.Count == 0 || r.MaxX <= r.MinX || r.MaxY <= r.MinY)
		{
			return;
		}

		double kx = r.Image.Width / (r.MaxX - r.MinX);
		double ky = r.Image.Height / (r.MaxY - r.MinY);
		using (Graphics g = Graphics.FromImage(r.Image))
		using (var fill = new SolidBrush(Color.FromArgb(70, 160, 170, 185)))
		using (var pen = new Pen(Color.FromArgb(150, 120, 130, 145), 2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
		using (var font = new Font("Segoe UI", Math.Max(10f, r.Image.Width / 260f)))
		using (var text = new SolidBrush(Color.FromArgb(200, 90, 100, 115)))
		{
			g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
			foreach ((string name, Outline box) in hidden)
			{
				var rect = new RectangleF(
					(float)((box.MinimumPoint.X - r.MinX) * kx),
					(float)((r.MaxY - box.MaximumPoint.Y) * ky),
					(float)((box.MaximumPoint.X - box.MinimumPoint.X) * kx),
					(float)((box.MaximumPoint.Y - box.MinimumPoint.Y) * ky));
				if (rect.Width < 2 || rect.Height < 2)
				{
					continue;
				}

				g.FillRectangle(fill, rect);
				g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
				var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
				g.DrawString(name, font, text, rect, format);
			}
		}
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
	/// Encuentra dónde se ve cada parámetro de texto comparando imágenes de la hoja. En lugar de una exportación por
	/// parámetro se usan pocas (búsqueda binaria): en la exportación k se vacían los parámetros cuyo número tiene el bit k,
	/// y cada píxel que cambia "dice" el número del parámetro que lo dibuja. Con 30 parámetros bastan 5 exportaciones.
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
		if (work.Count == 0)
		{
			return found;
		}

		int bits = 1;
		while ((1 << bits) <= work.Count)
		{
			bits++;
		}

		const int size = 2400;
		int total = bits + 1;
		progress?.Invoke(0, total);
		int[] codes;
		int width;
		int height;

		// Sin las vistas de modelo cada exportación es mucho más rápida (el membrete no depende de ellas). Se deshace al final.
		using var outer = new TransactionGroup(doc, "EMASY: ubicar parámetros (rápido)");
		outer.Start();
		try
		{
			HideModelViews(doc, sheet, null);
		}
		catch (Exception)
		{
		}

		try
		{
		using (Bitmap baseline = ExportSheet(doc, sheet, size))
		{
			width = baseline.Width;
			height = baseline.Height;
			codes = new int[width * height];
			byte[] basePixels = Pixels(baseline);
			for (int bit = 0; bit < bits; bit++)
			{
				progress?.Invoke(bit + 1, total);
				using (var group = new TransactionGroup(doc, "EMASY: ubicar parámetros"))
				{
					group.Start();
					try
					{
						using (var t = new Transaction(doc, "EMASY: ubicar"))
						{
							t.Start();
							for (int i = 0; i < work.Count; i++)
							{
								if (((i + 1) & (1 << bit)) != 0)
								{
									work[i].Parameter.Set(string.Empty);
								}
							}

							t.Commit();
						}

						using Bitmap changed = ExportSheet(doc, sheet, size);
						if (changed.Width == width && changed.Height == height)
						{
							byte[] pixels = Pixels(changed);
							for (int p = 0, k = 0; p < codes.Length; p++, k += 4)
							{
								int d = Math.Abs(pixels[k] - basePixels[k]) + Math.Abs(pixels[k + 1] - basePixels[k + 1]) + Math.Abs(pixels[k + 2] - basePixels[k + 2]);
								if (d > 90)
								{
									codes[p] |= 1 << bit;
								}
							}
						}
					}
					finally
					{
						group.RollBack();
					}
				}
			}
		}
		}
		finally
		{
			outer.RollBack();
		}

		// Caja de los píxeles de cada código (código = número del parámetro + 1).
		var minX = new int[work.Count + 1];
		var minY = new int[work.Count + 1];
		var maxX = new int[work.Count + 1];
		var maxY = new int[work.Count + 1];
		var count = new int[work.Count + 1];
		for (int i = 0; i <= work.Count; i++)
		{
			minX[i] = minY[i] = int.MaxValue;
			maxX[i] = maxY[i] = -1;
		}

		for (int y = 0, p = 0; y < height; y++)
		{
			for (int x = 0; x < width; x++, p++)
			{
				int code = codes[p];
				if (code == 0 || code > work.Count)
				{
					continue;
				}

				count[code]++;
				minX[code] = Math.Min(minX[code], x);
				maxX[code] = Math.Max(maxX[code], x);
				minY[code] = Math.Min(minY[code], y);
				maxY[code] = Math.Max(maxY[code], y);
			}
		}

		double fx = (bounds.MaxX - bounds.MinX) / width;
		double fy = (bounds.MaxY - bounds.MinY) / height;
		for (int code = 1; code <= work.Count; code++)
		{
			if (count[code] < 3)
			{
				continue;
			}

			found.Add(new ParamLocation
			{
				Param = work[code - 1].Param,
				MinX = bounds.MinX + (minX[code] - 2) * fx,
				MaxX = bounds.MinX + (maxX[code] + 3) * fx,
				MaxY = bounds.MaxY - (minY[code] - 2) * fy,
				MinY = bounds.MaxY - (maxY[code] + 3) * fy
			});
		}

		progress?.Invoke(total, total);
		return found;
	}

	private static byte[] Pixels(Bitmap bitmap)
	{
		var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
		BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
		try
		{
			var bytes = new byte[bitmap.Width * bitmap.Height * 4];
			for (int y = 0; y < bitmap.Height; y++)
			{
				Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * bitmap.Width * 4, bitmap.Width * 4);
			}

			return bytes;
		}
		finally
		{
			bitmap.UnlockBits(data);
		}
	}

	/// <summary>Resolución de la vista previa: ~4,5 px por mm de papel (nítida al hacer zoom), entre 3600 y 6000 px.</summary>
	private static int PreviewPixels(ViewSheet sheet)
	{
		BoundingBoxUV o = sheet.Outline;
		double widthMm = (o.Max.U - o.Min.U) * 304.8;
		return (int)Math.Max(3600, Math.Min(5200, widthMm * 4.2));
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
