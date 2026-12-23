using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using RevitSharedParams.Core;
using Form = System.Windows.Forms.Form;
using Panel = System.Windows.Forms.Panel;

namespace RevitSharedParams.UI;

internal enum CategoryMode
{
	Replace,
	Add,
	Remove
}

/// <summary>Lista de categorías vinculables con búsqueda y filtro; para varias filas permite reemplazar, añadir o quitar.</summary>
internal sealed class CategoryPickerForm : Form
{
	private readonly Catalog _catalog;

	private readonly HashSet<ElementId> _checked;

	private readonly TextBox _search = new() { PlaceholderText = "Buscar categoría…" };

	private readonly ComboBox _type = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };

	private readonly CheckedListBox _list = new() { CheckOnClick = true, IntegralHeight = false, Dock = DockStyle.Fill };

	private readonly RadioButton _replace = new() { Text = "Reemplazar", Checked = true, AutoSize = true };

	private readonly RadioButton _add = new() { Text = "Añadir", AutoSize = true };

	private readonly RadioButton _remove = new() { Text = "Quitar", AutoSize = true };

	private readonly Label _count = new() { AutoSize = true, ForeColor = System.Drawing.Color.DimGray };

	private List<Category> _shown = new();

	private bool _filling;

	public CategoryPickerForm(Catalog catalog, IEnumerable<ElementId> initial, int rowCount)
	{
		_catalog = catalog;
		_checked = new HashSet<ElementId>(initial);
		Text = rowCount > 1 ? $"Categorías · {rowCount} filas" : "Categorías";
		StartPosition = FormStartPosition.CenterParent;
		Size = new Size(460, 640);
		MinimumSize = new Size(380, 420);
		Font = new System.Drawing.Font("Segoe UI", 9f);
		ShowInTaskbar = false;
		MinimizeBox = false;

		_type.Items.AddRange(new object[] { "Todas", "Modelo", "Anotación", "Modelo analítico", "Marcadas" });
		_type.SelectedIndex = 0;

		var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(6, 6, 6, 0), WrapContents = false };
		_search.Width = 260;
		top.Controls.Add(_search);
		top.Controls.Add(_type);

		var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(6, 2, 6, 0), WrapContents = false };
		var all = new Button { Text = "Marcar visibles", AutoSize = true };
		var none = new Button { Text = "Desmarcar visibles", AutoSize = true };
		all.Click += (s, e) => SetShown(true);
		none.Click += (s, e) => SetShown(false);
		tools.Controls.Add(all);
		tools.Controls.Add(none);
		tools.Controls.Add(_count);

		var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
		var ok = new Button { Text = "Aceptar", DialogResult = DialogResult.OK, Width = 90 };
		var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Width = 90 };
		bottom.Controls.Add(cancel);
		bottom.Controls.Add(ok);
		if (rowCount > 1)
		{
			bottom.Controls.Add(_remove);
			bottom.Controls.Add(_add);
			bottom.Controls.Add(_replace);
		}

		var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 2, 6, 0) };
		middle.Controls.Add(_list);
		Controls.Add(middle);
		Controls.Add(tools);
		Controls.Add(top);
		Controls.Add(bottom);
		AcceptButton = ok;
		CancelButton = cancel;

		_search.TextChanged += (s, e) => Fill();
		_type.SelectedIndexChanged += (s, e) => Fill();
		_list.ItemCheck += (s, e) =>
		{
			if (_filling || e.Index < 0 || e.Index >= _shown.Count)
			{
				return;
			}

			if (e.NewValue == CheckState.Checked)
			{
				_checked.Add(_shown[e.Index].Id);
			}
			else
			{
				_checked.Remove(_shown[e.Index].Id);
			}

			BeginInvoke(new Action(UpdateCount));
		};
		Shown += (s, e) => _search.Focus();
		Fill();
	}

	public List<ElementId> Selected => _catalog.Categories.Where(c => _checked.Contains(c.Id)).Select(c => c.Id).ToList();

	public CategoryMode Mode => _add.Checked ? CategoryMode.Add : _remove.Checked ? CategoryMode.Remove : CategoryMode.Replace;

	private void Fill()
	{
		string search = Catalog.Normalize(_search.Text);
		_shown = _catalog.Categories.Where(c =>
		{
			if (search.Length > 0 && !Catalog.Normalize(c.Name).Contains(search))
			{
				return false;
			}

			return _type.SelectedIndex switch
			{
				1 => c.CategoryType == CategoryType.Model,
				2 => c.CategoryType == CategoryType.Annotation,
				3 => c.CategoryType == CategoryType.AnalyticalModel,
				4 => _checked.Contains(c.Id),
				_ => true
			};
		}).ToList();

		_filling = true;
		_list.BeginUpdate();
		_list.Items.Clear();
		foreach (Category c in _shown)
		{
			_list.Items.Add(c.Name, _checked.Contains(c.Id));
		}

		_list.EndUpdate();
		_filling = false;
		UpdateCount();
	}

	private void SetShown(bool value)
	{
		foreach (Category c in _shown)
		{
			if (value)
			{
				_checked.Add(c.Id);
			}
			else
			{
				_checked.Remove(c.Id);
			}
		}

		Fill();
	}

	private void UpdateCount() => _count.Text = $"{_checked.Count} marcada(s)";
}
