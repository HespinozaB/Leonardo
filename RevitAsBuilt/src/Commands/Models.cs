using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevitAsBuilt.Commands;

/// <summary>Dónde vive un parámetro del membrete.</summary>
public enum ParamScope
{
	Hoja,
	MembreteEjemplar,
	MembreteTipo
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

/// <summary>Lo que el asistente necesita saber del modelo (se lee una vez al abrir).</summary>
internal sealed class ModelInfo
{
	public string DocumentTitle;
	public List<SheetInfo> Sheets = new List<SheetInfo>();
	public ElementId ActiveSheetId = ElementId.InvalidElementId;
	public List<ParamInfo> Params = new List<ParamInfo>();
}

/// <summary>Revisión nueva que se agrega a las hojas.</summary>
public sealed class NewRevision
{
	public string Number;
	public string Date;
	public string Description;
}

/// <summary>Parámetro elegido que pasa a tener un valor nuevo.</summary>
public sealed class ParamEdit
{
	public string Name;
	public ParamScope Scope;
	public string Value;
}

/// <summary>Todo lo que el usuario eligió en el asistente.</summary>
internal sealed class AsBuiltSettings
{
	public List<ElementId> SheetIds = new List<ElementId>();

	// Membrete
	/// <summary>null: no se crea revisión.</summary>
	public NewRevision Revision;
	public List<ParamEdit> Edits = new List<ParamEdit>();

	// Ocultar
	/// <summary>Deja en la tabla de revisiones de cada hoja solo la revisión nueva (o la actual si no se crea una).</summary>
	public bool HidePreviousRevisions = true;
	public bool HideClouds = true;
	public bool HideCloudTags = true;
	public bool HideTables;
	public string TableCriterion = string.Empty;
}

/// <summary>Tabla colocada en la hoja (incluida la tabla de revisiones del membrete).</summary>
internal sealed class SheetTable
{
	public string Name;
	public bool IsTitleBlockRevision;
	/// <summary>"" = tabla de planificación; "leyenda" o "vista de dibujo" para vistas colocadas que hacen de tabla.</summary>
	public string Kind = string.Empty;
	/// <summary>En cuántas de las hojas marcadas está.</summary>
	public int Sheets = 1;

	public override string ToString() => Name + (IsTitleBlockRevision ? "  (del membrete)" : Kind.Length > 0 ? $"  ({Kind})" : string.Empty);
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

	public bool HidePreviousRevisions = true;
	public bool HideClouds = true;
	public bool HideCloudTags = true;
	public bool HideTables;
	public string TableCriterion = string.Empty;
}
