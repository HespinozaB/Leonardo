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
	public Func<AsBuiltSettings, ElementId, PreviewResult> Preview;
	public Func<ElementId, IList<ParamInfo>, Action<int, int>, List<ParamLocation>> Locate;
	public Func<AsBuiltSettings, Action<string>, List<string>> Apply;
	public Func<List<string>> Arrowheads;
}

/// <summary>
/// Asistente en 5 pasos: 1 Hojas · 2 Membrete · 3 Etiqueta · 4 Ocultar · 5 Revisar y aplicar.
/// Desde el paso 2 la vista previa (calca) de la hoja está a la derecha: ahí se seleccionan parámetros, se mueve y
/// dimensiona la etiqueta y se eligen las tablas a ocultar.
/// </summary>
internal sealed class AsBuiltForm : Form
{
	private const double MmPerFoot = 304.8;
	private const int RevRows = 3;

	private static readonly string[] StepNames = { "Hojas", "Membrete", "Etiqueta", "Ocultar", "Revisar y aplicar" };
	private static readonly Color Accent = Color.FromArgb(0, 102, 204);

	private readonly ModelInfo _info;
	private readonly RevitActions _revit;
	private readonly Dictionary<ElementId, bool> _sheetChecked = new Dictionary<ElementId, bool>();
	private readonly Dictionary<ElementId, List<ParamLocation>> _locations = new Dictionary<ElementId, List<ParamLocation>>();
	private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };
	private int _step;

	// Estructura
	private readonly FlowLayoutPanel _stepBar = new FlowLayoutPanel();
	private readonly SplitContainer _split = new SplitContainer();
	private readonly Panel[] _pages = new Panel[5];
	private readonly Button _back = new Button();
	private readonly Button _next = new Button();
	private readonly Button _apply = new Button();
	private readonly Button _applyClose = new Button();
	private readonly Button _exportTemplate = new Button();
	private readonly Label _status = new Label();
	private readonly FlowLayoutPanel _templateBar = new FlowLayoutPanel();
	private readonly Button _goToText = new Button();
	private readonly List<KeyValuePair<string, PreviewResult>> _cache = new List<KeyValuePair<string, PreviewResult>>();

	// 1 Hojas
	private readonly ComboBox _template = new ComboBox();
	private readonly TextBox _sheetSearch = new TextBox();
	private readonly ListView _sheets = new ListView();
	private bool _fillingSheets;

	// 2 Membrete
	private readonly DataGridView _changes = new DataGridView();
	private readonly CheckBox _pickOnSheet = new CheckBox();

	// 3 Etiqueta
	private readonly CheckBox _placeText = new CheckBox();
	private readonly TextBox _text = new TextBox();
	private readonly NumericUpDown _size = Number(0.5m, 50m, 2, 3.5m);
	private readonly NumericUpDown _x = Number(-5000, 5000, 1, 0);
	private readonly NumericUpDown _y = Number(-5000, 5000, 1, 0);
	private readonly CheckBox _replaceText = new CheckBox();
	private readonly TextBox _typeName = new TextBox();
	private readonly ComboBox _font = new ComboBox();
	private readonly Button _color = new Button();
	private readonly CheckBox _bold = new CheckBox();
	private readonly CheckBox _italic = new CheckBox();
	private readonly CheckBox _underline = new CheckBox();
	private readonly NumericUpDown _widthFactor = Number(0.1m, 5m, 3, 0.9m);
	private readonly CheckBox _border = new CheckBox();
	private readonly ComboBox _background = new ComboBox();
	private readonly NumericUpDown _lineWeight = Number(1, 16, 0, 2);
	private readonly NumericUpDown _leaderOffset = Number(0, 20, 4, 0.05m);
	private readonly ComboBox _arrow = new ComboBox();
	private readonly NumericUpDown _tab = Number(0, 100, 2, 6);
	private Color _textColor = Color.Red;
	private bool _freePositionKnown;

	// 4 Ocultar
	private readonly CheckBox _hidePrevious = new CheckBox();
	private readonly CheckBox _showDrawings = new CheckBox();
	private readonly CheckBox _hideTables = new CheckBox();
	private readonly TextBox _tableCriterion = new TextBox();
	private readonly CheckBox _pickTable = new CheckBox();
	private readonly ListBox _tableList = new ListBox();
	private readonly CheckedListBox _yesNo = new CheckedListBox();
	private readonly List<CheckState> _yesNoInitial = new List<CheckState>();

	// 5 Revisar
	private readonly TextBox _summary = new TextBox();

	// Vista previa
	private readonly ComboBox _previewSheet = new ComboBox();
	private readonly ZoomPanel _zoom = new ZoomPanel();
	private readonly Label _previewInfo = new Label();
	private PreviewResult _lastPreview;
	private string _lastSignature;

	public AsBuiltForm(ModelInfo info, RevitActions revit)
	{
		_info = info;
		_revit = revit;
		foreach (SheetInfo s in info.Sheets)
		{
			_sheetChecked[s.Id] = true;
		}

		BuildLayout();
		LoadStyle(info.ExistingStyle ?? new TextStyleSettings());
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
		Text = $"EMASY · Membrete As-Built {typeof(AsBuiltForm).Assembly.GetName().Version.ToString(2)}  —  " + _info.DocumentTitle;
		StartPosition = FormStartPosition.CenterScreen;
		Size = new Size(1400, 860);
		MinimumSize = new Size(1050, 680);
		Font = new Font("Segoe UI", 9.5f);
		ShowInTaskbar = false;

		_stepBar.Dock = DockStyle.Top;
		_stepBar.Height = 44;
		_stepBar.Padding = new Padding(12, 10, 12, 0);
		_stepBar.BackColor = Color.FromArgb(245, 247, 250);

		_split.Dock = DockStyle.Fill;
		_split.FixedPanel = FixedPanel.Panel1;
		_pages[0] = BuildSheetsPage();
		_pages[1] = BuildTitleBlockPage();
		_pages[2] = BuildLabelPage();
		_pages[3] = BuildHidePage();
		_pages[4] = BuildReviewPage();
		foreach (Panel page in _pages)
		{
			page.Dock = DockStyle.Fill;
			page.Padding = new Padding(14, 10, 10, 10);
			_split.Panel1.Controls.Add(page);
		}

		_split.Panel2.Controls.Add(BuildPreviewPanel());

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

		Controls.Add(_split);
		Controls.Add(bottom);
		Controls.Add(_stepBar);
		CancelButton = close;
		Shown += (s, e) => ShowStep(_step);
		FormClosed += (s, e) =>
		{
			foreach (PreviewResult r in _cache.Select(c => c.Value).Distinct())
			{
				r.Image?.Dispose();
			}
		};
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

		// Paso 1 sin vista previa; desde el paso 2 la hoja ocupa la derecha.
		_split.Panel2Collapsed = step == 0;
		if (step > 0 && _split.Width > 700)
		{
			_split.SplitterDistance = Math.Min(560, _split.Width - 420);
		}

		_back.Visible = step > 0;
		_next.Visible = step < _pages.Length - 1;
		_apply.Visible = _applyClose.Visible = _exportTemplate.Visible = step == _pages.Length - 1;
		_templateBar.Visible = step == 0;
		_goToText.Visible = step == 2;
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

		_pickOnSheet.Checked = false;
		_pickTable.Checked = false;
		if (step == 4)
		{
			_summary.Text = string.Join(Environment.NewLine, Summary());
		}

		if (step > 0)
		{
			// Primero se pinta la página nueva y luego se genera la vista previa (así la ventana no queda a medio dibujar).
			if (IsHandleCreated)
			{
				BeginInvoke(new Action(() =>
				{
					if (_step == step)
					{
						EnsurePreview();
					}
				}));
			}
			else
			{
				EnsurePreview();
			}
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

	private SheetInfo PreviewSheet => _previewSheet.SelectedItem as SheetInfo ?? ActiveOrFirst();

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
			Text = "Se agrega una revisión nueva a las hojas marcadas. En el paso 4 puedes ocultar las anteriores (R01, R02…).\n" +
				"Para cambiar otros datos del membrete: \"Seleccionar en el plano\" o \"Elegir más parámetros\".",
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
				RefreshLocationOverlays();
			}
		};
		_tips.SetToolTip(_changes, "Valor actual: lo que hoy muestra el plano (se elige de la lista del modelo). Valor nuevo: lo que pasará a mostrar.");

		var tools = Row();
		tools.Dock = DockStyle.Bottom;
		tools.Height = 44;
		tools.Padding = new Padding(0, 8, 0, 0);
		tools.Controls.Add(SmallButton("+ Elegir más parámetros", (s, e) => PickMoreParams()));
		_pickOnSheet.Text = "⬚  Seleccionar en el plano";
		_pickOnSheet.Appearance = Appearance.Button;
		_pickOnSheet.AutoSize = true;
		_pickOnSheet.Margin = new Padding(8, 0, 0, 0);
		_pickOnSheet.CheckedChanged += (s, e) => OnPickOnSheet();
		tools.Controls.Add(_pickOnSheet);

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
			RefreshLocationOverlays();
		}
	}

	/// <summary>Herramienta de selección: ubica los parámetros en la hoja (una vez por hoja) y deja seleccionar con recuadro.</summary>
	private void OnPickOnSheet()
	{
		_zoom.SelectMode = _pickOnSheet.Checked && _step == 1;
		if (!_pickOnSheet.Checked || _step != 1)
		{
			RefreshOverlays();
			return;
		}

		SheetInfo sheet = PreviewSheet;
		if (sheet != null && !_locations.ContainsKey(sheet.Id))
		{
			Cursor = Cursors.WaitCursor;
			try
			{
				List<ParamInfo> candidates = _info.Params.Where(p => p.IsText && !string.IsNullOrWhiteSpace(p.DisplayValue)).ToList();
				_locations[sheet.Id] = _revit.Locate(sheet.Id, candidates, (done, total) =>
				{
					_previewInfo.Text = $"Ubicando los parámetros en el plano… paso {done} de {total}";
					_previewInfo.Refresh();
				});
				_previewInfo.Text = $"{_locations[sheet.Id].Count} parámetro(s) ubicados. Encierra con un recuadro (o haz clic) los que quieras cambiar.";
			}
			catch (Exception ex)
			{
				_previewInfo.Text = "No se pudieron ubicar los parámetros: " + ex.Message;
				_locations[sheet.Id] = new List<ParamLocation>();
			}
			finally
			{
				Cursor = Cursors.Default;
			}
		}

		RefreshOverlays();
	}

	private void OnAreaSelected(RectangleF area)
	{
		if (_step != 1 || _lastPreview?.Image == null || !_locations.TryGetValue(PreviewSheet.Id, out List<ParamLocation> list))
		{
			return;
		}

		int added = 0;
		foreach (ParamLocation loc in list.Where(l => ToPixels(l.MinX, l.MinY, l.MaxX, l.MaxY).IntersectsWith(area)))
		{
			if (!AddedParams().Any(p => p.Key == loc.Param.Key))
			{
				AddParamRow(loc.Param);
				added++;
			}
		}

		_previewInfo.Text = added > 0 ? $"{added} parámetro(s) agregados al cambio." : "No hay parámetros nuevos en esa zona.";
		RefreshLocationOverlays();
	}

	// ═════════════════════════════ 3 · Etiqueta ═════════════════════════════

	private Panel BuildLabelPage()
	{
		var page = new Panel { AutoScroll = true };
		var grid = Grid();

		_placeText.Text = "Colocar etiqueta AS-BUILT";
		_placeText.Checked = true;
		_placeText.AutoSize = true;
		_placeText.Font = new Font(Font, FontStyle.Bold);
		_placeText.CheckedChanged += (s, e) => RefreshOverlays();
		AddRow(grid, null, _placeText, null, null);
		AddHint(grid, "Arrástrala en el plano a donde quieras; la esquina rosa cambia el tamaño.");

		_text.Text = "AS-BUILT";
		_size.Font = new Font(Font, FontStyle.Bold);
		AddRow(grid, "Texto", _text, "Tamaño (mm)", _size);
		AddRow(grid, "X (mm)", _x, "Y (mm)", _y);
		_tips.SetToolTip(_x, "Esquina superior izquierda de la etiqueta, desde la esquina inferior izquierda del membrete.");
		_tips.SetToolTip(_y, "Esquina superior izquierda de la etiqueta, desde la esquina inferior izquierda del membrete.");
		_x.ValueChanged += (s, e) => _freePositionKnown |= _x.Focused;
		_y.ValueChanged += (s, e) => _freePositionKnown |= _y.Focused;
		_replaceText.Text = "Reemplazar la etiqueta que ya tenga la hoja";
		_replaceText.Checked = true;
		AddRow(grid, null, _replaceText, null, null);

		AddSection(grid, "Formato");
		_font.DropDownStyle = ComboBoxStyle.DropDown;
		_font.Items.Add("@Arial Unicode MS");
		using (var fonts = new InstalledFontCollection())
		{
			_font.Items.AddRange(fonts.Families.Select(x => (object)x.Name).ToArray());
		}

		_tips.SetToolTip(_font, "Las fuentes con @ son de escritura vertical: si el texto sale girado usa Arial.");
		_color.TextAlign = ContentAlignment.MiddleLeft;
		_color.Click += (s, e) => PickColor();
		AddRow(grid, "Fuente", _font, "Color", _color);
		_bold.Text = "N";
		_italic.Text = "K";
		_underline.Text = "S";
		_bold.Font = new Font(Font, FontStyle.Bold);
		_italic.Font = new Font(Font, FontStyle.Italic);
		_underline.Font = new Font(Font, FontStyle.Underline);
		var styles = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
		foreach (CheckBox c in new[] { _bold, _italic, _underline })
		{
			c.Appearance = Appearance.Button;
			c.Size = new Size(30, 26);
			c.TextAlign = ContentAlignment.MiddleCenter;
			styles.Controls.Add(c);
		}

		_tips.SetToolTip(styles, "Negrita · Cursiva · Subrayado");
		AddRow(grid, "Estilo", styles, "Factor anchura", _widthFactor);
		_border.Text = "Sí";
		_background.DropDownStyle = ComboBoxStyle.DropDownList;
		_background.Items.AddRange(new object[] { "Transparente", "Opaco" });
		AddRow(grid, "Borde", _border, "Fondo", _background);
		AddRow(grid, "Grosor línea", _lineWeight, "Desfase (mm)", _leaderOffset);
		_arrow.DropDownStyle = ComboBoxStyle.DropDown;
		_arrow.DropDown += (s, e) => LoadArrowheads();
		AddRow(grid, "Flecha", _arrow, "Tabulación (mm)", _tab);
		AddRow(grid, "Tipo de texto", _typeName, null, null);

		page.Controls.Add(grid);
		page.Controls.Add(Title("Etiqueta AS-BUILT"));
		return page;
	}

	private bool _arrowsLoaded;

	/// <summary>Las puntas de flecha se leen del modelo solo cuando se abre la lista.</summary>
	private void LoadArrowheads()
	{
		if (_arrowsLoaded || _revit.Arrowheads == null)
		{
			return;
		}

		_arrowsLoaded = true;
		string current = _arrow.Text;
		_arrow.Items.AddRange(_revit.Arrowheads().Cast<object>().ToArray());
		_arrow.Text = current;
	}

	private void LoadStyle(TextStyleSettings s)
	{
		_typeName.Text = s.TypeName;
		_textColor = s.Color;
		UpdateColorButton();
		_lineWeight.Value = Clamp(_lineWeight, s.LineWeight);
		_background.SelectedIndex = s.Transparent ? 0 : 1;
		_border.Checked = s.ShowBorder;
		_leaderOffset.Value = Clamp(_leaderOffset, s.LeaderOffsetMm);
		_arrow.Text = s.ArrowheadName;
		_font.Text = s.Font;
		_size.Value = Clamp(_size, s.SizeMm);
		_tab.Value = Clamp(_tab, s.TabMm);
		_bold.Checked = s.Bold;
		_italic.Checked = s.Italic;
		_underline.Checked = s.Underline;
		_widthFactor.Value = Clamp(_widthFactor, s.WidthFactor);
	}

	private TextStyleSettings ReadStyle() => new TextStyleSettings
	{
		TypeName = _typeName.Text.Trim(),
		Color = _textColor,
		LineWeight = (int)_lineWeight.Value,
		Transparent = _background.SelectedIndex == 0,
		ShowBorder = _border.Checked,
		LeaderOffsetMm = (double)_leaderOffset.Value,
		ArrowheadName = _arrow.Text.Trim(),
		Font = _font.Text.Trim(),
		SizeMm = (double)_size.Value,
		TabMm = (double)_tab.Value,
		Bold = _bold.Checked,
		Italic = _italic.Checked,
		Underline = _underline.Checked,
		WidthFactor = (double)_widthFactor.Value
	};

	private void PickColor()
	{
		using var dialog = new ColorDialog { Color = _textColor, FullOpen = true };
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			_textColor = dialog.Color;
			UpdateColorButton();
		}
	}

	private void UpdateColorButton()
	{
		_color.Text = _textColor.R == 255 && _textColor.G == 0 && _textColor.B == 0 ? "■ Rojo" : $"■ {_textColor.R},{_textColor.G},{_textColor.B}";
		_color.ForeColor = _textColor;
	}

	private void OnTextMoved(RectangleF rect)
	{
		if (_lastPreview?.Image == null)
		{
			return;
		}

		SetFreePosition(_lastPreview, rect);
		RunPreview(keepView: true);
	}

	private void OnTextResized(float factor)
	{
		_size.Value = Clamp(_size, (double)_size.Value * factor);
		RunPreview(keepView: true);
	}

	private void SetFreePosition(PreviewResult r, RectangleF rectPx)
	{
		double left = r.MinX + rectPx.X / PxPerFootX(r);
		double top = r.MaxY - rectPx.Y / PxPerFootY(r);
		_x.Value = Clamp(_x, (left - r.TbMinX) * MmPerFoot);
		_y.Value = Clamp(_y, (top - r.TbMinY) * MmPerFoot);
		_freePositionKnown = true;
	}

	// ═════════════════════════════ 4 · Ocultar ═════════════════════════════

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
		_pickTable.Text = "⬚  Elegir en el plano";
		_pickTable.Appearance = Appearance.Button;
		_pickTable.AutoSize = true;
		_pickTable.CheckedChanged += (s, e) => RefreshOverlays();
		AddRow(grid, "Contiene", _tableCriterion, null, _pickTable);
		AddHint(grid, "Si el nombre de una tabla contiene este texto, se oculta (sin importar mayúsculas ni tildes). " +
			"Para tomar un nombre: clic en la tabla del plano o en la lista. ✖ = se oculta.");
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
		AddRow(grid, "En la hoja", _tableList, null, null);

		if (_info.YesNoParams.Count > 0)
		{
			AddSection(grid, "Visibilidad del membrete");
			_yesNo.CheckOnClick = true;
			_yesNo.IntegralHeight = false;
			_yesNo.Height = 120;
			_yesNo.Dock = DockStyle.Fill;
			foreach (ParamInfo p in _info.YesNoParams)
			{
				CheckState state = p.Values.Count > 1 ? CheckState.Indeterminate : p.Values.Contains("Sí") ? CheckState.Checked : CheckState.Unchecked;
				_yesNo.Items.Add(new YesNoItem(p), state);
				_yesNoInitial.Add(state);
			}

			_tips.SetToolTip(_yesNo, "Marcado = visible. Solo se cambian los que toques.");
			AddRow(grid, null, _yesNo, null, null);
		}

		page.Controls.Add(grid);
		page.Controls.Add(Title("Ocultar elementos"));
		return page;
	}

	private void OnTableClicked(Overlay overlay)
	{
		if (_step == 3 && overlay.Tag is SheetTable table)
		{
			PickTable(table);
		}
		else if (_step == 1 && overlay.Tag is ParamLocation loc)
		{
			AddParamRow(loc.Param);
			RefreshLocationOverlays();
		}
	}

	private void PickTable(SheetTable table)
	{
		_tableCriterion.Text = table.Name;
		_hideTables.Checked = true;
		_previewInfo.Text = $"Se ocultan las tablas cuyo nombre contiene \"{table.Name}\"." +
			(table.IsTitleBlockRevision ? " Es la tabla de revisiones del membrete: se vacía en todas las hojas con ese membrete." : string.Empty);
		RefreshTables();
	}

	private void OnEmptyClicked()
	{
		if (_step == 3 && _pickTable.Checked)
		{
			_previewInfo.Text = "Ahí no hay una tabla de Revit: suele ser parte del dibujo del membrete. " +
				"Elígela en la lista \"En la hoja\" o usa \"Visibilidad del membrete\".";
		}
	}

	private sealed class TableItem
	{
		public SheetTable Table;
		public bool Hide;

		public override string ToString() => (Hide ? "✖  " : "     ") + Table + (Table.HasBox ? string.Empty : "  · no se ve en la vista previa");
	}

	private void RefreshTables()
	{
		_tableList.Items.Clear();
		foreach (SheetTable t in _lastPreview?.Tables ?? new List<SheetTable>())
		{
			bool hide = _hideTables.Checked && AsBuiltEngine.MatchesCriterion(t.Name, _tableCriterion.Text);
			_tableList.Items.Add(new TableItem { Table = t, Hide = hide });
		}

		if (_tableList.Items.Count == 0)
		{
			_tableList.Items.Add("(la hoja no tiene tablas)");
		}

		RefreshOverlays();
	}

	// ═════════════════════════════ 5 · Revisar ═════════════════════════════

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
		lines.Add("ETIQUETA");
		lines.Add(s.PlaceText ? $"   \"{s.Text}\"  {s.Style.SizeMm:0.##} mm  en X {s.XMm:0.#} · Y {s.YMm:0.#} mm" : "   (no se coloca)");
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

		if (s.YesNo.Count > 0)
		{
			lines.Add($"   Visibilidad del membrete: {s.YesNo.Count} cambio(s)");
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

			// El modelo cambió: las vistas previas y ubicaciones guardadas ya no sirven.
			foreach (PreviewResult r in _cache.Select(c => c.Value).Distinct().Where(r => !ReferenceEquals(r, _lastPreview)))
			{
				r.Image?.Dispose();
			}

			_cache.Clear();
			_locations.Clear();
			_lastSignature = null;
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

	// ═════════════════════════════ Vista previa ═════════════════════════════

	private Control BuildPreviewPanel()
	{
		var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
		var top = Row();
		top.Controls.Add(Caption("Hoja"));
		_previewSheet.DropDownStyle = ComboBoxStyle.DropDownList;
		_previewSheet.Width = 280;
		_previewSheet.Items.AddRange(_info.Sheets.Cast<object>().ToArray());
		_previewSheet.SelectedItem = ActiveOrFirst();
		_previewSheet.SelectedIndexChanged += (s, e) =>
		{
			if (_step > 0)
			{
				EnsurePreview();
			}
		};
		top.Controls.Add(_previewSheet);
		var run = SmallButton("⟳ Actualizar", (s, e) => RunPreview(keepView: true));
		run.Font = new Font(Font, FontStyle.Bold);
		top.Controls.Add(run);
		_showDrawings.Text = "Ver dibujos (lento)";
		_showDrawings.AutoSize = true;
		_showDrawings.Margin = new Padding(8, 6, 0, 0);
		_tips.SetToolTip(_showDrawings, "Sin marcar, las vistas de la hoja se muestran como recuadros grises: la vista previa es mucho más rápida.");
		_showDrawings.CheckedChanged += (s, e) =>
		{
			if (_step > 0)
			{
				EnsurePreview();
			}
		};
		top.Controls.Add(_showDrawings);
		_goToText.Text = "Ir a la etiqueta";
		_goToText.AutoSize = true;
		_goToText.Margin = new Padding(6, 2, 0, 0);
		_goToText.Click += (s, e) => ZoomToText();
		top.Controls.Add(_goToText);
		top.Controls.Add(SmallButton("Ajustar", (s, e) => _zoom.FitToView()));

		_zoom.Dock = DockStyle.Fill;
		_zoom.EmptyText = "Generando la vista previa…";
		_zoom.MarkerMoved += OnTextMoved;
		_zoom.MarkerResized += OnTextResized;
		_zoom.AreaSelected += OnAreaSelected;
		_zoom.OverlayClicked += OnTableClicked;
		_zoom.EmptyClicked += OnEmptyClicked;
		_previewInfo.Dock = DockStyle.Bottom;
		_previewInfo.Height = 26;
		_previewInfo.TextAlign = ContentAlignment.MiddleLeft;
		_previewInfo.ForeColor = Color.DimGray;

		panel.Controls.Add(_zoom);
		panel.Controls.Add(_previewInfo);
		panel.Controls.Add(top);
		return panel;
	}

	/// <summary>
	/// Lo que se muestra en cada paso: Membrete = solo cambios del membrete (sin etiqueta); Etiqueta = + etiqueta;
	/// Ocultar y Revisar = todo.
	/// </summary>
	private AsBuiltSettings PreviewSettings()
	{
		AsBuiltSettings s = BuildSettings();
		s.PreviewDrawings = _showDrawings.Checked;
		if (_step <= 1)
		{
			s.PlaceText = false;
		}

		if (_step <= 2)
		{
			s.HidePreviousRevisions = s.HideClouds = s.HideCloudTags = s.HideTables = false;
			s.YesNo = new List<YesNoEdit>();
		}

		return s;
	}

	private string PreviewSignature() =>
		PreviewSheet?.Id + "|" + Math.Min(_step, 3) + "|" + _showDrawings.Checked + "|" + TemplateStore.Signature(ToTemplate());

	/// <summary>Muestra la vista previa del paso: la toma de la memoria si ya se generó con los mismos ajustes.</summary>
	private void EnsurePreview()
	{
		string signature = PreviewSignature();
		if (signature == _lastSignature && _lastPreview?.Image != null)
		{
			RefreshOverlays();
			return;
		}

		PreviewResult cached = _cache.Where(c => c.Key == signature).Select(c => c.Value).FirstOrDefault();
		if (cached != null)
		{
			Show(cached, signature, keepView: true);
			return;
		}

		RunPreview(keepView: _lastPreview?.Image != null);
	}

	private void RunPreview(bool keepView)
	{
		SheetInfo sheet = PreviewSheet;
		if (sheet == null)
		{
			return;
		}

		AsBuiltSettings settings = PreviewSettings();
		Cursor = Cursors.WaitCursor;
		_previewInfo.Text = "Generando vista previa de " + sheet + "…";
		Refresh(); // que la ventana se pinte completa antes de que Revit trabaje
		try
		{
			PreviewResult result = _revit.Preview(settings, sheet.Id);

			// La primera vez la posición libre parte de donde quedó la etiqueta (arriba a la derecha).
			if (!_freePositionKnown && result.Image != null && TextRect(result) is RectangleF rect)
			{
				SetFreePosition(result, rect);
			}

			string signature = PreviewSignature();
			_cache.Add(new KeyValuePair<string, PreviewResult>(signature, result));
			while (_cache.Count > 5)
			{
				// Se libera la más antigua (si no es la que se está mostrando).
				PreviewResult oldest = _cache[0].Value;
				_cache.RemoveAt(0);
				if (!ReferenceEquals(oldest, _lastPreview) && !_cache.Any(c => ReferenceEquals(c.Value, oldest)))
				{
					oldest.Image?.Dispose();
				}
			}

			Show(result, signature, keepView);
		}
		catch (Exception ex)
		{
			_previewInfo.Text = "No se pudo generar la vista previa: " + ex.Message;
		}
		finally
		{
			Cursor = Cursors.Default;
		}
	}

	private void Show(PreviewResult result, string signature, bool keepView)
	{
		SheetInfo sheet = PreviewSheet;
		bool sameSheet = _lastPreview != null && _lastSignature?.StartsWith(sheet.Id + "|") == true;
		_lastPreview = result;
		_lastSignature = signature;
		if (keepView && sameSheet)
		{
			_zoom.ReplaceImage(result.Image);
		}
		else
		{
			_zoom.Image = result.Image;
		}

		_previewInfo.Text = (result.Real ? "Vista previa de " : "Vista previa (sin cambios) de ") + sheet +
			(string.IsNullOrEmpty(result.Message) ? "  ·  el modelo no cambia" : "  ·  " + result.Message);
		RefreshTables();
		if (!(keepView && sameSheet) && _step == 2)
		{
			ZoomToText();
		}
	}

	private RectangleF? TextRect(PreviewResult r) =>
		r?.Image != null && r.HasTextBox ? ToPixels(r.TextMinX, r.TextMinY, r.TextMaxX, r.TextMaxY) : (RectangleF?)null;

	/// <summary>Dibuja sobre la hoja lo que corresponde al paso: parámetros (2), etiqueta (3) o tablas (4).</summary>
	private void RefreshOverlays()
	{
		_zoom.Overlays.Clear();
		_zoom.Marker = null;
		_zoom.SelectMode = _step == 1 && _pickOnSheet.Checked;
		if (_lastPreview?.Image == null)
		{
			_zoom.Invalidate();
			return;
		}

		if (_step == 1 && _pickOnSheet.Checked && _locations.TryGetValue(PreviewSheet.Id, out List<ParamLocation> locations))
		{
			var added = new HashSet<string>(AddedParams().Select(p => p.Key));
			foreach (ParamLocation loc in locations)
			{
				bool on = added.Contains(loc.Param.Key);
				_zoom.Overlays.Add(new Overlay
				{
					Rect = ToPixels(loc.MinX, loc.MinY, loc.MaxX, loc.MaxY),
					Label = loc.Param.Name,
					Color = on ? Color.DarkOrange : Color.DodgerBlue,
					Filled = on,
					Tag = loc
				});
			}
		}
		else if (_step == 2 && _placeText.Checked)
		{
			_zoom.Marker = TextRect(_lastPreview);
		}
		else if (_step == 3)
		{
			foreach (SheetTable t in _lastPreview.Tables)
			{
				bool hide = _hideTables.Checked && AsBuiltEngine.MatchesCriterion(t.Name, _tableCriterion.Text);
				if (!t.HasBox || (!hide && !_pickTable.Checked))
				{
					continue;
				}

				_zoom.Overlays.Add(new Overlay
				{
					Rect = ToPixels(t.MinX, t.MinY, t.MaxX, t.MaxY),
					Label = t.Name,
					Color = hide ? Color.Red : Color.DodgerBlue,
					Filled = hide,
					Tag = t
				});
			}
		}

		_zoom.Invalidate();
	}

	private void RefreshLocationOverlays()
	{
		if (_step == 1)
		{
			RefreshOverlays();
		}
	}

	private void ZoomToText()
	{
		if (_lastPreview?.Image == null)
		{
			return;
		}

		RectangleF area = TextRect(_lastPreview) ?? new RectangleF(ToPixels(_lastPreview.AnchorX, _lastPreview.AnchorY, _lastPreview.AnchorX, _lastPreview.AnchorY).Location, SizeF.Empty);
		float pxPerMm = PxPerFootX(_lastPreview) / (float)MmPerFoot;
		var center = new PointF(area.X + area.Width / 2f, area.Y + area.Height / 2f);
		float w = Math.Max(area.Width * 3f, 260 * pxPerMm);
		float h = Math.Max(area.Height * 3f, 180 * pxPerMm);
		_zoom.ZoomTo(new RectangleF(center.X - w / 2f, center.Y - h / 2f, w, h));
	}

	private static float PxPerFootX(PreviewResult r) => (float)(r.Image.Width / Math.Max(1e-6, r.MaxX - r.MinX));

	private static float PxPerFootY(PreviewResult r) => (float)(r.Image.Height / Math.Max(1e-6, r.MaxY - r.MinY));

	private RectangleF ToPixels(double minX, double minY, double maxX, double maxY)
	{
		PreviewResult r = _lastPreview;
		float sx = PxPerFootX(r);
		float sy = PxPerFootY(r);
		return RectangleF.FromLTRB((float)(minX - r.MinX) * sx, (float)(r.MaxY - maxY) * sy, (float)(maxX - r.MinX) * sx, (float)(r.MaxY - minY) * sy);
	}

	// ═════════════════════════════ Ajustes y plantillas ═════════════════════════════

	private AsBuiltSettings BuildSettings()
	{
		_changes.EndEdit();
		var s = new AsBuiltSettings
		{
			SheetIds = _info.Sheets.Where(x => _sheetChecked[x.Id]).Select(x => x.Id).ToList(),
			PlaceText = _placeText.Checked,
			Text = _text.Text,
			Style = ReadStyle(),
			Anchor = _freePositionKnown ? TextAnchor.Libre : TextAnchor.SuperiorDerecha,
			XMm = (double)_x.Value,
			YMm = (double)_y.Value,
			ReplaceExistingText = _replaceText.Checked,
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

		for (int i = 0; i < _yesNoInitial.Count && i < _yesNo.Items.Count; i++)
		{
			CheckState state = _yesNo.GetItemCheckState(i);
			if (state != _yesNoInitial[i] && state != CheckState.Indeterminate && _yesNo.Items[i] is YesNoItem item)
			{
				s.YesNo.Add(new YesNoEdit { Name = item.Param.Name, Scope = item.Param.Scope, Value = state == CheckState.Checked });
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
			PlaceText = s.PlaceText,
			Text = s.Text,
			Style = s.Style,
			HasPosition = _freePositionKnown,
			XMm = s.XMm,
			YMm = s.YMm,
			ReplaceExistingText = s.ReplaceExistingText,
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

		_placeText.Checked = t.PlaceText;
		_text.Text = t.Text;
		LoadStyle(t.Style ?? new TextStyleSettings());
		_freePositionKnown = t.HasPosition;
		if (t.HasPosition)
		{
			_x.Value = Clamp(_x, t.XMm);
			_y.Value = Clamp(_y, t.YMm);
		}

		_replaceText.Checked = t.ReplaceExistingText;
		_hidePrevious.Checked = t.HidePreviousRevisions;
		_hideTables.Checked = t.HideTables;
		_tableCriterion.Text = t.TableCriterion ?? string.Empty;
		_lastSignature = null;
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

	private sealed class YesNoItem
	{
		public YesNoItem(ParamInfo param) => Param = param;

		public ParamInfo Param { get; }

		public override string ToString() => Param.Name + (Param.Scope == ParamScope.MembreteTipo ? "  (tipo)" : string.Empty);
	}
}
