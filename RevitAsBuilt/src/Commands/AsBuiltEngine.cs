using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;

namespace RevitAsBuilt.Commands;

/// <summary>Aplica los cambios As-Built al modelo: revisión nueva, parámetros del membrete y ocultar revisiones/tablas.</summary>
internal static class AsBuiltEngine
{
	private const string SequencePrefix = "EMASY As-Built ";

	/// <summary>Aplica todo en una sola transacción (Ctrl+Z lo deshace). Devuelve el resumen.</summary>
	public static List<string> Apply(Document doc, AsBuiltSettings s, Action<string> progress = null)
	{
		var report = new List<string>();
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
		Step($"Leyendo {sheets.Count} hoja(s)…");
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

			Step("Revisiones…");
			Revision newRevision = ApplyRevisions(doc, s, sheets, report);
			ApplyPreviousRevisions(doc, s, sheets, newRevision, revisions, report);
			Lap("revisiones");
			Step($"Parámetros del membrete en {sheets.Count} hoja(s)…");
			ApplyParameters(doc, s, sheets, report);
			Lap("parámetros");
			Step("Ocultando elementos…");
			ApplyClouds(doc, s, sheets, report);
			ApplyTables(doc, s, tables, report);
			Lap("ocultar");
			Step("Guardando y regenerando el modelo…");
			t.Commit();
			Lap("guardar");
		}

		report.Add("Tiempos: " + string.Join(" · ", times));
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

		// Vistas donde puede haber nubes que "cuentan" para la hoja: la hoja, sus vistas colocadas y, si alguna es
		// dependiente, su vista principal (las nubes de la principal se ven en la dependiente).
		var sheetViews = new Dictionary<ElementId, List<ElementId>>();
		foreach (ViewSheet sheet in sheets)
		{
			var views = new List<ElementId> { sheet.Id };
			foreach (ElementId id in sheet.GetAllPlacedViews())
			{
				views.Add(id);
				if (doc.GetElement(id) is View v)
				{
					ElementId primary = v.GetPrimaryViewId();
					if (primary != ElementId.InvalidElementId)
					{
						views.Add(primary);
					}
				}
			}

			sheetViews[sheet.Id] = views.Distinct().ToList();
		}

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
	/// Deja en la tabla de revisiones de cada hoja solo la revisión nueva (AB):
	/// 1) se quitan las demás de "Revisiones en hoja";
	/// 2) las que la hoja sigue teniendo por nubes (en la hoja o en sus vistas) pasan sus nubes a AB (quedan ocultas);
	/// 3) se comprueba hoja por hoja; solo si aún queda alguna, se filtra la tabla de revisiones del membrete.
	/// El resumen dice qué hojas siguen mostrando otra revisión y por qué.
	/// </summary>
	private static void ApplyPreviousRevisions(Document doc, AsBuiltSettings s, List<ViewSheet> sheets, Revision newRevision,
		RevisionPlan plan, List<string> report)
	{
		if (!s.HidePreviousRevisions)
		{
			return;
		}

		var keepOf = new Dictionary<ElementId, ElementId>();
		int removedFrom = 0;
		int moved = 0;
		var failedClouds = new List<string>();
		foreach (ViewSheet sheet in sheets)
		{
			ElementId keep = newRevision?.Id ?? (plan.Current.TryGetValue(sheet.Id, out ElementId c) ? c : ElementId.InvalidElementId);
			if (keep == ElementId.InvalidElementId)
			{
				continue;
			}

			keepOf[sheet.Id] = keep;
			ICollection<ElementId> ids = sheet.GetAdditionalRevisionIds();
			var only = ids.Where(id => id == keep).ToList();
			if (!ids.Contains(keep) && newRevision != null)
			{
				only.Add(keep);
			}

			if (only.Count != ids.Count || !ids.All(only.Contains))
			{
				sheet.SetAdditionalRevisionIds(only);
				removedFrom++;
			}

			if (!(plan.FromClouds.TryGetValue(sheet.Id, out HashSet<ElementId> fromClouds) && fromClouds.Any(id => id != keep)))
			{
				continue;
			}

			Revision target = doc.GetElement(keep) as Revision;
			foreach (RevisionCloud cloud in plan.Clouds[sheet.Id].Select(id => doc.GetElement(id)).OfType<RevisionCloud>())
			{
				if (cloud.RevisionId == keep || !(doc.GetElement(cloud.RevisionId) is Revision old))
				{
					continue;
				}

				// Una revisión emitida bloquea sus nubes: se des-emite un momento y se vuelve a dejar como estaba.
				bool oldIssued = old.Issued;
				bool targetIssued = target?.Issued ?? false;
				try
				{
					old.Issued = false;
					if (target != null)
					{
						target.Issued = false;
					}

					cloud.RevisionId = keep;
					moved++;
				}
				catch (Exception ex)
				{
					failedClouds.Add($"{sheet.SheetNumber}: nube de {old.RevisionNumber} ({ex.Message})");
				}
				finally
				{
					old.Issued = oldIssued;
					if (target != null)
					{
						target.Issued = targetIssued;
					}
				}
			}
		}

		// Comprobación real: una sola regeneración para todas las hojas.
		doc.Regenerate();
		var still = new List<ViewSheet>();
		foreach (ViewSheet sheet in sheets)
		{
			if (keepOf.TryGetValue(sheet.Id, out ElementId keep) && sheet.GetAllRevisionIds().Any(id => id != keep))
			{
				still.Add(sheet);
			}
		}

		// Último recurso: filtrar la tabla de revisiones del membrete (afecta a todas las hojas con ese membrete).
		int filtered = 0;
		var filterTargets = new Dictionary<ElementId, ElementId>();
		var conflicts = new HashSet<ElementId>();
		foreach (ViewSheet sheet in still)
		{
			foreach (ElementId schedule in plan.Schedules[sheet.Id])
			{
				if (filterTargets.TryGetValue(schedule, out ElementId other) && other != keepOf[sheet.Id])
				{
					conflicts.Add(schedule);
				}

				filterTargets[schedule] = keepOf[sheet.Id];
			}
		}

		foreach (KeyValuePair<ElementId, ElementId> entry in filterTargets)
		{
			if (!conflicts.Contains(entry.Key) && doc.GetElement(entry.Key) is ViewSchedule schedule
				&& doc.GetElement(entry.Value) is Revision rev && FilterToRevision(schedule, rev))
			{
				filtered++;
			}
		}

		report.Add($"Revisiones anteriores: quitadas de \"Revisiones en hoja\" en {removedFrom} hoja(s)" +
			(moved > 0 ? $"; {moved} nube(s) de revisiones anteriores pasadas a {(newRevision?.RevisionNumber ?? "la actual")}" : string.Empty) + ".");
		if (still.Count == 0)
		{
			report.Add("Comprobado: todas las hojas marcadas muestran solo la revisión nueva.");
		}
		else
		{
			string Names(ViewSheet sh) => string.Join(", ", sh.GetAllRevisionIds().Where(id => id != keepOf[sh.Id])
				.Select(id => (doc.GetElement(id) as Revision)?.RevisionNumber ?? "?"));
			report.Add($"{still.Count} hoja(s) siguen teniendo revisiones anteriores (por nubes que no se pudieron mover): " +
				string.Join("; ", still.Take(8).Select(sh => $"{sh.SheetNumber} → {Names(sh)}")) + (still.Count > 8 ? "…" : string.Empty) +
				(filtered > 0 ? $". Se filtró la tabla de revisiones de {filtered} membrete(s) para mostrar solo la nueva." : ". La tabla del membrete no se pudo filtrar."));
		}

		if (failedClouds.Count > 0)
		{
			report.Add("Nubes que Revit no dejó cambiar: " + string.Join("; ", failedClouds.Take(5)) + (failedClouds.Count > 5 ? "…" : string.Empty));
		}
	}

	/// <summary>
	/// Informe de dónde sale cada fila de la tabla de revisiones de una hoja: revisiones de la hoja y su origen
	/// ("Revisiones en hoja" o nubes en qué vista), tablas de revisiones del membrete con sus filtros, y parámetros del
	/// membrete/hoja que contienen textos de revisión (si la fila es un rótulo de la familia y no una revisión de Revit).
	/// No cambia nada.
	/// </summary>
	public static string Diagnose(Document doc, ElementId sheetId)
	{
		var sb = new StringBuilder();
		if (!(doc.GetElement(sheetId) is ViewSheet sheet))
		{
			return "Elige una hoja.";
		}

		string Rev(ElementId id) => doc.GetElement(id) is Revision r
			? $"{r.RevisionNumber} · {r.RevisionDate} · {r.Description}  [orden {r.SequenceNumber}, {(r.Issued ? "emitida" : "no emitida")}, mostrar: {r.Visibility}, id {id.Value}]"
			: $"(id {id.Value})";

		sb.AppendLine($"HOJA {sheet.SheetNumber} - {sheet.Name}   (Revit {doc.Application.VersionNumber}, addin {typeof(AsBuiltEngine).Assembly.GetName().Version})");
		sb.AppendLine();

		var additional = new HashSet<ElementId>(sheet.GetAdditionalRevisionIds());
		var views = new Dictionary<ElementId, string> { [sheet.Id] = "la hoja" };
		foreach (ElementId id in sheet.GetAllPlacedViews())
		{
			if (doc.GetElement(id) is View v)
			{
				views[id] = "vista colocada \"" + v.Name + "\"";
				ElementId primary = v.GetPrimaryViewId();
				if (primary != ElementId.InvalidElementId && doc.GetElement(primary) is View pv && !views.ContainsKey(primary))
				{
					views[primary] = "vista principal \"" + pv.Name + "\" (de la dependiente \"" + v.Name + "\")";
				}
			}
		}

		var cloudsByRev = new FilteredElementCollector(doc).OfClass(typeof(RevisionCloud)).Cast<RevisionCloud>()
			.GroupBy(c => c.RevisionId).ToDictionary(g => g.Key, g => g.ToList());

		sb.AppendLine("REVISIONES QUE REVIT ASIGNA A LA HOJA (lo que lista su tabla de revisiones):");
		IList<ElementId> all = sheet.GetAllRevisionIds();
		if (all.Count == 0)
		{
			sb.AppendLine("   (ninguna)");
		}

		foreach (ElementId id in all)
		{
			sb.AppendLine("   • " + Rev(id));
			if (additional.Contains(id))
			{
				sb.AppendLine("       origen: marcada en \"Revisiones en hoja\"");
			}

			List<RevisionCloud> clouds = cloudsByRev.TryGetValue(id, out List<RevisionCloud> list) ? list : new List<RevisionCloud>();
			foreach (IGrouping<ElementId, RevisionCloud> g in clouds.Where(c => views.ContainsKey(c.OwnerViewId)).GroupBy(c => c.OwnerViewId))
			{
				sb.AppendLine($"       origen: {g.Count()} nube(s) en {views[g.Key]}");
			}

			if (!additional.Contains(id) && !clouds.Any(c => views.ContainsKey(c.OwnerViewId)))
			{
				sb.AppendLine("       origen: no encontrado (¿nube en otra vista que se ve en esta hoja?)");
			}
		}

		sb.AppendLine();
		sb.AppendLine("TABLAS DE REVISIONES EN LA HOJA:");
		foreach (ScheduleSheetInstance inst in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
		{
			if (!(doc.GetElement(inst.ScheduleId) is ViewSchedule vs) || !(inst.IsTitleblockRevisionSchedule || vs.IsTitleblockRevisionSchedule))
			{
				continue;
			}

			sb.AppendLine($"   • {inst.Name}  (del membrete: {inst.IsTitleblockRevisionSchedule}, tabla id {vs.Id.Value})");
			try
			{
				ScheduleDefinition def = vs.Definition;
				var fields = Enumerable.Range(0, def.GetFieldCount()).Select(def.GetField).ToList();
				sb.AppendLine("       campos: " + string.Join(" | ", fields.Select(f => f.GetName() + (f.IsHidden ? " (oculto)" : string.Empty))));
				IList<ScheduleFilter> filters = def.GetFilters();
				sb.AppendLine("       filtros: " + (filters.Count == 0 ? "(ninguno)" : string.Join(" | ", filters.Select(f =>
					(fields.FirstOrDefault(x => x.FieldId == f.FieldId)?.GetName() ?? "?") + " " + f.FilterType + " \"" +
					(f.IsStringValue ? f.GetStringValue() : f.IsIntegerValue ? f.GetIntegerValue().ToString() : f.IsDoubleValue ? f.GetDoubleValue().ToString() : "") + "\""))));
			}
			catch (Exception ex)
			{
				sb.AppendLine("       (no se pudo leer la definición: " + ex.Message + ")");
			}
		}

		sb.AppendLine();
		sb.AppendLine("PARÁMETROS DE LA HOJA Y DEL MEMBRETE QUE PARECEN DE REVISIÓN (si la fila R01 está aquí, es un rótulo de la familia):");
		var revTexts = Revision.GetAllRevisionIds(doc).Select(id => doc.GetElement(id)).OfType<Revision>()
			.SelectMany(r => new[] { r.RevisionNumber, r.RevisionDate }).Where(x => !string.IsNullOrWhiteSpace(x)).Select(Normalize).ToHashSet();
		bool Looks(string name, string value)
		{
			string n = Normalize(name);
			string v = Normalize(value);
			return (v.Length > 0 && (revTexts.Contains(v) || v.Contains("emitido") || v.Contains("as built")))
				|| ((n.Contains("rev") || n.Contains("fecha") || n.Contains("descrip")) && v.Length > 0);
		}

		FamilyInstance tb = ModelReader.GetTitleBlock(doc, sheet);
		var owners = new List<(string Scope, Element Element)> { ("hoja", sheet) };
		if (tb != null)
		{
			owners.Add(("membrete", tb));
			owners.Add(("membrete (tipo " + tb.Symbol.Name + ")", tb.Symbol));
		}

		int shown = 0;
		foreach ((string scope, Element e) in owners)
		{
			foreach (Parameter p in e.Parameters.Cast<Parameter>().OrderBy(x => x.Definition?.Name))
			{
				string value = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
				if (p.Definition == null || string.IsNullOrWhiteSpace(value) || !Looks(p.Definition.Name, value))
				{
					continue;
				}

				sb.AppendLine($"   {scope}: {p.Definition.Name} = {value}" + (p.IsReadOnly ? "  (solo lectura)" : string.Empty));
				shown++;
			}
		}

		if (shown == 0)
		{
			sb.AppendLine("   (ninguno)");
		}

		sb.AppendLine();
		sb.AppendLine("TODAS LAS REVISIONES DEL PROYECTO (en orden):");
		foreach (ElementId id in Revision.GetAllRevisionIds(doc))
		{
			sb.AppendLine("   " + Rev(id) + (all.Contains(id) ? "   ← en esta hoja" : string.Empty));
		}

		return sb.ToString();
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
	/// colocadas, que a menudo hacen de tabla. Solo se leen nombres: no se mide nada (es instantáneo).
	/// </summary>
	public static List<(Element Element, SheetTable Info)> GetTables(Document doc, ViewSheet sheet,
		Dictionary<ElementId, List<ScheduleSheetInstance>> schedules, Dictionary<ElementId, List<Viewport>> viewports)
	{
		var list = new List<(Element, SheetTable)>();
		if (schedules.TryGetValue(sheet.Id, out List<ScheduleSheetInstance> instances))
		{
			foreach (ScheduleSheetInstance inst in instances)
			{
				string name = inst.Name;
				if (string.IsNullOrWhiteSpace(name) && doc.GetElement(inst.ScheduleId) is ViewSchedule vs)
				{
					name = vs.Name;
				}

				list.Add((inst, new SheetTable { Name = name ?? "(tabla)", IsTitleBlockRevision = inst.IsTitleblockRevisionSchedule }));
			}
		}

		if (viewports.TryGetValue(sheet.Id, out List<Viewport> vps))
		{
			foreach (Viewport vp in vps)
			{
				if (doc.GetElement(vp.ViewId) is View view && (view.ViewType == ViewType.Legend || view.ViewType == ViewType.DraftingView))
				{
					list.Add((vp, new SheetTable { Name = view.Name, Kind = view.ViewType == ViewType.Legend ? "leyenda" : "vista de dibujo" }));
				}
			}
		}

		return list;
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
			foreach ((Element inst, SheetTable info) in GetTables(doc, sheet, index, viewports))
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

	/// <summary>Tablas de las hojas marcadas (sin medir ni exportar nada: es instantáneo). Se agrupan por nombre.</summary>
	public static List<SheetTable> TableNames(Document doc, IList<ElementId> sheetIds)
	{
		Dictionary<ElementId, List<ScheduleSheetInstance>> schedules = ModelReader.ByOwnerView<ScheduleSheetInstance>(doc, sheetIds);
		Dictionary<ElementId, List<Viewport>> viewports = ModelReader.ByOwnerView<Viewport>(doc, sheetIds);
		var byName = new Dictionary<string, SheetTable>();
		foreach (ViewSheet sheet in sheetIds.Select(id => doc.GetElement(id)).OfType<ViewSheet>())
		{
			foreach (SheetTable t in GetTables(doc, sheet, schedules, viewports).Select(x => x.Info))
			{
				string key = t.Name + "|" + t.IsTitleBlockRevision + "|" + t.Kind;
				if (byName.TryGetValue(key, out SheetTable existing))
				{
					existing.Sheets++;
				}
				else
				{
					byName[key] = t;
				}
			}
		}

		return byName.Values.OrderBy(t => t.IsTitleBlockRevision ? 0 : 1).ThenBy(t => t.Name).ToList();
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
