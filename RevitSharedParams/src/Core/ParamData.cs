using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevitSharedParams.Core;

/// <summary>Una fila de la tabla: un parámetro compartido y cómo debe quedar en el proyecto.</summary>
internal sealed class ParamData
{
	/// <summary>Vinculado al proyecto (Activo = el parámetro existe en el modelo para esas categorías).</summary>
	public bool Active;

	public string Name = string.Empty;

	/// <summary>Grupo dentro del archivo de parámetros compartidos.</summary>
	public string FileGroup = string.Empty;

	public ForgeTypeId Spec;

	public bool IsInstance = true;

	/// <summary>Grupo de propiedades (dónde aparece en la paleta de Propiedades).</summary>
	public ForgeTypeId PropertyGroup;

	public List<ElementId> Categories = new();

	public bool VaryBetweenGroups;

	public bool Visible = true;

	public bool UserModifiable = true;

	public string Description = string.Empty;

	public Guid? Guid;

	/// <summary>Definición en el archivo de parámetros compartidos (null si aún no existe).</summary>
	public ExternalDefinition FileDefinition;

	/// <summary>Definición vinculada en el proyecto (null si no está vinculado).</summary>
	public InternalDefinition ProjectDefinition;

	/// <summary>La definición ya existe (en el archivo o en el proyecto): nombre, tipo y GUID no se pueden cambiar.</summary>
	public bool Exists => FileDefinition != null || ProjectDefinition != null;

	public bool WasBound => ProjectDefinition != null;
}

/// <summary>Resultado de "Aplicar".</summary>
internal sealed class ApplyReport
{
	public int CreatedInFile;

	public int Bound;

	public int Updated;

	public int Unbound;

	public List<string> Errors = new();

	public override string ToString()
	{
		var parts = new List<string>();
		if (CreatedInFile > 0)
		{
			parts.Add($"{CreatedInFile} creado(s) en el archivo");
		}

		if (Bound > 0)
		{
			parts.Add($"{Bound} activado(s) en el proyecto");
		}

		if (Updated > 0)
		{
			parts.Add($"{Updated} actualizado(s)");
		}

		if (Unbound > 0)
		{
			parts.Add($"{Unbound} desactivado(s)");
		}

		string text = parts.Count == 0 ? "No había cambios que aplicar." : string.Join(" · ", parts) + ".";
		if (Errors.Count > 0)
		{
			text += $"\n\n{Errors.Count} error(es):\n• " + string.Join("\n• ", Errors);
		}

		return text;
	}
}
