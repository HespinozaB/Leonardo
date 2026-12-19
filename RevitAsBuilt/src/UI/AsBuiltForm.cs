using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Text.RegularExpressions;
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

/// <summary>
/// Ventana principal: a la izquierda las pestañas (Hojas, Membrete, Texto, Ocultar) y a la derecha la vista previa
/// (calca), donde el texto AS-BUILT se arrastra con el ratón.
/// </summary>
internal sealed class AsBuiltForm : Form
{
	private const double MmPerFoot = 304.8;

	private static readonly string[] AnchorNames =
	{
		"Libre (arrastrar en la vista previa)", "Esquina superior derecha", "Esquina superior izquierda",
		"Esquina inferior derecha", "Esquina inferior izquierda", "Centro"
	};

	private static readonly string[] RevisionModes = { "Modificar la revisión actual", "Agregar revisión nueva", "No tocar" };

	private static readonly Regex DateLike = new Regex(@"^\d{1,2}[/.-]\d{1,2}[/.-]\d{2,4}$");

	private readonly ModelInfo _info;
	private readonly Func<AsBuiltSettings, ElementId, PreviewResult> _preview;
	private readonly Dictionary<ElementId, bool> _sheetChecked = new Dictionary<ElementId, bool>();
	private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };

	// Hojas
	private readonly TextBox _sheetSearch = new TextBox();
	private readonly ListView _sheets = new ListView();
	private bool _fillingSheets;

	// Membrete: cambio de revisión (campo, valor actual elegible, valor nuevo)
	private readonly CheckBox[] _fieldOn = new CheckBox[3];
	private readonly ComboBox[] _fieldOld = new ComboBox[3];
	private readonly TextBox[] _fieldNew = new TextBox[3];
	private readonly ComboBox _revMode = new ComboBox();
	private readonly CheckBox _revIssued = new CheckBox();
	private readonly CheckBox _replaceInParams = new CheckBox();
	private readonly TextBox _paramSearch = new TextBox();
	private readonly CheckBox _onlyMatches = new CheckBox();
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
	private readonly NumericUpDown _tab = Number(0, 100, 2, 6);
	private readonly CheckBox _bold = new CheckBox();
	private readonly CheckBox _italic = new CheckBox();
	private readonly CheckBox _underline = new CheckBox();
	private readonly NumericUpDown _widthFactor = Number(0.1m, 5m, 3, 0.9m);
	private readonly ComboBox _anchor = new ComboBox();
	private readonly NumericUpDown _x = Number(-5000, 5000, 1, 15);
	private readonly NumericUpDown _y = Number(-5000, 5000, 1, 15);
	private readonly Label _xLabel = new Label();
	private readonly Label _yLabel = new Label();
	private readonly CheckBox _replaceText = new CheckBox();
	private readonly Panel _sample = new Panel();
	private Color _textColor;
	private bool _freePositionKnown;

	// Ocultar
	private readonly CheckedListBox _yesNo = new CheckedListBox();
	private readonly CheckedListBox _subcats = new CheckedListBox();
	private readonly CheckBox _hideCloudsRev = new CheckBox();
	private readonly CheckBox _hideCloudsViews = new CheckBox();
	private readonly CheckBox _removeRevisions = new CheckBox();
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
		LoadCurrentRevision(ActiveOrFirst());
		UpdateAnchorLabels();
		UpdateApply();
	}

	public AsBuiltSettings Settings { get; private set; }

	// ───────────────────────────── Construcción ─────────────────────────────

	private void BuildLayout()
	{
		Text = "EMASY · Membrete As-Built  —  " + _info.DocumentTitle;
		StartPosition = FormStartPosition.CenterScreen;
		Size = new Size(1400, 840);
		MinimumSize = new Size(1050, 660);
		Font = new Font("Segoe UI", 9f);
		ShowInTaskbar = false;

		var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
		var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
		tabs.TabPages.Add(BuildSheetsTab());
		tabs.TabPages.Add(BuildTitleBlockTab());
		tabs.TabPages.Add(BuildTextTab());
		tabs.TabPages.Add(BuildHideTab());
		split.Panel1.Controls.Add(tabs);
		split.Panel2.Controls.Add(BuildPreviewPanel());

		var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 7, 8, 0) };
		var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Size = new Size(100, 30) };
		_apply.Size = new Size(190, 30);
		_apply.Font = new Font(Font, FontStyle.Bold);
		_apply.BackColor = Color.FromArgb(220, 235, 255);
		_apply.Click += (s, e) => OnApply();
		_status.AutoSize = true;
		_status.Margin = new Padding(0, 8, 20, 0);
		_status.ForeColor = Color.DimGray;
		bottom.Controls.AddRange(new Control[] { cancel, _apply, _status });

		Controls.Add(split);
		Controls.Add(bottom);
		CancelButton = cancel;
		Shown += (s, e) => split.SplitterDistance = Math.Min(600, Math.Max(200, split.Width - 300));
	}

	private TabPage BuildSheetsTab()
	{
		var page = new TabPage("Hojas") { Padding = new Padding(8) };
		var top = Row();
		top.Controls.Add(Caption("Buscar"));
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
		_sheets.Columns.Add("Nombre", 250);
		_sheets.Columns.Add("Rev. actual", 80);
		_sheets.Columns.Add("Membrete", 200);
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
		_tips.SetToolTip(_sheets, "Marca los planos que pasan a As-Built. Selecciona uno para verlo en la vista previa.");

		page.Controls.Add(_sheets);
		page.Controls.Add(top);
		return page;
	}

	private TabPage BuildTitleBlockTab()
	{
		var page = new TabPage("Membrete") { Padding = new Padding(8) };

		// ── Cambio de revisión: Campo | Valor actual (elegible) | → | Valor nuevo
		var change = new GroupBox { Text = "Cambio de revisión", Dock = DockStyle.Top, Height = 190, Padding = new Padding(8, 4, 8, 4) };
		var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 5 };
		table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
		table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
		table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 26));
		table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
		table.Controls.Add(Header(""), 0, 0);
		table.Controls.Add(Header("Valor actual"), 1, 0);
		table.Controls.Add(Header(""), 2, 0);
		table.Controls.Add(Header("Valor nuevo"), 3, 0);

		string[] fields = { "Rev N°", "Fecha", "Descripción" };
		string[] news = { "AB", "09/02/2027", "As Built" };
		for (int i = 0; i < 3; i++)
		{
			_fieldOn[i] = new CheckBox { Text = fields[i], Checked = true, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
			_fieldOld[i] = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, MaxDropDownItems = 20 };
			_fieldNew[i] = new TextBox { Text = news[i], Dock = DockStyle.Fill };
			_fieldOld[i].Items.AddRange(Candidates(i).Cast<object>().ToArray());
			int index = i;
			_fieldOn[i].CheckedChanged += (s, e) =>
			{
				_fieldOld[index].Enabled = _fieldNew[index].Enabled = _fieldOn[index].Checked;
				UpdateMatches();
			};
			_fieldOld[i].TextChanged += (s, e) => UpdateMatches();
			_fieldNew[i].TextChanged += (s, e) => UpdateMatches();
			table.Controls.Add(_fieldOn[i], 0, i + 1);
			table.Controls.Add(_fieldOld[i], 1, i + 1);
			table.Controls.Add(new Label { Text = "→", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(4, 6, 0, 0) }, 2, i + 1);
			table.Controls.Add(_fieldNew[i], 3, i + 1);
		}

		_tips.SetToolTip(_fieldOld[0], "Elige el valor que hoy muestra el membrete (la lista sale del modelo) o escríbelo.");
		var dateTools = Row();
		dateTools.Dock = DockStyle.None;
		dateTools.AutoSize = true;
		dateTools.Controls.Add(SmallButton("Hoy", (s, e) => _fieldNew[1].Text = DateTime.Today.ToString("dd/MM/yyyy")));
		dateTools.Controls.Add(SmallButton("Rev. actual de la hoja", (s, e) => LoadCurrentRevision(_previewSheet.SelectedItem as SheetInfo)));
		table.Controls.Add(dateTools, 1, 4);
		table.SetColumnSpan(dateTools, 3);
		change.Controls.Add(table);

		// ── Opciones de aplicación en una sola fila
		var options = new GroupBox { Text = "Aplicar el cambio en", Dock = DockStyle.Top, Height = 84, Padding = new Padding(8, 4, 8, 4) };
		var optRows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
		optRows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
		optRows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
		optRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
		optRows.Controls.Add(Caption("Revisión Revit"), 0, 0);
		_revMode.DropDownStyle = ComboBoxStyle.DropDownList;
		_revMode.Items.AddRange(RevisionModes);
		_revMode.SelectedIndex = 0;
		_revMode.Width = 230;
		_tips.SetToolTip(_revMode, "La tabla Rev N° / Fecha / Descripción sale de las revisiones del proyecto.\n" +
			"Modificar: cambia la revisión que hoy tiene el valor actual. El número AB se logra con una secuencia \"EMASY As-Built AB\".");
		optRows.Controls.Add(_revMode, 1, 0);
		_revIssued.Text = "Emitida";
		_revIssued.AutoSize = true;
		_revIssued.Margin = new Padding(3, 5, 3, 0);
		optRows.Controls.Add(_revIssued, 2, 0);
		optRows.Controls.Add(Caption("Parámetros"), 0, 1);
		_replaceInParams.Text = "Reemplazar en los parámetros que coinciden";
		_replaceInParams.Checked = true;
		_replaceInParams.AutoSize = true;
		_replaceInParams.Margin = new Padding(3, 5, 3, 0);
		_replaceInParams.CheckedChanged += (s, e) => UpdateMatches();
		optRows.Controls.Add(_replaceInParams, 1, 1);
		optRows.SetColumnSpan(_replaceInParams, 2);
		options.Controls.Add(optRows);

		// ── Parámetros del membrete (por elegir)
		var paramsBox = new GroupBox { Text = "Parámetros del membrete", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8) };
		var search = Row();
		search.Controls.Add(Caption("Buscar"));
		_paramSearch.Width = 200;
		_paramSearch.TextChanged += (s, e) => FilterParams();
		search.Controls.Add(_paramSearch);
		_onlyMatches.Text = "Solo los que cambian";
		_onlyMatches.AutoSize = true;
		_onlyMatches.Margin = new Padding(12, 5, 0, 0);
		_onlyMatches.CheckedChanged += (s, e) => FilterParams();
		search.Controls.Add(_onlyMatches);

		_params.Dock = DockStyle.Fill;
		StyleGrid(_params);
		_params.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "", Width = 30 });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Parámetro", Width = 170, ReadOnly = true });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Actual", Width = 140, ReadOnly = true });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Nuevo", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
		_params.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Origen", Width = 110, ReadOnly = true });
		_params.CurrentCellDirtyStateChanged += (s, e) => CommitCheckbox(_params);
		_params.CellValueChanged += (s, e) =>
		{
			// Escribir un valor nuevo marca la fila.
			if (e.RowIndex >= 0 && e.ColumnIndex == 3)
			{
				_params.Rows[e.RowIndex].Cells[0].Value = !string.IsNullOrEmpty(_params.Rows[e.RowIndex].Cells[3].Value as string);
			}
		};
		paramsBox.Controls.Add(_params);
		paramsBox.Controls.Add(search);

		page.Controls.Add(paramsBox);
		page.Controls.Add(options);
		page.Controls.Add(change);
		return page;
	}

	private TabPage BuildTextTab()
	{
		var page = new TabPage("Texto AS-BUILT") { Padding = new Padding(8), AutoScroll = true };
		var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };

		_placeText.Text = "Colocar texto en las hojas";
		_placeText.Checked = true;
		_placeText.AutoSize = true;
		_placeText.Font = new Font(Font, FontStyle.Bold);
		stack.Controls.Add(_placeText);

		// Contenido y formato
		var format = Group("Texto", out TableLayoutPanel f);
		_text.Text = "AS-BUILT";
		_text.Width = 160;
		_typeName.Width = 160;
		AddPair(f, "Texto", _text, "Tipo", _typeName);
		_size.Font = new Font(Font, FontStyle.Bold);
		_size.Width = 80;
		_font.DropDownStyle = ComboBoxStyle.DropDown;
		_font.Width = 160;
		_font.Items.Add("@Arial Unicode MS");
		using (var fonts = new InstalledFontCollection())
		{
			_font.Items.AddRange(fonts.Families.Select(x => (object)x.Name).ToArray());
		}

		_tips.SetToolTip(_font, "Las fuentes con @ son de escritura vertical: si el texto sale girado usa Arial.");
		AddPair(f, "Tamaño (mm)", _size, "Fuente", _font);
		_color.Size = new Size(100, 25);
		_color.TextAlign = ContentAlignment.MiddleLeft;
		_color.Click += (s, e) => PickColor();
		_widthFactor.Width = 80;
		AddPair(f, "Color", _color, "Factor anchura", _widthFactor);
		_bold.Text = "Negrita";
		_italic.Text = "Cursiva";
		_underline.Text = "Subrayado";
		var styles = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
		foreach (CheckBox c in new[] { _bold, _italic, _underline })
		{
			c.AutoSize = true;
			styles.Controls.Add(c);
		}

		AddPair(f, "Estilo", styles, null, null);
		stack.Controls.Add(format);

		// Borde
		var border = Group("Borde y directriz", out TableLayoutPanel b);
		_border.Text = "Mostrar borde";
		_border.AutoSize = true;
		_background.DropDownStyle = ComboBoxStyle.DropDownList;
		_background.Items.AddRange(new object[] { "Transparente", "Opaco" });
		_background.Width = 110;
		AddPair(b, "Borde", _border, "Fondo", _background);
		_lineWeight.Width = 80;
		_leaderOffset.Width = 80;
		AddPair(b, "Grosor línea", _lineWeight, "Desfase (mm)", _leaderOffset);
		_arrow.DropDownStyle = ComboBoxStyle.DropDown;
		_arrow.Width = 160;
		_arrow.Items.AddRange(_info.Arrowheads.Select(a => (object)a.Name).ToArray());
		_tab.Width = 80;
		AddPair(b, "Tabulación (mm)", _tab, "Flecha", _arrow);
		stack.Controls.Add(border);

		// Posición
		var position = Group("Posición", out TableLayoutPanel p);
		_anchor.DropDownStyle = ComboBoxStyle.DropDownList;
		_anchor.Items.AddRange(AnchorNames);
		_anchor.SelectedIndex = 0;
		_anchor.Width = 250;
		_anchor.SelectedIndexChanged += (s, e) =>
		{
			// Al volver a "Libre" desde una esquina, la posición se toma de donde quede el texto en la próxima vista previa.
			if (_anchor.SelectedIndex == 0)
			{
				_freePositionKnown = false;
			}

			UpdateAnchorLabels();
		};
		AddPair(p, "Desde", _anchor, null, null);
		_x.Width = 80;
		_y.Width = 80;
		_x.ValueChanged += (s, e) => _freePositionKnown |= _x.Focused;
		_y.ValueChanged += (s, e) => _freePositionKnown |= _y.Focused;
		AddPair(p, _xLabel, _x, _yLabel, _y);
		_replaceText.Text = "Reemplazar los AS-BUILT que ya tenga la hoja";
		_replaceText.Checked = true;
		_replaceText.AutoSize = true;
		AddPair(p, "", _replaceText, null, null);
		stack.Controls.Add(position);

		// Muestra a tamaño real
		_sample.Size = new Size(540, 80);
		_sample.BackColor = Color.White;
		_sample.BorderStyle = BorderStyle.FixedSingle;
		_sample.Margin = new Padding(3, 8, 3, 3);
		_sample.Paint += (s, e) => PaintSample(e.Graphics);
		_tips.SetToolTip(_sample, "Muestra a tamaño real de papel.");
		stack.Controls.Add(_sample);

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

		_placeText.CheckedChanged += (s, e) =>
		{
			format.Enabled = border.Enabled = position.Enabled = _placeText.Checked;
			if (!_placeText.Checked)
			{
				_zoom.Marker = null;
			}
		};

		page.Controls.Add(stack);
		return page;
	}

	private TabPage BuildHideTab()
	{
		var page = new TabPage("Ocultar") { Padding = new Padding(8) };

		var clouds = new GroupBox { Text = "Revisiones y nubes", Dock = DockStyle.Top, Height = 104, Padding = new Padding(10, 4, 8, 4) };
		var cloudRows = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
		_hideCloudsRev.Text = "Ocultar nubes y etiquetas de revisión";
		_hideCloudsRev.Checked = true;
		_tips.SetToolTip(_hideCloudsRev, "Todas las revisiones pasan a Mostrar: Ninguno.");
		_hideCloudsViews.Text = "Ocultar la categoría Nubes de revisión en las vistas de las hojas";
		_hideCloudsViews.Checked = true;
		_tips.SetToolTip(_hideCloudsViews, "Visibilidad/Gráficos de la hoja y de sus vistas (o de su plantilla).");
		_removeRevisions.Text = "Quitar las demás revisiones de las hojas (tabla de control de cambios)";
		_tips.SetToolTip(_removeRevisions, "Deja solo la revisión As-Built. Las revisiones que vienen de nubes dibujadas en las vistas se mantienen.");
		foreach (CheckBox c in new[] { _hideCloudsRev, _hideCloudsViews, _removeRevisions })
		{
			c.AutoSize = true;
			c.Margin = new Padding(3, 4, 3, 0);
			cloudRows.Controls.Add(c);
		}

		clouds.Controls.Add(cloudRows);

		var lists = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(0, 6, 0, 0) };
		lists.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
		lists.RowStyles.Add(new RowStyle(SizeType.Percent, 45));

		var yesNoBox = new GroupBox { Text = "Visibilidad del membrete (marcado = visible)", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8) };
		_yesNo.Dock = DockStyle.Fill;
		_yesNo.CheckOnClick = true;
		_yesNo.IntegralHeight = false;
		_yesNo.BorderStyle = BorderStyle.None;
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

		_tips.SetToolTip(_yesNo, "Parámetros Sí/No de la familia del membrete. Solo se cambian los que toques.");
		yesNoBox.Controls.Add(_yesNo);
		lists.Controls.Add(yesNoBox, 0, 0);

		var subBox = new GroupBox { Text = "Subcategorías del membrete a ocultar", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8) };
		_subcats.Dock = DockStyle.Fill;
		_subcats.CheckOnClick = true;
		_subcats.IntegralHeight = false;
		_subcats.BorderStyle = BorderStyle.None;
		_subcats.Items.AddRange(_info.TitleBlockSubcategories.Cast<object>().ToArray());
		_tips.SetToolTip(_subcats, "Se ocultan en la Visibilidad/Gráficos de cada hoja.");
		subBox.Controls.Add(_subcats);
		lists.Controls.Add(subBox, 0, 1);

		page.Controls.Add(lists);
		page.Controls.Add(clouds);
		return page;
	}

	private Control BuildPreviewPanel()
	{
		var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
		var top = Row();
		top.Controls.Add(Caption("Hoja"));
		_previewSheet.DropDownStyle = ComboBoxStyle.DropDownList;
		_previewSheet.Width = 280;
		_previewSheet.Items.AddRange(_info.Sheets.Cast<object>().ToArray());
		_previewSheet.SelectedItem = ActiveOrFirst();
		top.Controls.Add(_previewSheet);
		var run = SmallButton("▶ Vista previa", (s, e) => RunPreview());
		run.Font = new Font(Font, FontStyle.Bold);
		top.Controls.Add(run);
		top.Controls.Add(SmallButton("Ir al texto", (s, e) => ZoomToText()));
		top.Controls.Add(SmallButton("Ajustar", (s, e) => _zoom.FitToView()));

		_zoom.Dock = DockStyle.Fill;
		_zoom.EmptyText = "▶ Vista previa: muestra la hoja con los cambios (el modelo no cambia).\n\n" +
			"Arrastra el texto AS-BUILT para moverlo · rueda = zoom · doble clic = ajustar";
		_zoom.MarkerMoved += OnTextDragged;
		_previewInfo.Dock = DockStyle.Bottom;
		_previewInfo.Height = 24;
		_previewInfo.ForeColor = Color.DimGray;

		panel.Controls.Add(_zoom);
		panel.Controls.Add(_previewInfo);
		panel.Controls.Add(top);
		return panel;
	}

	// ───────────────────────────── Hojas ─────────────────────────────

	private SheetInfo ActiveOrFirst() =>
		_info.Sheets.FirstOrDefault(s => s.Id == _info.ActiveSheetId) ?? _info.Sheets.FirstOrDefault();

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
		ElementId target = ActiveOrFirst()?.Id;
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

	/// <summary>Valores del modelo que se ofrecen como "valor actual" de cada campo.</summary>
	private IEnumerable<string> Candidates(int field)
	{
		var values = new List<string>();
		IEnumerable<string> fromRevisions = field switch
		{
			0 => _info.RevNumbers,
			1 => _info.RevDates,
			_ => _info.RevDescriptions
		};
		values.AddRange(fromRevisions);

		foreach (ParamInfo p in _info.Params)
		{
			string name = AsBuiltEngine.Normalize(p.Name);
			foreach (string v in p.Values.Where(v => !string.IsNullOrWhiteSpace(v) && v != "<varios>"))
			{
				bool fits = field switch
				{
					0 => name.Contains("REV") && v.Length <= 8,
					1 => DateLike.IsMatch(v.Trim()),
					_ => name.Contains("DESC") || name.Contains("EMIS") || name.Contains("ESTADO")
				};
				if (fits)
				{
					values.Add(v.Trim());
				}
			}
		}

		return values.Distinct(StringComparer.CurrentCultureIgnoreCase);
	}

	/// <summary>Pone como "valor actual" la revisión vigente de la hoja (lo que hoy muestra el membrete).</summary>
	private void LoadCurrentRevision(SheetInfo sheet)
	{
		string[] current = { sheet?.RevNumber, sheet?.RevDate, sheet?.RevDescription };
		string[] fallback = { "R01", "22/06/2026", "EMITIDO PARA APROBACIÓN" };
		for (int i = 0; i < 3; i++)
		{
			_fieldOld[i].Text = string.IsNullOrWhiteSpace(current[i]) ? fallback[i] : current[i];
		}

		UpdateMatches();
	}

	private void FillParams()
	{
		foreach (ParamInfo p in _info.Params)
		{
			int row = _params.Rows.Add(false, p.Name, p.DisplayValue, string.Empty, p.ScopeText);
			_params.Rows[row].Tag = p;
			if (p.Scope == ParamScope.MembreteTipo)
			{
				_params.Rows[row].Cells[4].ToolTipText = "De tipo: cambia en todas las hojas con ese membrete.";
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
			bool text = filter.Length == 0 || (p.Name + " " + p.DisplayValue).IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
			bool changes = !_onlyMatches.Checked || row.Cells[2].Tag != null || (row.Cells[0].Value is bool b && b);
			row.Visible = text && changes;
		}
	}

	/// <summary>Muestra en la tabla qué parámetros cambiarán con el reemplazo (columna "Nuevo" en gris).</summary>
	private void UpdateMatches()
	{
		if (_fieldOld[0] == null || _params.Columns.Count == 0)
		{
			return;
		}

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
			row.Cells[2].Tag = hit ? newValue : null;
			row.Cells[2].ToolTipText = hit ? "→ " + newValue : string.Empty;
			if (hit)
			{
				matches++;
			}
		}

		_status.Text = matches > 0 ? $"{matches} parámetro(s) cambian con el reemplazo" : string.Empty;
		if (_onlyMatches.Checked)
		{
			FilterParams();
		}
	}

	private List<Replacement> ReadReplacements()
	{
		var list = new List<Replacement>();
		for (int i = 0; i < 3; i++)
		{
			string old = _fieldOld[i].Text.Trim();
			list.Add(_fieldOn[i].Checked && old.Length > 0
				? new Replacement { Field = _fieldOn[i].Text, OldValue = old, NewValue = _fieldNew[i].Text.Trim() }
				: null);
		}

		return list;
	}

	// ───────────────────────────── Texto ─────────────────────────────

	private void UpdateAnchorLabels()
	{
		bool free = _anchor.SelectedIndex == 0;
		_xLabel.Text = free ? "X (mm)" : "Margen X (mm)";
		_yLabel.Text = free ? "Y (mm)" : "Margen Y (mm)";
		string tip = free ? "Esquina superior izquierda del texto, medida desde la esquina inferior izquierda del membrete." : "Distancia hacia dentro desde la esquina.";
		_tips.SetToolTip(_x, tip);
		_tips.SetToolTip(_y, tip);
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
		RectangleF box = DrawStamp(g, ReadStyle(), _text.Text, pxPerMm, new PointF(_sample.Width / 2f, _sample.Height / 2f - 6),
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

	private void RunPreview(bool keepView = false)
	{
		if (!(_previewSheet.SelectedItem is SheetInfo sheet))
		{
			return;
		}

		AsBuiltSettings settings = BuildSettings();
		Cursor = Cursors.WaitCursor;
		_previewInfo.Text = "Generando vista previa de " + sheet + "…";
		_previewInfo.Refresh();
		try
		{
			PreviewResult result = _preview(settings, sheet.Id);
			RectangleF? marker = null;
			if (result.Image != null && settings.PlaceText)
			{
				if (result.Real && result.HasTextBox)
				{
					PointF a = ToPixel(result, result.TextMinX, result.TextMaxY);
					PointF b = ToPixel(result, result.TextMaxX, result.TextMinY);
					marker = RectangleF.FromLTRB(a.X, a.Y, b.X, b.Y);
				}
				else
				{
					// Sin simulación: se dibuja el texto encima de la imagen de la hoja (aproximado).
					using Graphics g = Graphics.FromImage(result.Image);
					marker = DrawStamp(g, settings.Style, settings.Text, PxPerFoot(result) / (float)MmPerFoot,
						ToPixel(result, result.AnchorX, result.AnchorY), HAlign(result.Anchor), VAlign(result.Anchor));
				}
			}

			// La primera vez, la posición libre parte de donde quedó el texto.
			if (_anchor.SelectedIndex == 0 && !_freePositionKnown && marker is RectangleF m && result.Image != null)
			{
				SetFreePosition(result, m);
			}

			Image old = _zoom.Image;
			_lastPreview = result;
			if (keepView)
			{
				_zoom.ReplaceImage(result.Image);
			}
			else
			{
				_zoom.Image = result.Image;
			}

			old?.Dispose();
			_zoom.Marker = marker;
			_previewInfo.Text = (result.Real ? "Vista previa real de " : "Vista previa aproximada de ") + sheet +
				(string.IsNullOrEmpty(result.Message) ? string.Empty : " · " + result.Message);
			if (!keepView && marker != null)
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

	/// <summary>El usuario soltó el texto en otro sitio: pasa a posición libre y se vuelve a generar la vista previa.</summary>
	private void OnTextDragged(RectangleF rect)
	{
		if (_lastPreview?.Image == null)
		{
			return;
		}

		_anchor.SelectedIndex = 0;
		SetFreePosition(_lastPreview, rect);
		RunPreview(keepView: true);
	}

	private void SetFreePosition(PreviewResult r, RectangleF rectPx)
	{
		double pxPerFoot = PxPerFoot(r);
		double left = r.MinX + rectPx.X / pxPerFoot;
		double top = r.MaxY - rectPx.Y / (r.Image.Height / Math.Max(1e-6, r.MaxY - r.MinY));
		_x.Value = Clamp(_x, (left - r.TbMinX) * MmPerFoot);
		_y.Value = Clamp(_y, (top - r.TbMinY) * MmPerFoot);
		_freePositionKnown = true;
	}

	private void ZoomToText()
	{
		PreviewResult r = _lastPreview;
		if (r?.Image == null)
		{
			return;
		}

		RectangleF area = _zoom.Marker ?? new RectangleF(ToPixel(r, r.AnchorX, r.AnchorY), SizeF.Empty);
		float pxPerMm = PxPerFoot(r) / (float)MmPerFoot;
		var center = new PointF(area.X + area.Width / 2f, area.Y + area.Height / 2f);
		float w = Math.Max(area.Width * 3f, 220 * pxPerMm);
		float h = Math.Max(area.Height * 3f, 160 * pxPerMm);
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
		TextAnchor.Libre or TextAnchor.SuperiorIzquierda or TextAnchor.InferiorIzquierda => StringAlignment.Near,
		TextAnchor.Centro => StringAlignment.Center,
		_ => StringAlignment.Far
	};

	private static StringAlignment VAlign(TextAnchor a) => a switch
	{
		TextAnchor.Libre or TextAnchor.SuperiorDerecha or TextAnchor.SuperiorIzquierda => StringAlignment.Near,
		TextAnchor.Centro => StringAlignment.Center,
		_ => StringAlignment.Far
	};

	// ───────────────────────────── Aplicar ─────────────────────────────

	private AsBuiltSettings BuildSettings()
	{
		_params.EndEdit();
		List<Replacement> replacements = ReadReplacements();
		var anchor = (TextAnchor)_anchor.SelectedIndex;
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
			// Libre sin posición conocida todavía: primero se coloca arriba a la derecha y luego se arrastra.
			Anchor = anchor == TextAnchor.Libre && !_freePositionKnown ? TextAnchor.SuperiorDerecha : anchor,
			XMm = (double)_x.Value,
			YMm = (double)_y.Value,
			ReplaceExistingText = _replaceText.Checked,
			HideCloudsByRevision = _hideCloudsRev.Checked,
			HideCloudsInViews = _hideCloudsViews.Checked,
			RemoveOtherRevisions = _removeRevisions.Checked
		};

		// En "Agregar revisión nueva" los valores nuevos se usan aunque el valor actual esté vacío.
		if (s.RevisionMode == RevisionMode.AgregarNueva)
		{
			s.RevNumber ??= NewOnly(0);
			s.RevDate ??= NewOnly(1);
			s.RevDescription ??= NewOnly(2);
		}

		foreach (DataGridViewRow row in _params.Rows)
		{
			if (row.Cells[0].Value is bool b && b)
			{
				var p = (ParamInfo)row.Tag;
				s.Edits.Add(new ParamEdit { Name = p.Name, Scope = p.Scope, Value = row.Cells[3].Value as string ?? string.Empty });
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

	private Replacement NewOnly(int i) =>
		_fieldOn[i].Checked ? new Replacement { Field = _fieldOn[i].Text, OldValue = string.Empty, NewValue = _fieldNew[i].Text.Trim() } : null;

	private void OnApply()
	{
		AsBuiltSettings s = BuildSettings();
		if (s.SheetIds.Count == 0)
		{
			MessageBox.Show(this, "Marca al menos una hoja.", "EMASY · As-Built", MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		if (s.PlaceText && (TextAnchor)_anchor.SelectedIndex == TextAnchor.Libre && !_freePositionKnown &&
			MessageBox.Show(this, "Aún no ubicaste el texto en la vista previa: irá en la esquina superior derecha.\n¿Continuar?",
				"EMASY · As-Built", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
		{
			return;
		}

		var lines = new List<string> { $"Hojas: {s.SheetIds.Count}" };
		string changes = string.Join("   ", s.Replacements().Select(r => $"{r.OldValue} → {r.NewValue}"));
		if (changes.Length > 0)
		{
			lines.Add("Cambio: " + changes);
		}

		if (s.Edits.Count > 0)
		{
			lines.Add($"Parámetros elegidos: {s.Edits.Count}");
		}

		if (s.PlaceText)
		{
			lines.Add($"Texto: \"{s.Text}\" {s.Style.SizeMm:0.##} mm");
		}

		if (MessageBox.Show(this, string.Join("\n", lines) + "\n\n¿Aplicar? (Ctrl+Z lo deshace)", "EMASY · As-Built",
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
		Width = 90
	};

	private static decimal Clamp(NumericUpDown n, double value) =>
		Math.Max(n.Minimum, Math.Min(n.Maximum, Math.Round((decimal)value, n.DecimalPlaces)));

	private static FlowLayoutPanel Row() => new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };

	private static Label Caption(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(3, 7, 6, 0) };

	private static Label Header(string text) => new Label
	{
		Text = text,
		AutoSize = true,
		ForeColor = Color.DimGray,
		Margin = new Padding(3, 2, 3, 0)
	};

	private static Button SmallButton(string text, EventHandler click)
	{
		var b = new Button { Text = text, AutoSize = true, Margin = new Padding(6, 2, 0, 0) };
		b.Click += click;
		return b;
	}

	private static GroupBox Group(string title, out TableLayoutPanel grid)
	{
		var box = new GroupBox { Text = title, Width = 560, AutoSize = true, Padding = new Padding(8, 4, 8, 6), Margin = new Padding(3, 8, 3, 0) };
		grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
		grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
		box.Controls.Add(grid);
		return box;
	}

	/// <summary>Una fila con dos pares etiqueta/control (el segundo par es opcional).</summary>
	private static void AddPair(TableLayoutPanel grid, object label1, Control control1, object label2, Control control2)
	{
		int row = grid.RowCount++;
		grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		grid.Controls.Add(AsLabel(label1), 0, row);
		grid.Controls.Add(control1, 1, row);
		if (control2 == null)
		{
			grid.SetColumnSpan(control1, 3);
			return;
		}

		grid.Controls.Add(AsLabel(label2), 2, row);
		grid.Controls.Add(control2, 3, row);
	}

	private static Label AsLabel(object label)
	{
		Label l = label as Label ?? new Label { Text = label as string ?? string.Empty };
		l.AutoSize = true;
		l.Margin = new Padding(3, 7, 3, 0);
		return l;
	}

	private static void StyleGrid(DataGridView grid)
	{
		grid.AllowUserToAddRows = false;
		grid.AllowUserToDeleteRows = false;
		grid.AllowUserToResizeRows = false;
		grid.RowHeadersVisible = false;
		grid.BackgroundColor = Color.White;
		grid.BorderStyle = BorderStyle.None;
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

	private sealed class YesNoItem
	{
		public YesNoItem(ParamInfo param) => Param = param;

		public ParamInfo Param { get; }

		public override string ToString() => Param.Name + (Param.Scope == ParamScope.MembreteTipo ? "  (tipo)" : string.Empty);
	}
}
