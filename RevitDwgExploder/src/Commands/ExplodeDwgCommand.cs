using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DialogResult = System.Windows.Forms.DialogResult;
using OpenFileDialog = System.Windows.Forms.OpenFileDialog;
using View = Autodesk.Revit.DB.View;

namespace RevitDwgExploder.Commands;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class ExplodeDwgCommand : IExternalCommand
{
	/// <summary>Tamaño de texto mínimo que admite Revit: 0.2526 mm en papel.</summary>
	internal const double MinTextSizeFeet = 0.2526 / 304.8;

	private const double MaxTextSizeFeet = 1.0;

	/// <summary>
	/// Corrección de altura del texto: a igual "Tamaño de texto", las letras de Revit (Arial) salen algo
	/// más grandes que las del DWG, así que se reduce un 10 % para que quepan en sus recuadros.
	/// </summary>
	private const double TextHeightFactor = 0.9;

	private const string DefaultFont = "Arial";

	/// <summary>Cantidad de curvas por llamada a NewDetailCurveArray.</summary>
	private const int CurveBatchSize = 500;

	/// <summary>Redondeo (en pies) usado para detectar segmentos duplicados.</summary>
	private const double DedupTolerance = 1E-05;

	public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
	{
		try
		{
			return Run(commandData, ref message);
		}
		catch (Autodesk.Revit.Exceptions.OperationCanceledException)
		{
			return Result.Cancelled;
		}
		catch (Exception ex)
		{
			ErrorReport.Show("Explotar DWGs", "Explotar en Vista Actual", ex);
			return Result.Cancelled;
		}
	}

	private static Result Run(ExternalCommandData commandData, ref string message)
	{
		UIDocument uiDoc = commandData.Application.ActiveUIDocument;
		Document doc = uiDoc.Document;
		View view = uiDoc.ActiveView;

		if (!ExplodeDwgAvailability.SupportsDetailCurves(view))
		{
			TaskDialog.Show("Explotar DWGs", "La vista activa no admite líneas de detalle (por ejemplo vistas 3D, plantillas o tablas). Abre una planta, alzado, sección o vista de dibujo.");
			return Result.Cancelled;
		}

		List<ImportInstance> targets = GetSelectedImportInstances(uiDoc);
		if (targets.Count == 0)
		{
			targets = GetImportInstancesInView(doc, view);
		}

		if (targets.Count == 0)
		{
			TaskDialog.Show("Explotar DWGs", "No se encontraron instancias de DWG importado/vinculado en la selección actual ni en la vista activa.");
			return Result.Cancelled;
		}

		double shortCurve = commandData.Application.Application.ShortCurveTolerance;
		Dictionary<ElementId, string> manualPaths = AskForManualDwgPaths(doc, targets);
		var stats = new Stats();
		if (!ExplodeInView(doc, view, targets, manualPaths, shortCurve, ScalePolicy.Ask, stats))
		{
			message = "No se pudo confirmar la transacción.";
			return Result.Failed;
		}

		ShowSummary(stats);
		return Result.Succeeded;
	}

	/// <summary>
	/// Explota los CAD indicados en una vista (Detail Lines, Filled Regions y TextNotes) en una transacción.
	/// Se usa tanto desde "Explotar en Vista Actual" como desde "Explotar Varios DWG's" (una vez por vista).
	/// Las estadísticas se acumulan en <paramref name="stats"/>. Devuelve false si Revit no confirmó la transacción.
	/// </summary>
	internal static bool ExplodeInView(Document doc, View view, List<ImportInstance> targets, Dictionary<ElementId, string> manualPaths,
		double shortCurveTolerance, ScalePolicy scalePolicy, Stats stats)
	{
		double minLength = shortCurveTolerance * 1.01;

		// 1) Leer textos (fuera de la transacción principal: exportar requiere documento no modificable).
		var textsByInstance = new Dictionary<ElementId, (List<DwgTextImporter.DwgTextEntry> Texts, bool IsOcr)>();
		var exportedHatches = new Dictionary<ElementId, List<HatchRegion>>();

		// Imagen de los CAD tal como se ven ahora, para leer el color real de los rellenos: una sola por vista,
		// y solo si algún CAD tiene rellenos (la mayoría de detalles son solo líneas y textos).
		var samplers = new Dictionary<ElementId, ViewColorSampler>();
		List<ImportInstance> withFills = targets.Where(t => ViewColorSampler.HasFills(t, view)).ToList();
		ViewColorSampler viewSampler = null;
		try
		{
			viewSampler = withFills.Count > 0 ? ViewColorSampler.Capture(doc, view, withFills) : null;
		}
		catch (Exception ex)
		{
			// Sin imagen de colores se usan los colores del DWG.
			stats.Errors.Add(ErrorReport.Log("Lectura de colores de la vista", ex));
		}

		foreach (ImportInstance instance in withFills)
		{
			samplers[instance.Id] = viewSampler;
		}

		try
		{
			var fileCache = new DwgTextImporter.FileCache();
			using (var roundTrip = new DwgRoundTripTextExtractor(doc, view, targets.Select(t => t.Id)))
			{
				foreach (ImportInstance instance in targets)
				{
					try
					{
						ReadInstanceTexts(doc, view, instance, manualPaths, fileCache, roundTrip, exportedHatches, textsByInstance, stats);
					}
					catch (Exception ex)
					{
						// Un DWG ilegible no detiene a los demás: se explota sin textos.
						stats.Errors.Add(ErrorReport.Log($"Lectura de textos de \"{SafeName(doc, instance)}\"", ex));
						textsByInstance[instance.Id] = (new List<DwgTextImporter.DwgTextEntry>(), false);
					}
				}
			}

			CreateAll(doc, view, targets, shortCurveTolerance, minLength, scalePolicy, stats, fileCache, exportedHatches, textsByInstance, samplers, out bool committed);
			if (!committed)
			{
				return false;
			}
		}
		finally
		{
			viewSampler?.Dispose();
		}

		return true;
	}

	private static string SafeName(Document doc, ImportInstance instance)
	{
		try
		{
			return doc.GetElement(instance.GetTypeId())?.Name ?? instance.Id.ToString();
		}
		catch (Exception)
		{
			return instance.Id.ToString();
		}
	}

	private static void ReadInstanceTexts(Document doc, View view, ImportInstance instance, Dictionary<ElementId, string> manualPaths,
		DwgTextImporter.FileCache fileCache, DwgRoundTripTextExtractor roundTrip, Dictionary<ElementId, List<HatchRegion>> exportedHatches,
		Dictionary<ElementId, (List<DwgTextImporter.DwgTextEntry> Texts, bool IsOcr)> textsByInstance, Stats stats)
	{
		manualPaths.TryGetValue(instance.Id, out string path);
		DwgTextImporter.ReadStatus status = DwgTextImporter.TryReadTexts(doc, instance, fileCache, out List<DwgTextImporter.DwgTextEntry> texts, path);
		if (fileCache.ForInstance(instance.Id) == null)
		{
			// Sin DWG original: los hatch (con su patrón) se leen de la vista reexportada a DWG.
			exportedHatches[instance.Id] = roundTrip.ExtractHatches(instance);
		}
		switch (status)
		{
			case DwgTextImporter.ReadStatus.NotLinked:
				stats.NotLinked++;
				break;
			case DwgTextImporter.ReadStatus.FileNotFound:
			case DwgTextImporter.ReadStatus.ReadError:
				stats.Unreadable++;
				break;
		}

		// Si los textos leídos del DWG no caen sobre el CAD (unidades o escala de inserción distintas),
		// se descartan y se usa la reexportación, que ya viene a la escala real del modelo.
		if (status == DwgTextImporter.ReadStatus.Ok && texts.Count > 0 && FractionInside(texts, instance, view) >= 0.5)
		{
			// Objetos proxy (AutoCAD Architecture, Civil 3D…) que no se pueden leer del archivo: sus
			// textos se completan con la reexportación de la vista, sin repetir los que ya se leyeron.
			if (fileCache.ForInstance(instance.Id)?.OpaqueEntities > 0)
			{
				int added = AddMissingTexts(texts, roundTrip.Extract(instance));
				stats.ComplementedTexts += added;
			}

			textsByInstance[instance.Id] = (texts, false);
			return;
		}

		List<DwgTextImporter.DwgTextEntry> roundTripTexts = roundTrip.Extract(instance);
		if (roundTripTexts.Count > 0)
		{
			textsByInstance[instance.Id] = (roundTripTexts, false);
			return;
		}

		// OCR (lento) solo si la exportación falló; si funcionó y no hay textos, el CAD no tiene textos.
		textsByInstance[instance.Id] = roundTrip.ExportFailed
			? (DwgTextImageOcr.Recognize(doc, view, instance), true)
			: (new List<DwgTextImporter.DwgTextEntry>(), false);
	}

	private static void CreateAll(Document doc, View view, List<ImportInstance> targets, double shortCurveTolerance, double minLength,
		ScalePolicy scalePolicy, Stats stats, DwgTextImporter.FileCache fileCache, Dictionary<ElementId, List<HatchRegion>> exportedHatches,
		Dictionary<ElementId, (List<DwgTextImporter.DwgTextEntry> Texts, bool IsOcr)> textsByInstance, Dictionary<ElementId, ViewColorSampler> samplers,
		out bool committed)
	{
		committed = false;
		// 2) Crear la geometría y los textos nativos en una sola transacción (un solo "deshacer").
		var createdTextKeys = new HashSet<string>(StringComparer.Ordinal);
		using (var tx = new Transaction(doc, "Explotar DWGs a Detail Lines"))
		{
			FailureHandlingOptions failureOptions = tx.GetFailureHandlingOptions();
			var swallower = new WarningSwallower();
			failureOptions.SetFailuresPreprocessor(swallower);
			failureOptions.SetClearAfterRollback(true);
			tx.SetFailureHandlingOptions(failureOptions);
			tx.Start();

			// Textos del DWG más pequeños que lo que Revit permite a la escala de la vista: se ofrece
			// ajustar la escala de la vista para que conserven su tamaño relativo al dibujo.
			double minTextSize = MinTextSizeFeet;
			try
			{
				AdjustViewScaleIfNeeded(view, textsByInstance.Values.SelectMany(v => v.Texts), minTextSize, stats, scalePolicy);
			}
			catch (Exception ex)
			{
				stats.Errors.Add(ErrorReport.Log("Ajuste de escala de la vista", ex));
			}

			var textTypeCache = new TextNoteTypeCache(doc, view.Scale, minTextSize);

			var lineStyles = new LineStyleMapper(doc);
			var regions = new FilledRegionBuilder(doc, view, shortCurveTolerance);
			var layers = new LayerLookup(doc);
			var geometryOptions = new Options
			{
				View = view,
				ComputeReferences = false,
				IncludeNonVisibleObjects = false
			};

			foreach (ImportInstance instance in targets)
			{
				DwgTextImporter.FileCache.Entry source = fileCache.ForInstance(instance.Id);
				samplers.TryGetValue(instance.Id, out ViewColorSampler sampler);

				string name = SafeName(doc, instance);

				// a) Hatch del DWG → Filled Regions (se crean primero para que queden debajo de líneas y textos).
				var hatchAreas = new HatchAreaIndex(Math.Max(minLength * 2.0, 0.003));
				try
				{
					List<HatchRegion> hatches = source != null
						? DwgHatchReader.Read(source.Cad, fileCache.FeetPerUnitFor(instance.Id), instance.GetTransform())
						: exportedHatches.TryGetValue(instance.Id, out var exported) ? exported : new List<HatchRegion>();
					ApplySampledColors(hatches, sampler);
					foreach (HatchRegion hatch in hatches)
					{
						if (regions.Create(hatch))
						{
							hatchAreas.Add(hatch);
						}
					}
				}
				catch (Exception ex)
				{
					stats.Errors.Add(ErrorReport.Log($"Rellenos (hatch) de \"{name}\"", ex));
				}

				// b) Geometría del CAD → Detail Lines (sin las líneas/rellenos de los hatch ya convertidos).
				try
				{
				var curves = new List<(Curve Curve, ElementId StyleId)>();
				var fills = new List<(GeometryObject Fill, ElementId StyleId)>();
				GeometryElement geometry = instance.get_Geometry(geometryOptions);
				if (geometry != null)
				{
					var seen = new HashSet<(long, long, long, long, long, long, long)>();
					CollectCurves(geometry, curves, fills, seen, minLength, ref stats.Skipped);
					ConvertFills(fills, hatchAreas, regions, layers, curves, seen, minLength, stats, sampler);
					if (!hatchAreas.IsEmpty)
					{
						int before = curves.Count;
						curves.RemoveAll(c => hatchAreas.IsPatternLine(layers.NameOf(c.StyleId), c.Curve));
						stats.HatchLinesReplaced += before - curves.Count;
					}
				}

				DwgLinetypeIndex linetypes = null;
				if (source != null)
				{
					linetypes = DwgLinetypeIndex.Build(source.Cad, fileCache.FeetPerUnitFor(instance.Id), instance.GetTransform(), view.Scale);
				}

				CreateDetailCurves(doc, view, curves, lineStyles, linetypes, stats);
				}
				catch (Exception ex)
				{
					stats.Errors.Add(ErrorReport.Log($"Líneas y rellenos de \"{name}\"", ex));
				}

				// c) Textos (al final, por encima de todo).
				if (!textsByInstance.TryGetValue(instance.Id, out var textInfo))
				{
					textInfo = (new List<DwgTextImporter.DwgTextEntry>(), false);
				}

				var (texts, isOcr) = textInfo;
				int textErrors = 0;
				foreach (DwgTextImporter.DwgTextEntry entry in texts)
				{
					if (!createdTextKeys.Add(TextKey(entry)))
					{
						continue;
					}

					if (textTypeCache.IsBelowMinimum(entry.HeightFeet))
					{
						stats.ClampedTexts++;
					}

					bool created;
					try
					{
						created = CreateTextNote(doc, view, entry, textTypeCache);
					}
					catch (Exception ex)
					{
						created = false;
						if (textErrors++ == 0)
						{
							stats.Errors.Add(ErrorReport.Log($"Textos de \"{name}\"", ex));
						}
					}

					if (created)
					{
						if (isOcr)
						{
							stats.OcrTexts++;
						}
						else
						{
							stats.ExactTexts++;
						}
					}
					else if (!string.IsNullOrWhiteSpace(entry.Text))
					{
						stats.FailedTexts++;
					}
				}

				stats.Processed++;
			}

			stats.CreatedStyles += lineStyles.CreatedStyles;
			stats.CreatedPatterns += lineStyles.CreatedPatterns;
			stats.FilledRegions += regions.Created;
			stats.FillPatterns += regions.CreatedPatterns;
			stats.FailedRegions += regions.Failed;
			committed = tx.Commit() == TransactionStatus.Committed;
			stats.DeletedOnError += swallower.DeletedOnError;
		}
	}

	/// <summary>Qué hacer si los textos del DWG son demasiado pequeños para la escala de la vista.</summary>
	internal enum ScalePolicy
	{
		Ask,
		Adjust,
		Keep
	}

	internal sealed class Stats
	{
		public int NotLinked;
		public int Unreadable;
		public int Processed;
		public int Lines;
		public int Skipped;
		public int ExactTexts;
		public int OcrTexts;
		public int CreatedStyles;
		public int CreatedPatterns;
		public int PatternedLines;
		public int OldScale;
		public int NewScale;
		public int ClampedTexts;
		public int FilledRegions;
		public int FillPatterns;
		public int FailedRegions;
		public int HatchLinesReplaced;
		public int Views;
		public int ScaleChanges;
		public int DeletedOriginals;
		public List<string> FailedViews = new List<string>();
		public int SuppressedDialogs;
		public int FailedTexts;
		public int ComplementedTexts;
		public int DeletedOnError;
		public List<string> Errors = new List<string>();
	}

	internal static void ShowSummary(Stats s)
	{
		string notLinked = s.NotLinked > 0
			? $"\n{s.NotLinked} DWG estaban importados (no vinculados) o sin archivo indicado: para esos el texto se obtuvo reexportando la vista a DWG, o por OCR si eso tampoco dio resultado."
			: string.Empty;
		string unreadable = s.Unreadable > 0
			? $"\n{s.Unreadable} DWG no se pudieron releer desde su archivo original (movido/no encontrado, o formato no soportado)."
			: string.Empty;
		string styles = s.CreatedStyles > 0
			? $"\nLine Styles creados a partir de capas del DWG: {s.CreatedStyles} (prefijo \"DWG-\")."
			: string.Empty;
		if (s.CreatedPatterns > 0 || s.PatternedLines > 0)
		{
			styles += $"\nLíneas con tipo de línea leído del DWG original: {s.PatternedLines} (patrones de línea creados: {s.CreatedPatterns}).";
		}
		if (s.FilledRegions > 0 || s.FailedRegions > 0)
		{
			styles += $"\nHatch/rellenos convertidos en Filled Regions: {s.FilledRegions} (patrones de relleno creados: {s.FillPatterns}).";
			if (s.FailedRegions > 0)
			{
				styles += $" {s.FailedRegions} no se pudieron convertir y se dejaron como líneas.";
			}
		}

		if (s.ScaleChanges > 1)
		{
			styles += $"\nEscala ajustada en {s.ScaleChanges} vistas para que los textos conserven el tamaño del DWG.";
		}
		else if (s.NewScale > 0)
		{
			styles += $"\nEscala de la vista cambiada de 1:{s.OldScale} a 1:{s.NewScale} para que los textos conserven el tamaño del DWG.";
		}

		if (s.Views > 1)
		{
			styles = $"\nVistas procesadas: {s.Views}." + styles;
		}

		if (s.FailedViews.Count > 0)
		{
			styles += $"\nVistas que no se pudieron explotar ({s.FailedViews.Count}): " +
				string.Join(", ", s.FailedViews.Take(8)) + (s.FailedViews.Count > 8 ? "…" : string.Empty) +
				". Puedes abrirlas y usar \"Explotar en Vista Actual\".";
		}

		if (s.SuppressedDialogs > 0)
		{
			styles += $"\n{s.SuppressedDialogs} aviso(s) de Revit se cancelaron automáticamente durante el proceso.";
		}

		if (s.DeletedOriginals > 0)
		{
			styles += $"\n{s.DeletedOriginals} DWG original(es) eliminado(s) después de explotarlos.";
		}

		if (s.ClampedTexts > 0)
		{
			styles += $"\n{s.ClampedTexts} texto(s) quedaron algo más grandes que en el DWG porque Revit no admite un tamaño menor a esta escala de vista.";
		}

		if (s.ComplementedTexts > 0)
		{
			styles += $"\n{s.ComplementedTexts} texto(s) de objetos proxy (AutoCAD Architecture/Civil 3D…) se recuperaron reexportando la vista.";
		}

		if (s.FailedTexts > 0)
		{
			styles += $"\n{s.FailedTexts} texto(s) no se pudieron crear como TextNote (Revit los rechazó).";
		}

		if (s.DeletedOnError > 0)
		{
			styles += $"\n{s.DeletedOnError} elemento(s) con error se descartaron para no deshacer el resto de la vista.";
		}

		string ocr = s.OcrTexts > 0
			? "\n\nOjo: hubo textos creados por OCR (reconocimiento aproximado). Conviene verificarlos."
			: string.Empty;

		TaskDialog.Show("Explotar DWGs — resumen",
			$"DWGs procesados: {s.Processed}\n" +
			$"Detail Lines creadas: {s.Lines}\n" +
			$"Segmentos omitidos: {s.Skipped}\n" +
			$"TextNotes con texto exacto: {s.ExactTexts}\n" +
			$"TextNotes por OCR (aproximados): {s.OcrTexts}" +
			styles + notLinked + unreadable +
			(s.DeletedOriginals > 0 ? string.Empty : "\n\nLos DWG originales no se modificaron ni se eliminaron.") + ocr +
			ErrorReport.Summary(s.Errors));
	}

	// ---------------------------------------------------------------- Textos

	internal static bool CreateTextNote(Document doc, View view, DwgTextImporter.DwgTextEntry entry, TextNoteTypeCache types)
	{
		if (string.IsNullOrWhiteSpace(entry.Text) || entry.Position == null)
		{
			return false;
		}

		var options = new TextNoteOptions(types.Get(entry.HeightFeet, entry.WidthFactor, entry.FontName, entry.Bold))
		{
			HorizontalAlignment = entry.AnchorH switch
			{
				TextAnchorH.Center => HorizontalTextAlignment.Center,
				TextAnchorH.Right => HorizontalTextAlignment.Right,
				_ => HorizontalTextAlignment.Left
			},
			VerticalAlignment = entry.AnchorV switch
			{
				TextAnchorV.Top => VerticalTextAlignment.Top,
				TextAnchorV.Middle => VerticalTextAlignment.Middle,
				_ => VerticalTextAlignment.Bottom
			},
			Rotation = NormalizeAngle(RotationInView(view, entry)),
			KeepRotatedTextReadable = false
		};

		string text = entry.Text.Replace("\r\n", "\r").Replace('\n', '\r');
		if (TryCreateTextNote(doc, view, entry.Position, text, options))
		{
			return true;
		}

		// Segundo intento: punto llevado al plano de la vista (DWG a otra cota, o en alzados/secciones).
		XYZ projected = ProjectToViewPlane(view, entry.Position);
		if (projected != null && projected.DistanceTo(entry.Position) > 1E-09 && TryCreateTextNote(doc, view, projected, text, options))
		{
			return true;
		}

		// Tercer intento: el texto en una sola línea y sin caracteres de control.
		string flat = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
		return flat.Length > 0 && TryCreateTextNote(doc, view, projected ?? entry.Position, flat, options);
	}

	private static bool TryCreateTextNote(Document doc, View view, XYZ position, string text, TextNoteOptions options)
	{
		try
		{
			return TextNote.Create(doc, view.Id, position, text, options) != null;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// Giro del texto respecto al eje horizontal de la vista. Si se conoce su dirección en el modelo se proyecta
	/// sobre los ejes de la vista (válido en plantas, alzados y secciones); si no, el ángulo ya calculado en planta.
	/// </summary>
	private static double RotationInView(View view, DwgTextImporter.DwgTextEntry entry)
	{
		try
		{
			if (entry.Direction != null && view.RightDirection != null && view.UpDirection != null)
			{
				double x = entry.Direction.DotProduct(view.RightDirection);
				double y = entry.Direction.DotProduct(view.UpDirection);
				if (Math.Abs(x) + Math.Abs(y) > 1E-06)
				{
					return Math.Atan2(y, x);
				}
			}
		}
		catch (Exception)
		{
		}

		return entry.RotationRadians;
	}

	private static XYZ ProjectToViewPlane(View view, XYZ point)
	{
		try
		{
			XYZ normal = view.ViewDirection;
			XYZ origin = view.SketchPlane?.GetPlane()?.Origin ?? view.Origin;
			if (normal == null || origin == null || point == null)
			{
				return null;
			}

			double d = (point - origin).DotProduct(normal);
			return point - normal.Multiply(d);
		}
		catch (Exception)
		{
			return null;
		}
	}

	/// <summary>
	/// Agrega a <paramref name="texts"/> los textos de <paramref name="extra"/> que no estén ya (mismo sitio, o el
	/// mismo contenido cerca). Devuelve cuántos se agregaron.
	/// </summary>
	private static int AddMissingTexts(List<DwgTextImporter.DwgTextEntry> texts, List<DwgTextImporter.DwgTextEntry> extra)
	{
		if (extra == null || extra.Count == 0)
		{
			return 0;
		}

		static string Norm(string t) => new string((t ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

		var known = texts.Where(t => t.Position != null).Select(t => (t.Position, Norm(t.Text), Math.Max(t.HeightFeet, 1E-04))).ToList();
		int added = 0;
		foreach (DwgTextImporter.DwgTextEntry e in extra)
		{
			if (e.Position == null || string.IsNullOrWhiteSpace(e.Text))
			{
				continue;
			}

			string norm = Norm(e.Text);
			bool duplicate = false;
			foreach (var (position, knownNorm, height) in known)
			{
				double h = Math.Max(height, e.HeightFeet);
				double dx = position.X - e.Position.X, dy = position.Y - e.Position.Y, dz = position.Z - e.Position.Z;
				double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
				if (distance < 1.5 * h || (norm.Length > 0 && knownNorm.Contains(norm) && distance < 4.0 * h * Math.Max(1, knownNorm.Length / 4)))
				{
					duplicate = true;
					break;
				}
			}

			if (!duplicate)
			{
				texts.Add(e);
				known.Add((e.Position, norm, Math.Max(e.HeightFeet, 1E-04)));
				added++;
			}
		}

		return added;
	}

	private static double NormalizeAngle(double angle)
	{
		if (Math.Abs(angle) < 1E-09 || double.IsNaN(angle))
		{
			return 0.0;
		}

		const double twoPi = 2.0 * Math.PI;
		angle %= twoPi;
		return angle < 0.0 ? angle + twoPi : angle;
	}

	private static string TextKey(DwgTextImporter.DwgTextEntry e)
	{
		return e.Text + "|" + Math.Round(e.Position.X / 0.01) + "|" + Math.Round(e.Position.Y / 0.01);
	}

	/// <summary>Fracción de textos que caen dentro (con margen) de la caja del CAD en la vista.</summary>
	private static double FractionInside(List<DwgTextImporter.DwgTextEntry> texts, ImportInstance instance, View view)
	{
		BoundingBoxXYZ bbox = instance.get_BoundingBox(view);
		if (bbox == null || texts.Count == 0)
		{
			return 1.0;
		}

		// Se compara en los ejes de la vista (derecha/arriba): en alzados y secciones el CAD está en un plano
		// vertical y su caja en planta no tiene ancho.
		XYZ right = view.RightDirection ?? XYZ.BasisX;
		XYZ up = view.UpDirection ?? XYZ.BasisY;
		var corners = new List<XYZ>();
		foreach (double x in new[] { bbox.Min.X, bbox.Max.X })
		foreach (double y in new[] { bbox.Min.Y, bbox.Max.Y })
		foreach (double z in new[] { bbox.Min.Z, bbox.Max.Z })
		{
			corners.Add(new XYZ(x, y, z));
		}

		double minU = corners.Min(c => c.DotProduct(right)), maxU = corners.Max(c => c.DotProduct(right));
		double minV = corners.Min(c => c.DotProduct(up)), maxV = corners.Max(c => c.DotProduct(up));
		double marginU = (maxU - minU) * 0.1 + 0.01;
		double marginV = (maxV - minV) * 0.1 + 0.01;
		int inside = texts.Count(t =>
		{
			if (t.Position == null)
			{
				return false;
			}

			double u = t.Position.DotProduct(right), v = t.Position.DotProduct(up);
			return u >= minU - marginU && u <= maxU + marginU && v >= minV - marginV && v <= maxV + marginV;
		});
		return (double)inside / texts.Count;
	}

	/// <summary>
	/// Si una parte importante de los textos del DWG quedaría por debajo del tamaño mínimo que admite
	/// Revit a la escala actual de la vista (DWG pequeño o insertado a escala reducida), propone cambiar
	/// la escala de la vista a una en la que todos conserven su tamaño relativo al dibujo.
	/// </summary>
	private static void AdjustViewScaleIfNeeded(View view, IEnumerable<DwgTextImporter.DwgTextEntry> allTexts, double minTextSize, Stats stats, ScalePolicy policy)
	{
		List<double> heights = allTexts.Where(t => t.HeightFeet > 1E-06).Select(t => t.HeightFeet * TextHeightFactor).OrderBy(h => h).ToList();
		if (heights.Count == 0)
		{
			return;
		}

		int scale = Math.Max(view.Scale, 1);
		int below = heights.Count(h => h / scale < minTextSize * 0.95);
		if (below < Math.Max(1, heights.Count / 10))
		{
			return;
		}

		// Escala más grande (1:N) con la que el 95 % de los textos queda por encima del mínimo.
		double reference = heights[Math.Min(heights.Count - 1, (int)Math.Floor(heights.Count * 0.05))];
		int suggested = Math.Max(1, (int)Math.Floor(reference / minTextSize));
		if (suggested >= scale)
		{
			return;
		}

		bool canChange;
		try
		{
			Parameter scaleParam = view.get_Parameter(BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC) ?? view.get_Parameter(BuiltInParameter.VIEW_SCALE);
			canChange = scaleParam == null || !scaleParam.IsReadOnly;
		}
		catch (Exception)
		{
			canChange = false;
		}

		if (!canChange || policy == ScalePolicy.Keep)
		{
			return;
		}

		if (policy == ScalePolicy.Adjust)
		{
			ApplyScale(view, scale, suggested, stats);
			return;
		}

		var dialog = new TaskDialog("Explotar DWGs")
		{
			MainInstruction = "Los textos del DWG son muy pequeños para la escala de esta vista",
			MainContent = $"{below} de {heights.Count} texto(s) del DWG necesitarían un tamaño menor al mínimo que admite Revit " +
				$"({minTextSize * 304.8:0.##} mm) a la escala actual 1:{scale}, así que saldrían más grandes que en el DWG " +
				"(por ejemplo, desbordando sus recuadros).\n\n" +
				$"Si cambias la escala de la vista a 1:{suggested}, los textos se crearán con el mismo tamaño relativo al dibujo " +
				"que en el DWG. Las líneas no cambian de tamaño; solo cambia el tamaño de las anotaciones de la vista.",
			CommonButtons = TaskDialogCommonButtons.None
		};
		dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, $"Cambiar la escala de la vista a 1:{suggested} (recomendado)");
		dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, $"Mantener 1:{scale}");
		if (dialog.Show() != TaskDialogResult.CommandLink1)
		{
			return;
		}

		ApplyScale(view, scale, suggested, stats);
	}

	private static void ApplyScale(View view, int oldScale, int newScale, Stats stats)
	{
		try
		{
			view.Scale = newScale;
			stats.OldScale = oldScale;
			stats.NewScale = newScale;
			stats.ScaleChanges++;
		}
		catch (Exception)
		{
		}
	}

	/// <summary>
	/// Busca o crea tipos de TextNote "DWG x mm" una sola vez por combinación de tamaño, anchura y fuente
	/// (el colector de tipos existentes se ejecuta una sola vez). Todos quedan con fondo transparente,
	/// sin borde y con desfase de directriz/borde 0, para que no tapen las líneas ni agranden el recuadro.
	/// </summary>
	internal sealed class TextNoteTypeCache
	{
		private readonly Document _doc;

		private readonly int _viewScale;

		private readonly double _minTextSize;

		private readonly Dictionary<(int, int, string, bool), ElementId> _byKey = new Dictionary<(int, int, string, bool), ElementId>();

		private Dictionary<string, TextNoteType> _existingByName;

		public TextNoteTypeCache(Document doc, int viewScale, double minTextSize)
		{
			_doc = doc;
			_viewScale = Math.Max(viewScale, 1);
			_minTextSize = minTextSize > 0.0 ? minTextSize : MinTextSizeFeet;
		}

		public bool IsBelowMinimum(double modelHeightFeet) => modelHeightFeet * TextHeightFactor / _viewScale < _minTextSize * 0.95;

		public ElementId Get(double modelHeightFeet, double widthFactor, string fontName, bool bold)
		{
			double paperHeight = modelHeightFeet * TextHeightFactor / _viewScale;
			paperHeight = Math.Max(_minTextSize, Math.Min(MaxTextSizeFeet, paperHeight));
			double mm = paperHeight * 304.8;
			widthFactor = Math.Round(Math.Max(0.01, Math.Min(10.0, widthFactor > 0.0 ? widthFactor : 1.0)), 2);
			string font = string.IsNullOrWhiteSpace(fontName) ? DefaultFont : fontName;

			// Resolución de 0.01 mm en el tamaño (antes 0.05 mm, que en textos pequeños era ~10 % de error).
			var key = ((int)Math.Round(mm * 100.0), (int)Math.Round(widthFactor * 100.0), font, bold);
			if (_byKey.TryGetValue(key, out ElementId id))
			{
				return id;
			}

			string typeName = $"DWG {mm:0.00} mm";
			if (Math.Abs(widthFactor - 1.0) > 0.005)
			{
				typeName += $" x{widthFactor:0.00}";
			}

			if (!font.Equals(DefaultFont, StringComparison.OrdinalIgnoreCase))
			{
				typeName += " " + font;
			}

			if (bold)
			{
				typeName += " Negrita";
			}

			id = FindOrCreate(typeName, paperHeight, widthFactor, font, bold);
			_byKey[key] = id;
			return id;
		}

		private ElementId FindOrCreate(string typeName, double paperHeight, double widthFactor, string font, bool bold)
		{
			_existingByName ??= new FilteredElementCollector(_doc)
				.OfClass(typeof(TextNoteType))
				.Cast<TextNoteType>()
				.GroupBy(t => t.Name)
				.ToDictionary(g => g.Key, g => g.First());

			if (_existingByName.TryGetValue(typeName, out TextNoteType existing))
			{
				// Tipo creado por una versión anterior del addin: se corrige su configuración.
				Configure(existing, paperHeight, widthFactor, font, bold);
				return existing.Id;
			}

			ElementId defaultTypeId = _doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
			if (!(_doc.GetElement(defaultTypeId) is TextNoteType defaultType))
			{
				defaultType = _existingByName.Values.FirstOrDefault();
				if (defaultType == null)
				{
					return defaultTypeId;
				}

				defaultTypeId = defaultType.Id;
			}

			TextNoteType created;
			try
			{
				created = defaultType.Duplicate(typeName) as TextNoteType;
			}
			catch (Autodesk.Revit.Exceptions.ArgumentException)
			{
				return defaultTypeId;
			}

			if (created == null)
			{
				return defaultTypeId;
			}

			Configure(created, paperHeight, widthFactor, font, bold);
			_existingByName[typeName] = created;
			return created.Id;
		}

		private static void Configure(TextNoteType type, double paperHeight, double widthFactor, string font, bool bold)
		{
			TrySet(type, BuiltInParameter.TEXT_STYLE_BOLD, p => p.Set(bold ? 1 : 0));
			TrySet(type, BuiltInParameter.TEXT_SIZE, p => p.Set(paperHeight));
			TrySet(type, BuiltInParameter.TEXT_WIDTH_SCALE, p => p.Set(widthFactor));
			TrySet(type, BuiltInParameter.TEXT_FONT, p => p.Set(font));
			// Fondo: 0 = Opaco, 1 = Transparente.
			TrySet(type, BuiltInParameter.TEXT_BACKGROUND, p => p.Set(1));
			// "Desfase de línea directriz/borde" = 0: el recuadro de la nota se ajusta al texto.
			TrySet(type, BuiltInParameter.LEADER_OFFSET_SHEET, p => p.Set(0.0));
			// "Mostrar borde" desactivado.
			TrySet(type, BuiltInParameter.TEXT_BOX_VISIBILITY, p => p.Set(0));
		}

		private static void TrySet(Element element, BuiltInParameter id, Action<Parameter> set)
		{
			try
			{
				Parameter parameter = element.get_Parameter(id);
				if (parameter != null && !parameter.IsReadOnly)
				{
					set(parameter);
				}
			}
			catch (Exception)
			{
			}
		}
	}

	// ---------------------------------------------------------------- Curvas

	private static void CreateDetailCurves(Document doc, View view, List<(Curve Curve, ElementId StyleId)> curves, LineStyleMapper lineStyles,
		DwgLinetypeIndex linetypes, Stats stats)
	{
		// Agrupar por Line Style resuelto: cada grupo se crea en lote con NewDetailCurveArray.
		var groups = new Dictionary<ElementId, (GraphicsStyle Style, List<Curve> Curves)>();
		foreach (var (curve, styleId) in curves)
		{
			// Si tenemos el DWG original, el tipo de línea real de la entidad (segmentada o continua)
			// manda sobre el de la capa.
			DwgLinePattern pattern = linetypes?.Find(curve);
			if (pattern != null)
			{
				stats.PatternedLines++;
			}

			GraphicsStyle style = pattern != null ? lineStyles.Resolve(styleId, pattern) : lineStyles.Resolve(styleId);
			ElementId key = style?.Id ?? ElementId.InvalidElementId;
			if (!groups.TryGetValue(key, out var group))
			{
				group = (style, new List<Curve>());
				groups[key] = group;
			}

			group.Curves.Add(curve);
		}

		foreach (var (style, groupCurves) in groups.Values)
		{
			for (int start = 0; start < groupCurves.Count; start += CurveBatchSize)
			{
				int count = Math.Min(CurveBatchSize, groupCurves.Count - start);
				List<Curve> batch = groupCurves.GetRange(start, count);
				List<DetailCurve> created = CreateBatch(doc, view, batch, ref stats.Skipped);
				stats.Lines += created.Count;
				if (style == null)
				{
					continue;
				}

				foreach (DetailCurve detailCurve in created)
				{
					try
					{
						detailCurve.LineStyle = style;
					}
					catch (Autodesk.Revit.Exceptions.ArgumentException)
					{
					}
				}
			}
		}
	}

	private static List<DetailCurve> CreateBatch(Document doc, View view, List<Curve> batch, ref int skipped)
	{
		var created = new List<DetailCurve>(batch.Count);
		try
		{
			var array = new CurveArray();
			foreach (Curve c in batch)
			{
				array.Append(c);
			}

			DetailCurveArray result = doc.Create.NewDetailCurveArray(view, array);
			foreach (DetailCurve dc in result)
			{
				created.Add(dc);
			}

			return created;
		}
		catch (Exception)
		{
			// Alguna curva del lote no es válida: se crean una a una para no perder las demás.
		}

		foreach (Curve curve in batch)
		{
			DetailCurve dc = TryCreateSingle(doc, view, curve);
			if (dc != null)
			{
				created.Add(dc);
			}
			else
			{
				skipped++;
			}
		}

		return created;
	}

	private static DetailCurve TryCreateSingle(Document doc, View view, Curve curve)
	{
		try
		{
			return doc.Create.NewDetailCurve(view, curve);
		}
		catch (Exception)
		{
		}

		// Segundo intento: proyectar la curva al plano de la vista (DWG con cota Z distinta de la vista).
		try
		{
			Curve projected = ProjectToViewPlane(view, curve);
			if (projected != null)
			{
				return doc.Create.NewDetailCurve(view, projected);
			}
		}
		catch (Exception)
		{
		}

		return null;
	}

	private static Curve ProjectToViewPlane(View view, Curve curve)
	{
		XYZ normal = view.ViewDirection;
		XYZ origin = view.SketchPlane?.GetPlane()?.Origin ?? view.Origin;
		if (normal == null || origin == null)
		{
			return null;
		}

		double d0 = (curve.GetEndPoint(0) - origin).DotProduct(normal);
		double d1 = (curve.GetEndPoint(1) - origin).DotProduct(normal);
		if (Math.Abs(d0 - d1) > 1E-06 || Math.Abs(d0) < 1E-09)
		{
			return null;
		}

		return curve.CreateTransformed(Transform.CreateTranslation(normal.Multiply(-d0)));
	}

	private static void CollectCurves(GeometryElement geometry, List<(Curve, ElementId)> output, List<(GeometryObject, ElementId)> fills,
		HashSet<(long, long, long, long, long, long, long)> seen, double minLength, ref int skipped)
	{
		foreach (GeometryObject obj in geometry)
		{
			switch (obj)
			{
				case GeometryInstance instance:
					GeometryElement instanceGeometry = instance.GetInstanceGeometry();
					if (instanceGeometry != null)
					{
						CollectCurves(instanceGeometry, output, fills, seen, minLength, ref skipped);
					}

					break;
				case Curve curve:
					AddCurve(curve, obj.GraphicsStyleId, output, seen, minLength, ref skipped);
					break;
				case PolyLine polyLine:
					IList<XYZ> points = polyLine.GetCoordinates();
					for (int i = 0; i < points.Count - 1; i++)
					{
						AddSegment(points[i], points[i + 1], obj.GraphicsStyleId, output, seen, minLength, ref skipped);
					}

					break;
				case Solid solid:
					if (solid.Faces.Size > 0 && Math.Abs(solid.Volume) < 1E-09)
					{
						// Lámina plana: es un relleno (hatch) del CAD, se decide después qué hacer con él.
						fills.Add((solid, obj.GraphicsStyleId));
						break;
					}

					foreach (Edge edge in solid.Edges)
					{
						AddCurve(edge.AsCurve(), obj.GraphicsStyleId, output, seen, minLength, ref skipped);
					}

					break;
				case Mesh mesh:
					fills.Add((mesh, obj.GraphicsStyleId));
					break;
			}
		}
	}

	private static void AddSegment(XYZ a, XYZ b, ElementId styleId, List<(Curve, ElementId)> output,
		HashSet<(long, long, long, long, long, long, long)> seen, double minLength, ref int skipped)
	{
		if (a.DistanceTo(b) <= minLength)
		{
			skipped++;
			return;
		}

		if (!seen.Add(SegmentKey(a, b, styleId)))
		{
			return;
		}

		try
		{
			output.Add((Line.CreateBound(a, b), styleId));
		}
		catch (Autodesk.Revit.Exceptions.ArgumentException)
		{
			skipped++;
		}
	}

	private static void AddCurve(Curve curve, ElementId styleId, List<(Curve, ElementId)> output,
		HashSet<(long, long, long, long, long, long, long)> seen, double minLength, ref int skipped)
	{
		if (curve == null)
		{
			skipped++;
			return;
		}

		try
		{
			// Los círculos/elipses completos llegan como curvas no acotadas: se dividen en dos mitades.
			if (!curve.IsBound)
			{
				if (!curve.IsCyclic)
				{
					skipped++;
					return;
				}

				double period = curve.Period;
				Curve first = curve.Clone();
				first.MakeBound(0.0, period / 2.0);
				Curve second = curve.Clone();
				second.MakeBound(period / 2.0, period);
				AddCurve(first, styleId, output, seen, minLength, ref skipped);
				AddCurve(second, styleId, output, seen, minLength, ref skipped);
				return;
			}

			if (curve.Length <= minLength)
			{
				skipped++;
				return;
			}

			if (curve is Line && !seen.Add(SegmentKey(curve.GetEndPoint(0), curve.GetEndPoint(1), styleId)))
			{
				return;
			}

			output.Add((curve, styleId));
		}
		catch (Exception)
		{
			skipped++;
		}
	}

	/// <summary>
	/// Rellenos que Revit muestra en el CAD (mallas y láminas planas, p.ej. hatch sólidos):
	/// - si ya los cubre un hatch convertido desde el DWG original, se descartan (no duplicar);
	/// - si no, se convierten en un Filled Region sólido con el color del relleno (material) o de su capa;
	/// - si Revit no acepta la región, se dibuja solo su contorno.
	/// </summary>
	private static void ConvertFills(List<(GeometryObject Fill, ElementId StyleId)> fills, HatchAreaIndex hatchAreas, FilledRegionBuilder regions,
		LayerLookup layers, List<(Curve, ElementId)> curves, HashSet<(long, long, long, long, long, long, long)> seen, double minLength, Stats stats,
		ViewColorSampler sampler)
	{
		// 1) Piezas de relleno (cada malla se separa en sus partes conectadas; cada cara de lámina es una pieza).
		var pieces = new List<(List<CurveLoop> Loops, XYZ Sample, Color Material, ElementId StyleId)>();
		foreach (var (fill, styleId) in fills)
		{
			if (fill is Mesh mesh && mesh.NumTriangles > 0)
			{
				Color material = layers.MaterialColor(mesh.MaterialElementId);
				foreach (var (loops, sample) in HatchAreaIndex.MeshPieces(mesh, minLength))
				{
					pieces.Add((loops, sample, material, styleId));
				}
			}
			else if (fill is Solid solid)
			{
				foreach (Face face in solid.Faces)
				{
					IList<CurveLoop> faceLoops = face.GetEdgesAsCurveLoops();
					if (faceLoops.Count > 0)
					{
						pieces.Add((faceLoops.ToList(), SamplePoint(face), layers.MaterialColor(face.MaterialElementId), styleId));
					}
				}
			}
		}

		// 2) Color más frecuente de los rellenos de cada capa que sí traen color (material): se usa para las
		//    piezas sin material (p.ej. rellenos solapados que Revit junta en una malla), en vez de caer en el
		//    color de la capa, que suele ser negro/blanco.
		var colorByStyle = pieces
			.Where(p => p.Material != null)
			.GroupBy(p => p.StyleId)
			.ToDictionary(g => g.Key, g => g.GroupBy(p => (p.Material.Red, p.Material.Green, p.Material.Blue))
				.OrderByDescending(c => c.Count()).First().First().Material);
		Color commonColor = pieces
			.Where(p => p.Material != null)
			.GroupBy(p => (p.Material.Red, p.Material.Green, p.Material.Blue))
			.OrderByDescending(c => c.Count())
			.FirstOrDefault()?.First().Material;

		List<(List<List<XYZ>> Polygons, (double, double, double, double) Box)> shapes = pieces
			.Select(p => HatchAreaIndex.ToPolygons(p.Loops))
			.Select(poly => (poly, Box(poly)))
			.ToList();

		// Color leído de la imagen para cada pieza, y si esa lectura es fiable: debe coincidir con el
		// material en la mayoría de las piezas que sí lo tienen (si la imagen quedó desalineada, no se usa).
		var shownColors = new Color[pieces.Count];
		if (sampler != null)
		{
			for (int index = 0; index < pieces.Count; index++)
			{
				var box = shapes[index].Box;
				IEnumerable<List<List<XYZ>>> others = shapes
					.Where((o, k) => k != index && Overlaps(o.Box, box))
					.Select(o => o.Polygons);
				shownColors[index] = sampler.Sample(HatchAreaIndex.InteriorPoint(shapes[index].Polygons, others));
			}
		}

		bool samplerTrusted = IsSamplerTrusted(pieces.Select((p, i) => (p.Material, shownColors[i])));

		for (int index = 0; index < pieces.Count; index++)
		{
			var (loops, sample, material, styleId) = pieces[index];
			if (loops.Count == 0 || (sample != null && hatchAreas.Contains(sample)))
			{
				continue;
			}

			// Si hay líneas de la misma capa dentro de la lámina, es un hatch con patrón que Revit ya
			// dibuja con líneas: no se rellena en sólido (se conservan esas líneas).
			if (HasLinesInside(loops, styleId, curves))
			{
				continue;
			}

			// El material del relleno es el color real del hatch (incluido el blanco de las máscaras). Si no
			// tiene, el color leído de la imagen (solo si se comprobó que la imagen es fiable), y luego el color
			// habitual de la capa, etc.
			Color color = material
				?? (samplerTrusted ? shownColors[index] : null)
				?? (colorByStyle.TryGetValue(styleId, out Color styleColor) ? styleColor : null)
				?? layers.ColorOf(styleId)
				?? commonColor;
			if (regions.CreateSolid(loops, color))
			{
				continue;
			}

			foreach (Curve c in loops.SelectMany(l => l))
			{
				AddCurve(c, styleId, curves, seen, minLength, ref stats.Skipped);
			}
		}
	}

	/// <summary>
	/// Corrige el color de los hatch sólidos con el color que Revit muestra en su interior (punto elegido
	/// fuera de otros hatch que lo tapen), pero solo si la imagen es fiable: la lectura debe coincidir con el
	/// color del DWG en la mayoría de los hatch. Así se corrigen los casos puntuales (colores "por bloque"
	/// mal resueltos) sin que una imagen desalineada estropee todos los colores.
	/// </summary>
	private static void ApplySampledColors(List<HatchRegion> hatches, ViewColorSampler sampler)
	{
		if (sampler == null || hatches.Count == 0)
		{
			return;
		}

		var boxes = hatches.Select(h => Box(h.Loops)).ToList();
		var shown = new Color[hatches.Count];
		for (int i = 0; i < hatches.Count; i++)
		{
			if (!hatches[i].IsSolid)
			{
				continue;
			}

			var box = boxes[i];
			IEnumerable<List<List<XYZ>>> others = hatches
				.Where((h, k) => k != i && Overlaps(boxes[k], box))
				.Select(h => h.Loops);
			shown[i] = sampler.Sample(HatchAreaIndex.InteriorPoint(hatches[i].Loops, others));
		}

		if (!IsSamplerTrusted(hatches.Select((h, i) => (h.IsSolid ? new Color(h.R, h.G, h.B) : null, shown[i]))))
		{
			return;
		}

		for (int i = 0; i < hatches.Count; i++)
		{
			if (shown[i] != null)
			{
				hatches[i].R = shown[i].Red;
				hatches[i].G = shown[i].Green;
				hatches[i].B = shown[i].Blue;
			}
		}
	}

	/// <summary>
	/// La imagen es fiable si, donde conocemos el color (material o color del DWG), lo leído coincide en al
	/// menos el 60 % de al menos 3 casos. Con menos referencias no se puede comprobar y no se usa.
	/// </summary>
	private static bool IsSamplerTrusted(IEnumerable<(Color Known, Color Shown)> pairs)
	{
		int total = 0, agree = 0;
		foreach (var (known, shown) in pairs)
		{
			if (known == null || shown == null)
			{
				continue;
			}

			total++;
			if (Math.Abs(known.Red - shown.Red) + Math.Abs(known.Green - shown.Green) + Math.Abs(known.Blue - shown.Blue) <= 90)
			{
				agree++;
			}
		}

		return total >= 3 && agree >= total * 0.6;
	}

	private static (double MinX, double MinY, double MaxX, double MaxY) Box(List<List<XYZ>> polygons)
	{
		List<XYZ> all = polygons.SelectMany(p => p).ToList();
		return all.Count == 0
			? (0, 0, 0, 0)
			: (all.Min(p => p.X), all.Min(p => p.Y), all.Max(p => p.X), all.Max(p => p.Y));
	}

	private static bool Overlaps((double MinX, double MinY, double MaxX, double MaxY) a, (double MinX, double MinY, double MaxX, double MaxY) b) =>
		a.MinX <= b.MaxX && b.MinX <= a.MaxX && a.MinY <= b.MaxY && b.MinY <= a.MaxY;

	private static bool HasLinesInside(List<CurveLoop> loops, ElementId styleId, List<(Curve, ElementId)> curves)
	{
		List<List<XYZ>> polygons = loops.Select(l => l.SelectMany(c => { IList<XYZ> t = c.Tessellate(); return t.Take(t.Count - 1); }).ToList()).ToList();
		List<XYZ> all = polygons.SelectMany(p => p).ToList();
		if (all.Count < 3)
		{
			return false;
		}

		double minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
		int inside = 0;
		foreach (var (curve, id) in curves)
		{
			if (id != styleId)
			{
				continue;
			}

			XYZ mid;
			try
			{
				mid = curve.Evaluate(0.5, true);
			}
			catch (Exception)
			{
				continue;
			}

			if (mid.X <= minX || mid.X >= maxX || mid.Y <= minY || mid.Y >= maxY)
			{
				continue;
			}

			bool odd = false;
			foreach (List<XYZ> poly in polygons)
			{
				for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
				{
					XYZ a = poly[i], b = poly[j];
					if ((a.Y > mid.Y) != (b.Y > mid.Y) && mid.X < (b.X - a.X) * (mid.Y - a.Y) / (b.Y - a.Y) + a.X)
					{
						odd = !odd;
					}
				}
			}

			if (odd && ++inside >= 3)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Un punto interior de la cara (centro de su caja UV si cae dentro, o su primer vértice).</summary>
	private static XYZ SamplePoint(Face face)
	{
		try
		{
			BoundingBoxUV box = face.GetBoundingBox();
			UV center = (box.Min + box.Max) / 2.0;
			if (face.IsInside(center))
			{
				return face.Evaluate(center);
			}

			return face.Triangulate()?.get_Triangle(0) is MeshTriangle t
				? (t.get_Vertex(0) + t.get_Vertex(1) + t.get_Vertex(2)) / 3.0
				: null;
		}
		catch (Exception)
		{
			return null;
		}
	}

	/// <summary>Nombre de capa (subcategoría del CAD) y color de cada estilo gráfico, con caché.</summary>
	private sealed class LayerLookup
	{
		private readonly Document _doc;

		private readonly Dictionary<ElementId, (string Name, Color Color)> _cache = new Dictionary<ElementId, (string, Color)>();

		public LayerLookup(Document doc)
		{
			_doc = doc;
		}

		public string NameOf(ElementId styleId) => Get(styleId).Name;

		public Color ColorOf(ElementId styleId) => Get(styleId).Color;

		private readonly Dictionary<ElementId, Color> _materialColors = new Dictionary<ElementId, Color>();

		/// <summary>Color del material del relleno (Revit guarda ahí el color real del hatch importado), o null.</summary>
		public Color MaterialColor(ElementId materialId)
		{
			if (materialId == null || materialId == ElementId.InvalidElementId)
			{
				return null;
			}

			if (!_materialColors.TryGetValue(materialId, out Color color))
			{
				try
				{
					color = (_doc.GetElement(materialId) as Material)?.Color;
					if (color != null && !color.IsValid)
					{
						color = null;
					}
				}
				catch (Exception)
				{
					color = null;
				}

				_materialColors[materialId] = color;
			}

			return color;
		}

		private (string Name, Color Color) Get(ElementId styleId)
		{
			if (styleId == null || styleId == ElementId.InvalidElementId)
			{
				return (null, null);
			}

			if (!_cache.TryGetValue(styleId, out var entry))
			{
				try
				{
					Category category = (_doc.GetElement(styleId) as GraphicsStyle)?.GraphicsStyleCategory;
					Color color = category?.LineColor;
					// El blanco se conserva: en los rellenos suele ser una máscara que tapa lo que hay debajo.
					entry = (category?.Name, color);
				}
				catch (Exception)
				{
					entry = (null, null);
				}

				_cache[styleId] = entry;
			}

			return entry;
		}
	}

	/// <summary>Clave independiente del sentido del segmento, para no crear dos veces la misma línea.</summary>
	private static (long, long, long, long, long, long, long) SegmentKey(XYZ a, XYZ b, ElementId styleId)
	{
		long ax = Round(a.X), ay = Round(a.Y), az = Round(a.Z);
		long bx = Round(b.X), by = Round(b.Y), bz = Round(b.Z);
		bool swap = ax > bx || (ax == bx && (ay > by || (ay == by && az > bz)));
		long style = styleId?.Value ?? -1;
		return swap ? (bx, by, bz, ax, ay, az, style) : (ax, ay, az, bx, by, bz, style);
	}

	private static long Round(double v) => (long)Math.Round(v / DedupTolerance);

	// ---------------------------------------------------------------- Selección / diálogos

	internal static Dictionary<ElementId, string> AskForManualDwgPaths(Document doc, List<ImportInstance> targets)
	{
		var result = new Dictionary<ElementId, string>();
		List<ImportInstance> unresolved = targets.Where(i => !HasResolvableLink(doc, i)).ToList();
		if (unresolved.Count == 0)
		{
			return result;
		}

		var dialog = new TaskDialog("Explotar DWGs")
		{
			MainInstruction = "Algunos DWG están importados (no vinculados)",
			MainContent = $"{unresolved.Count} de {targets.Count} instancia(s) de CAD están importadas (embebidas), no vinculadas. " +
				"Revit no conserva la ruta al archivo original para esos casos.\n\n" +
				"Si todavía tienes el/los archivo(s) .dwg originales, puedes localizarlos ahora para recuperar el texto exacto. " +
				"Si no los tienes (o prefieres saltarlo), el addin intentará primero reexportar la vista a DWG y, si no " +
				"obtiene texto, lo reconocerá por OCR sobre la geometría (aproximado).",
			CommonButtons = TaskDialogCommonButtons.None
		};
		dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Buscar los archivos .dwg originales (texto exacto)");
		dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Continuar sin buscarlos");
		if (dialog.Show() != TaskDialogResult.CommandLink1)
		{
			return result;
		}

		// Varias instancias del mismo tipo CAD comparten archivo: se pregunta una sola vez por tipo.
		var pathByType = new Dictionary<ElementId, string>();
		foreach (ImportInstance instance in unresolved)
		{
			ElementId typeId = instance.GetTypeId();
			if (!pathByType.TryGetValue(typeId, out string path))
			{
				string typeName = doc.GetElement(typeId)?.Name ?? string.Empty;
				using var fileDialog = new OpenFileDialog
				{
					Title = $"Selecciona el DWG original para \"{typeName}\" (Id {instance.Id.Value})",
					Filter = "Archivos DWG (*.dwg)|*.dwg|Todos los archivos (*.*)|*.*",
					CheckFileExists = true
				};
				path = fileDialog.ShowDialog() == DialogResult.OK ? fileDialog.FileName : null;
				pathByType[typeId] = path;
			}

			if (path != null)
			{
				result[instance.Id] = path;
			}
		}

		return result;
	}

	private static bool HasResolvableLink(Document doc, ImportInstance importInstance)
	{
		return importInstance.IsLinked && doc.GetElement(importInstance.GetTypeId())?.GetExternalFileReference() != null;
	}

	private static List<ImportInstance> GetSelectedImportInstances(UIDocument uiDoc)
	{
		Document doc = uiDoc.Document;
		return uiDoc.Selection.GetElementIds().Select(doc.GetElement).OfType<ImportInstance>().ToList();
	}

	private static List<ImportInstance> GetImportInstancesInView(Document doc, View view)
	{
		return new FilteredElementCollector(doc, view.Id)
			.OfClass(typeof(ImportInstance))
			.WhereElementIsNotElementType()
			.Cast<ImportInstance>()
			.ToList();
	}

	/// <summary>
	/// Elimina las advertencias (p.ej. "línea ligeramente fuera de eje") para que Revit no muestre
	/// un diálogo por cada una y la confirmación sea mucho más rápida, y resuelve los errores puntuales.
	/// </summary>
	internal sealed class WarningSwallower : IFailuresPreprocessor
	{
		/// <summary>Elementos eliminados por errores sin resolución.</summary>
		public int DeletedOnError;

		/// <summary>Solo se eliminan resultados de la explosión (nunca el CAD original ni otros elementos).</summary>
		private static bool IsDeletableResult(Element element) =>
			element is TextNote || element is FilledRegion || element is DetailCurve;

		public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
		{
			bool resolvedErrors = false;
			foreach (FailureMessageAccessor failure in failuresAccessor.GetFailureMessages())
			{
				FailureSeverity severity = failure.GetSeverity();
				if (severity == FailureSeverity.Warning)
				{
					failuresAccessor.DeleteWarning(failure);
				}
				else if (severity == FailureSeverity.Error && failure.HasResolutions())
				{
					// Un error en un elemento (p.ej. un Filled Region con contorno inválido) no debe deshacer
					// todo el resultado: se aplica la resolución por defecto, que elimina solo ese elemento.
					failuresAccessor.ResolveFailure(failure);
					resolvedErrors = true;
				}
				else if (severity == FailureSeverity.Error)
				{
					// Error sin resolución: antes Revit mostraba un aviso y, en "Explotar Varios", se cancelaba y se
					// perdía TODA la vista. Ahora se eliminan solo los elementos creados que fallan.
					List<ElementId> failing = failure.GetFailingElementIds()
						.Where(id => IsDeletableResult(failuresAccessor.GetDocument().GetElement(id)))
						.ToList();
					if (failing.Count > 0)
					{
						try
						{
							failuresAccessor.DeleteElements(failing);
							DeletedOnError += failing.Count;
							resolvedErrors = true;
						}
						catch (Exception)
						{
						}
					}
				}
			}

			return resolvedErrors ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;
		}
	}
}

/// <summary>Habilita el botón solo cuando la vista activa admite Detail Lines.</summary>
public class ExplodeDwgAvailability : IExternalCommandAvailability
{
	public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
	{
		return SupportsDetailCurves(applicationData?.ActiveUIDocument?.ActiveView);
	}

	internal static bool SupportsDetailCurves(View view)
	{
		if (view == null || view.IsTemplate)
		{
			return false;
		}

		switch (view.ViewType)
		{
			case ViewType.FloorPlan:
			case ViewType.CeilingPlan:
			case ViewType.EngineeringPlan:
			case ViewType.AreaPlan:
			case ViewType.Elevation:
			case ViewType.Section:
			case ViewType.Detail:
			case ViewType.DraftingView:
			case ViewType.Legend:
			case ViewType.DrawingSheet:
				return true;
			default:
				return false;
		}
	}
}
