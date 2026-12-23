using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace NavisworksMcp;

/// <summary>JSON sin dependencias externas (JavaScriptSerializer de .NET Framework).</summary>
internal static class Json
{
	private static JavaScriptSerializer Create() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

	public static object Parse(string text) => Create().DeserializeObject(text);

	public static string Write(object value) => Create().Serialize(value);
}

/// <summary>Objeto JSON con orden de claves estable (Dictionary conserva el orden de inserción).</summary>
internal sealed class JObj : Dictionary<string, object>
{
	public JObj() : base(StringComparer.Ordinal)
	{
	}

	public JObj Set(string key, object value)
	{
		this[key] = value;
		return this;
	}
}

/// <summary>Acceso tipado a los argumentos de una herramienta.</summary>
internal sealed class Args
{
	private readonly IDictionary<string, object> _values;

	public Args(IDictionary<string, object> values)
	{
		_values = values ?? new Dictionary<string, object>();
	}

	public bool Has(string name) => _values.TryGetValue(name, out object v) && v != null;

	public object Raw(string name) => _values.TryGetValue(name, out object v) ? v : null;

	public string Str(string name, string fallback = null)
	{
		object v = Raw(name);
		if (v == null)
		{
			return fallback;
		}

		string s = Convert.ToString(v, CultureInfo.InvariantCulture);
		return string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
	}

	public string Required(string name)
	{
		string s = Str(name);
		if (s == null)
		{
			throw new ToolException($"Falta el argumento obligatorio '{name}'.");
		}

		return s;
	}

	public int Int(string name, int fallback, int min = int.MinValue, int max = int.MaxValue)
	{
		object v = Raw(name);
		if (v == null)
		{
			return fallback;
		}

		try
		{
			int n = Convert.ToInt32(v, CultureInfo.InvariantCulture);
			return Math.Max(min, Math.Min(max, n));
		}
		catch (Exception)
		{
			throw new ToolException($"El argumento '{name}' debe ser un número entero.");
		}
	}

	public double? Double(string name)
	{
		object v = Raw(name);
		if (v == null)
		{
			return null;
		}

		try
		{
			return Convert.ToDouble(v, CultureInfo.InvariantCulture);
		}
		catch (Exception)
		{
			throw new ToolException($"El argumento '{name}' debe ser un número.");
		}
	}

	public bool Bool(string name, bool fallback)
	{
		object v = Raw(name);
		if (v == null)
		{
			return fallback;
		}

		if (v is bool b)
		{
			return b;
		}

		string s = Convert.ToString(v, CultureInfo.InvariantCulture).Trim().ToLowerInvariant();
		return s == "true" || s == "1" || s == "yes" || s == "si" || s == "sí";
	}

	public List<string> StrList(string name)
	{
		object v = Raw(name);
		if (v == null)
		{
			return new List<string>();
		}

		if (v is string single)
		{
			return new List<string> { single };
		}

		if (v is IEnumerable items)
		{
			return items.Cast<object>().Where(o => o != null).Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)).ToList();
		}

		return new List<string> { Convert.ToString(v, CultureInfo.InvariantCulture) };
	}

	public List<Args> ObjList(string name)
	{
		object v = Raw(name);
		if (v is IDictionary<string, object> one)
		{
			return new List<Args> { new Args(one) };
		}

		if (v is IEnumerable items && !(v is string))
		{
			return items.OfType<IDictionary<string, object>>().Select(d => new Args(d)).ToList();
		}

		return new List<Args>();
	}

	public Args Obj(string name) => Raw(name) is IDictionary<string, object> d ? new Args(d) : null;
}

/// <summary>Error de uso de una herramienta: se devuelve al cliente como resultado con isError.</summary>
internal sealed class ToolException : Exception
{
	public ToolException(string message) : base(message)
	{
	}
}
