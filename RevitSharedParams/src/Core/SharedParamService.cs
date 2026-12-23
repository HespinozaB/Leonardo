using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;

namespace RevitSharedParams.Core;

/// <summary>Lee el archivo de parámetros compartidos y las vinculaciones del proyecto, y aplica los cambios.</summary>
internal sealed class SharedParamService
{
	public const string ProjectOnlyGroup = "(solo en el proyecto)";

	private readonly Document _doc;

	private readonly Application _app;

	public SharedParamService(Document doc)
	{
		_doc = doc;
		_app = doc.Application;
		Catalog = new Catalog(doc);
	}

	public Catalog Catalog { get; }

	public string DocumentTitle => _doc.Title;

	public string SharedParametersFile => _app.SharedParametersFilename ?? string.Empty;

	/// <summary>Último problema al abrir el archivo (vacío si se abrió bien).</summary>
	public string FileProblem { get; private set; } = string.Empty;

	/// <summary>Grupos que existen en el archivo de parámetros compartidos.</summary>
	public List<string> FileGroups { get; } = new();

	/// <summary>Cambia el archivo de parámetros compartidos de Revit (es el mismo ajuste que Gestionar → Parámetros compartidos).</summary>
	public void SetSharedParametersFile(string path, bool create)
	{
		if (create && !File.Exists(path))
		{
			// Un archivo vacío es válido: Revit escribe la cabecera al añadir el primer grupo.
			File.WriteAllText(path, string.Empty, Encoding.Unicode);
		}

		_app.SharedParametersFilename = path;
	}

	public List<ParamData> Load()
	{
		var rows = new List<ParamData>();
		Dictionary<Guid, ParamData> bound = ReadProjectBindings();

		FileGroups.Clear();
		DefinitionFile file = OpenFile();
		if (file != null)
		{
			foreach (DefinitionGroup group in file.Groups)
			{
				FileGroups.Add(group.Name);
				foreach (Definition definition in group.Definitions)
				{
					if (definition is not ExternalDefinition ext)
					{
						continue;
					}

					ParamData row;
					if (bound.TryGetValue(ext.GUID, out row))
					{
						bound.Remove(ext.GUID);
					}
					else
					{
						row = new ParamData
						{
							Active = false,
							PropertyGroup = Catalog.DefaultGroup?.Id,
							IsInstance = true
						};
					}

					row.FileDefinition = ext;
					row.Name = ext.Name;
					row.FileGroup = group.Name;
					row.Guid = ext.GUID;
					row.Spec = SafeDataType(ext);
					row.Description = ext.Description ?? string.Empty;
					row.Visible = ext.Visible;
					row.UserModifiable = ext.UserModifiable;
					rows.Add(row);
				}
			}
		}

		// Vinculados al proyecto que no están en el archivo actual.
		foreach (ParamData row in bound.Values)
		{
			row.FileGroup = ProjectOnlyGroup;
			rows.Add(row);
		}

		return rows
			.OrderBy(r => r.FileGroup == ProjectOnlyGroup ? 1 : 0)
			.ThenBy(r => r.FileGroup, StringComparer.CurrentCultureIgnoreCase)
			.ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
			.ToList();
	}

	private DefinitionFile OpenFile()
	{
		FileProblem = string.Empty;
		string path = SharedParametersFile;
		if (string.IsNullOrWhiteSpace(path))
		{
			FileProblem = "No hay archivo de parámetros compartidos configurado.";
			return null;
		}

		if (!File.Exists(path))
		{
			FileProblem = "No se encuentra el archivo: " + path;
			return null;
		}

		try
		{
			DefinitionFile file = _app.OpenSharedParameterFile();
			if (file == null)
			{
				FileProblem = "Revit no pudo leer el archivo (¿formato incorrecto?): " + path;
			}

			return file;
		}
		catch (Exception ex)
		{
			FileProblem = "Revit no pudo leer el archivo: " + ex.Message;
			return null;
		}
	}

	private Dictionary<Guid, ParamData> ReadProjectBindings()
	{
		var result = new Dictionary<Guid, ParamData>();
		DefinitionBindingMapIterator it = _doc.ParameterBindings.ForwardIterator();
		it.Reset();
		while (it.MoveNext())
		{
			if (it.Key is not InternalDefinition definition || it.Current is not ElementBinding binding)
			{
				continue;
			}

			if (_doc.GetElement(definition.Id) is not SharedParameterElement shared)
			{
				continue; // Parámetro de proyecto no compartido: no se gestiona aquí.
			}

			var row = new ParamData
			{
				Active = true,
				Name = definition.Name,
				Guid = shared.GuidValue,
				Spec = SafeDataType(definition),
				IsInstance = binding is InstanceBinding,
				PropertyGroup = definition.GetGroupTypeId(),
				VaryBetweenGroups = definition.VariesAcrossGroups,
				Visible = definition.Visible,
				ProjectDefinition = definition
			};
			foreach (Category c in binding.Categories)
			{
				row.Categories.Add(c.Id);
			}

			result[shared.GuidValue] = row;
		}

		return result;
	}

	/// <summary>
	/// Aplica las filas modificadas: crea en el archivo las definiciones nuevas y vincula, actualiza o desvincula en
	/// el proyecto, todo en una transacción (se deshace con Ctrl+Z; lo escrito en el archivo .txt queda).
	/// </summary>
	public ApplyReport Apply(IReadOnlyList<ParamData> rows)
	{
		var report = new ApplyReport();
		if (rows.Count == 0)
		{
			return report;
		}

		DefinitionFile file = null;
		if (rows.Any(r => !r.Exists))
		{
			file = OpenFile();
			if (file == null)
			{
				report.Errors.Add(FileProblem.Length > 0 ? FileProblem : "No se pudo abrir el archivo de parámetros compartidos.");
				return report;
			}
		}

		using var transaction = new Transaction(_doc, "EMASY: parámetros compartidos");
		transaction.Start();
		BindingMap map = _doc.ParameterBindings;
		foreach (ParamData row in rows)
		{
			try
			{
				Definition definition = (Definition)row.ProjectDefinition ?? row.FileDefinition;
				if (definition == null)
				{
					definition = CreateInFile(file, row);
					report.CreatedInFile++;
				}

				if (!row.Active)
				{
					if (row.WasBound && map.Remove(row.ProjectDefinition))
					{
						report.Unbound++;
					}

					continue;
				}

				CategorySet categories = _app.Create.NewCategorySet();
				foreach (ElementId id in row.Categories)
				{
					Category c = Catalog.FindCategory(id);
					if (c != null)
					{
						categories.Insert(c);
					}
				}

				ElementBinding binding = row.IsInstance
					? _app.Create.NewInstanceBinding(categories)
					: _app.Create.NewTypeBinding(categories);
				ForgeTypeId group = row.PropertyGroup ?? new ForgeTypeId(string.Empty);

				bool ok;
				if (row.WasBound)
				{
					ok = map.ReInsert(definition, binding, group);
					if (ok)
					{
						report.Updated++;
					}
				}
				else
				{
					ok = map.Insert(definition, binding, group) || map.ReInsert(definition, binding, group);
					if (ok)
					{
						report.Bound++;
					}
				}

				if (!ok)
				{
					report.Errors.Add($"{row.Name}: Revit no aceptó la vinculación.");
					continue;
				}

				if (row.IsInstance && row.Guid.HasValue)
				{
					InternalDefinition internalDefinition = SharedParameterElement.Lookup(_doc, row.Guid.Value)?.GetDefinition();
					if (internalDefinition != null && internalDefinition.VariesAcrossGroups != row.VaryBetweenGroups)
					{
						try
						{
							internalDefinition.SetAllowVaryBetweenGroups(_doc, row.VaryBetweenGroups);
						}
						catch (Exception ex)
						{
							report.Errors.Add($"{row.Name}: no se pudo cambiar \"Varía entre grupos\" ({ex.Message}).");
						}
					}
				}
			}
			catch (Exception ex)
			{
				report.Errors.Add($"{row.Name}: {ex.Message}");
			}
		}

		if (transaction.Commit() != TransactionStatus.Committed)
		{
			report.Errors.Add("Revit rechazó la transacción: no se aplicaron los cambios en el proyecto.");
		}

		return report;
	}

	private ExternalDefinition CreateInFile(DefinitionFile file, ParamData row)
	{
		if (file == null)
		{
			throw new InvalidOperationException("no hay archivo de parámetros compartidos.");
		}

		string groupName = string.IsNullOrWhiteSpace(row.FileGroup) || row.FileGroup == ProjectOnlyGroup ? "General" : row.FileGroup.Trim();
		DefinitionGroup group = file.Groups.get_Item(groupName) ?? file.Groups.Create(groupName);
		if (group.Definitions.get_Item(row.Name) != null)
		{
			throw new InvalidOperationException($"ya existe en el grupo \"{groupName}\" del archivo.");
		}

		var options = new ExternalDefinitionCreationOptions(row.Name, row.Spec)
		{
			Description = row.Description ?? string.Empty,
			Visible = row.Visible,
			UserModifiable = row.UserModifiable
		};
		if (row.Guid.HasValue)
		{
			options.GUID = row.Guid.Value;
		}

		var definition = (ExternalDefinition)group.Definitions.Create(options);
		row.FileDefinition = definition;
		row.Guid = definition.GUID;
		return definition;
	}

	private static ForgeTypeId SafeDataType(Definition definition)
	{
		try
		{
			return definition.GetDataType();
		}
		catch (Exception)
		{
			return SpecTypeId.String.Text;
		}
	}
}
