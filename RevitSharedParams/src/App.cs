using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace RevitSharedParams;

public class App : IExternalApplication
{
	private const string TabName = "EMASY";

	private const string PanelName = "Parámetros";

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

		RibbonPanel panel = application.GetRibbonPanels(TabName).FirstOrDefault(p => p.Name == PanelName)
			?? application.CreateRibbonPanel(TabName, PanelName);
		panel.AddItem(new PushButtonData(
			"SharedParamsCommand",
			"Parámetros" + Environment.NewLine + "Compartidos",
			Assembly.GetExecutingAssembly().Location,
			"RevitSharedParams.Commands.SharedParamsCommand")
		{
			ToolTip = "Tabla tipo Excel para crear parámetros compartidos, activarlos (vincularlos al proyecto), " +
				"elegir categorías, tipo/ejemplar y grupo. Pega desde Excel, importa .xlsx/.csv y aplica todo de una vez.",
			LargeImage = LoadIcon("RevitSharedParams.sharedparams32.png"),
			Image = LoadIcon("RevitSharedParams.sharedparams16.png"),
			AvailabilityClassName = "RevitSharedParams.Commands.SharedParamsAvailability"
		});
		return Result.Succeeded;
	}

	public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

	private static ImageSource LoadIcon(string resourceName)
	{
		try
		{
			using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
			if (source == null)
			{
				return null;
			}

			var image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = source;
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
