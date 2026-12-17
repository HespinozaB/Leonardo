using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace NavisworksMcp;

/// <summary>Definición de una herramienta MCP.</summary>
internal sealed class ToolDef
{
	public string Name;

	public string Title;

	public string Description;

	public JObj InputSchema;

	public bool ReadOnly;

	/// <summary>Devuelve un objeto (se envía como JSON) o un <see cref="ToolResult"/>.</summary>
	public Func<Args, object> Handler;
}

/// <summary>Resultado con contenido MCP explícito (texto, imágenes).</summary>
internal sealed class ToolResult
{
	public readonly List<object> Content = new List<object>();

	public bool IsError;

	public static ToolResult Text(string text, bool isError = false)
	{
		var r = new ToolResult { IsError = isError };
		r.Content.Add(new JObj().Set("type", "text").Set("text", text));
		return r;
	}

	public ToolResult AddImage(byte[] png)
	{
		Content.Add(new JObj().Set("type", "image").Set("data", Convert.ToBase64String(png)).Set("mimeType", "image/png"));
		return this;
	}
}

/// <summary>
/// JSON-RPC 2.0 / MCP: initialize, ping, tools/list y tools/call. Sin estado (cada POST es independiente),
/// así funciona con el transporte "Streamable HTTP" respondiendo siempre application/json.
/// </summary>
internal sealed class McpProtocol
{
	private static readonly string[] SupportedVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

	private const string Instructions =
		"Servidor MCP dentro de Autodesk Navisworks 2027. Trabaja sobre el documento abierto.\n" +
		"- Los elementos se identifican con item_id del tipo \"0/3/1\" (índice de modelo y de hijos en el árbol de selección); " +
		"son válidos mientras no cambien los modelos cargados.\n" +
		"- Si no sabes los nombres de categorías/propiedades, usa list_property_names sobre algunos elementos antes de search_items. " +
		"Navisworks puede estar en español (\"Elemento\"/\"Nombre\") o en inglés (\"Item\"/\"Name\"): usa los nombres que veas.\n" +
		"- Casi todas las acciones aceptan item_ids, search o, si no se indica nada, la selección actual.\n" +
		"- capture_view devuelve una imagen de la vista actual para comprobar visualmente el resultado.";

	private readonly Dictionary<string, ToolDef> _tools;

	private readonly TimeSpan _toolTimeout;

	public McpProtocol(IEnumerable<ToolDef> tools, TimeSpan toolTimeout)
	{
		_tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
		_toolTimeout = toolTimeout;
	}

	public int ToolCount => _tools.Count;

	/// <summary>Procesa el cuerpo de un POST. Devuelve null si solo había notificaciones (HTTP 202).</summary>
	public string HandleBody(string body)
	{
		object parsed;
		try
		{
			parsed = Json.Parse(body);
		}
		catch (Exception ex)
		{
			return Json.Write(Error(null, -32700, "JSON no válido: " + ex.Message));
		}

		if (parsed is IDictionary<string, object> single)
		{
			object response = HandleMessage(single);
			return response == null ? null : Json.Write(response);
		}

		if (parsed is IEnumerable batch && !(parsed is string))
		{
			var responses = batch.Cast<object>()
				.Select(m => m is IDictionary<string, object> d ? HandleMessage(d) : Error(null, -32600, "Mensaje no válido"))
				.Where(r => r != null)
				.ToList();
			return responses.Count == 0 ? null : Json.Write(responses);
		}

		return Json.Write(Error(null, -32600, "Se esperaba un objeto JSON-RPC."));
	}

	private object HandleMessage(IDictionary<string, object> msg)
	{
		msg.TryGetValue("id", out object id);
		msg.TryGetValue("method", out object methodObj);
		string method = methodObj as string;
		bool isNotification = !msg.ContainsKey("id");

		if (method == null)
		{
			// Respuestas del cliente a peticiones del servidor: no enviamos ninguna, se ignoran.
			return isNotification || msg.ContainsKey("result") || msg.ContainsKey("error") ? null : Error(id, -32600, "Falta 'method'.");
		}

		msg.TryGetValue("params", out object p);
		var parameters = p as IDictionary<string, object> ?? new Dictionary<string, object>();

		try
		{
			object result;
			switch (method)
			{
				case "initialize":
					result = Initialize(parameters);
					break;
				case "ping":
					result = new JObj();
					break;
				case "tools/list":
					result = new JObj().Set("tools", _tools.Values.Select(Describe).ToList());
					break;
				case "tools/call":
					result = CallTool(parameters);
					break;
				case "resources/list":
					result = new JObj().Set("resources", new List<object>());
					break;
				case "resources/templates/list":
					result = new JObj().Set("resourceTemplates", new List<object>());
					break;
				case "prompts/list":
					result = new JObj().Set("prompts", new List<object>());
					break;
				default:
					if (method.StartsWith("notifications/", StringComparison.Ordinal))
					{
						return null;
					}

					return isNotification ? null : Error(id, -32601, "Método no soportado: " + method);
			}

			return isNotification ? null : new JObj().Set("jsonrpc", "2.0").Set("id", id).Set("result", result);
		}
		catch (Exception ex)
		{
			return isNotification ? null : Error(id, -32603, ex.Message);
		}
	}

	private static JObj Initialize(IDictionary<string, object> parameters)
	{
		parameters.TryGetValue("protocolVersion", out object requested);
		string version = SupportedVersions.Contains(requested as string) ? (string)requested : SupportedVersions[0];
		return new JObj()
			.Set("protocolVersion", version)
			.Set("capabilities", new JObj().Set("tools", new JObj().Set("listChanged", false)))
			.Set("serverInfo", new JObj()
				.Set("name", "navisworks-mcp")
				.Set("title", "Navisworks 2027")
				.Set("version", typeof(McpProtocol).Assembly.GetName().Version.ToString(3)))
			.Set("instructions", Instructions);
	}

	private static JObj Describe(ToolDef t)
	{
		var o = new JObj().Set("name", t.Name);
		if (t.Title != null)
		{
			o.Set("title", t.Title);
		}

		o.Set("description", t.Description).Set("inputSchema", t.InputSchema);
		o.Set("annotations", new JObj()
			.Set("title", t.Title ?? t.Name)
			.Set("readOnlyHint", t.ReadOnly)
			.Set("destructiveHint", false)
			.Set("openWorldHint", false));
		return o;
	}

	private JObj CallTool(IDictionary<string, object> parameters)
	{
		parameters.TryGetValue("name", out object nameObj);
		string name = nameObj as string;
		if (name == null || !_tools.TryGetValue(name, out ToolDef tool))
		{
			throw new InvalidOperationException("Herramienta desconocida: " + name);
		}

		parameters.TryGetValue("arguments", out object a);
		var args = new Args(a as IDictionary<string, object>);

		ToolResult result;
		try
		{
			object value = UiThread.Run(() => tool.Handler(args), _toolTimeout);
			result = value as ToolResult ?? ToolResult.Text(Json.Write(value ?? new JObj().Set("ok", true)));
		}
		catch (Exception ex)
		{
			Exception inner = ex;
			while ((inner is System.Reflection.TargetInvocationException || inner is AggregateException) && inner.InnerException != null)
			{
				inner = inner.InnerException;
			}

			string message = inner is ToolException
				? inner.Message
				: inner is System.IO.FileNotFoundException fnf && (fnf.FileName ?? "").IndexOf("Clash", StringComparison.OrdinalIgnoreCase) >= 0
					? "Clash Detective no está disponible (requiere Navisworks Manage)."
					: inner.GetType().Name + ": " + inner.Message;
			McpHost.Log($"Error en {name}: {inner}");
			result = ToolResult.Text(message, isError: true);
		}

		return new JObj().Set("content", result.Content).Set("isError", result.IsError);
	}

	private static JObj Error(object id, int code, string message) =>
		new JObj().Set("jsonrpc", "2.0").Set("id", id).Set("error", new JObj().Set("code", code).Set("message", message));
}
