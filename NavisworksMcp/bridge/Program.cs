using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NavisworksMcp.Bridge;

/// <summary>
/// Puente stdio ⇄ HTTP para clientes MCP que solo lanzan procesos locales (Claude Desktop):
/// lee mensajes JSON-RPC por stdin (uno por línea), los envía al plugin dentro de Navisworks
/// (http://127.0.0.1:2027/mcp) y escribe las respuestas en stdout.
/// </summary>
internal static class Program
{
	private static readonly object OutputLock = new object();

	private static TextWriter _stdout;

	private static string _endpoint;

	private static int Main(string[] args)
	{
		string port = Environment.GetEnvironmentVariable("NAVISWORKS_MCP_PORT") ?? "2027";
		_endpoint = args.Length > 0 ? args[0] : $"http://127.0.0.1:{port}/mcp";

		var utf8 = new UTF8Encoding(false);
		_stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
		var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
		Log($"Puente MCP de Navisworks → {_endpoint}");

		var pending = new List<Thread>();
		string line;
		while ((line = stdin.ReadLine()) != null)
		{
			if (string.IsNullOrWhiteSpace(line))
			{
				continue;
			}

			// Cada mensaje en su hilo: un "ping" no espera a que termine una herramienta larga.
			string message = line;
			var worker = new Thread(() => Forward(message)) { IsBackground = true };
			worker.Start();
			pending.Add(worker);
			pending.RemoveAll(t => !t.IsAlive);
		}

		foreach (Thread t in pending)
		{
			t.Join(TimeSpan.FromSeconds(30));
		}

		return 0;
	}

	private static void Forward(string message)
	{
		Exception lastError = null;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				string response = Post(message);
				if (!string.IsNullOrWhiteSpace(response))
				{
					Write(response);
				}

				return;
			}
			catch (WebException ex) when (ex.Response is HttpWebResponse http)
			{
				string body = ReadBody(http);
				lastError = new Exception($"HTTP {(int)http.StatusCode}: {body}");
				break;
			}
			catch (Exception ex)
			{
				lastError = ex;
				Thread.Sleep(500);
			}
		}

		Log("Error: " + lastError?.Message);
		object id = TryGetId(message, out bool isRequest);
		if (isRequest)
		{
			Write(new JavaScriptSerializer().Serialize(new Dictionary<string, object>
			{
				["jsonrpc"] = "2.0",
				["id"] = id,
				["error"] = new Dictionary<string, object>
				{
					["code"] = -32000,
					["message"] = "No se pudo conectar con Navisworks en " + _endpoint +
						". Abre Navisworks con el plugin MCP instalado (pestaña Complementos de herramientas → MCP Claude) y vuelve a intentarlo. " +
						"Detalle: " + lastError?.Message,
				},
			}));
		}
	}

	private static string Post(string message)
	{
		var request = (HttpWebRequest)WebRequest.Create(_endpoint);
		request.Method = "POST";
		request.Proxy = null;
		request.ContentType = "application/json";
		request.Accept = "application/json, text/event-stream";
		request.Timeout = (int)TimeSpan.FromMinutes(15).TotalMilliseconds;
		request.ReadWriteTimeout = request.Timeout;
		byte[] body = new UTF8Encoding(false).GetBytes(message);
		request.ContentLength = body.Length;
		using (Stream s = request.GetRequestStream())
		{
			s.Write(body, 0, body.Length);
		}

		using (var response = (HttpWebResponse)request.GetResponse())
		{
			return response.StatusCode == HttpStatusCode.Accepted ? null : ReadBody(response).Trim();
		}
	}

	private static string ReadBody(HttpWebResponse response)
	{
		using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
		{
			return reader.ReadToEnd();
		}
	}

	private static object TryGetId(string message, out bool isRequest)
	{
		isRequest = false;
		try
		{
			if (new JavaScriptSerializer().DeserializeObject(message) is Dictionary<string, object> d && d.ContainsKey("method") && d.ContainsKey("id"))
			{
				isRequest = true;
				return d["id"];
			}
		}
		catch (Exception)
		{
		}

		return null;
	}

	private static void Write(string json)
	{
		// stdio de MCP: un mensaje por línea, sin saltos de línea dentro.
		string single = json.Replace("\r", "").Replace("\n", "");
		lock (OutputLock)
		{
			_stdout.WriteLine(single);
		}
	}

	private static void Log(string message)
	{
		try
		{
			Console.Error.WriteLine("[navisworks-mcp] " + message);
		}
		catch (Exception)
		{
		}
	}
}
