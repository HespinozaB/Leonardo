using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace RevitSharedParams.Core;

/// <summary>Lee y escribe tablas simples en .xlsx (primera hoja) y .csv, sin dependencias externas.</summary>
internal static class TableIO
{
	public static List<string[]> Read(string path)
	{
		string ext = Path.GetExtension(path).ToLowerInvariant();
		return ext == ".xlsx" || ext == ".xlsm" ? ReadXlsx(path) : ReadCsv(path);
	}

	public static void Write(string path, IReadOnlyList<string[]> rows)
	{
		if (Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
		{
			WriteXlsx(path, rows);
		}
		else
		{
			WriteCsv(path, rows);
		}
	}

	// ---------------- CSV ----------------

	public static List<string[]> ReadCsv(string path)
	{
		string text = File.ReadAllText(path, Encoding.UTF8);
		return ParseDelimited(text, DetectDelimiter(text));
	}

	public static char DetectDelimiter(string text)
	{
		string first = text.Split('\n').FirstOrDefault() ?? string.Empty;
		int tabs = first.Count(c => c == '\t');
		int semis = first.Count(c => c == ';');
		int commas = first.Count(c => c == ',');
		if (tabs >= semis && tabs >= commas && tabs > 0)
		{
			return '\t';
		}

		return semis >= commas ? ';' : ',';
	}

	/// <summary>Separa texto delimitado respetando comillas (como lo copia/guarda Excel).</summary>
	public static List<string[]> ParseDelimited(string text, char delimiter)
	{
		var rows = new List<string[]>();
		var row = new List<string>();
		var cell = new StringBuilder();
		bool quoted = false;
		for (int i = 0; i < text.Length; i++)
		{
			char ch = text[i];
			if (quoted)
			{
				if (ch == '"')
				{
					if (i + 1 < text.Length && text[i + 1] == '"')
					{
						cell.Append('"');
						i++;
					}
					else
					{
						quoted = false;
					}
				}
				else
				{
					cell.Append(ch);
				}
			}
			else if (ch == '"' && cell.Length == 0)
			{
				quoted = true;
			}
			else if (ch == delimiter)
			{
				row.Add(cell.ToString());
				cell.Clear();
			}
			else if (ch == '\r' || ch == '\n')
			{
				if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
				{
					i++;
				}

				row.Add(cell.ToString());
				cell.Clear();
				rows.Add(row.ToArray());
				row.Clear();
			}
			else
			{
				cell.Append(ch);
			}
		}

		if (cell.Length > 0 || row.Count > 0)
		{
			row.Add(cell.ToString());
			rows.Add(row.ToArray());
		}

		// Quita filas totalmente vacías al final.
		while (rows.Count > 0 && rows[^1].All(string.IsNullOrWhiteSpace))
		{
			rows.RemoveAt(rows.Count - 1);
		}

		return rows;
	}

	private static void WriteCsv(string path, IReadOnlyList<string[]> rows)
	{
		var sb = new StringBuilder();
		foreach (string[] row in rows)
		{
			sb.AppendLine(string.Join(";", row.Select(Quote)));
		}

		File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
	}

	private static string Quote(string value)
	{
		value ??= string.Empty;
		return value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
	}

	// ---------------- XLSX ----------------

	private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

	private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

	private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

	public static List<string[]> ReadXlsx(string path)
	{
		// FileShare.ReadWrite: se puede leer aunque el libro esté abierto en Excel.
		using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

		var shared = new List<string>();
		ZipArchiveEntry sst = zip.GetEntry("xl/sharedStrings.xml");
		if (sst != null)
		{
			XDocument x = Load(sst);
			shared.AddRange(x.Root.Elements(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))));
		}

		string sheetPath = "xl/worksheets/sheet1.xml";
		ZipArchiveEntry workbook = zip.GetEntry("xl/workbook.xml");
		ZipArchiveEntry rels = zip.GetEntry("xl/_rels/workbook.xml.rels");
		if (workbook != null && rels != null)
		{
			string rid = Load(workbook).Descendants(S + "sheet").FirstOrDefault()?.Attribute(R + "id")?.Value;
			string target = Load(rels).Root.Elements(Pr + "Relationship").FirstOrDefault(e => (string)e.Attribute("Id") == rid)?.Attribute("Target")?.Value;
			if (!string.IsNullOrEmpty(target))
			{
				sheetPath = target.StartsWith("/") ? target.TrimStart('/') : "xl/" + target;
			}
		}

		ZipArchiveEntry sheet = zip.GetEntry(sheetPath) ?? throw new InvalidDataException("El libro no tiene hojas.");
		var rows = new List<string[]>();
		foreach (XElement r in Load(sheet).Descendants(S + "row"))
		{
			var cells = new SortedDictionary<int, string>();
			int next = 0;
			foreach (XElement c in r.Elements(S + "c"))
			{
				int col = ColumnIndex((string)c.Attribute("r"), next);
				next = col + 1;
				string type = (string)c.Attribute("t");
				string value = c.Element(S + "v")?.Value ?? string.Empty;
				if (type == "s" && int.TryParse(value, out int si) && si >= 0 && si < shared.Count)
				{
					value = shared[si];
				}
				else if (type == "inlineStr")
				{
					value = string.Concat(c.Descendants(S + "t").Select(t => t.Value));
				}
				else if (type == "b")
				{
					value = value == "1" ? "Sí" : "No";
				}

				cells[col] = value;
			}

			int rowIndex = int.TryParse((string)r.Attribute("r"), out int ri) ? ri - 1 : rows.Count;
			while (rows.Count < rowIndex)
			{
				rows.Add(Array.Empty<string>());
			}

			var array = new string[cells.Count == 0 ? 0 : cells.Keys.Max() + 1];
			foreach (KeyValuePair<int, string> kv in cells)
			{
				array[kv.Key] = kv.Value;
			}

			rows.Add(array.Select(v => v ?? string.Empty).ToArray());
		}

		while (rows.Count > 0 && rows[^1].All(string.IsNullOrWhiteSpace))
		{
			rows.RemoveAt(rows.Count - 1);
		}

		return rows;
	}

	private static int ColumnIndex(string reference, int fallback)
	{
		if (string.IsNullOrEmpty(reference))
		{
			return fallback;
		}

		int index = 0;
		foreach (char ch in reference)
		{
			if (!char.IsLetter(ch))
			{
				break;
			}

			index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
		}

		return index - 1;
	}

	private static string ColumnName(int index)
	{
		string name = string.Empty;
		index++;
		while (index > 0)
		{
			int m = (index - 1) % 26;
			name = (char)('A' + m) + name;
			index = (index - 1) / 26;
		}

		return name;
	}

	private static XDocument Load(ZipArchiveEntry entry)
	{
		using Stream s = entry.Open();
		return XDocument.Load(s);
	}

	private static void WriteXlsx(string path, IReadOnlyList<string[]> rows)
	{
		int columns = rows.Count == 0 ? 1 : rows.Max(r => r.Length);
		var sheet = new StringBuilder();
		sheet.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
		sheet.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
		sheet.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
		sheet.Append("<cols>");
		for (int c = 0; c < columns; c++)
		{
			int width = Math.Clamp(rows.Max(r => c < r.Length ? (r[c] ?? string.Empty).Length : 0) + 3, 8, 60);
			sheet.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{width}\" customWidth=\"1\"/>");
		}

		sheet.Append("</cols><sheetData>");
		for (int r = 0; r < rows.Count; r++)
		{
			sheet.Append($"<row r=\"{r + 1}\">");
			for (int c = 0; c < rows[r].Length; c++)
			{
				string style = r == 0 ? " s=\"1\"" : string.Empty;
				sheet.Append($"<c r=\"{ColumnName(c)}{r + 1}\" t=\"inlineStr\"{style}><is><t xml:space=\"preserve\">{SecurityElement.Escape(rows[r][c] ?? string.Empty)}</t></is></c>");
			}

			sheet.Append("</row>");
		}

		sheet.Append("</sheetData>");
		if (rows.Count > 0)
		{
			sheet.Append($"<autoFilter ref=\"A1:{ColumnName(columns - 1)}{rows.Count}\"/>");
		}

		sheet.Append("</worksheet>");

		var parts = new Dictionary<string, string>
		{
			["[Content_Types].xml"] =
				"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
				"<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
				"<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
				"<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
				"<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
				"<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>",
			["_rels/.rels"] =
				"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
				"<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>",
			["xl/workbook.xml"] =
				"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
				"<sheets><sheet name=\"Parametros\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
			["xl/_rels/workbook.xml.rels"] =
				"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
				"<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
				"<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>",
			["xl/styles.xml"] =
				"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
				"<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><color rgb=\"FFFFFFFF\"/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
				"<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
				"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F5EA0\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
				"<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
				"<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
				"<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
				"<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/></cellXfs>" +
				"<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>",
			["xl/worksheets/sheet1.xml"] = sheet.ToString()
		};

		if (File.Exists(path))
		{
			File.Delete(path);
		}

		using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
		foreach (KeyValuePair<string, string> part in parts)
		{
			ZipArchiveEntry entry = zip.CreateEntry(part.Key, CompressionLevel.Optimal);
			using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
			writer.Write(part.Value);
		}
	}
}
