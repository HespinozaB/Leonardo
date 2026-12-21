using System;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAsBuilt.UI;

namespace RevitAsBuilt.Commands;

[Transaction(TransactionMode.Manual)]
public class AsBuiltCommand : IExternalCommand
{
	public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
	{
		UIDocument uidoc = commandData.Application.ActiveUIDocument;
		Document doc = uidoc?.Document;
		if (doc == null || doc.IsFamilyDocument)
		{
			TaskDialog.Show("EMASY · As-Built", "Abre un modelo de proyecto (no una familia).");
			return Result.Cancelled;
		}

		ModelInfo info = ModelReader.Read(doc, uidoc.ActiveView);
		if (info.Sheets.Count == 0)
		{
			TaskDialog.Show("EMASY · As-Built", "El modelo no tiene planos (hojas).");
			return Result.Cancelled;
		}

		// La ventana es modal: mientras está abierta el comando sigue activo y puede usar la API
		// (vista previa, ubicar parámetros y aplicar sin cerrar).
		var actions = new RevitActions
		{
			Preview = (settings, sheetId) => AsBuiltEngine.Preview(doc, settings, sheetId),
			Locate = (sheetId, candidates, progress) => AsBuiltEngine.LocateParameters(doc, sheetId, candidates, progress),
			Apply = (settings, progress) => AsBuiltEngine.Apply(doc, settings, out _, progress),
			Arrowheads = () => ModelReader.GetArrowheads(doc).Select(a => a.Name).Distinct().OrderBy(n => n).ToList()
		};

		try
		{
			using var form = new AsBuiltForm(info, actions);
			form.ShowDialog(new RevitWindow(commandData.Application.MainWindowHandle));
			return form.Applied ? Result.Succeeded : Result.Cancelled;
		}
		catch (Exception ex)
		{
			message = ex.Message;
			TaskDialog.Show("EMASY · As-Built", "Error: " + ex.Message);
			return Result.Failed;
		}
	}
}

public class AsBuiltAvailability : IExternalCommandAvailability
{
	public bool IsCommandAvailable(UIApplication app, CategorySet selectedCategories) =>
		app.ActiveUIDocument?.Document is Document doc && !doc.IsFamilyDocument;
}

internal sealed class RevitWindow : IWin32Window
{
	public RevitWindow(IntPtr handle) => Handle = handle;

	public IntPtr Handle { get; }
}
