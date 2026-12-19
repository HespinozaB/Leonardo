using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RevitAsBuilt.Commands;

namespace RevitAsBuilt.UI;

/// <summary>Lista de parámetros del membrete para agregar al cambio.</summary>
internal sealed class PickParamsDialog : Form
{
	private readonly List<ParamInfo> _all;
	private readonly HashSet<ParamInfo> _checked = new HashSet<ParamInfo>();
	private readonly TextBox _search = new TextBox();
	private readonly CheckedListBox _list = new CheckedListBox();
	private bool _filling;

	public PickParamsDialog(IEnumerable<ParamInfo> parameters)
	{
		_all = parameters.ToList();
		Text = "Elegir parámetros";
		StartPosition = FormStartPosition.CenterParent;
		Size = new Size(460, 520);
		MinimumSize = new Size(360, 360);
		Font = new Font("Segoe UI", 9f);
		ShowInTaskbar = false;
		MinimizeBox = false;
		MaximizeBox = false;

		_search.Dock = DockStyle.Top;
		_search.TextChanged += (s, e) => Fill();
		var searchRow = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 6, 8, 0) };
		searchRow.Controls.Add(_search);
		searchRow.Controls.Add(new Label { Text = "Buscar", Dock = DockStyle.Left, Width = 50, TextAlign = ContentAlignment.MiddleLeft });

		_list.Dock = DockStyle.Fill;
		_list.CheckOnClick = true;
		_list.IntegralHeight = false;
		_list.ItemCheck += (s, e) =>
		{
			if (!_filling && _list.Items[e.Index] is Item item)
			{
				if (e.NewValue == CheckState.Checked)
				{
					_checked.Add(item.Param);
				}
				else
				{
					_checked.Remove(item.Param);
				}
			}
		};
		var listHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
		listHost.Controls.Add(_list);

		var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 4, 8, 0) };
		var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
		var ok = new Button { Text = "Agregar", DialogResult = DialogResult.OK, Size = new Size(90, 28) };
		buttons.Controls.AddRange(new Control[] { cancel, ok });

		Controls.Add(listHost);
		Controls.Add(searchRow);
		Controls.Add(buttons);
		AcceptButton = ok;
		CancelButton = cancel;
		Fill();
	}

	public List<ParamInfo> Selected => _all.Where(_checked.Contains).ToList();

	private void Fill()
	{
		string filter = _search.Text.Trim();
		_filling = true;
		_list.BeginUpdate();
		_list.Items.Clear();
		foreach (ParamInfo p in _all.Where(p => filter.Length == 0 || (p.Name + " " + p.DisplayValue).IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0))
		{
			_list.Items.Add(new Item(p), _checked.Contains(p));
		}

		_list.EndUpdate();
		_filling = false;
	}

	private sealed class Item
	{
		public Item(ParamInfo param) => Param = param;

		public ParamInfo Param { get; }

		public override string ToString() =>
			Param.Name + (string.IsNullOrEmpty(Param.DisplayValue) ? string.Empty : "  =  " + Param.DisplayValue) + "   · " + Param.ScopeText;
	}
}
