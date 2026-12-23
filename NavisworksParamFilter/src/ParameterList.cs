using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace EmasyNavisParams;

/// <summary>Un parámetro de la lista: nombre, pestaña opcional de Navisworks y grupo (para ordenar la lista).</summary>
internal sealed class ParamEntry
{
	public string Name;

	/// <summary>Pestaña de Navisworks donde buscarlo (p. ej. "Elemento"). Null: en cualquier pestaña.</summary>
	public string Category;

	public string Group;

	public string Key => (Category ?? "*") + "|" + Name;

	public string Label => Category == null ? Name : $"{Name}  [{Category}]";
}

/// <summary>
/// Lee la lista de parámetros desde:
/// <list type="bullet">
/// <item>un archivo de parámetros compartidos de Revit (.txt con líneas *PARAM / PARAM);</item>
/// <item>una tabla CSV/TXT (separada por ; , o tabulador), con o sin cabecera: Parametro; Pestaña; Grupo;</item>
/// <item>un TXT con un nombre por línea.</item>
/// </list>
/// </summary>
internal static class ParameterList
{
	private static readonly string[] NameHeaders = { "parametro", "parámetro", "parameter", "nombre", "name", "propiedad", "property" };

	private static readonly string[] CategoryHeaders = { "pestaña", "pestana", "categoria", "categoría", "category", "tab" };

	private static readonly string[] GroupHeaders = { "grupo", "group" };

	public static List<ParamEntry> Load(string path, out string kind)
	{
		string[] lines = ReadText(path).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		bool shared = lines.Any(l => l.StartsWith("*PARAM", StringComparison.Ordinal) || l.StartsWith("PARAM\t", StringComparison.Ordinal));
		List<ParamEntry> entries;
		if (shared)
		{
			kind = "parámetros compartidos de Revit";
			entries = LoadShared(lines);
		}
		else
		{
			kind = "tabla";
			entries = LoadTable(lines);
		}

		// Sin duplicados (mismo nombre y pestaña), manteniendo el orden del archivo.
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		return entries.Where(e => !string.IsNullOrWhiteSpace(e.Name) && seen.Add(e.Key)).ToList();
	}

	private static List<ParamEntry> LoadShared(string[] lines)
	{
		var groups = new Dictionary<string, string>();
		var result = new List<ParamEntry>();
		foreach (string line in lines)
		{
			string[] c = line.Split('\t');
			if (c[0] == "GROUP" && c.Length >= 3)
			{
				groups[c[1].Trim()] = c[2].Trim();
			}
		}

		foreach (string line in lines)
		{
			string[] c = line.Split('\t');
			// PARAM  GUID  NAME  DATATYPE  DATACATEGORY  GROUP  VISIBLE  DESCRIPTION ...
			if (c[0] == "PARAM" && c.Length >= 3)
			{
				string group = c.Length > 5 && groups.TryGetValue(c[5].Trim(), out string g) ? g : null;
				result.Add(new ParamEntry { Name = c[2].Trim(), Group = group });
			}
		}

		return result;
	}

	private static List<ParamEntry> LoadTable(string[] lines)
	{
		List<string> rows = lines.Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("#", StringComparison.Ordinal)).ToList();
		if (rows.Count == 0)
		{
			return new List<ParamEntry>();
		}

		char separator = new[] { '\t', ';', ',' }.OrderByDescending(s => rows[0].Count(ch => ch == s)).First();
		if (rows[0].IndexOf(separator) < 0)
		{
			separator = '\0';
		}

		string[] Cells(string row) => (separator == '\0' ? new[] { row } : SplitCsv(row, separator)).Select(Clean).ToArray();

		string[] first = Cells(rows[0]);
		int nameCol = Find(first, NameHeaders);
		int catCol = Find(first, CategoryHeaders);
		int groupCol = Find(first, GroupHeaders);
		bool hasHeader = nameCol >= 0 || catCol >= 0 || groupCol >= 0;
		if (!hasHeader)
		{
			nameCol = 0;
			catCol = first.Length > 1 ? 1 : -1;
			groupCol = first.Length > 2 ? 2 : -1;
		}
		else if (nameCol < 0)
		{
			nameCol = 0;
		}

		var result = new List<ParamEntry>();
		foreach (string row in rows.Skip(hasHeader ? 1 : 0))
		{
			string[] c = Cells(row);
			string At(int i) => i >= 0 && i < c.Length && c[i].Length > 0 ? c[i] : null;
			result.Add(new ParamEntry { Name = At(nameCol), Category = At(catCol), Group = At(groupCol) });
		}

		return result;
	}

	private static int Find(string[] header, string[] names) =>
		Array.FindIndex(header, h => names.Contains(h.Trim().ToLowerInvariant()));

	private static string Clean(string s) => s.Trim().Trim('"').Trim();

	private static string[] SplitCsv(string row, char separator)
	{
		var cells = new List<string>();
		var current = new StringBuilder();
		bool quoted = false;
		for (int i = 0; i < row.Length; i++)
		{
			char ch = row[i];
			if (ch == '"')
			{
				if (quoted && i + 1 < row.Length && row[i + 1] == '"')
				{
					current.Append('"');
					i++;
				}
				else
				{
					quoted = !quoted;
				}
			}
			else if (ch == separator && !quoted)
			{
				cells.Add(current.ToString());
				current.Clear();
			}
			else
			{
				current.Append(ch);
			}
		}

		cells.Add(current.ToString());
		return cells.ToArray();
	}

	/// <summary>Los archivos de parámetros compartidos suelen ser UTF-16; las tablas de Excel, UTF-8 o ANSI.</summary>
	private static string ReadText(string path)
	{
		byte[] bytes = File.ReadAllBytes(path);
		if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
		{
			return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
		}

		if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
		{
			return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
		}

		if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
		{
			return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
		}

		if (bytes.Length >= 2 && bytes.Take(200).Where((b, i) => i % 2 == 1).Count(b => b == 0) > 20)
		{
			return Encoding.Unicode.GetString(bytes);
		}

		try
		{
			return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
		}
		catch (DecoderFallbackException)
		{
			return Encoding.GetEncoding(1252).GetString(bytes);
		}
	}
}

/// <summary>Configuración guardada en %AppData%\EMASY\NavisworksParametros (la lista se copia allí).</summary>
internal sealed class Settings
{
	public string SourceName;

	public List<string> Hidden = new List<string>();

	public bool HideEmpty;

	public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EMASY", "NavisworksParametros");

	public static string ListCopy => Path.Combine(Folder, "lista-actual.txt");

	private static string File_ => Path.Combine(Folder, "config.json");

	public static Settings Load()
	{
		try
		{
			if (File.Exists(File_))
			{
				var d = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(File_, Encoding.UTF8));
				if (d != null)
				{
					d.Hidden ??= new List<string>();
					return d;
				}
			}
		}
		catch (Exception)
		{
		}

		return new Settings();
	}

	public void Save()
	{
		try
		{
			Directory.CreateDirectory(Folder);
			File.WriteAllText(File_, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
		}
		catch (Exception)
		{
		}
	}

	public static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
