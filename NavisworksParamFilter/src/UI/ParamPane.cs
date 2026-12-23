using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Color = System.Drawing.Color;
using NwApp = Autodesk.Navisworks.Api.Application;

namespace EmasyNavisParams.UI;

/// <summary>
/// Panel con tres pestañas:
/// Propiedades (los parámetros de la lista para la selección actual), Lista (elegir cuáles mostrar)
/// y Conjuntos (un conjunto por cada valor de un parámetro, para Clash Detective).
/// </summary>
internal sealed class ParamPane : UserControl
{
	private const int MaxItemsForValues = 5000;

	private readonly Settings _settings = Settings.Load();

	private List<ParamEntry> _entries = new List<ParamEntry>();

	private Document _doc;

	private readonly Timer _refreshTimer = new Timer { Interval = 250 };

	// Propiedades
	private readonly Label _listInfo = new Label();

	private readonly Label _selectionInfo = new Label();

	private readonly CheckBox _hideEmpty = new CheckBox();

	private readonly DataGridView _props = NewGrid();

	// Lista
	private readonly TextBox _filter = new TextBox();

	private readonly CheckedListBox _checks = new CheckedListBox();

	private bool _fillingChecks;

	// Conjuntos
	private readonly ComboBox _setParam = new ComboBox();

	private readonly RadioButton _scopeAll = new RadioButton();

	private readonly RadioButton _scopeSelection = new RadioButton();

	private readonly CheckBox _searchSets = new CheckBox();

	private readonly TextBox _folder = new TextBox();

	private readonly DataGridView _values = NewGrid();

	private readonly Label _setsInfo = new Label();

	private List<ValueGroup> _groups = new List<ValueGroup>();

	public ParamPane()
	{
		Font = new Font("Segoe UI", 9f);
		BackColor = SystemColors.Window;

		var tabs = new TabControl { Dock = DockStyle.Fill };
		tabs.TabPages.Add(BuildPropertiesTab());
		tabs.TabPages.Add(BuildListTab());
		tabs.TabPages.Add(BuildSetsTab());
		Controls.Add(tabs);

		_refreshTimer.Tick += (s, e) =>
		{
			_refreshTimer.Stop();
			RefreshProperties();
		};

		LoadSavedList();
		NwApp.ActiveDocumentChanged += OnActiveDocumentChanged;
		AttachDocument(NwApp.ActiveDocument);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			NwApp.ActiveDocumentChanged -= OnActiveDocumentChanged;
			AttachDocument(null);
			_refreshTimer.Dispose();
		}

		base.Dispose(disposing);
	}

	// ================================================================ documento

	private void OnActiveDocumentChanged(object sender, EventArgs e) => AttachDocument(NwApp.ActiveDocument);

	private void AttachDocument(Document doc)
	{
		if (_doc != null)
		{
			_doc.CurrentSelection.Changed -= OnSelectionChanged;
		}

		_doc = doc;
		if (_doc != null)
		{
			_doc.CurrentSelection.Changed += OnSelectionChanged;
		}

		ScheduleRefresh();
	}

	private void OnSelectionChanged(object sender, EventArgs e) => ScheduleRefresh();

	private void ScheduleRefresh()
	{
		_refreshTimer.Stop();
		_refreshTimer.Start();
	}

	private List<ParamEntry> VisibleEntries() => _entries.Where(e => !_settings.Hidden.Contains(e.Key)).ToList();

	// ================================================================ pestaña Propiedades

	private TabPage BuildPropertiesTab()
	{
		var page = new TabPage("Propiedades") { Padding = new Padding(6) };

		var load = new Button { Text = "Cargar lista…", AutoSize = true };
		load.Click += (s, e) => ChooseList();
		var export = new Button { Text = "Exportar CSV…", AutoSize = true };
		export.Click += (s, e) => ExportCsv();
		_hideEmpty.Text = "Ocultar los que no tienen valor";
		_hideEmpty.AutoSize = true;
		_hideEmpty.Checked = _settings.HideEmpty;
		_hideEmpty.CheckedChanged += (s, e) =>
		{
			_settings.HideEmpty = _hideEmpty.Checked;
			_settings.Save();
			RefreshProperties();
		};

		var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
		buttons.Controls.AddRange(new Control[] { load, export, _hideEmpty });

		_listInfo.Dock = DockStyle.Top;
		_listInfo.AutoSize = true;
		_listInfo.ForeColor = Color.DimGray;
		_listInfo.Padding = new Padding(0, 4, 0, 2);
		_selectionInfo.Dock = DockStyle.Top;
		_selectionInfo.AutoSize = true;
		_selectionInfo.Padding = new Padding(0, 2, 0, 4);
		_selectionInfo.Font = new Font(Font, FontStyle.Bold);

		_props.Columns.Add("param", "Parámetro");
		_props.Columns.Add("value", "Valor");
		_props.Columns.Add("tab", "Pestaña");
		_props.Columns[0].FillWeight = 35;
		_props.Columns[1].FillWeight = 45;
		_props.Columns[2].FillWeight = 20;

		page.Controls.Add(_props);
		page.Controls.Add(_selectionInfo);
		page.Controls.Add(_listInfo);
		page.Controls.Add(buttons);
		return page;
	}

	private void RefreshProperties()
	{
		if (IsDisposed)
		{
			return;
		}

		_props.Rows.Clear();
		UpdateListInfo();
		if (_entries.Count == 0)
		{
			_selectionInfo.Text = "Carga una lista de parámetros (tabla CSV/TXT o parámetros compartidos de Revit).";
			return;
		}

		ModelItemCollection selected = _doc == null || _doc.IsClear ? new ModelItemCollection() : _doc.CurrentSelection.SelectedItems;
		if (selected.Count == 0)
		{
			_selectionInfo.Text = "Selecciona un elemento en el modelo.";
			return;
		}

		List<ModelItem> items = selected.Take(MaxItemsForValues).ToList();
		_selectionInfo.Text = selected.Count == 1
			? selected.First.DisplayName
			: $"{selected.Count} elementos seleccionados" + (selected.Count > items.Count ? $" (valores de los primeros {items.Count})" : "");

		foreach (ParamEntry entry in VisibleEntries())
		{
			var values = new HashSet<string>();
			string tab = null;
			int missing = 0;
			var lookup = new InheritedLookup(_doc, entry);
			foreach (ModelItem item in items)
			{
				FoundValue found = lookup.Find(item);
				if (found == null)
				{
					missing++;
					continue;
				}

				tab ??= found.Tab;
				values.Add(found.Text);
			}

			if (values.Count == 0 && _hideEmpty.Checked)
			{
				continue;
			}

			string text = values.Count == 0 ? "" : values.Count == 1 ? values.First() : $"‹{values.Count} valores distintos›";
			if (values.Count > 0 && missing > 0 && items.Count > 1)
			{
				text += $"  (sin el parámetro: {missing})";
			}

			int row = _props.Rows.Add(entry.Name, text, tab ?? "");
			if (values.Count == 0)
			{
				_props.Rows[row].DefaultCellStyle.ForeColor = Color.Gray;
			}
			else if (values.Count > 1)
			{
				_props.Rows[row].Cells[1].Style.ForeColor = Color.DarkOrange;
			}
		}
	}

	private void ExportCsv()
	{
		if (_doc == null || _doc.CurrentSelection.SelectedItems.Count == 0)
		{
			MessageBox.Show(this, "Selecciona primero los elementos a exportar.", "Parámetros EMASY", MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		using (var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "parametros.csv" })
		{
			if (dialog.ShowDialog(this) != DialogResult.OK)
			{
				return;
			}

			List<ParamEntry> columns = VisibleEntries();
			var csv = new StringBuilder();
			csv.AppendLine(string.Join(";", new[] { "Elemento" }.Concat(columns.Select(c => c.Name)).Select(Csv)));
			List<InheritedLookup> lookups = columns.Select(c => new InheritedLookup(_doc, c)).ToList();
			foreach (ModelItem item in _doc.CurrentSelection.SelectedItems)
			{
				IEnumerable<string> cells = lookups.Select(l => l.Find(item)?.Text ?? "");
				csv.AppendLine(string.Join(";", new[] { item.DisplayName }.Concat(cells).Select(Csv)));
			}

			File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
		}
	}

	private static string Csv(string s) =>
		s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

	// ================================================================ pestaña Lista

	private TabPage BuildListTab()
	{
		var page = new TabPage("Lista") { Padding = new Padding(6) };
		var help = new Label
		{
			Text = "Marca los parámetros que quieres ver. Se guardan para la próxima vez.",
			Dock = DockStyle.Top,
			AutoSize = true,
			ForeColor = Color.DimGray,
			Padding = new Padding(0, 0, 0, 4)
		};

		_filter.Dock = DockStyle.Top;
		_filter.TextChanged += (s, e) => FillChecks();
		SetCue(_filter, "Buscar parámetro…");

		var all = new Button { Text = "Todos", AutoSize = true };
		all.Click += (s, e) => SetAllVisible(true);
		var none = new Button { Text = "Ninguno", AutoSize = true };
		none.Click += (s, e) => SetAllVisible(false);
		var load = new Button { Text = "Cargar lista…", AutoSize = true };
		load.Click += (s, e) => ChooseList();
		var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
		buttons.Controls.AddRange(new Control[] { all, none, load });

		_checks.Dock = DockStyle.Fill;
		_checks.CheckOnClick = true;
		_checks.IntegralHeight = false;
		_checks.ItemCheck += (s, e) =>
		{
			if (_fillingChecks)
			{
				return;
			}

			var entry = (EntryItem)_checks.Items[e.Index];
			if (e.NewValue == CheckState.Checked)
			{
				_settings.Hidden.Remove(entry.Entry.Key);
			}
			else if (!_settings.Hidden.Contains(entry.Entry.Key))
			{
				_settings.Hidden.Add(entry.Entry.Key);
			}

			_settings.Save();
			FillSetParams();
			ScheduleRefresh();
		};

		page.Controls.Add(_checks);
		page.Controls.Add(_filter);
		page.Controls.Add(help);
		page.Controls.Add(buttons);
		return page;
	}

	private void FillChecks()
	{
		_fillingChecks = true;
		_checks.BeginUpdate();
		_checks.Items.Clear();
		string filter = _filter.Text.Trim();
		foreach (ParamEntry entry in _entries)
		{
			if (filter.Length > 0 && entry.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0 &&
				(entry.Group ?? "").IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0)
			{
				continue;
			}

			_checks.Items.Add(new EntryItem(entry), !_settings.Hidden.Contains(entry.Key));
		}

		_checks.EndUpdate();
		_fillingChecks = false;
	}

	private void SetAllVisible(bool visible)
	{
		foreach (EntryItem item in _checks.Items)
		{
			_settings.Hidden.Remove(item.Entry.Key);
			if (!visible)
			{
				_settings.Hidden.Add(item.Entry.Key);
			}
		}

		_settings.Save();
		FillChecks();
		FillSetParams();
		ScheduleRefresh();
	}

	private sealed class EntryItem
	{
		public EntryItem(ParamEntry entry)
		{
			Entry = entry;
		}

		public ParamEntry Entry { get; }

		public override string ToString() => Entry.Group == null ? Entry.Label : $"{Entry.Group}  ·  {Entry.Label}";
	}

	// ================================================================ pestaña Conjuntos

	private TabPage BuildSetsTab()
	{
		var page = new TabPage("Conjuntos") { Padding = new Padding(6) };

		var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

		_setParam.DropDownStyle = ComboBoxStyle.DropDownList;
		_setParam.Dock = DockStyle.Fill;
		_setParam.SelectedIndexChanged += (s, e) =>
		{
			if (_setParam.SelectedItem is EntryItem item)
			{
				_folder.Text = "EMASY - " + item.Entry.Name;
			}

			_groups.Clear();
			_values.Rows.Clear();
			_setsInfo.Text = "";
		};
		_folder.Dock = DockStyle.Fill;

		_scopeAll.Text = "Todo el modelo";
		_scopeAll.Checked = true;
		_scopeAll.AutoSize = true;
		_scopeSelection.Text = "Solo la selección actual";
		_scopeSelection.AutoSize = true;
		var scope = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
		scope.Controls.AddRange(new Control[] { _scopeAll, _scopeSelection });

		_searchSets.Text = "Conjuntos de búsqueda (se actualizan al cambiar el modelo)";
		_searchSets.Checked = true;
		_searchSets.AutoSize = true;

		layout.Controls.Add(new Label { Text = "Parámetro:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
		layout.Controls.Add(_setParam, 1, 0);
		layout.Controls.Add(new Label { Text = "Ámbito:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
		layout.Controls.Add(scope, 1, 1);
		layout.Controls.Add(new Label { Text = "Carpeta:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
		layout.Controls.Add(_folder, 1, 2);
		layout.Controls.Add(_searchSets, 0, 3);
		layout.SetColumnSpan(_searchSets, 2);

		var analyze = new Button { Text = "1. Analizar valores", AutoSize = true };
		analyze.Click += (s, e) => Analyze();
		var create = new Button { Text = "2. Crear conjuntos", AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
		create.Click += (s, e) => CreateSets();
		var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
		top.Controls.AddRange(new Control[] { analyze, create });

		var all = new Button { Text = "Marcar todos", AutoSize = true };
		all.Click += (s, e) => CheckAllValues(true);
		var none = new Button { Text = "Ninguno", AutoSize = true };
		none.Click += (s, e) => CheckAllValues(false);
		var select = new Button { Text = "Seleccionar en el modelo", AutoSize = true };
		select.Click += (s, e) => SelectChecked();
		var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
		bottom.Controls.AddRange(new Control[] { all, none, select });

		_values.ReadOnly = false;
		_values.Columns.Add(new DataGridViewCheckBoxColumn { Name = "use", HeaderText = "", FillWeight = 8 });
		_values.Columns.Add("value", "Valor");
		_values.Columns.Add("tab", "Pestaña");
		_values.Columns.Add("count", "Elementos");
		_values.Columns[1].FillWeight = 52;
		_values.Columns[2].FillWeight = 22;
		_values.Columns[3].FillWeight = 18;
		for (int i = 1; i < 4; i++)
		{
			_values.Columns[i].ReadOnly = true;
		}

		_values.CellDoubleClick += (s, e) =>
		{
			if (e.RowIndex >= 0 && e.RowIndex < _groups.Count && _doc != null)
			{
				_doc.CurrentSelection.CopyFrom(_groups[e.RowIndex].Items);
			}
		};

		_setsInfo.Dock = DockStyle.Bottom;
		_setsInfo.AutoSize = true;
		_setsInfo.ForeColor = Color.DimGray;
		_setsInfo.Padding = new Padding(0, 4, 0, 0);

		page.Controls.Add(_values);
		page.Controls.Add(top);
		page.Controls.Add(layout);
		page.Controls.Add(_setsInfo);
		page.Controls.Add(bottom);
		return page;
	}

	private void FillSetParams()
	{
		string previous = (_setParam.SelectedItem as EntryItem)?.Entry.Key;
		_setParam.BeginUpdate();
		_setParam.Items.Clear();
		foreach (ParamEntry entry in VisibleEntries())
		{
			int index = _setParam.Items.Add(new EntryItem(entry));
			if (entry.Key == previous)
			{
				_setParam.SelectedIndex = index;
			}
		}

		_setParam.EndUpdate();
		if (_setParam.SelectedIndex < 0 && _setParam.Items.Count > 0)
		{
			_setParam.SelectedIndex = 0;
		}
	}

	/// <summary>
	/// Null: todo el modelo. Si lo seleccionado está por debajo del elemento que tiene el parámetro (p. ej. la geometría),
	/// se usa ese elemento, porque la búsqueda solo mira hacia abajo.
	/// </summary>
	private ModelItemCollection Scope(ParamEntry entry)
	{
		if (!_scopeSelection.Checked)
		{
			return null;
		}

		var scope = new ModelItemCollection();
		var lookup = new InheritedLookup(_doc, entry);
		scope.AddRange(_doc.CurrentSelection.SelectedItems.Select(item => lookup.Find(item)?.Owner ?? item).Distinct());
		if (scope.Count == 0)
		{
			throw new InvalidOperationException("Has elegido \"Solo la selección actual\" pero no hay nada seleccionado.");
		}

		return scope;
	}

	private bool Ready(out ParamEntry entry)
	{
		entry = (_setParam.SelectedItem as EntryItem)?.Entry;
		if (_doc == null || _doc.IsClear)
		{
			Warn("Abre un modelo primero.");
			return false;
		}

		if (entry == null)
		{
			Warn("Carga una lista y elige un parámetro.");
			return false;
		}

		return true;
	}

	private void Analyze()
	{
		if (!Ready(out ParamEntry entry))
		{
			return;
		}

		try
		{
			Cursor = Cursors.WaitCursor;
			_groups = SetBuilder.Analyze(_doc, entry, Scope(entry));
			_values.Rows.Clear();
			foreach (ValueGroup group in _groups)
			{
				_values.Rows.Add(true, group.Text.Length == 0 ? "(vacío)" : group.Text, group.Tab, group.Items.Count);
			}

			_setsInfo.Text = _groups.Count == 0
				? $"Ningún elemento tiene \"{entry.Name}\"."
				: $"{_groups.Count} valores distintos en {_groups.Sum(g => g.Items.Count)} elementos. Doble clic en una fila para seleccionarlos.";
		}
		catch (Exception ex)
		{
			Warn(ex.Message);
		}
		finally
		{
			Cursor = Cursors.Default;
		}
	}

	private List<ValueGroup> CheckedGroups()
	{
		_values.EndEdit();
		var result = new List<ValueGroup>();
		for (int i = 0; i < _values.Rows.Count && i < _groups.Count; i++)
		{
			if (_values.Rows[i].Cells[0].Value is bool b && b)
			{
				result.Add(_groups[i]);
			}
		}

		return result;
	}

	private void CheckAllValues(bool value)
	{
		foreach (DataGridViewRow row in _values.Rows)
		{
			row.Cells[0].Value = value;
		}
	}

	private void SelectChecked()
	{
		if (_doc == null)
		{
			return;
		}

		var items = new ModelItemCollection();
		foreach (ValueGroup group in CheckedGroups())
		{
			items.AddRange(group.Items);
		}

		_doc.CurrentSelection.CopyFrom(items);
	}

	private void CreateSets()
	{
		if (!Ready(out ParamEntry entry))
		{
			return;
		}

		if (_groups.Count == 0)
		{
			Analyze();
		}

		List<ValueGroup> chosen = CheckedGroups();
		if (chosen.Count == 0)
		{
			Warn("Marca al menos un valor (o pulsa \"1. Analizar valores\").");
			return;
		}

		string folder = string.IsNullOrWhiteSpace(_folder.Text) ? "EMASY - " + entry.Name : _folder.Text.Trim();
		try
		{
			Cursor = Cursors.WaitCursor;
			int count = SetBuilder.Create(_doc, entry, chosen, folder, _searchSets.Checked, Scope(entry));
			_setsInfo.Text = $"Creados {count} conjuntos en la carpeta \"{folder}\" (ventana Conjuntos). " +
				"Úsalos en Clash Detective como Selección A / Selección B.";
		}
		catch (Exception ex)
		{
			Warn("No se pudieron crear los conjuntos: " + ex.Message);
		}
		finally
		{
			Cursor = Cursors.Default;
		}
	}

	// ================================================================ lista de parámetros

	private void ChooseList()
	{
		using (var dialog = new OpenFileDialog
		{
			Title = "Lista de parámetros",
			Filter = "Tabla o parámetros compartidos (*.txt;*.csv;*.tsv)|*.txt;*.csv;*.tsv|Todos los archivos (*.*)|*.*"
		})
		{
			if (dialog.ShowDialog(this) != DialogResult.OK)
			{
				return;
			}

			try
			{
				List<ParamEntry> entries = ParameterList.Load(dialog.FileName, out string kind);
				if (entries.Count == 0)
				{
					Warn("No se encontró ningún parámetro en el archivo.");
					return;
				}

				Directory.CreateDirectory(Settings.Folder);
				File.Copy(dialog.FileName, Settings.ListCopy, overwrite: true);
				_settings.SourceName = $"{Path.GetFileName(dialog.FileName)} ({kind})";
				_settings.Hidden.Clear();
				_settings.Save();
				SetEntries(entries);
			}
			catch (Exception ex)
			{
				Warn("No se pudo leer la lista: " + ex.Message);
			}
		}
	}

	private void LoadSavedList()
	{
		try
		{
			if (File.Exists(Settings.ListCopy))
			{
				SetEntries(ParameterList.Load(Settings.ListCopy, out _));
				return;
			}
		}
		catch (Exception)
		{
		}

		SetEntries(new List<ParamEntry>());
	}

	private void SetEntries(List<ParamEntry> entries)
	{
		_entries = entries;
		FillChecks();
		FillSetParams();
		ScheduleRefresh();
	}

	private void UpdateListInfo()
	{
		_listInfo.Text = _entries.Count == 0
			? "Sin lista cargada."
			: $"Lista: {_settings.SourceName ?? "guardada"} · {VisibleEntries().Count} de {_entries.Count} parámetros visibles";
	}

	// ================================================================ utilidades

	private void Warn(string message) =>
		MessageBox.Show(this, message, "Parámetros EMASY", MessageBoxButtons.OK, MessageBoxIcon.Warning);

	private static DataGridView NewGrid() => new DataGridView
	{
		Dock = DockStyle.Fill,
		AllowUserToAddRows = false,
		AllowUserToDeleteRows = false,
		AllowUserToResizeRows = false,
		ReadOnly = true,
		RowHeadersVisible = false,
		SelectionMode = DataGridViewSelectionMode.FullRowSelect,
		AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
		BackgroundColor = SystemColors.Window,
		BorderStyle = BorderStyle.None,
		ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
	};

	[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
	private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

	private static void SetCue(TextBox box, string text) =>
		box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501, (IntPtr)1, text);
}
