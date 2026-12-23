using System.Windows.Forms;
using Autodesk.Navisworks.Api.Plugins;
using EmasyNavisParams.UI;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace EmasyNavisParams;

/// <summary>Panel acoplable "Parámetros EMASY".</summary>
[Plugin(PaneId.Name, PaneId.Developer, DisplayName = "Parámetros EMASY", ToolTip = "Parámetros de tu lista y conjuntos automáticos")]
[DockPanePlugin(420, 640, FixedSize = false, AutoScroll = false, MinimumWidth = 300, MinimumHeight = 300)]
public sealed class ParamPanePlugin : DockPanePlugin
{
	public override Control CreateControlPane()
	{
		var pane = new ParamPane { Dock = DockStyle.Fill };
		pane.CreateControl();
		return pane;
	}

	public override void DestroyControlPane(Control pane) => pane?.Dispose();
}

/// <summary>Botón en "Complementos de herramientas" que muestra u oculta el panel.</summary>
[Plugin("EmasyParametrosBoton", PaneId.Developer, DisplayName = "Parámetros EMASY", ToolTip = "Muestra u oculta el panel de parámetros EMASY")]
[AddInPlugin(AddInLocation.AddIn)]
public sealed class ParamPaneToggle : AddInPlugin
{
	public override int Execute(params string[] parameters)
	{
		PluginRecord record = NwApp.Plugins.FindPlugin(PaneId.Name + "." + PaneId.Developer);
		if (record is DockPanePluginRecord && record.IsEnabled)
		{
			var pane = (DockPanePlugin)(record.LoadedPlugin ?? record.LoadPlugin());
			pane.Visible = !pane.Visible;
			if (pane.Visible)
			{
				pane.ActivatePane();
			}
		}

		return 0;
	}
}

internal static class PaneId
{
	public const string Name = "EmasyParametros";

	public const string Developer = "EMSY";
}
