using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using Autodesk.Navisworks.Api.Plugins;
using NavisworksMcp.Tools;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace NavisworksMcp;

/// <summary>Arranca el servidor MCP al abrir Navisworks (los EventWatcherPlugin no se cargan en diferido).</summary>
[Plugin("NavisworksMcp.Server", "EMSY", DisplayName = "Servidor MCP", ToolTip = "Servidor MCP para Claude")]
public sealed class ServerPlugin : EventWatcherPlugin
{
	public override void OnLoaded()
	{
		// Con Navisworks automatizado (procesos por lotes) no se abre el puerto.
		if (NwApp.IsAutomated)
		{
			return;
		}

		UiThread.Init();
		McpHost.Start();
	}

	public override void OnUnloading() => McpHost.Stop();
}

/// <summary>Botón en la pestaña Complementos: estado del servidor, reiniciar y configuración para Claude.</summary>
[Plugin("NavisworksMcp.Status", "EMSY", DisplayName = "MCP Claude", ToolTip = "Estado del servidor MCP para Claude")]
[AddInPlugin(AddInLocation.AddIn)]
public sealed class StatusPlugin : AddInPlugin
{
	public override int Execute(params string[] parameters)
	{
		UiThread.Init();
		using (var form = new StatusForm())
		{
			form.ShowDialog();
		}

		return 0;
	}
}

internal static class McpHost
{
	public const int DefaultPort = 2027;

	private static readonly object Gate = new object();

	private static HttpServer _server;

	public static string LastError { get; private set; }

	public static HttpServer Server => _server;

	public static string LogFile => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NavisworksMcp", "navisworks-mcp.log");

	public static int ConfiguredPort
	{
		get
		{
			string env = Environment.GetEnvironmentVariable("NAVISWORKS_MCP_PORT");
			return int.TryParse(env, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p > 0 && p < 65536 ? p : DefaultPort;
		}
	}

	public static void Start()
	{
		lock (Gate)
		{
			if (_server != null && _server.IsRunning)
			{
				return;
			}

			try
			{
				var protocol = new McpProtocol(ToolCatalog.All(), TimeSpan.FromMinutes(10));
				var server = new HttpServer(protocol, ConfiguredPort);
				server.Start();
				_server = server;
				LastError = null;
				Log($"Servidor MCP escuchando en {server.Endpoint} ({protocol.ToolCount} herramientas).");
			}
			catch (Exception ex)
			{
				LastError = $"No se pudo abrir el puerto {ConfiguredPort}: {ex.Message} (¿hay otro Navisworks abierto?)";
				Log(LastError);
			}
		}
	}

	public static void Stop()
	{
		lock (Gate)
		{
			_server?.Stop();
			_server = null;
		}
	}

	public static void Restart()
	{
		Stop();
		Start();
	}

	public static void Log(string message)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
			var info = new FileInfo(LogFile);
			if (info.Exists && info.Length > 2 * 1024 * 1024)
			{
				info.Delete();
			}

			File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
		}
		catch (Exception)
		{
		}
	}

	/// <summary>Fragmento para claude_desktop_config.json (usa el puente stdio instalado junto al plugin).</summary>
	public static string ClaudeDesktopSnippet()
	{
		string bridge = Path.Combine(Path.GetDirectoryName(typeof(McpHost).Assembly.Location) ?? "", "NavisworksMcp.Bridge.exe");
		return "{\r\n  \"mcpServers\": {\r\n    \"navisworks\": {\r\n      \"command\": " + Json.Write(bridge) +
			"\r\n    }\r\n  }\r\n}";
	}

	public static string ClaudeCodeCommand() =>
		$"claude mcp add --transport http navisworks http://127.0.0.1:{ConfiguredPort}/mcp";
}

internal sealed class StatusForm : Form
{
	private readonly Label _state = new Label();

	public StatusForm()
	{
		Text = "MCP para Claude · Navisworks 2027";
		FormBorderStyle = FormBorderStyle.FixedDialog;
		MaximizeBox = false;
		MinimizeBox = false;
		StartPosition = FormStartPosition.CenterScreen;
		ClientSize = new Size(560, 330);
		Font = new Font("Segoe UI", 9.5f);
		BackColor = Color.White;

		var title = new Label
		{
			Text = "Servidor MCP de Navisworks",
			Font = new Font("Segoe UI", 14f, FontStyle.Bold),
			Location = new Point(18, 14),
			AutoSize = true
		};

		_state.Location = new Point(20, 52);
		_state.Size = new Size(520, 64);

		var desktopLabel = new Label { Text = "Claude Desktop (claude_desktop_config.json):", Location = new Point(20, 120), AutoSize = true };
		var desktop = new TextBox
		{
			Text = McpHost.ClaudeDesktopSnippet(),
			Multiline = true,
			ReadOnly = true,
			ScrollBars = ScrollBars.Vertical,
			Font = new Font("Consolas", 9f),
			Location = new Point(20, 142),
			Size = new Size(520, 92)
		};
		var codeLabel = new Label { Text = "Claude Code:", Location = new Point(20, 240), AutoSize = true };
		var code = new TextBox
		{
			Text = McpHost.ClaudeCodeCommand(),
			ReadOnly = true,
			Font = new Font("Consolas", 9f),
			Location = new Point(20, 260),
			Size = new Size(520, 24)
		};

		var restart = new Button { Text = "Reiniciar servidor", Location = new Point(20, 292), Size = new Size(140, 30) };
		restart.Click += (s, e) =>
		{
			McpHost.Restart();
			Refresh();
			UpdateState();
		};
		var log = new Button { Text = "Ver registro", Location = new Point(168, 292), Size = new Size(110, 30) };
		log.Click += (s, e) =>
		{
			if (File.Exists(McpHost.LogFile))
			{
				System.Diagnostics.Process.Start("notepad.exe", "\"" + McpHost.LogFile + "\"");
			}
		};
		var close = new Button { Text = "Cerrar", DialogResult = DialogResult.OK, Location = new Point(450, 292), Size = new Size(90, 30) };

		Controls.AddRange(new Control[] { title, _state, desktopLabel, desktop, codeLabel, code, restart, log, close });
		AcceptButton = close;
		CancelButton = close;
		UpdateState();
	}

	private void UpdateState()
	{
		HttpServer server = McpHost.Server;
		if (server != null && server.IsRunning)
		{
			_state.ForeColor = Color.DarkGreen;
			_state.Text = $"● Activo en {server.Endpoint}\nPeticiones atendidas: {server.Requests}.\n" +
				"Abre Claude con la configuración de abajo; Navisworks debe estar abierto mientras lo usas.";
		}
		else
		{
			_state.ForeColor = Color.Firebrick;
			_state.Text = "● Detenido. " + (McpHost.LastError ?? "") +
				"\nPuedes cambiar el puerto con la variable de entorno NAVISWORKS_MCP_PORT.";
		}
	}
}
