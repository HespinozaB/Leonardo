using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace RevitAsBuilt.Commands;

/// <summary>Guarda y lee configuraciones As-Built (.xml). Las plantillas viven en %AppData%\EMASY\AsBuilt\Plantillas.</summary>
internal static class TemplateStore
{
	public const string Extension = ".asbuilt.xml";

	public const string Filter = "Configuración EMASY As-Built (*.asbuilt.xml)|*.asbuilt.xml|XML (*.xml)|*.xml";

	public static string Folder
	{
		get
		{
			string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EMASY", "AsBuilt", "Plantillas");
			Directory.CreateDirectory(folder);
			return folder;
		}
	}

	/// <summary>Plantillas guardadas: (nombre visible, ruta).</summary>
	public static List<KeyValuePair<string, string>> List()
	{
		try
		{
			return Directory.GetFiles(Folder, "*" + Extension)
				.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
				.Select(f => new KeyValuePair<string, string>(Path.GetFileName(f).Substring(0, Path.GetFileName(f).Length - Extension.Length), f))
				.ToList();
		}
		catch (Exception)
		{
			return new List<KeyValuePair<string, string>>();
		}
	}

	public static void Save(string path, AsBuiltTemplate template)
	{
		var serializer = new XmlSerializer(typeof(AsBuiltTemplate));
		using var stream = File.Create(path);
		serializer.Serialize(stream, template);
	}

	public static AsBuiltTemplate Load(string path)
	{
		var serializer = new XmlSerializer(typeof(AsBuiltTemplate));
		using var stream = File.OpenRead(path);
		return (AsBuiltTemplate)serializer.Deserialize(stream);
	}

	/// <summary>Texto que identifica la configuración (para saber si la vista previa quedó desactualizada).</summary>
	public static string Signature(AsBuiltTemplate template)
	{
		var serializer = new XmlSerializer(typeof(AsBuiltTemplate));
		using var writer = new StringWriter();
		serializer.Serialize(writer, template);
		return writer.ToString();
	}
}
