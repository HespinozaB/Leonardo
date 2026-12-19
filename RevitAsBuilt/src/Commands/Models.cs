using System.Collections.Generic;
using System.Drawing;
using Autodesk.Revit.DB;
using Color = System.Drawing.Color;

namespace RevitAsBuilt.Commands;

/// <summary>Dónde vive un parámetro del membrete.</summary>
internal enum ParamScope
{
	Hoja,
	MembreteEjemplar,
	MembreteTipo
}

/// <summary>Esquina del membrete (cajetín) desde la que se mide la posición del texto AS-BUILT.</summary>
internal enum TextAnchor
{
	Libre,
	SuperiorDerecha,
	SuperiorIzquierda,
	InferiorDerecha,
	InferiorIzquierda,
	Centro
}

/// <summary>Qué hacer con las revisiones de Revit (las que llenan la tabla Rev N° / Fecha / Descripción).</summary>
internal enum RevisionMode
{
	ModificarCoincidente,
	AgregarNueva,
	NoTocar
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
	public readonly HashSet<string> Values = new HashSet<string>();

	public string ScopeText => Scope switch
	{
		ParamScope.Hoja => "Hoja",
		ParamScope.MembreteEjemplar => "Membrete (ejemplar)",
		_ => "Membrete (tipo)"
	};

	public string DisplayValue => Values.Count == 0 ? string.Empty : Values.Count == 1 ? First() : "<varios>";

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

/// <summary>Lo que el formulario necesita saber del modelo (se lee una vez al abrir).</summary>
internal sealed class ModelInfo
{
	public string DocumentTitle;
	public List<SheetInfo> Sheets = new List<SheetInfo>();
	public ElementId ActiveSheetId = ElementId.InvalidElementId;
	public List<ParamInfo> Params = new List<ParamInfo>();
	public List<ParamInfo> YesNoParams = new List<ParamInfo>();
	public List<NamedId> TitleBlockSubcategories = new List<NamedId>();
	public List<NamedId> Arrowheads = new List<NamedId>();

	/// <summary>Valores que ya existen en el modelo, para elegir el "valor actual" de cada campo.</summary>
	public SortedSet<string> RevNumbers = new SortedSet<string>(System.StringComparer.CurrentCultureIgnoreCase);
	public SortedSet<string> RevDates = new SortedSet<string>(System.StringComparer.CurrentCultureIgnoreCase);
	public SortedSet<string> RevDescriptions = new SortedSet<string>(System.StringComparer.CurrentCultureIgnoreCase);

	/// <summary>Valores del tipo de texto AS-BUILT si ya existe en el modelo (si no, los de la imagen de referencia).</summary>
	public TextStyleSettings ExistingStyle;
}

/// <summary>Propiedades del tipo de texto (las de "Propiedades de tipo" de Revit). Medidas en mm de papel.</summary>
internal sealed class TextStyleSettings
{
	public string TypeName = "AS-BUILT";
	public Color Color = Color.FromArgb(255, 0, 0);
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
}

internal sealed class Replacement
{
	public string Field;
	public string OldValue;
	public string NewValue;
}

internal sealed class ParamEdit
{
	public string Name;
	public ParamScope Scope;
	public string Value;
}

internal sealed class YesNoEdit
{
	public string Name;
	public ParamScope Scope;
	public bool Value;
}

/// <summary>Todo lo que el usuario eligió en el formulario.</summary>
internal sealed class AsBuiltSettings
{
	public List<ElementId> SheetIds = new List<ElementId>();

	// Membrete
	public Replacement RevNumber;
	public Replacement RevDate;
	public Replacement RevDescription;
	public bool ReplaceInParameters = true;
	public RevisionMode RevisionMode = RevisionMode.ModificarCoincidente;
	public bool RevisionIssued;
	public List<ParamEdit> Edits = new List<ParamEdit>();

	// Texto AS-BUILT
	public bool PlaceText = true;
	public string Text = "AS-BUILT";
	public TextStyleSettings Style = new TextStyleSettings();
	public TextAnchor Anchor = TextAnchor.Libre;

	/// <summary>Libre: esquina superior izquierda del texto medida desde la esquina inferior izquierda del membrete.
	/// Esquinas: margen hacia dentro.</summary>
	public double XMm = 15;
	public double YMm = 15;
	public bool ReplaceExistingText = true;

	// Ocultar
	public List<YesNoEdit> YesNo = new List<YesNoEdit>();
	public List<ElementId> HideSubcategories = new List<ElementId>();
	public bool HideCloudsByRevision = true;
	public bool HideCloudsInViews = true;
	public bool RemoveOtherRevisions;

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

/// <summary>Resultado de la vista previa (calca): imagen de la hoja y cómo pasar de coordenadas de hoja a píxeles.</summary>
internal sealed class PreviewResult
{
	public Bitmap Image;

	/// <summary>true: la imagen ya tiene los cambios aplicados (se aplicaron y se deshicieron). false: hoja actual + dibujo aproximado.</summary>
	public bool Real;

	public string Message;

	/// <summary>Extensión de la hoja en pies (coordenadas de papel) que cubre la imagen.</summary>
	public double MinX, MinY, MaxX, MaxY;

	/// <summary>Esquina inferior izquierda del membrete (pies): origen de la posición libre.</summary>
	public double TbMinX, TbMinY;

	/// <summary>Punto de inserción del texto (pies) y alineación usada.</summary>
	public double AnchorX, AnchorY;
	public TextAnchor Anchor;

	/// <summary>Caja del texto AS-BUILT creado (pies), si la vista previa es real.</summary>
	public bool HasTextBox;
	public double TextMinX, TextMinY, TextMaxX, TextMaxY;
}
