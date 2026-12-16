using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.UI;

namespace RevitDwgExploder.Commands;

/// <summary>
/// Errores inesperados: en vez del aviso genérico de Revit ("no ha podido completar el comando externo"), se
/// muestra qué falló y se guarda el detalle en un archivo de texto para poder enviarlo.
/// </summary>
internal static class ErrorReport
{
	private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "EMASY-DWGTools-errores.txt");

	/// <summary>Guarda el error en el archivo de registro y devuelve una línea corta para el resumen.</summary>
	public static string Log(string context, Exception ex)
	{
		try
		{
			string version = typeof(ErrorReport).Assembly.GetName().Version?.ToString() ?? "?";
			File.AppendAllText(LogPath,
				$"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} · EMASY {version} · {context}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
		}
		catch (Exception)
		{
		}

		return $"{context}: {ex?.GetType().Name} – {ex?.Message}";
	}

	public static string FilePath => LogPath;

	/// <summary>Muestra un error que detuvo el comando.</summary>
	public static void Show(string title, string context, Exception ex)
	{
		Log(context, ex);
		try
		{
			var dialog = new TaskDialog(title)
			{
				MainInstruction = "El comando se detuvo por un error inesperado",
				MainContent = $"{ex.GetType().Name}: {ex.Message}\n\nNo se guardó ningún cambio parcial de la parte que falló. " +
					$"El detalle completo está en:\n{LogPath}\n(envíalo para poder corregirlo).",
				ExpandedContent = ex.ToString(),
				CommonButtons = TaskDialogCommonButtons.Close
			};
			dialog.Show();
		}
		catch (Exception)
		{
		}
	}

	/// <summary>Añade al resumen los errores que no detuvieron el proceso.</summary>
	public static string Summary(List<string> errors)
	{
		if (errors == null || errors.Count == 0)
		{
			return string.Empty;
		}

		return $"\n\nPartes con error que se omitieron ({errors.Count}):\n· " + string.Join("\n· ", errors.GetRange(0, Math.Min(6, errors.Count))) +
			(errors.Count > 6 ? "\n· …" : string.Empty) + $"\nDetalle en: {LogPath}";
	}
}
