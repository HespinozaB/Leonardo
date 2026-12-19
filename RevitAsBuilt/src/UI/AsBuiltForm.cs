using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using RevitAsBuilt.Commands;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using Form = System.Windows.Forms.Form;
using Panel = System.Windows.Forms.Panel;
using Rectangle = System.Drawing.Rectangle;
using TextBox = System.Windows.Forms.TextBox;
using View = System.Windows.Forms.View;
using ComboBox = System.Windows.Forms.ComboBox;
using CheckBox = System.Windows.Forms.CheckBox;
using Control = System.Windows.Forms.Control;
using Label = System.Windows.Forms.Label;
using Button = System.Windows.Forms.Button;
using Point = System.Drawing.Point;

namespace RevitAsBuilt.UI;

/// <summary>
/// Ventana principal: a la izquierda las pestañas (Hojas, Membrete, Texto AS-BUILT, Ocultar) y a la derecha la
/// vista previa (calca) de la hoja con los cambios.
/// </summary>
internal sealed class AsBuiltForm : Form
{
	private static readonly string[] AnchorNames =
	{
		"Esquina superior derecha", "Esquina superior izquierda", "Esquina inferior derecha", "Esquina inferior izquierda", "Centro"
	};

	private static readonly string[] RevisionModes =
	{
		"Modificar la revisión que coincide (R01 → AB)",
		"Agregar una revisión nueva con los valores nuevos",
		"No modificar las revisiones de Revit"
	};

	private readonly ModelInfo _info;
	private readonly Func<AsBuiltSettings, ElementId, PreviewResult> _preview;
	private readonly Dictionary<ElementId, bool> _sheetChecked = new Dictionary<ElementId, bool>();

	// Hojas
	private readonly TextBox _sheetSearch = new TextBox();
	private readonly ListView _sheets = new ListView();
	private bool _fillingSheets;

	// Membrete
	private readonly DataGridView _replace = new DataGridView();
	private readonly CheckBox _replaceInParams = new CheckBox();
	private readonly ComboBox _revMode = new ComboBox();
	private readonly CheckBox _revIssued = new CheckBox();
	private readonly TextBox _paramSearch = new TextBox();
	private readonly DataGridView _params = new DataGridView();

	// Texto
	private readonly CheckBox _placeText = new CheckBox();
	private readonly TextBox _text = new TextBox();
	private readonly TextBox _typeName = new TextBox();
	private readonly ComboBox _font = new ComboBox();
	private readonly NumericUpDown _size = Number(0.5m, 50m, 2, 3.5m);
	private readonly Button _color = new Button();
	private readonly NumericUpDown _lineWeight = Number(1, 16, 0, 2);
	private readonly ComboBox _background = new ComboBox();
	private readonly CheckBox _border = new CheckBox();
	private readonly NumericUpDown _leaderOffset = Number(0, 20, 4, 0.05m);
	private readonly ComboBox _arrow = new ComboBox();
	private readonly NumericUpDown _tab = Number(0, 100, 4, 6);
	private readonly CheckBox _bold = new CheckBox();
	private readonly CheckBox _italic = new CheckBox();
	private readonly CheckBox _underline = new CheckBox();
	private readonly NumericUpDown _widthFactor = Number(0.1m, 5m, 6, 0.9m);
	private readonly ComboBox _anchor = new ComboBox();
	private readonly NumericUpDown _marginX = Number(-2000, 2000, 1, 15);
	private readonly NumericUpDown _marginY = Number(-2000, 2000, 1, 15);
	private readonly CheckBox _replaceText = new CheckBox();
	private readonly Panel _sample = new Panel();
	private Color _textColor;

	// Ocultar
	private readonly CheckedListBox _yesNo = new CheckedListBox();
	private readonly CheckedListBox _subcats = new CheckedListBox();
	private readonly CheckBox _hideCloudsRev = new CheckBox();
	private readonly CheckBox _hideCloudsViews = new CheckBox();
	private readonly List<CheckState> _yesNoInitial = new List<CheckState>();

	// Vista previa
	private readonly ComboBox _previewSheet = new ComboBox();
	private readonly ZoomPanel _zoom = new ZoomPanel();
	private readonly Label _previewInfo = new Label();
	private PreviewResult _lastPreview;

	private readonly Label _status = new Label();
	private readonly Button _apply = new Button();

	public AsBuiltForm(ModelInfo info, Func<AsBuiltSettings, ElementId, PreviewResult> preview)
	{
		_info = info;
		_preview = preview;
		foreach (SheetInfo s in info.Sheets)
		{
			_sheetChecked[s.Id] = true;
		}

		BuildLayout();
		LoadStyle(info.ExistingStyle ?? new TextStyleSettings());
		FillSheets();
		FillParams();
		UpdateMatches();
		UpdateApply();
	}

	public AsBuiltSettings Settings { get; private set; }

	// ───────────────────────────── Construcción ─────────────────────────────

	private void BuildLayout()
	{
		Text = "EMASY · Membrete As-Built  —  " + _info.DocumentTitle;
		StartPosition = FormStartPosition.CenterScreen;
		Size = new Size(1400, 820);
		MinimumSize = new Size(1000, 640);
		Font = new Font("Segoe UI", 9f);
		ShowInTaskbar = false;
		KeyPreview = true;

		var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
		var tabs = new TabControl { Dock = DockStyle.Fill };
		tabs.TabPages.Add(BuildSheetsTab());
		tabs.TabPages.Add(BuildTitleBlockTab());
		tabs.TabPages.Add(BuildTextTab());
		tabs.TabPages.Add(BuildHideTab());
		split.Panel1.Controls.Add(tabs);
		split.Panel2.Controls.Add(BuildPreviewPanel());

		var bottom = new FlowLayoutPanel
		{
			Dock = DockStyle.Bottom,
			Height = 44,
			FlowDirection = FlowDirection.RightToLeft,
			Padding = new Padding(8, 6, 8, 0)
		};
		var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Size = new Size(100, 30) };
		_apply.Size = new Size(200, 30);
		_apply.Font = new Font(Font, FontStyle.Bold);
		_apply.Click += (s, e) => OnApply();
		_status.AutoSize = true;
		_status.Margin = new Padding(0, 8, 20, 0);
		_status.ForeColor = Color.DimGray;
		bottom.Controls.AddRange(new Control[] { cancel, _apply, _status });

		Controls.Add(split);
		Controls.Add(bottom);
		CancelButton = cancel;
		Shown += (s, e) => split.SplitterDistance = Math.Min(640, Math.Max(200, split.Width - 300));
	}

	private TabPage BuildSheetsTab()
	{
		var page = new TabPage("1. Hojas") { Padding = new Padding(8) };
		var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
		top.Controls.Add(new Label { Text = "Buscar:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
		_sheetSearch.Width = 200;
		_sheetSearch.TextChanged += (s, e) => FillSheets();
		top.Controls.Add(_sheetSearch);
		top.Controls.Add(SmallButton("Todas", (s, e) => SetSheets(true)));
		top.Controls.Add(SmallButton("Ninguna", (s, e) => SetSheets(false)));
		top.Controls.Add(SmallButton("Solo la activa", (s, e) => OnlyActive()));

		_sheets.Dock = DockStyle.Fill;
		_sheets.View = View.Details;
		_sheets.CheckBoxes = true;
		_sheets.FullRowSelect = true;
		_sheets.GridLines = true;
		_sheets.HideSelection = false;
		_sheets.Columns.Add("Número", 90);
		_sheets.Columns.Add("Nombre", 280);
		_sheets.Columns.Add("Membrete", 220);
		_sheets.ItemChecked += (s, e) =>
		{
			if (!_fillingSheets && e.Item.Tag is SheetInfo info)
			{
				_sheetChecked[info.Id] = e.Item.Checked;
				UpdateApply();
			}
		};
		_sheets.SelectedIndexChanged += (s, e) =>
		{
			if (_sheets.SelectedItems.Count == 1 && _sheets.SelectedItems[0].Tag is SheetInfo info)
			{
				_previewSheet.SelectedItem = info;
			}
		};

		var hint = new Label
		{
			Dock = DockStyle.Bottom,
			Height = 36,
			ForeColor = Color.DimGray,
			Text = "Marca los planos que pasan a As-Built. Al seleccionar uno se usa para la vista previa (derecha)."
		};
		page.Controls.Add(_sheets);
		page.Controls.Add(hint);
		page.Controls.Add(top);
		return page;
	}

	private TabPage BuildTitleBlockTab()
	{
		var page = new TabPage("2. Membrete") { Padding = new Padding(8) };

		var replaceBox = new GroupBox { Text = "Reemplazar valores del membrete (como en la imagen: R01 → AB)", Dock = DockStyle.Top, Height = 250 };
		_replace.Dock = DockStyle.Top;
		_replace.Height = 112;
		StyleGrid(_replace);
		_replace.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "✓", Width = 30 });
		_replace.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Campo", Width = 110, ReadOnly = true });
		_replace.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Valor actual (buscar)", Width = 200 });
		_replace.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Valor nuevo", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
		_replace.Rows.Add(true, "Rev N°", "R01", "AB");
		_replace.Rows.Add(true, "Fecha", "22/06/2026", "09/02/2027");
		_replace.Rows.Add(true, "Descripción", "EMITIDO PARA APROBACIÓN", "As Built");
		_replace.CellValueChanged += (s, e) => UpdateMatches();
		_replace.CurrentCellDirtyStateChanged += (s, e) => CommitCheckbox(_replace);

		var options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(0, 6, 0, 0) };
		options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
		options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
		_replaceInParams.Text = "Reemplazar en los parámetros de la hoja y del membrete que tengan ese valor (resaltados abajo)";
		_replaceInParams.Checked = true;
		_replaceInParams.AutoSize = true;
		_replaceInParams.CheckedChanged += (s, e) => UpdateMatches();
		options.Controls.Add(_replaceInParams, 0, 0);
		options.SetColumnSpan(_replaceInParams, 2);
		options.Controls.Add(new Label { Text = "Revisiones de Revit:", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 1);
		_revMode.DropDownStyle = ComboBoxStyle.DropDownList;
		_revMode.Items.AddRange(RevisionModes);
		_revMode.SelectedIndex = 0;
		_revMode.Width = 400;
		options.Controls.Add(_revMode, 1, 1);
		_revIssued.Text = "Marcar la revisión As-Built como emitida";
		_revIssued.AutoSize = true;
		options.Controls.Add(_revIssued, 1, 2);
		var revs = new Label
		{
			AutoSize = true,
			ForeColor = Color.DimGray,
			MaximumSize = new Size(560, 0),
			Text = "La tabla Rev N° / Fecha / Descripción suele salir de las revisiones del proyecto: el número AB se logra con una " +
				"secuencia alfanumérica \"EMASY As-Built AB\". Revisiones del modelo: " +
				(_info.RevisionSummary.Count == 0 ? "ninguna." : string.Join("  |  ", _info.RevisionSummary.Take(6)))
		};
		options.Controls.Add(revs, 0, 3);
		options.SetColumnSpan(revs, 2);
		replaceBox.Controls.Add(options);
		replaceBox.Controls.Add(_replace);

		var paramsBox = new GroupBox { Text = "Parámetros del membrete (elige cuáles cambiar y escribe el valor nuevo)", Dock = DockStyle.Fill };
		var search = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
		search.Controls.Add(new Label { Text = "Buscar:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
		_paramSearch.Width = 220;
		_paramSearch.TextChanged += (s, e) => FilterParams();
		search.Controls.Add(_paramSearch);
		search.Controls.Add(new Label { Text = "  Amarillo = coincide con un valor a reemplazar", AutoSize = true, ForeColor = Color.DarkGoldenrod, Margin = new Padding(8, 6, 0, 0) });

		_params.Dock = DockStyle.Fill;
		StyleGrid(_params);
		_params.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Cambiar", Width = 60 });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Origen", Width = 130, ReadOnly = true });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Parámetro", Width = 170, ReadOnly = true });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Valor actual", Width = 150, ReadOnly = true });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Nuevo valor", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
		_params.CurrentCellDirtyStateChanged += (s, e) => CommitCheckbox(_params);
		_params.CellValueChanged += (s, e) =>
		{
			// Escribir un valor nuevo marca la fila.
			if (e.RowIndex >= 0 && e.ColumnIndex == 4)
			{
				_params.Rows[e.RowIndex].Cells[0].Value = !string.IsNullOrEmpty(_params.Rows[e.RowIndex].Cells[4].Value as string);
			}
		};
		paramsBox.Controls.Add(_params);
		paramsBox.Controls.Add(search);

		page.Controls.Add(paramsBox);
		page.Controls.Add(replaceBox);
		return page;
	}

	private TabPage BuildTextTab()
	{
		var page = new TabPage("3. Texto AS-BUILT") { Padding = new Padding(8), AutoScroll = true };
		var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

		_placeText.Text = "Colocar el texto en las hojas marcadas";
		_placeText.Checked = true;
		_placeText.AutoSize = true;
		_placeText.Font = new Font(Font, FontStyle.Bold);
		AddRow(grid, null, _placeText);

		_text.Text = "AS-BUILT";
		_text.Width = 220;
		AddRow(grid, "Texto", _text);
		_typeName.Width = 220;
		AddRow(grid, "Nombre del tipo de texto", _typeName);

		AddSection(grid, "Gráficos");
		_color.Size = new Size(120, 26);
		_color.TextAlign = ContentAlignment.MiddleLeft;
		_color.Click += (s, e) => PickColor();
		AddRow(grid, "Color", _color);
		AddRow(grid, "Grosor de línea", _lineWeight);
		_background.DropDownStyle = ComboBoxStyle.DropDownList;
		_background.Items.AddRange(new object[] { "Transparente", "Opaco" });
		AddRow(grid, "Fondo", _background);
		_border.Text = "Sí";
		AddRow(grid, "Mostrar borde", _border);
		AddRow(grid, "Desfase de línea directriz/borde (mm)", _leaderOffset);
		_arrow.DropDownStyle = ComboBoxStyle.DropDown;
		_arrow.Width = 260;
		_arrow.Items.AddRange(_info.Arrowheads.Select(a => (object)a.Name).ToArray());
		AddRow(grid, "Punta de flecha de directriz", _arrow);

		AddSection(grid, "Texto");
		_font.DropDownStyle = ComboBoxStyle.DropDown;
		_font.Width = 260;
		_font.Items.Add("@Arial Unicode MS");
		using (var fonts = new InstalledFontCollection())
		{
			_font.Items.AddRange(fonts.Families.Select(f => (object)f.Name).ToArray());
		}

		AddRow(grid, "Tipo de letra", _font);
		_size.Font = new Font(Font, FontStyle.Bold);
		AddRow(grid, "Tamaño de texto (mm)", _size);
		AddRow(grid, "Distancia de tabulación (mm)", _tab);
		_bold.Text = "Negrita";
		_italic.Text = "Cursiva";
		_underline.Text = "Subrayado";
		var styles = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
		styles.Controls.AddRange(new Control[] { _bold, _italic, _underline });
		AddRow(grid, "Estilo", styles);
		AddRow(grid, "Factor de anchura", _widthFactor);

		AddSection(grid, "Ubicación en la hoja");
		_anchor.DropDownStyle = ComboBoxStyle.DropDownList;
		_anchor.Items.AddRange(AnchorNames);
		_anchor.SelectedIndex = 0;
		_anchor.Width = 220;
		AddRow(grid, "Desde la esquina del membrete", _anchor);
		AddRow(grid, "Margen horizontal hacia dentro (mm)", _marginX);
		AddRow(grid, "Margen vertical hacia dentro (mm)", _marginY);
		_replaceText.Text = "Borrar los textos de este tipo que ya estén en la hoja";
		_replaceText.Checked = true;
		_replaceText.AutoSize = true;
		AddRow(grid, null, _replaceText);

		AddSection(grid, "Muestra (tamaño real en papel)");
		_sample.Size = new Size(380, 90);
		_sample.BackColor = Color.White;
		_sample.BorderStyle = BorderStyle.FixedSingle;
		_sample.Paint += (s, e) => PaintSample(e.Graphics);
		AddRow(grid, null, _sample);

		foreach (Control c in new Control[] { _text, _font, _size, _lineWeight, _background, _border, _leaderOffset, _bold, _italic, _underline, _widthFactor })
		{
			c.TextChanged += (s, e) => _sample.Invalidate();
			if (c is CheckBox cb)
			{
				cb.CheckedChanged += (s, e) => _sample.Invalidate();
			}
			else if (c is NumericUpDown n)
			{
				n.ValueChanged += (s, e) => _sample.Invalidate();
			}
			else if (c is ComboBox combo)
			{
				combo.SelectedIndexChanged += (s, e) => _sample.Invalidate();
			}
		}

		page.Controls.Add(grid);
		return page;
	}

	private TabPage BuildHideTab()
	{
		var page = new TabPage("4. Ocultar") { Padding = new Padding(8) };
		var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

		layout.Controls.Add(new Label
		{
			AutoSize = true,
			MaximumSize = new Size(600, 0),
			Margin = new Padding(0, 0, 0, 4),
			Text = "Parámetros Sí/No del membrete (visibilidad). Marcado = Sí, desmarcado = No. Para ocultar la tabla de control " +
				"de cambios desmarca su parámetro (p. ej. \"Mostrar tabla de revisiones\"). Solo se cambian los que toques."
		}, 0, 0);
		_yesNo.Dock = DockStyle.Fill;
		_yesNo.CheckOnClick = true;
		_yesNo.IntegralHeight = false;
		foreach (ParamInfo p in _info.YesNoParams)
		{
			CheckState state = p.Values.Count > 1 ? CheckState.Indeterminate : p.Values.Contains("Sí") ? CheckState.Checked : CheckState.Unchecked;
			_yesNo.Items.Add(new YesNoItem(p), state);
			_yesNoInitial.Add(state);
		}

		if (_info.YesNoParams.Count == 0)
		{
			_yesNo.Items.Add("(el membrete no tiene parámetros Sí/No)");
			_yesNo.Enabled = false;
		}

		layout.Controls.Add(_yesNo, 0, 1);

		layout.Controls.Add(new Label
		{
			AutoSize = true,
			MaximumSize = new Size(600, 0),
			Margin = new Padding(0, 8, 0, 4),
			Text = "Subcategorías del membrete a ocultar en las hojas (Visibilidad/Gráficos de la hoja). Úsalo si la tabla de " +
				"control de cambios u otra parte del membrete está en su propia subcategoría."
		}, 0, 2);
		_subcats.Dock = DockStyle.Fill;
		_subcats.CheckOnClick = true;
		_subcats.IntegralHeight = false;
		_subcats.Items.AddRange(_info.TitleBlockSubcategories.Cast<object>().ToArray());
		layout.Controls.Add(_subcats, 0, 3);

		var clouds = new GroupBox { Text = "Nubes de revisión", Dock = DockStyle.Top, Height = 78 };
		_hideCloudsRev.Text = "Ocultar nubes y etiquetas de todas las revisiones (Revisiones de hoja → Mostrar: Ninguno)";
		_hideCloudsRev.Checked = true;
		_hideCloudsRev.AutoSize = true;
		_hideCloudsRev.Location = new Point(10, 22);
		_hideCloudsViews.Text = "Ocultar además las categorías Nubes de revisión y sus etiquetas en las vistas de las hojas";
		_hideCloudsViews.Checked = true;
		_hideCloudsViews.AutoSize = true;
		_hideCloudsViews.Location = new Point(10, 46);
		clouds.Controls.AddRange(new Control[] { _hideCloudsRev, _hideCloudsViews });
		layout.Controls.Add(clouds, 0, 4);

		page.Controls.Add(layout);
		return page;
	}

	private Control BuildPreviewPanel()
	{
		var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
		var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, WrapContents = false };
		top.Controls.Add(new Label { Text = "Hoja:", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
		_previewSheet.DropDownStyle = ComboBoxStyle.DropDownList;
		_previewSheet.Width = 300;
		_previewSheet.Items.AddRange(_info.Sheets.Cast<object>().ToArray());
		_previewSheet.SelectedItem = _info.Sheets.FirstOrDefault(s => s.Id == _info.ActiveSheetId) ?? _info.Sheets.FirstOrDefault();
		top.Controls.Add(_previewSheet);
		var run = SmallButton("Vista previa (calca)", (s, e) => RunPreview());
		run.Font = new Font(Font, FontStyle.Bold);
		top.Controls.Add(run);
		top.Controls.Add(SmallButton("Ir al texto", (s, e) => ZoomToText()));
		top.Controls.Add(SmallButton("Ajustar", (s, e) => _zoom.FitToView()));

		_zoom.Dock = DockStyle.Fill;
		_zoom.EmptyText = "Pulsa \"Vista previa (calca)\" para ver la hoja con los cambios.\n\n" +
			"Se aplican en memoria, se exporta la imagen y se deshacen: el modelo no cambia.\n" +
			"Rueda = zoom · arrastrar = mover · doble clic = ajustar.";
		_previewInfo.Dock = DockStyle.Bottom;
		_previewInfo.Height = 40;
		_previewInfo.ForeColor = Color.DimGray;

		panel.Controls.Add(_zoom);
		panel.Controls.Add(_previewInfo);
		panel.Controls.Add(top);
		return panel;
	}

	// ───────────────────────────── Hojas ─────────────────────────────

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

			var item = new ListViewItem(new[] { s.Number, s.Name, s.TitleBlock }) { Tag = s, Checked = _sheetChecked[s.Id] };
			_sheets.Items.Add(item);
		}

		_sheets.EndUpdate();
		_fillingSheets = false;
	}

	private void SetSheets(bool value)
	{
		foreach (ListViewItem item in _sheets.Items)
		{
			_sheetChecked[((SheetInfo)item.Tag).Id] = value;
		}

		FillSheets();
		UpdateApply();
	}

	private void OnlyActive()
	{
		ElementId target = _info.ActiveSheetId != ElementId.InvalidElementId ? _info.ActiveSheetId : (_previewSheet.SelectedItem as SheetInfo)?.Id;
		foreach (ElementId id in _sheetChecked.Keys.ToList())
		{
			_sheetChecked[id] = id == target;
		}

		FillSheets();
		UpdateApply();
	}

	private void UpdateApply()
	{
		int count = _sheetChecked.Values.Count(v => v);
		_apply.Text = $"Aplicar a {count} hoja(s)";
		_apply.Enabled = count > 0;
	}

	// ───────────────────────────── Membrete ─────────────────────────────

	private void FillParams()
	{
		foreach (ParamInfo p in _info.Params)
		{
			int row = _params.Rows.Add(false, p.ScopeText, p.Name, p.DisplayValue, string.Empty);
			_params.Rows[row].Tag = p;
			if (p.Scope == ParamScope.MembreteTipo)
			{
				_params.Rows[row].Cells[1].ToolTipText = "Parámetro de tipo: cambia en todas las hojas que usan ese tipo de membrete.";
			}
		}
	}

	private void FilterParams()
	{
		string filter = _paramSearch.Text.Trim();
		_params.CurrentCell = null;
		foreach (DataGridViewRow row in _params.Rows)
		{
			var p = (ParamInfo)row.Tag;
			row.Visible = filter.Length == 0 ||
				(p.Name + " " + p.DisplayValue).IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
		}
	}

	private void UpdateMatches()
	{
		var olds = new Dictionary<string, string>();
		foreach (Replacement r in ReadReplacements().Where(r => r != null))
		{
			olds[AsBuiltEngine.Normalize(r.OldValue)] = r.NewValue;
		}

		int matches = 0;
		foreach (DataGridViewRow row in _params.Rows)
		{
			var p = (ParamInfo)row.Tag;
			string newValue = null;
			bool hit = _replaceInParams.Checked && p.Values.Any(v => olds.TryGetValue(AsBuiltEngine.Normalize(v), out newValue));
			row.DefaultCellStyle.BackColor = hit ? Color.FromArgb(255, 246, 190) : Color.White;
			row.Cells[3].ToolTipText = hit ? $"Se reemplazará por \"{newValue}\"" : string.Empty;
			if (hit)
			{
				matches++;
			}
		}

		_status.Text = matches > 0 ? $"{matches} parámetro(s) del membrete coinciden con los valores a reemplazar." : string.Empty;
	}

	private List<Replacement> ReadReplacements()
	{
		var list = new List<Replacement>();
		foreach (DataGridViewRow row in _replace.Rows)
		{
			bool on = row.Cells[0].Value is bool b && b;
			string old = (row.Cells[2].Value as string ?? string.Empty).Trim();
			list.Add(on && old.Length > 0
				? new Replacement { Field = row.Cells[1].Value as string, OldValue = old, NewValue = (row.Cells[3].Value as string ?? string.Empty).Trim() }
				: null);
		}

		return list;
	}

	// ───────────────────────────── Texto ─────────────────────────────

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
			_sample.Invalidate();
		}
	}

	private void UpdateColorButton()
	{
		_color.Text = _textColor.R == 255 && _textColor.G == 0 && _textColor.B == 0 ? "■ Rojo" : $"■ {_textColor.R},{_textColor.G},{_textColor.B}";
		_color.ForeColor = _textColor;
	}

	/// <summary>Dibuja el texto en la muestra a escala 1:1 de papel (según los ppp de la pantalla).</summary>
	private void PaintSample(Graphics g)
	{
		g.Clear(Color.White);
		float pxPerMm = g.DpiX / 25.4f;
		RectangleF box = DrawStamp(g, ReadStyle(), _text.Text, pxPerMm, new PointF(_sample.Width / 2f, _sample.Height / 2f),
			StringAlignment.Center, StringAlignment.Center);
		TextRenderer.DrawText(g, $"{_size.Value:0.##} mm · ancho ≈ {box.Width / pxPerMm:0.#} mm", new Font("Segoe UI", 7.5f),
			new Point(4, _sample.Height - 16), Color.Gray);
	}

	/// <summary>Dibujo aproximado del texto con su borde (para la muestra y la vista previa sin simulación).</summary>
	private static RectangleF DrawStamp(Graphics g, TextStyleSettings st, string text, float pxPerMm, PointF at,
		StringAlignment horizontal, StringAlignment vertical)
	{
		text = string.IsNullOrEmpty(text) ? " " : text;
		g.SmoothingMode = SmoothingMode.AntiAlias;
		g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
		FontStyle style = (st.Bold ? FontStyle.Bold : 0) | (st.Italic ? FontStyle.Italic : 0) | (st.Underline ? FontStyle.Underline : 0);
		string family = (st.Font ?? "Arial").TrimStart('@');

		// En Revit el "tamaño de texto" es la altura de las mayúsculas (~0,72 del cuerpo de la fuente).
		float em = Math.Max(1f, (float)st.SizeMm * pxPerMm / 0.716f);
		Font font;
		try
		{
			font = new Font(family, em, style, GraphicsUnit.Pixel);
		}
		catch (Exception)
		{
			font = new Font("Arial", em, style, GraphicsUnit.Pixel);
		}

		using (font)
		using (var brush = new SolidBrush(st.Color))
		using (var format = new StringFormat(StringFormat.GenericTypographic))
		{
			SizeF size = g.MeasureString(text, font, PointF.Empty, format);
			float width = size.Width * (float)st.WidthFactor;
			float pad = Math.Max(1.5f, (float)st.LeaderOffsetMm * pxPerMm + 0.6f * pxPerMm);
			float x = horizontal == StringAlignment.Near ? at.X : horizontal == StringAlignment.Far ? at.X - width : at.X - width / 2f;
			float y = vertical == StringAlignment.Near ? at.Y : vertical == StringAlignment.Far ? at.Y - size.Height : at.Y - size.Height / 2f;
			var rect = new RectangleF(x - pad, y - pad, width + 2 * pad, size.Height + 2 * pad);

			if (!st.Transparent)
			{
				g.FillRectangle(Brushes.White, rect);
			}

			GraphicsState state = g.Save();
			g.TranslateTransform(x, y);
			g.ScaleTransform((float)st.WidthFactor, 1f);
			g.DrawString(text, font, brush, PointF.Empty, format);
			g.Restore(state);

			if (st.ShowBorder)
			{
				using var pen = new Pen(st.Color, Math.Max(1f, st.LineWeight * 0.09f * pxPerMm));
				g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
			}

			return rect;
		}
	}

	// ───────────────────────────── Vista previa ─────────────────────────────

	private void RunPreview()
	{
		if (!(_previewSheet.SelectedItem is SheetInfo sheet))
		{
			return;
		}

		AsBuiltSettings settings = BuildSettings(requireSheets: false);
		Cursor = Cursors.WaitCursor;
		_previewInfo.Text = "Generando la vista previa de " + sheet + "…";
		_previewInfo.Refresh();
		try
		{
			PreviewResult result = _preview(settings, sheet.Id);
			if (result.Image != null && !result.Real && settings.PlaceText)
			{
				// Sin simulación: se dibuja el texto encima de la imagen de la hoja (aproximado).
				using Graphics g = Graphics.FromImage(result.Image);
				float pxPerMm = PxPerFoot(result) / 304.8f;
				PointF at = ToPixel(result, result.AnchorX, result.AnchorY);
				DrawStamp(g, settings.Style, settings.Text, pxPerMm, at, HAlign(result.Anchor), VAlign(result.Anchor));
			}

			_zoom.Image?.Dispose();
			_lastPreview = result;
			_zoom.Image = result.Image;
			_previewInfo.Text = (result.Real
					? "Vista previa real de " + sheet + " (los cambios se aplicaron y se deshicieron; el modelo no cambió)."
					: "Vista previa aproximada de " + sheet + ".") +
				(string.IsNullOrEmpty(result.Message) ? string.Empty : "  " + result.Message);
			if (result.Image != null && settings.PlaceText)
			{
				ZoomToText();
			}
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

	private void ZoomToText()
	{
		PreviewResult r = _lastPreview;
		if (r?.Image == null)
		{
			return;
		}

		PointF a;
		PointF b;
		if (r.HasTextBox)
		{
			a = ToPixel(r, r.TextMinX, r.TextMaxY);
			b = ToPixel(r, r.TextMaxX, r.TextMinY);
		}
		else
		{
			a = ToPixel(r, r.AnchorX, r.AnchorY);
			b = a;
		}

		// Encuadre de unos 160 x 100 mm alrededor del texto.
		float pxPerMm = PxPerFoot(r) / 304.8f;
		var center = new PointF((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);
		float w = Math.Max(Math.Abs(b.X - a.X) * 3f, 160 * pxPerMm);
		float h = Math.Max(Math.Abs(b.Y - a.Y) * 3f, 100 * pxPerMm);
		_zoom.ZoomTo(new RectangleF(center.X - w / 2f, center.Y - h / 2f, w, h));
	}

	private static float PxPerFoot(PreviewResult r) => (float)(r.Image.Width / Math.Max(1e-6, r.MaxX - r.MinX));

	private static PointF ToPixel(PreviewResult r, double x, double y)
	{
		float sx = (float)(r.Image.Width / Math.Max(1e-6, r.MaxX - r.MinX));
		float sy = (float)(r.Image.Height / Math.Max(1e-6, r.MaxY - r.MinY));
		return new PointF((float)(x - r.MinX) * sx, (float)(r.MaxY - y) * sy);
	}

	private static StringAlignment HAlign(TextAnchor a) => a switch
	{
		TextAnchor.SuperiorIzquierda or TextAnchor.InferiorIzquierda => StringAlignment.Near,
		TextAnchor.Centro => StringAlignment.Center,
		_ => StringAlignment.Far
	};

	private static StringAlignment VAlign(TextAnchor a) => a switch
	{
		TextAnchor.SuperiorDerecha or TextAnchor.SuperiorIzquierda => StringAlignment.Near,
		TextAnchor.Centro => StringAlignment.Center,
		_ => StringAlignment.Far
	};

	// ───────────────────────────── Aplicar ─────────────────────────────

	private AsBuiltSettings BuildSettings(bool requireSheets)
	{
		_params.EndEdit();
		_replace.EndEdit();
		List<Replacement> replacements = ReadReplacements();
		var s = new AsBuiltSettings
		{
			SheetIds = _info.Sheets.Where(x => _sheetChecked[x.Id]).Select(x => x.Id).ToList(),
			RevNumber = replacements[0],
			RevDate = replacements[1],
			RevDescription = replacements[2],
			ReplaceInParameters = _replaceInParams.Checked,
			RevisionMode = (RevisionMode)_revMode.SelectedIndex,
			RevisionIssued = _revIssued.Checked,
			PlaceText = _placeText.Checked,
			Text = _text.Text,
			Style = ReadStyle(),
			Anchor = (TextAnchor)_anchor.SelectedIndex,
			MarginXMm = (double)_marginX.Value,
			MarginYMm = (double)_marginY.Value,
			ReplaceExistingText = _replaceText.Checked,
			HideCloudsByRevision = _hideCloudsRev.Checked,
			HideCloudsInViews = _hideCloudsViews.Checked
		};

		// En "Agregar revisión nueva" los valores nuevos se usan aunque el valor actual esté vacío.
		if (s.RevisionMode == RevisionMode.AgregarNueva)
		{
			s.RevNumber ??= ReplacementFromRow(0);
			s.RevDate ??= ReplacementFromRow(1);
			s.RevDescription ??= ReplacementFromRow(2);
		}

		foreach (DataGridViewRow row in _params.Rows)
		{
			if (row.Cells[0].Value is bool b && b)
			{
				var p = (ParamInfo)row.Tag;
				s.Edits.Add(new ParamEdit { Name = p.Name, Scope = p.Scope, Value = row.Cells[4].Value as string ?? string.Empty });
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

		s.HideSubcategories = _subcats.CheckedItems.OfType<NamedId>().Select(n => n.Id).ToList();
		return s;
	}

	private Replacement ReplacementFromRow(int index)
	{
		DataGridViewRow row = _replace.Rows[index];
		return new Replacement { Field = row.Cells[1].Value as string, OldValue = string.Empty, NewValue = (row.Cells[3].Value as string ?? string.Empty).Trim() };
	}

	private void OnApply()
	{
		AsBuiltSettings s = BuildSettings(requireSheets: true);
		if (s.SheetIds.Count == 0)
		{
			MessageBox.Show(this, "Marca al menos una hoja.", "EMASY · As-Built", MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		var summary = new List<string> { $"Hojas: {s.SheetIds.Count}" };
		string changes = string.Join(", ", s.Replacements().Select(r => $"{r.OldValue} → {r.NewValue}"));
		if (changes.Length > 0)
		{
			summary.Add("Reemplazos: " + changes);
		}

		summary.Add("Revisiones: " + RevisionModes[(int)s.RevisionMode]);
		if (s.Edits.Count > 0)
		{
			summary.Add($"Parámetros elegidos: {s.Edits.Count}" +
				(s.Edits.Any(e => e.Scope == ParamScope.MembreteTipo) ? " (incluye parámetros de tipo)" : string.Empty));
		}

		if (s.PlaceText)
		{
			summary.Add($"Texto \"{s.Text}\" tipo \"{s.Style.TypeName}\" de {s.Style.SizeMm:0.##} mm en {AnchorNames[(int)s.Anchor].ToLower()}");
		}

		if (s.YesNo.Count > 0 || s.HideSubcategories.Count > 0)
		{
			summary.Add($"Ocultar: {s.YesNo.Count} parámetro(s) Sí/No, {s.HideSubcategories.Count} subcategoría(s)");
		}

		if (s.HideCloudsByRevision || s.HideCloudsInViews)
		{
			summary.Add("Nubes de revisión: ocultas");
		}

		if (MessageBox.Show(this, string.Join("\n", summary) + "\n\n¿Aplicar? (se puede deshacer con Ctrl+Z)", "EMASY · As-Built",
				MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
		{
			return;
		}

		Settings = s;
		DialogResult = DialogResult.OK;
		Close();
	}

	protected override void OnFormClosed(FormClosedEventArgs e)
	{
		_zoom.Image?.Dispose();
		base.OnFormClosed(e);
	}

	// ───────────────────────────── Utilidades de interfaz ─────────────────────────────

	private static NumericUpDown Number(decimal min, decimal max, int decimals, decimal value) => new NumericUpDown
	{
		Minimum = min,
		Maximum = max,
		DecimalPlaces = decimals,
		Increment = decimals == 0 ? 1 : 0.1m,
		Value = value,
		Width = 110
	};

	private static decimal Clamp(NumericUpDown n, double value) =>
		Math.Max(n.Minimum, Math.Min(n.Maximum, Math.Round((decimal)value, n.DecimalPlaces)));

	private static Button SmallButton(string text, EventHandler click)
	{
		var b = new Button { Text = text, AutoSize = true, Margin = new Padding(8, 2, 0, 0) };
		b.Click += click;
		return b;
	}

	private static void StyleGrid(DataGridView grid)
	{
		grid.AllowUserToAddRows = false;
		grid.AllowUserToDeleteRows = false;
		grid.AllowUserToResizeRows = false;
		grid.RowHeadersVisible = false;
		grid.BackgroundColor = Color.White;
		grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
		grid.EditMode = DataGridViewEditMode.EditOnEnter;
		grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
	}

	private static void CommitCheckbox(DataGridView grid)
	{
		if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell)
		{
			grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
		}
	}

	private static void AddRow(TableLayoutPanel grid, string label, Control control)
	{
		int row = grid.RowCount++;
		grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		if (label == null)
		{
			grid.Controls.Add(control, 0, row);
			grid.SetColumnSpan(control, 2);
		}
		else
		{
			grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, row);
			grid.Controls.Add(control, 1, row);
		}

		if (control is CheckBox cb)
		{
			cb.AutoSize = true;
		}
	}

	private static void AddSection(TableLayoutPanel grid, string title)
	{
		var label = new Label
		{
			Text = title,
			AutoSize = false,
			Height = 24,
			Dock = DockStyle.Fill,
			TextAlign = ContentAlignment.BottomLeft,
			Font = new Font("Segoe UI", 9f, FontStyle.Bold),
			ForeColor = Color.FromArgb(40, 70, 130),
			Margin = new Padding(0, 8, 0, 2)
		};
		AddRow(grid, null, label);
	}

	private sealed class YesNoItem
	{
		public YesNoItem(ParamInfo param) => Param = param;

		public ParamInfo Param { get; }

		public override string ToString() =>
			Param.Name + "   (" + Param.ScopeText + (Param.Values.Count > 1 ? ", valores distintos" : string.Empty) + ")";
	}
}
