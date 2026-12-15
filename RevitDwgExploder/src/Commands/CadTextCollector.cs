using System;
using System.Collections.Generic;
using System.Linq;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp;
using ACadSharp.Entities;
using System.Text.RegularExpressions;
using CSMath;

namespace RevitDwgExploder.Commands;

/// <summary>
/// Texto leído de un DWG, ya expresado en coordenadas del espacio modelo (unidades del DWG).
/// </summary>
internal sealed class RawText
{
	public string Text;

	public double X;

	public double Y;

	public double Z;

	public double Height;

	public double Rotation;

	public TextAnchorH AnchorH;

	public TextAnchorV AnchorV;

	/// <summary>Factor de anchura del texto en el DWG (1 = normal).</summary>
	public double WidthFactor = 1.0;

	/// <summary>Fuente TrueType equivalente en Windows, o null si el DWG usa una fuente SHX.</summary>
	public string FontName;

	/// <summary>Negrita (estilo con fuente "bd"/"bold" o MTEXT con \f…|b1).</summary>
	public bool Bold;
}

internal enum TextAnchorH
{
	Left,
	Center,
	Right
}

internal enum TextAnchorV
{
	Bottom,
	Middle,
	Top
}

/// <summary>
/// Recorre el espacio modelo de un <see cref="CadDocument"/> y devuelve todos los TEXT, MTEXT y
/// ATTRIB visibles, incluidos los que están dentro de bloques anidados (aplicando la transformación
/// completa de cada INSERT: punto base, escala, rotación y normal).
/// </summary>
internal static class CadTextCollector
{
	private const int MaxBlockDepth = 8;

	public static List<RawText> Collect(CadDocument cadDoc)
	{
		var output = new List<RawText>();
		if (cadDoc?.Entities == null)
		{
			return output;
		}

		CollectFrom(cadDoc.Entities, output, Matrix4.Identity, 0);
		return output;
	}

	/// <summary>Cuenta las entidades proxy/desconocidas del espacio modelo (y de los bloques que inserta).</summary>
	public static int CountOpaqueEntities(CadDocument cadDoc)
	{
		if (cadDoc?.Entities == null)
		{
			return 0;
		}

		var visited = new HashSet<BlockRecord>();
		int Count(IEnumerable<Entity> entities, int depth)
		{
			int n = 0;
			foreach (Entity entity in entities)
			{
				switch (entity)
				{
					case ProxyEntity:
					case UnknownEntity:
						n++;
						break;
					case Insert insert when insert.Block != null && depth < MaxBlockDepth && visited.Add(insert.Block):
						n += Count(insert.Block.Entities, depth + 1);
						break;
				}
			}

			return n;
		}

		try
		{
			return Count(cadDoc.Entities, 0);
		}
		catch (Exception)
		{
			return 0;
		}
	}

	private static void CollectFrom(IEnumerable<Entity> entities, List<RawText> output, Matrix4 transform, int depth)
	{
		foreach (Entity entity in entities)
		{
			if (entity == null || entity.IsInvisible)
			{
				continue;
			}

			switch (entity)
			{
				case AttributeDefinition:
					// Las definiciones de atributo solo son plantillas dentro del bloque; el valor real va en el ATTRIB del INSERT.
					break;
				case TextEntity text:
					AddText(output, text, transform);
					break;
				case MText mText:
					AddMText(output, mText, transform);
					break;
				case Dimension dimension:
					AddDimension(output, dimension, transform, depth);
					break;
				case MultiLeader leader:
					AddMultiLeader(output, leader, transform, depth);
					break;
				case Insert insert:
					if (depth >= MaxBlockDepth || insert.Block == null)
					{
						break;
					}

					Matrix4 insertTransform;
					try
					{
						insertTransform = transform * insert.GetTransform().Matrix;
					}
					catch (Exception)
					{
						break;
					}

					CollectFrom(insert.Block.Entities, output, insertTransform, depth + 1);

					// Los ATTRIB ya están en coordenadas del contenedor del INSERT.
					foreach (AttributeEntity attribute in insert.Attributes)
					{
						if (attribute != null && !attribute.IsInvisible && (attribute.Flags & AttributeFlags.Hidden) == 0)
						{
							AddText(output, attribute, transform);
						}
					}

					break;
			}
		}
	}

	private static void AddText(List<RawText> output, TextEntity text, Matrix4 transform, string valueOverride = null)
	{
		GetTextAnchors(text, out TextAnchorH anchorH, out TextAnchorV anchorV, out bool useAlignmentPoint);
		XYZ point = useAlignmentPoint && text.AlignmentPoint != null ? text.AlignmentPoint : text.InsertPoint;
		double widthFactor = text.WidthFactor > 0.0 ? text.WidthFactor : text.Style?.Width ?? 1.0;
		Add(output, DecodeSpecials(valueOverride ?? text.Value), point, text.Height, text.Rotation, anchorH, anchorV, transform, widthFactor, GetFontName(text.Style), IsBoldStyle(text.Style));
	}

	/// <summary>
	/// Cotas: su texto (y flechas/líneas) está en el bloque anónimo "*D…" que AutoCAD guarda con la cota, ya en
	/// coordenadas del contenedor. Si el DWG no trae ese bloque, se usa el texto de la cota en su punto medio.
	/// </summary>
	private static void AddDimension(List<RawText> output, Dimension dimension, Matrix4 transform, int depth)
	{
		int before = output.Count;
		if (dimension.Block != null && depth < MaxBlockDepth)
		{
			try
			{
				CollectFrom(dimension.Block.Entities, output, transform, depth + 1);
			}
			catch (Exception)
			{
			}
		}

		if (output.Count > before || dimension.TextMiddlePoint == null)
		{
			return;
		}

		try
		{
			string measurement = null;
			try
			{
				measurement = dimension.GetMeasurementText();
			}
			catch (Exception)
			{
			}

			string text = dimension.Text;
			if (string.IsNullOrWhiteSpace(text))
			{
				text = measurement;
			}
			else if (text.Contains("<>"))
			{
				text = text.Replace("<>", measurement ?? string.Empty);
			}

			DimensionStyle style = dimension.Style;
			double height = style?.TextHeight > 0.0 ? style.TextHeight : 2.5;
			if (style?.ScaleFactor > 0.0)
			{
				height *= style.ScaleFactor;
			}

			var mText = new MText
			{
				Value = text ?? string.Empty,
				InsertPoint = dimension.TextMiddlePoint,
				Height = height,
				AlignmentPoint = new XYZ(Math.Cos(dimension.TextRotation), Math.Sin(dimension.TextRotation), 0.0),
				AttachmentPoint = AttachmentPointType.MiddleCenter
			};
			AddMText(output, mText, transform, style?.Style);
		}
		catch (Exception)
		{
		}
	}

	/// <summary>
	/// Directrices múltiples (MLEADER): el texto va en su contexto (no en un bloque), y si la directriz lleva un
	/// bloque (globo, etiqueta), sus atributos con el valor de esta directriz.
	/// </summary>
	private static void AddMultiLeader(List<RawText> output, MultiLeader leader, Matrix4 transform, int depth)
	{
		MultiLeaderObjectContextData context = leader.ContextData;
		if (context == null)
		{
			return;
		}

		try
		{
			if (!string.IsNullOrWhiteSpace(context.TextLabel) && context.TextLocation != null)
			{
				double height = context.TextHeight > 0.0 ? context.TextHeight : leader.Style?.TextHeight > 0.0 ? leader.Style.TextHeight : 2.5;
				double rotation = context.TextRotation;
				if (context.Direction != null && Math.Abs(context.Direction.X) + Math.Abs(context.Direction.Y) > 1E-09)
				{
					rotation = Math.Atan2(context.Direction.Y, context.Direction.X);
				}

				AttachmentPointType attachment = context.TextAlignment switch
				{
					TextAlignmentType.Center => AttachmentPointType.TopCenter,
					TextAlignmentType.Right => AttachmentPointType.TopRight,
					_ => AttachmentPointType.TopLeft
				};
				var mText = new MText
				{
					Value = context.TextLabel,
					InsertPoint = context.TextLocation,
					Height = height,
					AlignmentPoint = new XYZ(Math.Cos(rotation), Math.Sin(rotation), 0.0),
					AttachmentPoint = attachment
				};
				AddMText(output, mText, transform, context.TextStyle ?? leader.TextStyle);
			}
		}
		catch (Exception)
		{
		}

		BlockRecord block = context.BlockContent ?? leader.BlockContent;
		if (!context.HasContentsBlock || block == null || context.BlockContentLocation == null || depth >= MaxBlockDepth)
		{
			return;
		}

		try
		{
			XYZ scale = context.BlockContentScale;
			if (scale == null || (scale.X == 0.0 && scale.Y == 0.0))
			{
				scale = new XYZ(1.0, 1.0, 1.0);
			}

			Matrix4 blockTransform = transform
				* Matrix4.CreateTranslation(context.BlockContentLocation)
				* Matrix4.CreateFromAxisAngle(new XYZ(0.0, 0.0, 1.0), context.BlockContentRotation)
				* Matrix4.CreateScalingMatrix(scale.X, scale.Y, scale.Z == 0.0 ? 1.0 : scale.Z);
			CollectFrom(block.Entities, output, blockTransform, depth + 1);
			foreach (MultiLeader.BlockAttribute attribute in leader.BlockAttributes ?? new List<MultiLeader.BlockAttribute>())
			{
				if (attribute?.AttributeDefinition != null && !string.IsNullOrWhiteSpace(attribute.Text))
				{
					AddText(output, attribute.AttributeDefinition, blockTransform, attribute.Text);
				}
			}
		}
		catch (Exception)
		{
		}
	}

	private static void AddMText(List<RawText> output, MText mText, Matrix4 transform, ACadSharp.Tables.TextStyle styleOverride = null)
	{
		GetMTextAnchors(mText.AttachmentPoint, out TextAnchorH anchorH, out TextAnchorV anchorV);
		ACadSharp.Tables.TextStyle textStyle = styleOverride ?? mText.Style;
		double widthFactor = textStyle?.Width > 0.0 ? textStyle.Width : 1.0;
		double height = mText.Height;
		string font = GetFontName(textStyle);
		bool bold = IsBoldStyle(textStyle);

		// Formato interno del MTEXT (p.ej. "{\fArial|b1;\H5;SEGURIDAD}"): altura, anchura, fuente y negrita
		// del primer tramo con formato mandan sobre las del estilo.
		string raw = mText.Value ?? string.Empty;
		Match h = MTextHeight.Match(raw);
		if (h.Success && TryParse(h.Groups[1].Value, out double hv) && hv > 0.0)
		{
			height = h.Groups[2].Value.Length > 0 ? height * hv : hv;
		}

		Match w = MTextWidth.Match(raw);
		if (w.Success && TryParse(w.Groups[1].Value, out double wv) && wv > 0.0)
		{
			widthFactor = w.Groups[2].Value.Length > 0 ? widthFactor * wv : wv;
		}

		Match f = MTextFont.Match(raw);
		if (f.Success)
		{
			string family = f.Groups[1].Value.Trim();
			if (family.Length > 0 && !family.EndsWith(".shx", StringComparison.OrdinalIgnoreCase))
			{
				font = TrueTypeFonts.TryGetValue(System.IO.Path.GetFileNameWithoutExtension(family), out string mapped) ? mapped : family;
			}

			bold = f.Groups[2].Value == "1";
		}

		// Los saltos de línea del MTEXT (\P) se conservan: en Revit son párrafos de la misma nota.
		string plain = PlainMText(raw);
		Add(output, plain, mText.InsertPoint, height, mText.Rotation, anchorH, anchorV, transform, widthFactor, font, bold, keepLineBreaks: true);
	}

	private static readonly Regex UnicodeEscape = new Regex(@"\\[UM]\+([0-9A-Fa-f]{4})", RegexOptions.Compiled);

	/// <summary>Texto sin formato de un MTEXT, con los caracteres especiales (\U+00B0, %%c…) ya decodificados.</summary>
	internal static string PlainMText(string raw)
	{
		if (string.IsNullOrEmpty(raw))
		{
			return string.Empty;
		}

		string decoded = UnicodeEscape.Replace(raw, m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
		string plain;
		try
		{
			plain = new MText { Value = decoded }.PlainText ?? string.Empty;
		}
		catch (Exception)
		{
			plain = decoded;
		}

		return DecodeSpecials(plain);
	}

	private static readonly Regex PercentCode = new Regex("%%(\\d{3}|[cCdDpPuUoO%])", RegexOptions.Compiled);

	/// <summary>Códigos de control de AutoCAD: %%c → Ø, %%d → °, %%p → ±, %%nnn → carácter; %%u/%%o (subrayado) se quitan.</summary>
	internal static string DecodeSpecials(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return value ?? string.Empty;
		}

		value = UnicodeEscape.Replace(value, m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
		if (value.IndexOf("%%", StringComparison.Ordinal) < 0)
		{
			return value;
		}

		return PercentCode.Replace(value, m =>
		{
			string code = m.Groups[1].Value;
			switch (char.ToLowerInvariant(code[0]))
			{
				case 'c':
					return "Ø";
				case 'd':
					return "°";
				case 'p':
					return "±";
				case '%':
					return "%";
				case 'u':
				case 'o':
					return string.Empty;
				default:
					return int.TryParse(code, out int n) && n > 31 && n < 256 ? ((char)n).ToString() : string.Empty;
			}
		});
	}

	private static void Add(List<RawText> output, string value, XYZ localPoint, double localHeight, double localRotation,
		TextAnchorH anchorH, TextAnchorV anchorV, Matrix4 transform, double widthFactor, string fontName, bool bold, bool keepLineBreaks = false)
	{
		string clean = keepLineBreaks ? CleanMultiline(value) : CleanText(value);
		if (clean.Length == 0)
		{
			return;
		}

		// Transformamos el punto, un vector en la dirección del texto y otro en la dirección de su altura,
		// así la rotación y la escala resultantes son correctas aunque el bloque esté rotado/escalado/anidado.
		XYZ origin = transform * localPoint;
		var direction = new XYZ(Math.Cos(localRotation), Math.Sin(localRotation), 0.0);
		var up = new XYZ(-Math.Sin(localRotation), Math.Cos(localRotation), 0.0);
		XYZ dirEnd = transform * (localPoint + direction);
		XYZ upEnd = transform * (localPoint + up * localHeight);

		double dx = dirEnd.X - origin.X;
		double dy = dirEnd.Y - origin.Y;
		double height = Math.Sqrt(Math.Pow(upEnd.X - origin.X, 2) + Math.Pow(upEnd.Y - origin.Y, 2));
		if (double.IsNaN(height) || height <= 0.0)
		{
			height = localHeight;
		}

		output.Add(new RawText
		{
			Text = clean,
			X = origin.X,
			Y = origin.Y,
			Z = origin.Z,
			Height = height,
			Rotation = Math.Abs(dx) + Math.Abs(dy) > 1E-12 ? Math.Atan2(dy, dx) : localRotation,
			AnchorH = anchorH,
			AnchorV = anchorV,
			WidthFactor = widthFactor > 0.01 && widthFactor < 100.0 ? widthFactor : 1.0,
			FontName = fontName,
			Bold = bold
		});
	}

	private static readonly Regex MTextHeight = new Regex(@"\\H([0-9]*\.?[0-9]+)(x?);", RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex MTextWidth = new Regex(@"\\W([0-9]*\.?[0-9]+)(x?);", RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex MTextFont = new Regex(@"\\f([^|;]*)(?:\|b([01]))?[^;]*;", RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static bool TryParse(string value, out double result) =>
		double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result);

	private static bool IsBoldStyle(ACadSharp.Tables.TextStyle style)
	{
		string name = System.IO.Path.GetFileNameWithoutExtension(style?.Filename ?? string.Empty);
		return name.EndsWith("bd", StringComparison.OrdinalIgnoreCase) || name.IndexOf("bold", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	private static readonly Dictionary<string, string> TrueTypeFonts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		["arial"] = "Arial",
		["arialn"] = "Arial Narrow",
		["arialbd"] = "Arial",
		["arialblk"] = "Arial Black",
		["ariblk"] = "Arial Black",
		["arial black"] = "Arial Black",
		["arial narrow"] = "Arial Narrow",
		["timesbd"] = "Times New Roman",
		["calibrib"] = "Calibri",
		["verdanab"] = "Verdana",
		["tahomabd"] = "Tahoma",
		["calibri"] = "Calibri",
		["cambria"] = "Cambria",
		["consola"] = "Consolas",
		["cour"] = "Courier New",
		["couri"] = "Courier New",
		["isocp"] = "ISOCPEUR",
		["isocpeur"] = "ISOCPEUR",
		["segoeui"] = "Segoe UI",
		["tahoma"] = "Tahoma",
		["times"] = "Times New Roman",
		["verdana"] = "Verdana",
		["swiss"] = "Swis721 BT",
		["swissl"] = "Swis721 Lt BT",
		["century"] = "Century Gothic",
		["gothic"] = "Century Gothic"
	};

	/// <summary>
	/// Devuelve la fuente TrueType del estilo de texto (p.ej. "arial.ttf" → "Arial").
	/// Para fuentes SHX (romans, simplex, txt…) devuelve null y se usa la fuente del tipo por defecto.
	/// </summary>
	private static string GetFontName(ACadSharp.Tables.TextStyle style)
	{
		string file = style?.Filename;
		if (string.IsNullOrWhiteSpace(file))
		{
			return null;
		}

		string ext = System.IO.Path.GetExtension(file);
		string name = System.IO.Path.GetFileNameWithoutExtension(file);
		if (string.IsNullOrEmpty(ext))
		{
			// Algunos DWG guardan directamente el nombre de la familia ("Arial").
			return TrueTypeFonts.TryGetValue(name, out string mapped) ? mapped : null;
		}

		if (!ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".otf", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		return TrueTypeFonts.TryGetValue(name, out string font) ? font : null;
	}

	internal static string CleanText(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return string.Empty;
		}

		return raw.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
	}

	/// <summary>Como <see cref="CleanText"/> pero conserva los saltos de línea (como "\r", el separador de párrafos de Revit).</summary>
	internal static string CleanMultiline(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return string.Empty;
		}

		IEnumerable<string> lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd());
		return string.Join("\r", lines).Trim();
	}

	private static void GetTextAnchors(TextEntity text, out TextAnchorH anchorH, out TextAnchorV anchorV, out bool useAlignmentPoint)
	{
		anchorH = TextAnchorH.Left;
		anchorV = TextAnchorV.Bottom;
		useAlignmentPoint = false;

		switch (text.HorizontalAlignment)
		{
			case TextHorizontalAlignment.Center:
				anchorH = TextAnchorH.Center;
				useAlignmentPoint = true;
				break;
			case TextHorizontalAlignment.Middle:
				anchorH = TextAnchorH.Center;
				anchorV = TextAnchorV.Middle;
				useAlignmentPoint = true;
				break;
			case TextHorizontalAlignment.Right:
				anchorH = TextAnchorH.Right;
				useAlignmentPoint = true;
				break;
		}

		switch (text.VerticalAlignment)
		{
			case TextVerticalAlignmentType.Middle:
				anchorV = TextAnchorV.Middle;
				useAlignmentPoint = true;
				break;
			case TextVerticalAlignmentType.Top:
				anchorV = TextAnchorV.Top;
				useAlignmentPoint = true;
				break;
			case TextVerticalAlignmentType.Bottom:
				useAlignmentPoint = true;
				break;
		}
	}

	private static void GetMTextAnchors(AttachmentPointType attachment, out TextAnchorH anchorH, out TextAnchorV anchorV)
	{
		switch (attachment)
		{
			case AttachmentPointType.TopCenter:
				anchorH = TextAnchorH.Center;
				anchorV = TextAnchorV.Top;
				break;
			case AttachmentPointType.TopRight:
				anchorH = TextAnchorH.Right;
				anchorV = TextAnchorV.Top;
				break;
			case AttachmentPointType.MiddleLeft:
				anchorH = TextAnchorH.Left;
				anchorV = TextAnchorV.Middle;
				break;
			case AttachmentPointType.MiddleCenter:
				anchorH = TextAnchorH.Center;
				anchorV = TextAnchorV.Middle;
				break;
			case AttachmentPointType.MiddleRight:
				anchorH = TextAnchorH.Right;
				anchorV = TextAnchorV.Middle;
				break;
			case AttachmentPointType.BottomLeft:
				anchorH = TextAnchorH.Left;
				anchorV = TextAnchorV.Bottom;
				break;
			case AttachmentPointType.BottomCenter:
				anchorH = TextAnchorH.Center;
				anchorV = TextAnchorV.Bottom;
				break;
			case AttachmentPointType.BottomRight:
				anchorH = TextAnchorH.Right;
				anchorV = TextAnchorV.Bottom;
				break;
			default:
				anchorH = TextAnchorH.Left;
				anchorV = TextAnchorV.Top;
				break;
		}
	}
}
