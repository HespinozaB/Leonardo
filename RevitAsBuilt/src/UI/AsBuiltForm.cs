using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using RevitAsBuilt.Commands;
using Button = System.Windows.Forms.Button;
using CheckBox = System.Windows.Forms.CheckBox;
using Color = System.Drawing.Color;
using ComboBox = System.Windows.Forms.ComboBox;
using Control = System.Windows.Forms.Control;
using Font = System.Drawing.Font;
using Form = System.Windows.Forms.Form;
using Label = System.Windows.Forms.Label;
using Panel = System.Windows.Forms.Panel;
using Point = System.Drawing.Point;
using TextBox = System.Windows.Forms.TextBox;
using View = System.Windows.Forms.View;

namespace RevitAsBuilt.UI;

/// <summary>Callbacks hacia Revit (se ejecutan en el contexto del comando, con la ventana abierta).</summary>
internal sealed class RevitActions
{
	/// <summary>Tablas de las hojas (sin exportar nada).</summary>
	public Func<IList<ElementId>, List<SheetTable>> Tables;
	/// <summary>Informe de dónde sale cada revisión de la hoja (no cambia nada).</summary>
	public Func<ElementId, string> Diagnose;
	public Func<AsBuiltSettings, Action<string>, List<string>> Apply;
}

/// <summary>
/// Asistente en 4 pasos: 1 Hojas · 2 Membrete · 3 Ocultar · 4 Revisar y aplicar.
/// Sin vistas previas ni etiqueta: nada exporta imágenes, todo es inmediato.
/// </summary>
internal sealed class AsBuiltForm : Form
{
	private const int RevRows = 3;

	private static readonly string[] StepNames = { "Hojas", "Membrete", "Ocultar", "Revisar y aplicar" };
	private static readonly Color Accent = Color.FromArgb(0, 102, 204);

	private readonly ModelInfo _info;
	private readonly RevitActions _revit;
	private readonly Dictionary<ElementId, bool> _sheetChecked = new Dictionary<ElementId, bool>();
	private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };
	private int _step;

	// Estructura
	private readonly FlowLayoutPanel _stepBar = new FlowLayoutPanel();
	private readonly Panel _body = new Panel();
	private readonly Panel[] _pages = new Panel[4];
	private readonly Button _back = new Button();
	private readonly Button _next = new Button();
	private readonly Button _apply = new Button();
	private readonly Button _applyClose = new Button();
	private readonly Button _exportTemplate = new Button();
	private readonly Label _status = new Label();
	private readonly FlowLayoutPanel _templateBar = new FlowLayoutPanel();

	// 1 Hojas
	private readonly ComboBox _template = new ComboBox();
	private readonly TextBox _sheetSearch = new TextBox();
	private readonly ListView _sheets = new ListView();
	private bool _fillingSheets;

	// 2 Membrete
	private readonly DataGridView _changes = new DataGridView();

	// 4 Ocultar
	private readonly CheckBox _hidePrevious = new CheckBox();
	private readonly CheckBox _hideTables = new CheckBox();
	private readonly TextBox _tableCriterion = new TextBox();
	private readonly ListBox _tableList = new ListBox();
	private List<SheetTable> _tables = new List<SheetTable>();
	private string _tablesKey;

	// 5 Revisar
	private readonly TextBox _summary = new TextBox();

	public AsBuiltForm(ModelInfo info, RevitActions revit)
	{
		_info = info;
		_revit = revit;
		foreach (SheetInfo s in info.Sheets)
		{
			_sheetChecked[s.Id] = true;
		}

		BuildLayout();
		FillSheets();
		FillTemplates();
		AddRevisionRows();
		ShowStep(0);
	}

	/// <summary>true si se aplicó algo al modelo.</summary>
	public bool Applied { get; private set; }

	// ═════════════════════════════ Estructura ═════════════════════════════

	private void BuildLayout()
	{
		Text = $"EMASY · Membrete As-Built {typeof(AsBuiltForm).Assembly.GetName().Version.ToString(3)}  —  " + _info.DocumentTitle;
		StartPosition = FormStartPosition.CenterScreen;
		Size = new Size(1400, 860);
		MinimumSize = new Size(1050, 680);
		Font = new Font("Segoe UI", 9.5f);
		ShowInTaskbar = false;

		_stepBar.Dock = DockStyle.Top;
		_stepBar.Height = 44;
		_stepBar.Padding = new Padding(12, 10, 12, 0);
		_stepBar.BackColor = Color.FromArgb(245, 247, 250);

		_body.Dock = DockStyle.Fill;
		_pages[0] = BuildSheetsPage();
		_pages[1] = BuildTitleBlockPage();
		_pages[2] = BuildHidePage();
		_pages[3] = BuildReviewPage();
		foreach (Panel page in _pages)
		{
			page.Dock = DockStyle.Fill;
			page.Padding = new Padding(14, 10, 10, 10);
			_body.Controls.Add(page);
		}

		var bottom = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(12, 10, 12, 10), BackColor = Color.FromArgb(245, 247, 250) };
		var right = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false };
		var close = new Button { Text = "Cerrar", Size = new Size(96, 32), DialogResult = DialogResult.Cancel };
		_applyClose.Text = "Aplicar y cerrar";
		_applyClose.Size = new Size(130, 32);
		_applyClose.Click += (s, e) => DoApply(close: true);
		_apply.Text = "Aplicar";
		_apply.Size = new Size(96, 32);
		_apply.Click += (s, e) => DoApply(close: false);
		_next.Text = "Siguiente  ▶";
		_next.Size = new Size(120, 32);
		_next.Click += (s, e) => ShowStep(_step + 1);
		_back.Text = "◀  Atrás";
		_back.Size = new Size(96, 32);
		_back.Click += (s, e) => ShowStep(_step - 1);
		foreach (Button b in new[] { _next, _applyClose })
		{
			b.Font = new Font(Font, FontStyle.Bold);
			b.BackColor = Color.FromArgb(220, 235, 255);
		}

		right.Controls.AddRange(new Control[] { close, _applyClose, _apply, _next, _back });
		// Izquierda: plantilla / importar / exportar (paso 1) y exportar plantilla (último paso).
		var left = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, WrapContents = false };
		_templateBar.AutoSize = true;
		_templateBar.WrapContents = false;
		_templateBar.Margin = new Padding(0);
		_templateBar.Controls.Add(Caption("Plantilla"));
		_template.DropDownStyle = ComboBoxStyle.DropDownList;
		_template.Width = 200;
		_template.Margin = new Padding(0, 4, 0, 0);
		_template.SelectedIndexChanged += (s, e) =>
		{
			if (_template.SelectedItem is TemplateItem item && item.Path != null)
			{
				LoadTemplateFile(item.Path);
			}
		};
		_templateBar.Controls.Add(_template);
		_templateBar.Controls.Add(SmallButton("Importar…", (s, e) => ImportConfig()));
		_templateBar.Controls.Add(SmallButton("Exportar…", (s, e) => ExportConfig()));
		_tips.SetToolTip(_template, "Plantillas guardadas con \"Exportar plantilla\" en el último paso.");
		_exportTemplate.Text = "Exportar plantilla…";
		_exportTemplate.Size = new Size(140, 32);
		_exportTemplate.Click += (s, e) => ExportTemplate();
		left.Controls.Add(_templateBar);
		left.Controls.Add(_exportTemplate);
		_status.Dock = DockStyle.Fill;
		_status.TextAlign = ContentAlignment.MiddleRight;
		_status.ForeColor = Color.DimGray;
		bottom.Controls.Add(_status);
		bottom.Controls.Add(left);
		bottom.Controls.Add(right);

		Controls.Add(_body);
		Controls.Add(bottom);
		Controls.Add(_stepBar);
		CancelButton = close;
		Shown += (s, e) => ShowStep(_step);
	}

	private void ShowStep(int step)
	{
		if (step < 0 || step >= _pages.Length)
		{
			return;
		}

		if (step > 0 && _sheetChecked.Values.All(v => !v))
		{
			MessageBox.Show(this, "Marca al menos una hoja.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
			step = 0;
		}

		_step = step;
		for (int i = 0; i < _pages.Length; i++)
		{
			_pages[i].Visible = i == step;
		}

		_back.Visible = step > 0;
		_next.Visible = step < _pages.Length - 1;
		_apply.Visible = _applyClose.Visible = _exportTemplate.Visible = step == _pages.Length - 1;
		_templateBar.Visible = step == 0;
		AcceptButton = step == _pages.Length - 1 ? _applyClose : _next;

		_stepBar.Controls.Clear();
		for (int i = 0; i < StepNames.Length; i++)
		{
			int target = i;
			var label = new Label
			{
				Text = $"{i + 1}  {StepNames[i]}",
				AutoSize = true,
				Font = new Font(Font, i == step ? FontStyle.Bold : FontStyle.Regular),
				ForeColor = i == step ? Accent : i < step ? Color.Black : Color.Gray,
				Cursor = Cursors.Hand,
				Margin = new Padding(0, 2, 0, 0)
			};
			label.Click += (s, e) => ShowStep(target);
			_stepBar.Controls.Add(label);
			if (i < StepNames.Length - 1)
			{
				_stepBar.Controls.Add(new Label { Text = "  ›  ", AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(0, 2, 0, 0) });
			}
		}

		if (step == 2)
		{
			LoadTables();
		}

		if (step == 3)
		{
			_summary.Text = string.Join(Environment.NewLine, Summary());
		}
	}

	// ═════════════════════════════ 1 · Hojas ═════════════════════════════

	private Panel BuildSheetsPage()
	{
		var page = new Panel();

		var search = Row();
		search.Controls.Add(Caption("Buscar"));
		_sheetSearch.Width = 220;
		_sheetSearch.TextChanged += (s, e) => FillSheets();
		search.Controls.Add(_sheetSearch);
		search.Controls.Add(SmallButton("Todas", (s, e) => SetSheets(true)));
		search.Controls.Add(SmallButton("Ninguna", (s, e) => SetSheets(false)));
		search.Controls.Add(SmallButton("Solo la activa", (s, e) => OnlyActive()));

		_sheets.Dock = DockStyle.Fill;
		_sheets.View = View.Details;
		_sheets.CheckBoxes = true;
		_sheets.FullRowSelect = true;
		_sheets.GridLines = true;
		_sheets.HideSelection = false;
		_sheets.Columns.Add("Número", 110);
		_sheets.Columns.Add("Nombre", 420);
		_sheets.Columns.Add("Rev. actual", 100);
		_sheets.Columns.Add("Membrete", 360);
		_sheets.ItemChecked += (s, e) =>
		{
			if (!_fillingSheets && e.Item.Tag is SheetInfo info)
			{
				_sheetChecked[info.Id] = e.Item.Checked;
				UpdateStatus();
			}
		};

		page.Controls.Add(_sheets);
		page.Controls.Add(Spacer(6));
		page.Controls.Add(search);
		page.Controls.Add(Title("Hojas a pasar a As-Built"));
		return page;
	}

	private SheetInfo ActiveOrFirst() => _info.Sheets.FirstOrDefault(s => s.Id == _info.ActiveSheetId) ?? _info.Sheets.FirstOrDefault();

	private void FillSheets()
	{
		string filter = _sheetSearch.Text.Trim();
		_fillingSheets = true;
		_sheets.BeginUpdate();
		_sheets.Items.Clear();
		foreach (SheetInfo s in _info.Sheets)
		{
			if (filter.Length > 0 && (s.Number + " " + s.Name + " " + s.TitleBlock).IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0)
			{
				continue;
			}

			_sheets.Items.Add(new ListViewItem(new[] { s.Number, s.Name, s.RevNumber ?? string.Empty, s.TitleBlock }) { Tag = s, Checked = _sheetChecked[s.Id] });
		}

		_sheets.EndUpdate();
		_fillingSheets = false;
		UpdateStatus();
	}

	private void SetSheets(bool value)
	{
		foreach (ListViewItem item in _sheets.Items)
		{
			_sheetChecked[((SheetInfo)item.Tag).Id] = value;
		}

		FillSheets();
	}

	private void OnlyActive()
	{
		ElementId target = ActiveOrFirst()?.Id;
		foreach (ElementId id in _sheetChecked.Keys.ToList())
		{
			_sheetChecked[id] = id == target;
		}

		FillSheets();
	}

	private void UpdateStatus() => _status.Text = $"{_sheetChecked.Values.Count(v => v)} hoja(s) marcadas";

	// ═════════════════════════════ 2 · Membrete ═════════════════════════════

	private Panel BuildTitleBlockPage()
	{
		var page = new Panel();
		var note = new Label
		{
			Text = "Se agrega una revisión nueva a las hojas marcadas. En el paso 3 puedes ocultar las anteriores (R01, R02…).\n" +
				"Para cambiar otros datos del membrete: \"Elegir más parámetros\".",
			Dock = DockStyle.Top,
			Height = 40,
			ForeColor = Accent
		};

		_changes.Dock = DockStyle.Fill;
		StyleGrid(_changes);
		_changes.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "", Width = 30 });
		_changes.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Campo", Width = 130, ReadOnly = true });
		_changes.Columns.Add(new DataGridViewComboBoxColumn
		{
			HeaderText = "Valor actual",
			AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
			FillWeight = 55,
			DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox,
			FlatStyle = FlatStyle.Flat
		});
		_changes.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Valor nuevo", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 45 });
		_changes.Columns.Add(new DataGridViewButtonColumn { HeaderText = "", Width = 30, FlatStyle = FlatStyle.Flat });
		_changes.Columns[1].DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
		_changes.DataError += (s, e) => e.ThrowException = false;
		_changes.CurrentCellDirtyStateChanged += (s, e) =>
		{
			if (_changes.IsCurrentCellDirty && !(_changes.CurrentCell is DataGridViewTextBoxCell))
			{
				_changes.CommitEdit(DataGridViewDataErrorContexts.Commit);
			}
		};
		_changes.CellContentClick += (s, e) =>
		{
			if (e.RowIndex >= RevRows && e.ColumnIndex == 4)
			{
				_changes.Rows.RemoveAt(e.RowIndex);
			}
		};
		_tips.SetToolTip(_changes, "Valor actual: lo que hoy muestra el plano (se elige de la lista del modelo). Valor nuevo: lo que pasará a mostrar.");

		var tools = Row();
		tools.Dock = DockStyle.Bottom;
		tools.Height = 44;
		tools.Padding = new Padding(0, 8, 0, 0);
		tools.Controls.Add(SmallButton("+ Elegir más parámetros", (s, e) => PickMoreParams()));

		page.Controls.Add(_changes);
		page.Controls.Add(tools);
		page.Controls.Add(note);
		page.Controls.Add(Title("Nueva revisión"));
		return page;
	}

	/// <summary>Filas de la revisión nueva: solo el valor (no hay "valor actual": no se reemplaza nada).</summary>
	private void AddRevisionRows()
	{
		string[] fields = { "Rev N°", "Fecha", "Descripción" };
		string[] news = { "AB", "09/02/2027", "As Built" };
		for (int i = 0; i < RevRows; i++)
		{
			int row = _changes.Rows.Add(true, fields[i], null, news[i], string.Empty);
			DataGridViewRow r = _changes.Rows[row];
			r.Tag = i;
			r.Cells[2] = new DataGridViewTextBoxCell { Value = "nueva revisión" };
			r.Cells[2].ReadOnly = true;
			r.Cells[2].Style.ForeColor = Color.Gray;
			r.Cells[2].Style.Font = new Font(Font, FontStyle.Italic);
			r.Cells[4] = new DataGridViewTextBoxCell { Value = string.Empty };
			r.Cells[4].ReadOnly = true;
		}
	}

	private static void SetCombo(DataGridViewRow row, IEnumerable<string> values)
	{
		var cell = (DataGridViewComboBoxCell)row.Cells[2];
		cell.Items.Clear();
		foreach (string v in values)
		{
			cell.Items.Add(v);
		}

		cell.Value = cell.Items.Count > 0 ? cell.Items[0] : null;
	}

	private IEnumerable<ParamInfo> AddedParams() => _changes.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<ParamInfo>();

	private void AddParamRow(ParamInfo p)
	{
		if (AddedParams().Any(x => x.Key == p.Key))
		{
			return;
		}

		int row = _changes.Rows.Add(true, p.Name, null, string.Empty, "✕");
		_changes.Rows[row].Tag = p;
		_changes.Rows[row].Cells[1].ToolTipText = p.ScopeText + (p.Scope == ParamScope.MembreteTipo ? " (cambia en todas las hojas con ese membrete)" : string.Empty);
		SetCombo(_changes.Rows[row], p.Values.Count == 0 ? new[] { "(vacío)" } : p.Values.OrderBy(v => v));
	}

	private void PickMoreParams()
	{
		var used = new HashSet<string>(AddedParams().Select(p => p.Key));
		using var dialog = new PickParamsDialog(_info.Params.Where(p => !used.Contains(p.Key)));
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			dialog.Selected.ForEach(AddParamRow);
		}
	}

	// ═════════════════════════════ 3 · Ocultar ═════════════════════════════

	private Panel BuildHidePage()
	{
		var page = new Panel { AutoScroll = true };
		var grid = Grid();

		AddSection(grid, "Revisiones");
		_hidePrevious.Text = "Ocultar revisiones anteriores (solo dejar la revisión nueva)";
		_hidePrevious.AutoSize = true;
		_hidePrevious.Checked = true;
		AddRow(grid, null, _hidePrevious, null, null);
		AddHint(grid, "La tabla de revisiones queda solo con la nueva (R01, R02… se quitan de la hoja). También se ocultan nubes y etiquetas de revisión.");
		var diagnose = SmallButton("🔍  Diagnóstico de revisiones…", (s, e) => ShowDiagnosis());
		_tips.SetToolTip(diagnose, "Dice de dónde sale cada fila de la tabla de revisiones de la hoja activa (no cambia nada).");
		AddRow(grid, null, diagnose, null, null);

		AddSection(grid, "Tablas");
		_hideTables.Text = "Ocultar las tablas cuyo nombre contenga…";
		_hideTables.AutoSize = true;
		AddRow(grid, null, _hideTables, null, null);
		_tableCriterion.TextChanged += (s, e) =>
		{
			if (_tableCriterion.Focused && _tableCriterion.Text.Trim().Length > 0)
			{
				_hideTables.Checked = true;
			}

			RefreshTables();
		};
		_hideTables.CheckedChanged += (s, e) => RefreshTables();
		AddRow(grid, "Contiene", _tableCriterion, null, null);
		AddHint(grid, "Si el nombre de una tabla contiene este texto, se oculta (sin importar mayúsculas ni tildes). " +
			"Clic en la lista para tomar un nombre. ✖ = se oculta.");
		_tableList.Height = 110;
		_tableList.Dock = DockStyle.Fill;
		_tableList.IntegralHeight = false;
		_tableList.SelectionMode = SelectionMode.One;
		_tableList.Cursor = Cursors.Hand;
		_tableList.Click += (s, e) =>
		{
			if (_tableList.SelectedItem is TableItem item)
			{
				PickTable(item.Table);
			}
		};
		AddRow(grid, "En las hojas", _tableList, null, null);

		page.Controls.Add(grid);
		page.Controls.Add(Title("Ocultar elementos"));
		return page;
	}

	/// <summary>Muestra (y deja copiar) el diagnóstico de revisiones de la hoja activa, o de la primera marcada.</summary>
	private void ShowDiagnosis()
	{
		SheetInfo sheet = _info.Sheets.FirstOrDefault(x => x.Id == _info.ActiveSheetId)
			?? _info.Sheets.FirstOrDefault(x => _sheetChecked[x.Id]) ?? _info.Sheets.FirstOrDefault();
		if (sheet == null)
		{
			return;
		}

		string text;
		Cursor = Cursors.WaitCursor;
		try
		{
			text = _revit.Diagnose(sheet.Id);
		}
		catch (Exception ex)
		{
			text = "No se pudo hacer el diagnóstico: " + ex.Message;
		}
		finally
		{
			Cursor = Cursors.Default;
		}

		using var dialog = new Form
		{
			Text = "Diagnóstico de revisiones · " + sheet,
			Size = new Size(1000, 640),
			StartPosition = FormStartPosition.CenterParent,
			ShowInTaskbar = false,
			Font = Font
		};
		var box = new TextBox
		{
			Multiline = true,
			ReadOnly = true,
			ScrollBars = ScrollBars.Both,
			WordWrap = false,
			Dock = DockStyle.Fill,
			Font = new Font("Consolas", 9.5f),
			Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
			BackColor = Color.White
		};
		var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
		var close = new Button { Text = "Cerrar", Size = new Size(96, 30), DialogResult = DialogResult.Cancel };
		var copy = new Button { Text = "Copiar todo", Size = new Size(120, 30) };
		copy.Click += (s, e) =>
		{
			Clipboard.SetText(box.Text);
			copy.Text = "Copiado ✓";
		};
		bar.Controls.Add(close);
		bar.Controls.Add(copy);
		dialog.Controls.Add(box);
		dialog.Controls.Add(bar);
		dialog.CancelButton = close;
		dialog.ShowDialog(this);
	}

	private void PickTable(SheetTable table)
	{
		_tableCriterion.Text = table.Name;
		_hideTables.Checked = true;
		RefreshTables();
	}

	/// <summary>Nombres de las tablas de las hojas marcadas (instantáneo: no exporta ni mide nada).</summary>
	private void LoadTables()
	{
		List<ElementId> ids = _info.Sheets.Where(x => _sheetChecked[x.Id]).Select(x => x.Id).ToList();
		string key = string.Join(",", ids);
		if (key != _tablesKey)
		{
			try
			{
				_tables = _revit.Tables(ids);
				_tablesKey = key;
			}
			catch (Exception)
			{
				_tables = new List<SheetTable>();
			}
		}

		RefreshTables();
	}

	private sealed class TableItem
	{
		public SheetTable Table;
		public bool Hide;

		public override string ToString() => (Hide ? "✖  " : "     ") + Table + (Table.Sheets > 1 ? $"  · {Table.Sheets} hojas" : string.Empty);
	}

	private void RefreshTables()
	{
		_tableList.Items.Clear();
		foreach (SheetTable t in _tables)
		{
			bool hide = _hideTables.Checked && AsBuiltEngine.MatchesCriterion(t.Name, _tableCriterion.Text);
			_tableList.Items.Add(new TableItem { Table = t, Hide = hide });
		}

		if (_tableList.Items.Count == 0)
		{
			_tableList.Items.Add("(las hojas marcadas no tienen tablas)");
		}
	}

	// ═════════════════════════════ 4 · Revisar ═════════════════════════════

	private Panel BuildReviewPage()
	{
		var page = new Panel();
		_summary.Multiline = true;
		_summary.ReadOnly = true;
		_summary.Dock = DockStyle.Fill;
		_summary.BorderStyle = BorderStyle.None;
		_summary.BackColor = Color.White;
		_summary.ScrollBars = ScrollBars.Vertical;
		_summary.Font = new Font("Segoe UI", 10f);
		page.Controls.Add(_summary);
		page.Controls.Add(Title("Revisar y aplicar"));
		return page;
	}

	private List<string> Summary()
	{
		AsBuiltSettings s = BuildSettings();
		var lines = new List<string> { $"• Hojas: {s.SheetIds.Count}", string.Empty, "MEMBRETE" };
		if (s.Revision != null)
		{
			lines.Add($"   Revisión nueva:  {s.Revision.Number}  ·  {s.Revision.Date}  ·  {s.Revision.Description}" +
				(s.HidePreviousRevisions ? "  (las anteriores se ocultan)" : "  (las anteriores se mantienen)"));
		}

		foreach (ParamEdit e in s.Edits)
		{
			lines.Add($"   {e.Name}:  →  {e.Value}");
		}

		lines.Add(string.Empty);
		lines.Add("OCULTAR");
		if (s.HidePreviousRevisions)
		{
			lines.Add("   Revisiones anteriores (solo queda la nueva), con sus nubes y etiquetas");
		}

		if (s.HideTables && !string.IsNullOrWhiteSpace(s.TableCriterion))
		{
			lines.Add($"   Tablas que contienen \"{s.TableCriterion}\"");
		}

		lines.Add(string.Empty);
		lines.Add("Todo se aplica en una sola operación: Ctrl+Z lo deshace.");
		return lines;
	}

	private void DoApply(bool close)
	{
		AsBuiltSettings s = BuildSettings();
		if (s.SheetIds.Count == 0)
		{
			ShowStep(0);
			return;
		}

		Cursor = Cursors.WaitCursor;
		try
		{
			_apply.Enabled = _applyClose.Enabled = false;
			List<string> report = _revit.Apply(s, text =>
			{
				_status.Text = text;
				_status.Refresh();
			});
			Applied = true;

			// El modelo cambió: la lista de tablas guardada ya no sirve.
			_tablesKey = null;
			MessageBox.Show(this, $"Listo: {s.SheetIds.Count} hoja(s).\n\n• " + string.Join("\n• ", report) + "\n\nCtrl+Z lo deshace.",
				Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
			if (close)
			{
				DialogResult = DialogResult.OK;
				Close();
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo aplicar: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
		finally
		{
			Cursor = Cursors.Default;
			_apply.Enabled = _applyClose.Enabled = true;
			UpdateStatus();
		}
	}

	// ═════════════════════════════ Ajustes y plantillas ═════════════════════════════

	private AsBuiltSettings BuildSettings()
	{
		_changes.EndEdit();
		var s = new AsBuiltSettings
		{
			SheetIds = _info.Sheets.Where(x => _sheetChecked[x.Id]).Select(x => x.Id).ToList(),
			HidePreviousRevisions = _hidePrevious.Checked,
			HideClouds = _hidePrevious.Checked,
			HideCloudTags = _hidePrevious.Checked,
			HideTables = _hideTables.Checked,
			TableCriterion = _tableCriterion.Text.Trim()
		};

		foreach (DataGridViewRow row in _changes.Rows)
		{
			if (!(row.Cells[0].Value is bool on && on))
			{
				continue;
			}

			string value = (row.Cells[3].Value as string ?? string.Empty).Trim();
			if (row.Tag is int field)
			{
				s.Revision ??= new NewRevision();
				if (field == 0)
				{
					s.Revision.Number = value;
				}
				else if (field == 1)
				{
					s.Revision.Date = value;
				}
				else
				{
					s.Revision.Description = value;
				}
			}
			else if (row.Tag is ParamInfo p)
			{
				s.Edits.Add(new ParamEdit { Name = p.Name, Scope = p.Scope, Value = value });
			}
		}

		return s;
	}

	private AsBuiltTemplate ToTemplate()
	{
		AsBuiltSettings s = BuildSettings();
		string NewOf(int i) => (_changes.Rows[i].Cells[3].Value as string ?? string.Empty).Trim();
		bool On(int i) => _changes.Rows[i].Cells[0].Value is bool b && b;
		return new AsBuiltTemplate
		{
			NewRevNumber = NewOf(0),
			NewRevDate = NewOf(1),
			NewRevDescription = NewOf(2),
			UseRevNumber = On(0),
			UseRevDate = On(1),
			UseRevDescription = On(2),
			Edits = s.Edits,
			HidePreviousRevisions = s.HidePreviousRevisions,
			HideClouds = s.HideClouds,
			HideCloudTags = s.HideCloudTags,
			HideTables = s.HideTables,
			TableCriterion = s.TableCriterion
		};
	}

	private void FromTemplate(AsBuiltTemplate t)
	{
		string[] news = { t.NewRevNumber, t.NewRevDate, t.NewRevDescription };
		bool[] ons = { t.UseRevNumber, t.UseRevDate, t.UseRevDescription };
		for (int i = 0; i < RevRows; i++)
		{
			_changes.Rows[i].Cells[3].Value = news[i] ?? string.Empty;
			_changes.Rows[i].Cells[0].Value = ons[i];
		}

		for (int i = _changes.Rows.Count - 1; i >= RevRows; i--)
		{
			_changes.Rows.RemoveAt(i);
		}

		foreach (ParamEdit e in t.Edits ?? new List<ParamEdit>())
		{
			ParamInfo p = _info.Params.FirstOrDefault(x => x.Scope == e.Scope && x.Name == e.Name);
			if (p != null)
			{
				AddParamRow(p);
				_changes.Rows[_changes.Rows.Count - 1].Cells[3].Value = e.Value;
			}
		}

		_hidePrevious.Checked = t.HidePreviousRevisions;
		_hideTables.Checked = t.HideTables;
		_tableCriterion.Text = t.TableCriterion ?? string.Empty;
	}

	private void FillTemplates()
	{
		_template.Items.Clear();
		_template.Items.Add(new TemplateItem("(ninguna)", null));
		foreach (KeyValuePair<string, string> t in TemplateStore.List())
		{
			_template.Items.Add(new TemplateItem(t.Key, t.Value));
		}

		_template.SelectedIndex = 0;
	}

	private void LoadTemplateFile(string path)
	{
		try
		{
			FromTemplate(TemplateStore.Load(path));
			_status.Text = "Configuración cargada: " + Path.GetFileName(path);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo leer la configuración: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	private void ImportConfig()
	{
		using var dialog = new OpenFileDialog { Filter = TemplateStore.Filter, InitialDirectory = TemplateStore.Folder };
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			LoadTemplateFile(dialog.FileName);
		}
	}

	private void ExportConfig()
	{
		using var dialog = new SaveFileDialog { Filter = TemplateStore.Filter, FileName = "AsBuilt" + TemplateStore.Extension };
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			Save(dialog.FileName);
		}
	}

	private void ExportTemplate()
	{
		using var dialog = new SaveFileDialog
		{
			Filter = TemplateStore.Filter,
			InitialDirectory = TemplateStore.Folder,
			FileName = "Plantilla As-Built" + TemplateStore.Extension,
			Title = "Exportar plantilla"
		};
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			Save(dialog.FileName);
			FillTemplates();
		}
	}

	private void Save(string path)
	{
		try
		{
			TemplateStore.Save(path, ToTemplate());
			_status.Text = "Guardado: " + Path.GetFileName(path);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo guardar: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	// ═════════════════════════════ Utilidades de interfaz ═════════════════════════════

	private static NumericUpDown Number(decimal min, decimal max, int decimals, decimal value) => new NumericUpDown
	{
		Minimum = min,
		Maximum = max,
		DecimalPlaces = decimals,
		Increment = decimals == 0 ? 1 : 0.1m,
		Value = value,
		Width = 90
	};

	private static decimal Clamp(NumericUpDown n, double value) =>
		Math.Max(n.Minimum, Math.Min(n.Maximum, Math.Round((decimal)value, n.DecimalPlaces)));

	private static FlowLayoutPanel Row() => new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

	private static Panel Spacer(int height) => new Panel { Dock = DockStyle.Top, Height = height };

	private static Label Title(string text) => new Label
	{
		Text = text,
		Dock = DockStyle.Top,
		Height = 34,
		Font = new Font("Segoe UI Semibold", 13f),
		ForeColor = Color.FromArgb(30, 30, 30)
	};

	private static Label Caption(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(0, 7, 6, 0) };

	private static Button SmallButton(string text, EventHandler click)
	{
		var b = new Button { Text = text, AutoSize = true, Margin = new Padding(6, 2, 0, 0) };
		b.Click += click;
		return b;
	}

	/// <summary>Rejilla de 4 columnas: etiqueta | control | etiqueta | control.</summary>
	private static TableLayoutPanel Grid()
	{
		var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
		return grid;
	}

	private static void AddRow(TableLayoutPanel grid, string label1, Control control1, string label2, Control control2)
	{
		int row = grid.RowCount++;
		grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		if (control1 is TextBox || control1 is ComboBox || control1 is NumericUpDown || control1 is Button || control1 is ListBox)
		{
			control1.Dock = DockStyle.Fill;
		}

		if (control1 is CheckBox cb && cb.Appearance != Appearance.Button)
		{
			cb.AutoSize = true;
			cb.Margin = new Padding(3, 6, 3, 2);
		}

		if (label1 != null)
		{
			grid.Controls.Add(new Label { Text = label1, AutoSize = true, Margin = new Padding(3, 8, 3, 0) }, 0, row);
			grid.Controls.Add(control1, 1, row);
		}
		else
		{
			grid.Controls.Add(control1, 0, row);
			grid.SetColumnSpan(control1, control2 == null ? 4 : 2);
		}

		if (control2 == null)
		{
			if (label1 != null)
			{
				grid.SetColumnSpan(control1, 3);
			}

			return;
		}

		if (control2 is TextBox || control2 is ComboBox || control2 is NumericUpDown || control2 is Button)
		{
			control2.Dock = DockStyle.Fill;
		}

		if (label2 != null)
		{
			grid.Controls.Add(new Label { Text = label2, AutoSize = true, Margin = new Padding(12, 8, 3, 0) }, 2, row);
			grid.Controls.Add(control2, 3, row);
		}
		else
		{
			grid.Controls.Add(control2, 2, row);
			grid.SetColumnSpan(control2, 2);
		}
	}

	private static void AddSection(TableLayoutPanel grid, string title)
	{
		var label = new Label
		{
			Text = title,
			AutoSize = false,
			Height = 30,
			Dock = DockStyle.Fill,
			TextAlign = ContentAlignment.BottomLeft,
			Font = new Font("Segoe UI Semibold", 10f),
			ForeColor = Accent,
			Margin = new Padding(0, 10, 0, 2)
		};
		AddRow(grid, null, label, null, null);
	}

	private static void AddHint(TableLayoutPanel grid, string text)
	{
		var label = new Label { Text = text, AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(3, 0, 3, 6) };
		AddRow(grid, null, label, null, null);
	}

	private static void StyleGrid(DataGridView grid)
	{
		grid.AllowUserToAddRows = false;
		grid.AllowUserToDeleteRows = false;
		grid.AllowUserToResizeRows = false;
		grid.RowHeadersVisible = false;
		grid.BackgroundColor = Color.White;
		grid.BorderStyle = BorderStyle.FixedSingle;
		grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
		grid.EditMode = DataGridViewEditMode.EditOnEnter;
		grid.RowTemplate.Height = 30;
		grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
		grid.EnableHeadersVisualStyles = false;
		grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(245, 247, 250);
		grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.DimGray;
		grid.GridColor = Color.Gainsboro;
	}

	private sealed class TemplateItem
	{
		public TemplateItem(string name, string path)
		{
			Name = name;
			Path = path;
		}

		public string Name { get; }

		public string Path { get; }

		public override string ToString() => Name;
	}
}
