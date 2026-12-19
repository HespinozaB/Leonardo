using System;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace RevitAsBuilt;

public class App : IExternalApplication
{
	private const string TabName = "EMASY";

	public Result OnStartup(UIControlledApplication application)
	{
		try
		{
			application.CreateRibbonTab(TabName);
		}
		catch (Autodesk.Revit.Exceptions.ArgumentException)
		{
			// La pestaña ya existe (otro addin de EMASY la creó).
		}

		RibbonPanel panel = application.CreateRibbonPanel(TabName, "As-Built");
		panel.AddItem(new PushButtonData(
			"AsBuiltCommand",
			"Membrete" + Environment.NewLine + "As-Built",
			Assembly.GetExecutingAssembly().Location,
			"RevitAsBuilt.Commands.AsBuiltCommand")
		{
			ToolTip = "Pasa los planos a As-Built: cambia los parámetros del membrete (R01 → AB, fecha, descripción), " +
				"coloca el texto AS-BUILT con su tipo, oculta la tabla de control de cambios y las nubes de revisión. " +
				"Incluye vista previa (calca) antes de aplicar.",
			LargeImage = LoadIcon("RevitAsBuilt.asbuilt32.b64"),
			Image = LoadIcon("RevitAsBuilt.asbuilt16.b64"),
			AvailabilityClassName = "RevitAsBuilt.Commands.AsBuiltAvailability"
		});
		return Result.Succeeded;
	}

	public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

	/// <summary>Carga un PNG incrustado en la DLL como imagen del botón (null si falla: el botón queda sin icono).</summary>
	private static ImageSource LoadIcon(string resourceName)
	{
		try
		{
			// El PNG viaja como texto base64 incrustado en la DLL.
			using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
			if (source == null)
			{
				return null;
			}

			using var reader = new StreamReader(source);
			using var stream = new MemoryStream(Convert.FromBase64String(reader.ReadToEnd().Trim()));

			var image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = stream;
			image.EndInit();
			image.Freeze();
			return image;
		}
		catch (Exception)
		{
			return null;
		}
	}
}
