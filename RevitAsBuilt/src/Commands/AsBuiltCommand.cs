using System;
using System.Collections.Generic;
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

		// La ventana es modal: mientras está abierta el comando sigue activo y puede usar la API (vista previa).
		using var form = new AsBuiltForm(info, (settings, sheetId) => AsBuiltEngine.Preview(doc, settings, sheetId));
		if (form.ShowDialog(new RevitWindow(commandData.Application.MainWindowHandle)) != DialogResult.OK || form.Settings == null)
		{
			return Result.Cancelled;
		}

		try
		{
			List<string> report = AsBuiltEngine.Apply(doc, form.Settings, out _);
			var dialog = new TaskDialog("EMASY · As-Built")
			{
				MainInstruction = $"Listo: {form.Settings.SheetIds.Count} hoja(s) pasadas a As-Built.",
				MainContent = report.Count == 0 ? "No había nada que cambiar." : "• " + string.Join("\n• ", report),
				FooterText = "Todo se hizo en una sola operación: Ctrl+Z lo deshace."
			};
			dialog.Show();
			return Result.Succeeded;
		}
		catch (Exception ex)
		{
			message = ex.Message;
			TaskDialog.Show("EMASY · As-Built", "No se pudo aplicar: " + ex.Message);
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
