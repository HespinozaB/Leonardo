using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitSharedParams.Core;
using RevitSharedParams.UI;

namespace RevitSharedParams.Commands;

/// <summary>
/// Abre la tabla de parámetros compartidos como ventana modal: así "Aplicar" corre dentro del contexto del comando
/// y puede abrir transacciones directamente.
/// </summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class SharedParamsCommand : IExternalCommand
{
	public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
	{
		UIApplication app = commandData.Application;
		Document doc = app.ActiveUIDocument?.Document;
		if (doc == null)
		{
			return Result.Cancelled;
		}

		if (doc.IsFamilyDocument)
		{
			TaskDialog.Show("EMASY · Parámetros compartidos",
				"Esta herramienta trabaja con los parámetros del proyecto. Abre un proyecto (no una familia).");
			return Result.Cancelled;
		}

		try
		{
			var service = new SharedParamService(doc);
			using var form = new SharedParamsForm(service);
			form.ShowDialog(new WindowHandle(app.MainWindowHandle));
			return Result.Succeeded;
		}
		catch (Exception ex)
		{
			message = ex.Message;
			return Result.Failed;
		}
	}

	private sealed class WindowHandle : System.Windows.Forms.IWin32Window
	{
		public WindowHandle(IntPtr handle)
		{
			Handle = handle;
		}

		public IntPtr Handle { get; }
	}
}

public class SharedParamsAvailability : IExternalCommandAvailability
{
	public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) =>
		applicationData?.ActiveUIDocument != null;
}
