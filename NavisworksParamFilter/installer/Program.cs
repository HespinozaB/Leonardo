using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace EmasyInstaller;

/// <summary>
/// Instalador de Parámetros EMASY para Navisworks 2023-2027: detecta las versiones instaladas (Manage y Simulate),
/// copia a cada una el plugin compilado para ella y quita la marca de "descargado de Internet".
/// </summary>
internal static class Program
{
	/// <summary>Versiones incluidas en el instalador (una carpeta por año dentro de payload.zip).</summary>
	private static readonly string[] Years = { "2027", "2026", "2025", "2024", "2023" };

	private static readonly string[] Products = { "Manage", "Simulate" };

	private const string PluginFolderName = "EmasyNavisParams";

	private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

	/// <summary>
	/// Navisworks instalados, del más nuevo al más antiguo. El plugin va a la carpeta Plugins del programa
	/// (Program Files\Autodesk\Navisworks Manage 2027\Plugins), que Navisworks siempre revisa; si el programa no
	/// está en la ruta habitual, a la del usuario (%AppData%). UserRoot es la del usuario, para limpiar copias antiguas.
	/// </summary>
	internal static List<(string Year, string Product, string PluginRoot, string UserRoot)> Targets()
	{
		string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
		var found = new List<(string, string, string, string)>();
		foreach (string year in Years)
		{
			foreach (string product in Products)
			{
				string installDir = Path.Combine(programFiles, "Autodesk", $"Navisworks {product} {year}");
				string userDir = Path.Combine(AppData, $"Autodesk Navisworks {product} {year}");
				string userRoot = Path.Combine(userDir, "Plugins");
				if (Directory.Exists(installDir))
				{
					found.Add((year, product, Path.Combine(installDir, "Plugins"), userRoot));
				}
				else if (Directory.Exists(userDir))
				{
					found.Add((year, product, userRoot, userRoot));
				}
			}
		}

		return found;
	}

	internal static string Detected
	{
		get
		{
			var t = Targets();
			return t.Count == 0 ? "No se encontró Navisworks 2023-2027." : string.Join(", ", t.Select(x => $"Navisworks {x.Product} {x.Year}"));
		}
	}

	[STAThread]
	private static int Main(string[] args)
	{
		bool silent = args.Any(a => a.Equals("/silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/s", StringComparison.OrdinalIgnoreCase));
		bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
		if (silent)
		{
			try
			{
				Console.WriteLine(uninstall ? Uninstall() : Install());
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

	internal static bool IsInstalled => Targets().Any(t => File.Exists(Path.Combine(t.PluginRoot, PluginFolderName, "EmasyNavisParams.dll")));

	internal static bool IsNavisworksRunning => Process.GetProcessesByName("Roamer").Length > 0;

	internal static string Install()
	{
		var targets = Targets();
		if (targets.Count == 0)
		{
			throw new InvalidOperationException("No se encontró Navisworks Manage ni Simulate 2023, 2024, 2025, 2026 o 2027 en este equipo.");
		}

		var message = new StringBuilder();
		message.AppendLine("Plugin instalado para:");
		foreach (var (year, product, root, userRoot) in targets)
		{
			// Una copia antigua en la carpeta del usuario haría que Navisworks viera el plugin dos veces.
			string old = Path.Combine(userRoot, PluginFolderName);
			if (!string.Equals(root, userRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(old))
			{
				Directory.Delete(old, recursive: true);
			}

			string target = Path.Combine(root, PluginFolderName);
			if (Directory.Exists(target))
			{
				Directory.Delete(target, recursive: true);
			}

			Directory.CreateDirectory(target);
			Extract(year + "/", target);
			Unblock(target);
			message.AppendLine($"  Navisworks {product} {year}: {target}");
		}

		message.AppendLine();
		message.Append("Abre Navisworks: pestaña Complementos de herramientas → Parámetros EMASY.");
		return message.ToString();
	}

	internal static string Uninstall()
	{
		int removed = 0;
		foreach (var t in Targets())
		{
			foreach (string root in new[] { t.PluginRoot, t.UserRoot }.Distinct(StringComparer.OrdinalIgnoreCase))
			{
				string target = Path.Combine(root, PluginFolderName);
				if (Directory.Exists(target))
				{
					Directory.Delete(target, recursive: true);
					removed++;
				}
			}
		}

		return removed > 0 ? "Parámetros EMASY se desinstaló de Navisworks." : "No se encontró el plugin instalado.";
	}

	/// <summary>Extrae la carpeta del año (p. ej. "2024/") del paquete en la carpeta de destino.</summary>
	private static void Extract(string prefix, string target)
	{
		using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
		using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
		{
			string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
			foreach (ZipArchiveEntry entry in zip.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)))
			{
				string destination = Path.GetFullPath(Path.Combine(target, entry.FullName.Substring(prefix.Length)));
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

internal sealed class InstallerForm : Form
{
	private readonly Label _status = new Label();

	private readonly Button _install = new Button();

	private readonly Button _uninstall = new Button();

	public InstallerForm()
	{
		Text = "EMASY · Parámetros para Navisworks";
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
			Text = "EMASY · Parámetros Navisworks",
			Font = new Font("Segoe UI", 16f, FontStyle.Bold),
			Location = new Point(135, 22),
			AutoSize = true
		};
		var subtitle = new Label
		{
			Text = "Parámetros por lista y conjuntos para Clash · Navisworks 2023-2027",
			Location = new Point(137, 58),
			AutoSize = true,
			ForeColor = Color.DimGray
		};
		var folder = new Label
		{
			Text = "Detectado: " + Program.Detected,
			Location = new Point(137, 84),
			Size = new Size(410, 44),
			ForeColor = Color.DimGray
		};

		_status.Location = new Point(20, 166);
		_status.Size = new Size(520, 110);

		_install.Text = Program.IsInstalled ? "Actualizar" : "Instalar";
		_install.Location = new Point(240, 286);
		_install.Size = new Size(100, 32);
		_install.Click += (s, e) => Run(Program.Install);

		_uninstall.Text = "Desinstalar";
		_uninstall.Location = new Point(348, 286);
		_uninstall.Size = new Size(100, 32);
		_uninstall.Enabled = Program.IsInstalled;
		_uninstall.Click += (s, e) => Run(Program.Uninstall);

		var close = new Button { Text = "Cerrar", Location = new Point(456, 286), Size = new Size(84, 32) };
		close.Click += (s, e) => Close();

		Controls.AddRange(new Control[] { logo, title, subtitle, folder, _status, _install, _uninstall, close });
		AcceptButton = _install;
		CancelButton = close;
		_status.Text = Program.IsInstalled
			? "Ya hay una versión instalada. \"Actualizar\" la reemplaza por esta."
			: "Pulsa \"Instalar\".";
	}

	private void Run(Func<string> action)
	{
		while (Program.IsNavisworksRunning)
		{
			DialogResult answer = MessageBox.Show(this,
				"Navisworks está abierto. Ciérralo (guarda tu trabajo) y pulsa Reintentar, porque mientras está abierto los archivos del plugin están en uso.",
				"Parámetros EMASY", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
			if (answer == DialogResult.Cancel)
			{
				return;
			}
		}

		try
		{
			UseWaitCursor = true;
			string result = action();
			MessageBox.Show(this, result, "Parámetros EMASY", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
