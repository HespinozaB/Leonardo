using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace NavisworksMcp;

/// <summary>
/// Servidor HTTP mínimo, solo en 127.0.0.1 (no necesita permisos de administrador ni reservas de URL,
/// a diferencia de HttpListener). Atiende POST /mcp (MCP "Streamable HTTP") y GET /health.
/// </summary>
internal sealed class HttpServer
{
	private const int MaxBodyBytes = 16 * 1024 * 1024;

	private readonly McpProtocol _protocol;

	private TcpListener _listener;

	private Thread _thread;

	private volatile bool _running;

	private long _requests;

	public HttpServer(McpProtocol protocol, int port)
	{
		_protocol = protocol;
		Port = port;
	}

	public int Port { get; }

	public bool IsRunning => _running;

	public long Requests => Interlocked.Read(ref _requests);

	public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

	public void Start()
	{
		_listener = new TcpListener(IPAddress.Loopback, Port);
		_listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
		_listener.Start();
		_running = true;
		_thread = new Thread(AcceptLoop) { IsBackground = true, Name = "NavisworksMcp HTTP" };
		_thread.Start();
	}

	public void Stop()
	{
		_running = false;
		try
		{
			_listener?.Stop();
		}
		catch (Exception)
		{
		}
	}

	private void AcceptLoop()
	{
		while (_running)
		{
			TcpClient client;
			try
			{
				client = _listener.AcceptTcpClient();
			}
			catch (Exception)
			{
				if (!_running)
				{
					return;
				}

				Thread.Sleep(100);
				continue;
			}

			ThreadPool.QueueUserWorkItem(_ => Serve(client));
		}
	}

	private void Serve(TcpClient client)
	{
		using (client)
		{
			try
			{
				client.ReceiveTimeout = 30000;
				NetworkStream stream = client.GetStream();
				Request request = Request.Read(stream);
				if (request == null)
				{
					return;
				}

				Interlocked.Increment(ref _requests);
				Respond(stream, request);
			}
			catch (Exception ex)
			{
				McpHost.Log("HTTP: " + ex.Message);
			}
		}
	}

	private void Respond(Stream stream, Request request)
	{
		// Protección contra "DNS rebinding": una página web no puede hablar con el servidor local.
		if (request.Headers.TryGetValue("origin", out string origin) && !IsLocalOrigin(origin))
		{
			Write(stream, 403, "Forbidden", "application/json", "{\"error\":\"Origen no permitido\"}");
			return;
		}

		string path = request.Path.Split('?')[0].TrimEnd('/');
		if (request.Method == "GET" && (path == "" || path == "/health"))
		{
			string health = Json.Write(new JObj()
				.Set("server", "navisworks-mcp")
				.Set("endpoint", Endpoint)
				.Set("tools", _protocol.ToolCount)
				.Set("requests", Requests));
			Write(stream, 200, "OK", "application/json", health);
			return;
		}

		if (path != "/mcp")
		{
			Write(stream, 404, "Not Found", "application/json", "{\"error\":\"Usa POST /mcp\"}");
			return;
		}

		if (request.Method != "POST")
		{
			// Sin flujo SSE iniciado por el servidor: el estándar permite responder 405 a GET.
			Write(stream, 405, "Method Not Allowed", "application/json", "{\"error\":\"Solo POST\"}", "Allow: POST\r\n");
			return;
		}

		string response = _protocol.HandleBody(request.Body);
		if (response == null)
		{
			Write(stream, 202, "Accepted", null, null);
		}
		else
		{
			Write(stream, 200, "OK", "application/json", response);
		}
	}

	private static bool IsLocalOrigin(string origin)
	{
		if (string.IsNullOrEmpty(origin) || origin == "null")
		{
			return true;
		}

		return Uri.TryCreate(origin, UriKind.Absolute, out Uri uri) &&
			(uri.Host == "localhost" || uri.Host == "127.0.0.1" || uri.Host == "[::1]" || uri.Host == "::1");
	}

	private static void Write(Stream stream, int status, string reason, string contentType, string body, string extraHeaders = "")
	{
		byte[] payload = body == null ? new byte[0] : new UTF8Encoding(false).GetBytes(body);
		var header = new StringBuilder();
		header.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
		if (contentType != null)
		{
			header.Append("Content-Type: ").Append(contentType).Append("; charset=utf-8\r\n");
		}

		header.Append("Content-Length: ").Append(payload.Length).Append("\r\n");
		header.Append("Cache-Control: no-store\r\n");
		header.Append(extraHeaders);
		header.Append("Connection: close\r\n\r\n");
		byte[] head = Encoding.ASCII.GetBytes(header.ToString());
		stream.Write(head, 0, head.Length);
		stream.Write(payload, 0, payload.Length);
		stream.Flush();
	}

	private sealed class Request
	{
		public string Method;

		public string Path;

		public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		public string Body = "";

		public static Request Read(Stream stream)
		{
			string requestLine = ReadLine(stream);
			if (string.IsNullOrEmpty(requestLine))
			{
				return null;
			}

			string[] parts = requestLine.Split(' ');
			if (parts.Length < 2)
			{
				return null;
			}

			var request = new Request { Method = parts[0].ToUpperInvariant(), Path = parts[1] };
			string line;
			while (!string.IsNullOrEmpty(line = ReadLine(stream)))
			{
				int colon = line.IndexOf(':');
				if (colon > 0)
				{
					request.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
				}
			}

			byte[] body;
			if (request.Headers.TryGetValue("transfer-encoding", out string te) && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				body = ReadChunked(stream);
			}
			else if (request.Headers.TryGetValue("content-length", out string cl) && int.TryParse(cl, NumberStyles.Integer, CultureInfo.InvariantCulture, out int length) && length > 0)
			{
				if (length > MaxBodyBytes)
				{
					throw new InvalidDataException("Cuerpo demasiado grande.");
				}

				body = ReadExactly(stream, length);
			}
			else
			{
				body = new byte[0];
			}

			request.Body = Encoding.UTF8.GetString(body);
			return request;
		}

		private static byte[] ReadChunked(Stream stream)
		{
			var buffer = new MemoryStream();
			while (true)
			{
				string sizeLine = ReadLine(stream) ?? "0";
				int size = int.Parse(sizeLine.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
				if (size == 0)
				{
					while (!string.IsNullOrEmpty(ReadLine(stream)))
					{
					}

					return buffer.ToArray();
				}

				if (buffer.Length + size > MaxBodyBytes)
				{
					throw new InvalidDataException("Cuerpo demasiado grande.");
				}

				byte[] chunk = ReadExactly(stream, size);
				buffer.Write(chunk, 0, chunk.Length);
				ReadLine(stream);
			}
		}

		private static byte[] ReadExactly(Stream stream, int length)
		{
			byte[] data = new byte[length];
			int read = 0;
			while (read < length)
			{
				int n = stream.Read(data, read, length - read);
				if (n <= 0)
				{
					throw new EndOfStreamException();
				}

				read += n;
			}

			return data;
		}

		private static string ReadLine(Stream stream)
		{
			var bytes = new List<byte>();
			while (true)
			{
				int b = stream.ReadByte();
				if (b < 0)
				{
					return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
				}

				if (b == '\n')
				{
					break;
				}

				if (b != '\r')
				{
					bytes.Add((byte)b);
				}

				if (bytes.Count > 64 * 1024)
				{
					throw new InvalidDataException("Cabecera demasiado larga.");
				}
			}

			return Encoding.UTF8.GetString(bytes.ToArray());
		}
	}
}
