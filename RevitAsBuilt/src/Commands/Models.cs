using System.Collections.Generic;
using System.Drawing;
using Autodesk.Revit.DB;
using Color = System.Drawing.Color;

namespace RevitAsBuilt.Commands;

/// <summary>Dónde vive un parámetro del membrete.</summary>
public enum ParamScope
{
	Hoja,
	MembreteEjemplar,
	MembreteTipo
}

/// <summary>Esquina del membrete desde la que se mide la posición del texto (Libre = posición arrastrada).</summary>
internal enum TextAnchor
{
	Libre,
	SuperiorDerecha
}

internal sealed class SheetInfo
{
	public ElementId Id;
	public string Number;
	public string Name;
	public string TitleBlock;
	public string RevNumber;
	public string RevDate;
	public string RevDescription;

	public override string ToString() => Number + " - " + Name;
}

internal sealed class ParamInfo
{
	public string Name;
	public ParamScope Scope;
	public bool IsYesNo;
	public bool IsText;
	public readonly HashSet<string> Values = new HashSet<string>();

	public string ScopeText => Scope switch
	{
		ParamScope.Hoja => "Hoja",
		ParamScope.MembreteEjemplar => "Membrete",
		_ => "Membrete (tipo)"
	};

	public string DisplayValue => Values.Count == 0 ? string.Empty : Values.Count == 1 ? First() : "<varios>";

	public string Key => Scope + "|" + Name;

	private string First()
	{
		foreach (string v in Values)
		{
			return v;
		}

		return string.Empty;
	}
}

internal sealed class NamedId
{
	public ElementId Id;
	public string Name;

	public override string ToString() => Name;
}

/// <summary>Lo que el asistente necesita saber del modelo (se lee una vez al abrir).</summary>
internal sealed class ModelInfo
{
	public string DocumentTitle;
	public List<SheetInfo> Sheets = new List<SheetInfo>();
	public ElementId ActiveSheetId = ElementId.InvalidElementId;
	public List<ParamInfo> Params = new List<ParamInfo>();
	public List<ParamInfo> YesNoParams = new List<ParamInfo>();
	public List<NamedId> Arrowheads = new List<NamedId>();

	/// <summary>Valores que ya existen en el modelo, para elegir el "valor actual" de cada campo de revisión.</summary>
	public SortedSet<string> RevNumbers = new SortedSet<string>(System.StringComparer.CurrentCultureIgnoreCase);
	public SortedSet<string> RevDates = new SortedSet<string>(System.StringComparer.CurrentCultureIgnoreCase);
	public SortedSet<string> RevDescriptions = new SortedSet<string>(System.StringComparer.CurrentCultureIgnoreCase);

	/// <summary>Valores del tipo de texto AS-BUILT si ya existe en el modelo (si no, los de la imagen de referencia).</summary>
	public TextStyleSettings ExistingStyle;
}

/// <summary>Propiedades del tipo de texto (las de "Propiedades de tipo" de Revit). Medidas en mm de papel.</summary>
public sealed class TextStyleSettings
{
	public string TypeName = "AS-BUILT";
	public int ColorR = 255;
	public int ColorG;
	public int ColorB;
	public int LineWeight = 2;
	public bool Transparent = true;
	public bool ShowBorder = true;
	public double LeaderOffsetMm = 0.05;
	public string ArrowheadName = "eBIM - Flecha Llena 30 Grados";
	public string Font = "@Arial Unicode MS";
	public double SizeMm = 3.5;
	public double TabMm = 6.0;
	public bool Bold = true;
	public bool Italic;
	public bool Underline;
	public double WidthFactor = 0.9;

	internal Color Color
	{
		get => Color.FromArgb(ColorR, ColorG, ColorB);
		set
		{
			ColorR = value.R;
			ColorG = value.G;
			ColorB = value.B;
		}
	}
}

/// <summary>Cambio por valor (Rev N°, Fecha, Descripción): donde diga OldValue pasa a decir NewValue.</summary>
public sealed class Replacement
{
	public string Field;
	public string OldValue;
	public string NewValue;
}

/// <summary>Parámetro elegido (o seleccionado en el plano) que pasa a tener un valor nuevo.</summary>
public sealed class ParamEdit
{
	public string Name;
	public ParamScope Scope;
	public string Value;
}

public sealed class YesNoEdit
{
	public string Name;
	public ParamScope Scope;
	public bool Value;
}

/// <summary>Todo lo que el usuario eligió en el asistente.</summary>
internal sealed class AsBuiltSettings
{
	public List<ElementId> SheetIds = new List<ElementId>();

	// Membrete
	public Replacement RevNumber;
	public Replacement RevDate;
	public Replacement RevDescription;
	public List<ParamEdit> Edits = new List<ParamEdit>();

	// Etiqueta AS-BUILT
	public bool PlaceText = true;
	public string Text = "AS-BUILT";
	public TextStyleSettings Style = new TextStyleSettings();
	public TextAnchor Anchor = TextAnchor.Libre;

	/// <summary>Libre: esquina superior izquierda del texto medida desde la esquina inferior izquierda del membrete.</summary>
	public double XMm;
	public double YMm;
	public bool ReplaceExistingText = true;

	// Ocultar
	public bool HideClouds = true;
	public bool HideCloudTags = true;
	public bool HideTables;
	public string TableCriterion = string.Empty;
	public List<YesNoEdit> YesNo = new List<YesNoEdit>();

	public IEnumerable<Replacement> Replacements()
	{
		foreach (Replacement r in new[] { RevNumber, RevDate, RevDescription })
		{
			if (r != null && !string.IsNullOrWhiteSpace(r.OldValue))
			{
				yield return r;
			}
		}
	}

	public AsBuiltSettings ForSheet(ElementId sheetId)
	{
		var copy = (AsBuiltSettings)MemberwiseClone();
		copy.SheetIds = new List<ElementId> { sheetId };
		return copy;
	}
}

/// <summary>Tabla colocada en la hoja (incluida la tabla de revisiones del membrete).</summary>
internal sealed class SheetTable
{
	public string Name;
	public bool IsTitleBlockRevision;
	public double MinX, MinY, MaxX, MaxY;
}

/// <summary>Zona de la hoja donde se ve el valor de un parámetro (detectada comparando imágenes).</summary>
internal sealed class ParamLocation
{
	public ParamInfo Param;
	public double MinX, MinY, MaxX, MaxY;
}

/// <summary>Resultado de la vista previa (calca): imagen de la hoja y cómo pasar de coordenadas de hoja a píxeles.</summary>
internal sealed class PreviewResult
{
	public Bitmap Image;

	/// <summary>true: la imagen ya tiene los cambios aplicados (se aplicaron y se deshicieron).</summary>
	public bool Real;

	public string Message;

	/// <summary>Extensión de la hoja en pies (coordenadas de papel) que cubre la imagen.</summary>
	public double MinX, MinY, MaxX, MaxY;

	/// <summary>Esquina inferior izquierda del membrete (pies): origen de la posición libre.</summary>
	public double TbMinX, TbMinY;

	/// <summary>Punto de inserción del texto (pies).</summary>
	public double AnchorX, AnchorY;

	/// <summary>Caja del texto AS-BUILT creado (pies), si la vista previa es real.</summary>
	public bool HasTextBox;
	public double TextMinX, TextMinY, TextMaxX, TextMaxY;

	public List<SheetTable> Tables = new List<SheetTable>();
}

/// <summary>Configuración guardable (importar / exportar / plantilla). Solo valores, nada propio de un modelo.</summary>
public sealed class AsBuiltTemplate
{
	public string NewRevNumber = "AB";
	public string NewRevDate = "09/02/2027";
	public string NewRevDescription = "As Built";
	public bool UseRevNumber = true;
	public bool UseRevDate = true;
	public bool UseRevDescription = true;
	public List<ParamEdit> Edits = new List<ParamEdit>();

	public bool PlaceText = true;
	public string Text = "AS-BUILT";
	public TextStyleSettings Style = new TextStyleSettings();
	public bool HasPosition;
	public double XMm;
	public double YMm;
	public bool ReplaceExistingText = true;

	public bool HideClouds = true;
	public bool HideCloudTags = true;
	public bool HideTables;
	public string TableCriterion = string.Empty;
}
