using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace EmasyInstaller;

/// <summary>
/// Instalador del servidor MCP para Navisworks 2027: copia el plugin a la carpeta de plugins del usuario
/// (Manage y, si está instalado, Simulate), quita la marca de "descargado de Internet" y, opcionalmente,
/// registra el servidor en Claude Desktop.
/// </summary>
internal static class Program
{
	private const string Year = "2027";

	private const string PluginFolderName = "NavisworksMcp";

	private const string ServerKey = "navisworks";

	private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

	/// <summary>Carpetas de plugins por usuario: %AppData%\Autodesk Navisworks Manage 2027\Plugins.</summary>
	internal static IEnumerable<string> PluginRoots()
	{
		yield return Path.Combine(AppData, $"Autodesk Navisworks Manage {Year}", "Plugins");
		string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
		if (Directory.Exists(Path.Combine(programFiles, "Autodesk", $"Navisworks Simulate {Year}")) ||
			Directory.Exists(Path.Combine(AppData, $"Autodesk Navisworks Simulate {Year}")))
		{
			yield return Path.Combine(AppData, $"Autodesk Navisworks Simulate {Year}", "Plugins");
		}
	}

	private static string MainTarget => Path.Combine(PluginRoots().First(), PluginFolderName);

	internal static string BridgePath => Path.Combine(MainTarget, "NavisworksMcp.Bridge.exe");

	[STAThread]
	private static int Main(string[] args)
	{
		bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/s", StringComparison.OrdinalIgnoreCase));
		bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
		bool noClaude = args.Any(a => a.Equals("/noclaude", StringComparison.OrdinalIgnoreCase));
		if (silent)
		{
			try
			{
				Console.WriteLine(uninstall ? Uninstall() : Install(!noClaude));
				return 0;
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine(ex.Message);
				return 1;
			}
		}

		Application.EnableVisualStyles();
		Application.SetCompatibleTextRenderingDefault(false);
		Application.Run(new InstallerForm());
		return 0;
	}

	internal static string TargetFolder => MainTarget;

	internal static bool IsInstalled => File.Exists(Path.Combine(MainTarget, "NavisworksMcp.dll"));

	internal static bool IsNavisworksRunning => Process.GetProcessesByName("Roamer").Length > 0;

	internal static string Install(bool configureClaude)
	{
		var installed = new List<string>();
		foreach (string root in PluginRoots())
		{
			string target = Path.Combine(root, PluginFolderName);
			if (Directory.Exists(target))
			{
				Directory.Delete(target, recursive: true);
			}

			Directory.CreateDirectory(target);
			Extract(target);
			Unblock(target);
			installed.Add(target);
		}

		var message = new StringBuilder();
		message.AppendLine("Plugin instalado en:");
		foreach (string folder in installed)
		{
			message.AppendLine("  " + folder);
		}

		if (configureClaude)
		{
			message.AppendLine();
			message.AppendLine(ClaudeDesktopConfig.Register(ServerKey, BridgePath));
		}

		message.AppendLine();
		message.Append("Abre Navisworks 2027 y después reinicia Claude Desktop. Estado: Complementos → MCP Claude.");
		return message.ToString();
	}

	internal static string Uninstall()
	{
		int removed = 0;
		foreach (string root in PluginRoots())
		{
			string target = Path.Combine(root, PluginFolderName);
			if (Directory.Exists(target))
			{
				Directory.Delete(target, recursive: true);
				removed++;
			}
		}

		string claude = ClaudeDesktopConfig.Unregister(ServerKey);
		return (removed > 0 ? "El servidor MCP se desinstaló de Navisworks " + Year + "." : "No se encontró el plugin instalado.") +
			Environment.NewLine + claude;
	}

	private static void Extract(string target)
	{
		using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
		using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
		{
			string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
			foreach (ZipArchiveEntry entry in zip.Entries)
			{
				string destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
				if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				if (string.IsNullOrEmpty(entry.Name))
				{
					Directory.CreateDirectory(destination);
					continue;
				}

				Directory.CreateDirectory(Path.GetDirectoryName(destination));
				entry.ExtractToFile(destination, overwrite: true);
			}
		}
	}

	/// <summary>Borra el flujo "Zone.Identifier" (lo mismo que el botón "Desbloquear" de Propiedades).</summary>
	private static void Unblock(string folder)
	{
		foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
		{
			try
			{
				DeleteFile(file + ":Zone.Identifier");
			}
			catch (Exception)
			{
				// Fuera de Windows no hay flujos alternativos: nada que desbloquear.
			}
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DeleteFile(string name);
}

/// <summary>Alta/baja del servidor en claude_desktop_config.json, conservando el resto de la configuración.</summary>
internal static class ClaudeDesktopConfig
{
	/// <summary>Instalación clásica y la de Microsoft Store (MSIX), si existe.</summary>
	private static List<string> ConfigFiles()
	{
		var files = new List<string>
		{
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json"),
		};
		string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
		if (Directory.Exists(packages))
		{
			foreach (string pkg in Directory.GetDirectories(packages, "Claude_*"))
			{
				string dir = Path.Combine(pkg, "LocalCache", "Roaming", "Claude");
				if (Directory.Exists(dir))
				{
					files.Add(Path.Combine(dir, "claude_desktop_config.json"));
				}
			}
		}

		return files;
	}

	public static string Register(string key, string bridgePath)
	{
		var done = new List<string>();
		foreach (string file in ConfigFiles())
		{
			Dictionary<string, object> config = Read(file);
			if (!(config.TryGetValue("mcpServers", out object s) && s is Dictionary<string, object> servers))
			{
				servers = new Dictionary<string, object>();
				config["mcpServers"] = servers;
			}

			servers[key] = new Dictionary<string, object> { ["command"] = bridgePath, ["args"] = new object[0] };
			Write(file, config);
			done.Add(file);
		}

		return "Claude Desktop configurado (servidor \"" + key + "\") en:" + Environment.NewLine + string.Join(Environment.NewLine, done.Select(f => "  " + f));
	}

	public static string Unregister(string key)
	{
		int removed = 0;
		foreach (string file in ConfigFiles().Where(File.Exists))
		{
			Dictionary<string, object> config = Read(file);
			if (config.TryGetValue("mcpServers", out object s) && s is Dictionary<string, object> servers && servers.Remove(key))
			{
				Write(file, config);
				removed++;
			}
		}

		return removed > 0 ? "Se quitó de la configuración de Claude Desktop." : "";
	}

	private static Dictionary<string, object> Read(string file)
	{
		if (!File.Exists(file) || new FileInfo(file).Length == 0)
		{
			return new Dictionary<string, object>();
		}

		object parsed = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file, Encoding.UTF8));
		return parsed as Dictionary<string, object>
			?? throw new InvalidDataException("No se entiende " + file + "; corrígelo o bórralo y vuelve a instalar.");
	}

	private static void Write(string file, Dictionary<string, object> config)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file));
		if (File.Exists(file))
		{
			File.Copy(file, file + ".bak", overwrite: true);
		}

		var sb = new StringBuilder();
		Pretty(sb, config, 0);
		File.WriteAllText(file, sb.ToString() + Environment.NewLine, new UTF8Encoding(false));
	}

	/// <summary>JSON con sangría (JavaScriptSerializer solo escribe en una línea).</summary>
	private static void Pretty(StringBuilder sb, object value, int indent)
	{
		string pad = new string(' ', (indent + 1) * 2);
		string close = new string(' ', indent * 2);
		var serializer = new JavaScriptSerializer();
		switch (value)
		{
			case IDictionary<string, object> obj when obj.Count == 0:
				sb.Append("{}");
				break;
			case IDictionary<string, object> obj:
				sb.Append("{\n");
				int i = 0;
				foreach (KeyValuePair<string, object> kv in obj)
				{
					sb.Append(pad).Append(serializer.Serialize(kv.Key)).Append(": ");
					Pretty(sb, kv.Value, indent + 1);
					sb.Append(++i < obj.Count ? ",\n" : "\n");
				}

				sb.Append(close).Append('}');
				break;
			case string _:
				sb.Append(serializer.Serialize(value));
				break;
			case IEnumerable list:
				object[] items = list.Cast<object>().ToArray();
				if (items.Length == 0)
				{
					sb.Append("[]");
					break;
				}

				sb.Append("[\n");
				for (int j = 0; j < items.Length; j++)
				{
					sb.Append(pad);
					Pretty(sb, items[j], indent + 1);
					sb.Append(j + 1 < items.Length ? ",\n" : "\n");
				}

				sb.Append(close).Append(']');
				break;
			case decimal d:
				sb.Append(d.ToString(CultureInfo.InvariantCulture));
				break;
			default:
				sb.Append(serializer.Serialize(value));
				break;
		}
	}
}

internal sealed class InstallerForm : Form
{
	private readonly Label _status = new Label();

	private readonly Button _install = new Button();

	private readonly Button _uninstall = new Button();

	private readonly CheckBox _claude = new CheckBox();

	public InstallerForm()
	{
		Text = "EMASY · MCP para Navisworks 2027";
		FormBorderStyle = FormBorderStyle.FixedDialog;
		MaximizeBox = false;
		MinimizeBox = false;
		StartPosition = FormStartPosition.CenterScreen;
		ClientSize = new Size(560, 330);
		Font = new Font("Segoe UI", 9.5f);
		BackColor = Color.White;
		try
		{
			Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
		}
		catch (Exception)
		{
		}

		var logo = new PictureBox { Location = new Point(20, 20), Size = new Size(96, 96), SizeMode = PictureBoxSizeMode.Zoom };
		using (Stream png = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
		{
			if (png != null)
			{
				logo.Image = Image.FromStream(png);
			}
		}

		var title = new Label
		{
			Text = "EMASY · MCP Navisworks",
			Font = new Font("Segoe UI", 16f, FontStyle.Bold),
			Location = new Point(135, 22),
			AutoSize = true
		};
		var subtitle = new Label
		{
			Text = "Conecta Claude con Navisworks Manage/Simulate 2027",
			Location = new Point(137, 58),
			AutoSize = true,
			ForeColor = Color.DimGray
		};
		var folder = new Label
		{
			Text = "Se instalará en:\n" + Program.TargetFolder,
			Location = new Point(137, 84),
			Size = new Size(410, 44),
			ForeColor = Color.DimGray
		};

		_claude.Text = "Registrar en Claude Desktop (claude_desktop_config.json)";
		_claude.Checked = true;
		_claude.Location = new Point(22, 136);
		_claude.AutoSize = true;

		_status.Location = new Point(20, 166);
		_status.Size = new Size(520, 110);

		_install.Text = Program.IsInstalled ? "Actualizar" : "Instalar";
		_install.Location = new Point(240, 286);
		_install.Size = new Size(100, 32);
		_install.Click += (s, e) => Run(() => Program.Install(_claude.Checked));

		_uninstall.Text = "Desinstalar";
		_uninstall.Location = new Point(348, 286);
		_uninstall.Size = new Size(100, 32);
		_uninstall.Enabled = Program.IsInstalled;
		_uninstall.Click += (s, e) => Run(Program.Uninstall);

		var close = new Button { Text = "Cerrar", Location = new Point(456, 286), Size = new Size(84, 32) };
		close.Click += (s, e) => Close();

		Controls.AddRange(new Control[] { logo, title, subtitle, folder, _claude, _status, _install, _uninstall, close });
		AcceptButton = _install;
		CancelButton = close;
		_status.Text = Program.IsInstalled
			? "Ya hay una versión instalada. \"Actualizar\" la reemplaza por esta."
			: "Pulsa \"Instalar\". No se necesitan permisos de administrador.";
	}

	private void Run(Func<string> action)
	{
		while (Program.IsNavisworksRunning)
		{
			DialogResult answer = MessageBox.Show(this,
				"Navisworks está abierto. Ciérralo (guarda tu trabajo) y pulsa Reintentar, porque mientras está abierto los archivos del plugin están en uso.",
				"MCP Navisworks", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
			if (answer == DialogResult.Cancel)
			{
				return;
			}
		}

		try
		{
			UseWaitCursor = true;
			string result = action();
			MessageBox.Show(this, result, "MCP Navisworks", MessageBoxButtons.OK, MessageBoxIcon.Information);
			Close();
		}
		catch (Exception ex)
		{
			_status.ForeColor = Color.Firebrick;
			_status.Text = "No se pudo completar: " + ex.Message;
		}
		finally
		{
			UseWaitCursor = false;
		}
	}
}
