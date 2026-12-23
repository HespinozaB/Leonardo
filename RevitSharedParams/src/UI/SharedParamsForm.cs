using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using RevitSharedParams.Core;
using Color = System.Drawing.Color;
using Form = System.Windows.Forms.Form;
using Panel = System.Windows.Forms.Panel;
using Control = System.Windows.Forms.Control;

namespace RevitSharedParams.UI;

/// <summary>
/// Tabla tipo Excel de parámetros compartidos. Cada fila es un parámetro: "Activo" lo vincula al proyecto con las
/// categorías, tipo/ejemplar y grupo de la fila. Se edita como una hoja de cálculo (pegar desde Excel, rellenar
/// hacia abajo, deshacer, varias filas a la vez) y nada toca el modelo hasta pulsar "Aplicar cambios".
/// </summary>
internal sealed class SharedParamsForm : Form
{
	private const int CActive = 0;
	private const int CState = 1;
	private const int CName = 2;
	private const int CGroup = 3;
	private const int CSpec = 4;
	private const int CBinding = 5;
	private const int CPropGroup = 6;
	private const int CCats = 7;
	private const int CVary = 8;
	private const int CVisible = 9;
	private const int CEditable = 10;
	private const int CDesc = 11;
	private const int CGuid = 12;

	private const string Instance = "Ejemplar";
	private const string TypeBinding = "Tipo";

	private static readonly string[] Headers =
	{
		"Activo", "Estado", "Nombre", "Grupo (archivo)", "Tipo de dato", "Tipo / Ejemplar", "Agrupar en", "Categorías",
		"Varía entre grupos", "Visible", "Editable por usuario", "Descripción", "GUID"
	};

	/// <summary>Encabezados aceptados al importar o pegar con títulos (normalizados: solo letras).</summary>
	private static readonly Dictionary<string, int> HeaderAliases = new()
	{
		["activo"] = CActive, ["active"] = CActive, ["activar"] = CActive, ["vincular"] = CActive, ["vinculado"] = CActive,
		["nombre"] = CName, ["name"] = CName, ["parametro"] = CName, ["parameter"] = CName, ["nombredelparametro"] = CName,
		["grupoarchivo"] = CGroup, ["grupo"] = CGroup, ["group"] = CGroup, ["grupodelarchivo"] = CGroup, ["parametergroup"] = CGroup,
		["tipodedato"] = CSpec, ["tipodato"] = CSpec, ["datatype"] = CSpec, ["tipodeparametro"] = CSpec, ["spec"] = CSpec,
		["typeofparameter"] = CSpec, ["tipo"] = CSpec, ["type"] = CSpec,
		["tipoejemplar"] = CBinding, ["ejemplartipo"] = CBinding, ["vinculo"] = CBinding, ["binding"] = CBinding,
		["instancetype"] = CBinding, ["typeinstance"] = CBinding, ["tipooejemplar"] = CBinding, ["instancia"] = CBinding,
		["agruparen"] = CPropGroup, ["grupodepropiedades"] = CPropGroup, ["groupunder"] = CPropGroup,
		["grupodeparametros"] = CPropGroup, ["propertygroup"] = CPropGroup,
		["categorias"] = CCats, ["categories"] = CCats, ["categoria"] = CCats, ["category"] = CCats,
		["variaentregrupos"] = CVary, ["varia"] = CVary, ["varybetweengroups"] = CVary, ["valuesvarybygroupinstance"] = CVary,
		["visible"] = CVisible,
		["editableporusuario"] = CEditable, ["editable"] = CEditable, ["usermodifiable"] = CEditable, ["modificable"] = CEditable,
		["descripcion"] = CDesc, ["description"] = CDesc, ["tooltip"] = CDesc, ["informacionsobreherramientas"] = CDesc,
		["guid"] = CGuid
	};

	private static readonly int[] TextColumns = { CName, CGroup, CCats, CDesc, CGuid };

	private static readonly int[] CheckColumns = { CActive, CVary, CVisible, CEditable };

	private static readonly Color LockedBack = Color.FromArgb(242, 242, 242);
	private static readonly Color NewBack = Color.FromArgb(220, 235, 250);
	private static readonly Color ChangedBack = Color.FromArgb(255, 243, 196);
	private static readonly Color ErrorBack = Color.FromArgb(248, 208, 208);
	private static readonly Color ActiveBack = Color.FromArgb(214, 240, 218);

	private readonly SharedParamService _service;
	private readonly Catalog _catalog;
	private readonly Dictionary<string, Option> _specByLabel = new();
	private readonly Dictionary<string, Option> _groupByLabel = new();

	private readonly DataGridView _grid = new();
	private readonly Label _file = new() { AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(0, 7, 0, 0) };
	private readonly TextBox _search = new() { Width = 220, PlaceholderText = "Buscar (nombre, grupo, categoría…)" };
	private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
	private readonly Label _status = new() { AutoSize = true, Padding = new Padding(0, 9, 0, 0) };
	private readonly Button _apply = new() { Text = "Aplicar cambios", Width = 130, Height = 30 };
	private readonly ToolTip _tips = new();

	private readonly Stack<List<UndoItem>> _undo = new();
	private List<UndoItem> _undoBatch;
	private object _editOld;
	private bool _loading;
	private string _lastGroup = "General";

	public SharedParamsForm(SharedParamService service)
	{
		_service = service;
		_catalog = service.Catalog;
		Text = "EMASY · Parámetros compartidos · " + service.DocumentTitle;
		StartPosition = FormStartPosition.CenterParent;
		Size = new Size(1500, 820);
		MinimumSize = new Size(900, 500);
		Font = new System.Drawing.Font("Segoe UI", 9f);
		KeyPreview = true;
		ShowInTaskbar = false;

		BuildLayout();
		BuildGrid();
		Reload();
	}

	// ======================================================================================== Interfaz

	private void BuildLayout()
	{
		var fileBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(6, 5, 6, 0), WrapContents = false };
		fileBar.Controls.Add(new Label { Text = "Archivo de parámetros compartidos:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
		fileBar.Controls.Add(_file);
		fileBar.Controls.Add(MakeButton("Abrir…", "Elegir otro archivo .txt de parámetros compartidos", OpenFile));
		fileBar.Controls.Add(MakeButton("Nuevo…", "Crear un archivo de parámetros compartidos vacío y usarlo", NewFile));
		fileBar.Controls.Add(MakeButton("Recargar", "Volver a leer el archivo y el proyecto (descarta lo no aplicado)", () =>
		{
			if (ConfirmDiscard())
			{
				Reload();
			}
		}));

		var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(6, 4, 6, 0), WrapContents = false };
		_filter.Items.AddRange(new object[] { "Todos", "Activos", "Inactivos", "Nuevos", "Con cambios", "Con errores" });
		_filter.SelectedIndex = 0;
		_search.TextChanged += (s, e) => ApplyFilter();
		_filter.SelectedIndexChanged += (s, e) => ApplyFilter();
		tools.Controls.Add(_search);
		tools.Controls.Add(_filter);
		tools.Controls.Add(Separator());
		tools.Controls.Add(MakeButton("＋ Fila", "Añadir un parámetro nuevo (o escribe en la última fila)", AddEmptyRow));
		tools.Controls.Add(MakeButton("Duplicar", "Duplicar las filas seleccionadas como parámetros nuevos (Ctrl+Shift+D)", DuplicateRows));
		tools.Controls.Add(MakeButton("Quitar nuevas", "Quitar de la tabla las filas nuevas seleccionadas (aún no creadas)", RemoveNewRows));
		tools.Controls.Add(Separator());
		tools.Controls.Add(MakeButton("✔ Activar", "Marcar como activos los seleccionados (Ctrl+Espacio alterna)", () => SetActive(true)));
		tools.Controls.Add(MakeButton("✖ Desactivar", "Desmarcar los seleccionados", () => SetActive(false)));
		tools.Controls.Add(MakeButton("Categorías…", "Elegir categorías para todas las filas seleccionadas (doble clic en la celda para una sola)", PickCategories));
		tools.Controls.Add(Separator());
		tools.Controls.Add(MakeButton("Importar Excel/CSV…", "Leer un .xlsx o .csv con encabezados (Nombre, Tipo de dato, Categorías…)", ImportFile));
		tools.Controls.Add(MakeButton("Exportar…", "Guardar la tabla visible como .xlsx o .csv (sirve también de plantilla)", ExportFile));
		tools.Controls.Add(MakeButton("?", "Atajos de teclado y ayuda", ShowHelp));

		var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 6, 8, 6) };
		var close = new Button { Text = "Cerrar", Width = 90, Height = 30, Dock = DockStyle.Right };
		_apply.Dock = DockStyle.Right;
		_apply.Font = new System.Drawing.Font(Font, FontStyle.Bold);
		_apply.Click += (s, e) => ApplyChanges();
		close.Click += (s, e) => Close();
		_status.Dock = DockStyle.Left;
		bottom.Controls.Add(_status);
		bottom.Controls.Add(_apply);
		bottom.Controls.Add(new Panel { Width = 8, Dock = DockStyle.Right });
		bottom.Controls.Add(close);
		_tips.SetToolTip(_apply, "Crea en el archivo los parámetros nuevos y vincula / actualiza / desvincula en el proyecto (Ctrl+S)");

		_grid.Dock = DockStyle.Fill;
		Controls.Add(_grid);
		Controls.Add(tools);
		Controls.Add(fileBar);
		Controls.Add(bottom);

		FormClosing += (s, e) =>
		{
			if (!ConfirmDiscard())
			{
				e.Cancel = true;
			}
		};
	}

	private Button MakeButton(string text, string tip, Action action)
	{
		var b = new Button { Text = text, AutoSize = true, Height = 28, Margin = new Padding(2, 0, 2, 0) };
		b.Click += (s, e) => action();
		_tips.SetToolTip(b, tip);
		return b;
	}

	private static Control Separator() => new Label { Width = 1, Height = 24, BackColor = Color.Silver, Margin = new Padding(6, 2, 6, 0) };

	private void BuildGrid()
	{
		_grid.AllowUserToAddRows = true;
		_grid.AllowUserToDeleteRows = false;
		_grid.AllowUserToResizeRows = false;
		_grid.RowHeadersWidth = 28;
		_grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
		_grid.MultiSelect = true;
		_grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
		_grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
		_grid.BackgroundColor = Color.White;
		_grid.BorderStyle = BorderStyle.None;
		_grid.EnableHeadersVisualStyles = false;
		_grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(31, 94, 160);
		_grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
		_grid.ColumnHeadersDefaultCellStyle.Font = new System.Drawing.Font(Font, FontStyle.Bold);
		_grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
		_grid.ColumnHeadersHeight = 30;
		_grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(160, 196, 232);
		_grid.DefaultCellStyle.SelectionForeColor = Color.Black;
		_grid.GridColor = Color.FromArgb(218, 220, 224);
		_grid.RowTemplate.Height = 24;
		typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
			?.SetValue(_grid, true);

		foreach (Option o in _catalog.Specs)
		{
			_specByLabel[o.Label] = o;
		}

		foreach (Option o in _catalog.Groups)
		{
			_groupByLabel[o.Label] = o;
		}

		_grid.Columns.Add(Check(Headers[CActive], 55));
		_grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Headers[CState], Width = 130, ReadOnly = true });
		_grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Headers[CName], Width = 220, Frozen = false });
		_grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Headers[CGroup], Width = 130 });
		_grid.Columns.Add(Combo(Headers[CSpec], 170, _catalog.Specs.Select(o => o.Label)));
		_grid.Columns.Add(Combo(Headers[CBinding], 95, new[] { Instance, TypeBinding }));
		_grid.Columns.Add(Combo(Headers[CPropGroup], 150, _catalog.Groups.Select(o => o.Label)));
		_grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Headers[CCats], Width = 260 });
		_grid.Columns.Add(Check(Headers[CVary], 70));
		_grid.Columns.Add(Check(Headers[CVisible], 55));
		_grid.Columns.Add(Check(Headers[CEditable], 70));
		_grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Headers[CDesc], Width = 220 });
		_grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = Headers[CGuid], Width = 260 });
		foreach (DataGridViewColumn c in _grid.Columns)
		{
			c.SortMode = DataGridViewColumnSortMode.Programmatic;
			c.HeaderCell.Style.WrapMode = DataGridViewTriState.True;
		}

		_grid.Columns[CName].Frozen = true; // Activo, Estado y Nombre quedan fijos al desplazar.
		_grid.Columns[CCats].ToolTipText = "Doble clic para elegir. También se puede escribir o pegar: Muros; Puertas; Ventanas";

		_grid.DefaultValuesNeeded += (s, e) => InitRowDefaults(e.Row);
		_grid.UserAddedRow += (s, e) =>
		{
			DataGridViewRow row = _grid.Rows[e.Row.Index - 1];
			row.Tag ??= new RowInfo();
			PushUndo(new List<UndoItem> { UndoItem.Added(row) });
			RefreshStates();
		};
		_grid.CellBeginEdit += (s, e) => _editOld = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value;
		_grid.CellValueChanged += OnCellValueChanged;
		_grid.CurrentCellDirtyStateChanged += (s, e) =>
		{
			// Casillas y desplegables se confirman al instante, como en Excel.
			if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell or DataGridViewComboBoxCell)
			{
				_grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
			}
		};
		_grid.DataError += (s, e) => e.ThrowException = false;
		_grid.CellDoubleClick += (s, e) =>
		{
			if (e.RowIndex >= 0 && e.ColumnIndex == CCats && !_grid.Rows[e.RowIndex].IsNewRow)
			{
				PickCategories();
			}
		};
		_grid.CellClick += (s, e) =>
		{
			// Un clic en un desplegable de la celda actual lo abre directamente.
			if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.SelectedCells.Count > 1)
			{
				return;
			}

			DataGridViewCell cell = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
			if (cell is DataGridViewComboBoxCell && !cell.ReadOnly && _grid.BeginEdit(true) && _grid.EditingControl is ComboBox combo)
			{
				combo.DroppedDown = true;
			}
		};
		_grid.EditingControlShowing += (s, e) =>
		{
			if (e.Control is TextBox tb)
			{
				tb.AutoCompleteMode = AutoCompleteMode.None;
				if (_grid.CurrentCell?.ColumnIndex == CGroup)
				{
					var source = new AutoCompleteStringCollection();
					source.AddRange(AllGroupNames().ToArray());
					tb.AutoCompleteCustomSource = source;
					tb.AutoCompleteSource = AutoCompleteSource.CustomSource;
					tb.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
				}
			}
			else if (e.Control is ComboBox cb)
			{
				cb.MaxDropDownItems = 25;
			}
		};
		_grid.ColumnHeaderMouseClick += (s, e) => SortBy(e.ColumnIndex);
		_grid.KeyDown += OnGridKeyDown;
		_grid.CellToolTipTextNeeded += (s, e) =>
		{
			if (e.RowIndex >= 0 && e.ColumnIndex == CState && _grid.Rows[e.RowIndex].Tag is RowInfo info && info.Errors.Count > 0)
			{
				e.ToolTipText = string.Join("\n", info.Errors);
			}
		};

		var menu = new ContextMenuStrip();
		menu.Items.Add("Copiar\tCtrl+C", null, (s, e) => CopySelection());
		menu.Items.Add("Pegar\tCtrl+V", null, (s, e) => PasteClipboard());
		menu.Items.Add("Rellenar hacia abajo\tCtrl+D", null, (s, e) => FillDown());
		menu.Items.Add("Borrar contenido\tSupr", null, (s, e) => ClearSelection());
		menu.Items.Add("Deshacer\tCtrl+Z", null, (s, e) => Undo());
		menu.Items.Add(new ToolStripSeparator());
		menu.Items.Add("Activar", null, (s, e) => SetActive(true));
		menu.Items.Add("Desactivar", null, (s, e) => SetActive(false));
		menu.Items.Add("Categorías…", null, (s, e) => PickCategories());
		menu.Items.Add("Copiar categorías de la primera fila seleccionada", null, (s, e) => FillColumnFromFirst(CCats));
		menu.Items.Add(new ToolStripSeparator());
		menu.Items.Add("Duplicar como nuevos\tCtrl+Shift+D", null, (s, e) => DuplicateRows());
		menu.Items.Add("Quitar filas nuevas", null, (s, e) => RemoveNewRows());
		_grid.ContextMenuStrip = menu;
		_grid.CellMouseDown += (s, e) =>
		{
			// Clic derecho fuera de la selección: selecciona esa celda (como Excel).
			if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0 && !_grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Selected)
			{
				_grid.ClearSelection();
				_grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
			}
		};
	}

	private static DataGridViewCheckBoxColumn Check(string header, int width) => new()
	{
		HeaderText = header,
		Width = width,
		TrueValue = true,
		FalseValue = false
	};

	private static DataGridViewComboBoxColumn Combo(string header, int width, IEnumerable<string> items)
	{
		var column = new DataGridViewComboBoxColumn
		{
			HeaderText = header,
			Width = width,
			DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox,
			DisplayStyleForCurrentCellOnly = true,
			FlatStyle = FlatStyle.Flat,
			DropDownWidth = Math.Max(width, 280)
		};
		column.Items.AddRange(items.Cast<object>().ToArray());
		return column;
	}

	// ======================================================================================== Datos

	private sealed class RowInfo
	{
		/// <summary>Estado leído de Revit (null = fila nueva).</summary>
		public ParamData Source;

		public string Snapshot = string.Empty;

		public bool Changed;

		public List<string> Errors = new();
	}

	private void Reload()
	{
		_loading = true;
		_grid.SuspendLayout();
		try
		{
			_grid.Rows.Clear();
			_undo.Clear();
			List<ParamData> data = _service.Load();
			foreach (ParamData d in data)
			{
				AddRow(d);
			}

			UpdateFileLabel();
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudieron leer los parámetros: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
		finally
		{
			_grid.ResumeLayout();
			_loading = false;
		}

		RefreshStates();
		ApplyFilter();
	}

	private void UpdateFileLabel()
	{
		string path = _service.SharedParametersFile;
		_file.Text = string.IsNullOrWhiteSpace(path) ? "(ninguno)" : path;
		_file.ForeColor = _service.FileProblem.Length > 0 ? Color.Firebrick : Color.DimGray;
		_tips.SetToolTip(_file, _service.FileProblem.Length > 0 ? _service.FileProblem : path);
	}

	private DataGridViewRow AddRow(ParamData d, int index = -1)
	{
		int i;
		if (index >= 0)
		{
			_grid.Rows.Insert(index, 1);
			i = index;
		}
		else
		{
			i = _grid.Rows.Add();
		}

		DataGridViewRow row = _grid.Rows[i];
		bool exists = d.Exists;
		row.Tag = new RowInfo { Source = exists ? d : null };
		bool wasLoading = _loading;
		_loading = true;
		WriteRow(row, d);
		_loading = wasLoading;

		foreach (int c in new[] { CName, CGroup, CSpec, CVisible, CEditable, CDesc, CGuid })
		{
			Lock(row.Cells[c], exists);
		}

		if (exists)
		{
			((RowInfo)row.Tag).Snapshot = Signature(row);
		}

		return row;
	}

	private void WriteRow(DataGridViewRow row, ParamData d)
	{
		row.Cells[CActive].Value = d.Active;
		row.Cells[CName].Value = d.Name;
		row.Cells[CGroup].Value = d.FileGroup;
		row.Cells[CSpec].Value = SpecLabel(d.Spec);
		row.Cells[CBinding].Value = d.IsInstance ? Instance : TypeBinding;
		row.Cells[CPropGroup].Value = GroupLabel(d.PropertyGroup);
		row.Cells[CCats].Value = _catalog.CategoriesText(d.Categories);
		row.Cells[CVary].Value = d.VaryBetweenGroups;
		row.Cells[CVisible].Value = d.Visible;
		row.Cells[CEditable].Value = d.UserModifiable;
		row.Cells[CDesc].Value = d.Description;
		row.Cells[CGuid].Value = d.Guid?.ToString() ?? string.Empty;
	}

	private string SpecLabel(ForgeTypeId spec)
	{
		Option o = _catalog.FindSpecById(spec);
		if (o != null)
		{
			return o.Label;
		}

		// Tipo no listado (p. ej. de una versión posterior): se añade al desplegable para poder mostrarlo.
		string label = "(otro) " + Catalog.Key(spec);
		var column = (DataGridViewComboBoxColumn)_grid.Columns[CSpec];
		if (!column.Items.Contains(label))
		{
			column.Items.Add(label);
			_specByLabel[label] = new Option(label, spec);
		}

		return label;
	}

	private string GroupLabel(ForgeTypeId group)
	{
		Option o = _catalog.FindGroupById(group);
		if (o != null)
		{
			return o.Label;
		}

		string label = "(otro) " + Catalog.Key(group);
		var column = (DataGridViewComboBoxColumn)_grid.Columns[CPropGroup];
		if (!column.Items.Contains(label))
		{
			column.Items.Add(label);
			_groupByLabel[label] = new Option(label, group);
		}

		return label;
	}

	private static void Lock(DataGridViewCell cell, bool locked)
	{
		cell.ReadOnly = locked;
		cell.Style.BackColor = locked ? LockedBack : Color.Empty;
		cell.Style.ForeColor = locked ? Color.DimGray : Color.Empty;
	}

	private void InitRowDefaults(DataGridViewRow row)
	{
		row.Cells[CActive].Value = true;
		row.Cells[CGroup].Value = _lastGroup;
		row.Cells[CSpec].Value = _catalog.DefaultSpec?.Label;
		row.Cells[CBinding].Value = Instance;
		row.Cells[CPropGroup].Value = _catalog.DefaultGroup?.Label;
		row.Cells[CCats].Value = string.Empty;
		row.Cells[CVary].Value = false;
		row.Cells[CVisible].Value = true;
		row.Cells[CEditable].Value = true;
		row.Cells[CDesc].Value = string.Empty;
		row.Cells[CGuid].Value = string.Empty;
	}

	private DataGridViewRow NewRow(int index = -1)
	{
		int i;
		if (index >= 0)
		{
			_grid.Rows.Insert(index, 1);
			i = index;
		}
		else
		{
			i = _grid.Rows.Add();
		}

		DataGridViewRow row = _grid.Rows[i];
		row.Tag = new RowInfo();
		bool wasLoading = _loading;
		_loading = true;
		InitRowDefaults(row);
		_loading = wasLoading;
		_undoBatch?.Add(UndoItem.Added(row));
		return row;
	}

	private IEnumerable<DataGridViewRow> DataRows() => _grid.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow);

	private static RowInfo Info(DataGridViewRow row) => row.Tag as RowInfo ?? (RowInfo)(row.Tag = new RowInfo());

	private static string CellText(DataGridViewRow row, int col) => Convert.ToString(row.Cells[col].Value)?.Trim() ?? string.Empty;

	private static bool Bool(DataGridViewRow row, int col) => row.Cells[col].Value is bool b && b;

	private IEnumerable<string> AllGroupNames() =>
		_service.FileGroups.Concat(DataRows().Select(r => CellText(r, CGroup)))
			.Where(g => g.Length > 0 && g != SharedParamService.ProjectOnlyGroup)
			.Distinct(StringComparer.CurrentCultureIgnoreCase)
			.OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase);

	/// <summary>Valores editables de la fila, para saber si cambió respecto a lo leído de Revit.</summary>
	private string Signature(DataGridViewRow row)
	{
		List<ElementId> cats = _catalog.ParseCategories(CellText(row, CCats), out List<string> unknown);
		bool instance = CellText(row, CBinding) != TypeBinding;
		return string.Join("|", new[]
		{
			Bool(row, CActive).ToString(), CellText(row, CName), CellText(row, CGroup), CellText(row, CSpec), instance.ToString(),
			CellText(row, CPropGroup),
			string.Join(",", cats.Select(c => c.Value).OrderBy(v => v)) + "+" + string.Join(",", unknown),
			(instance && Bool(row, CVary)).ToString(), Bool(row, CVisible).ToString(), Bool(row, CEditable).ToString(),
			CellText(row, CDesc), CellText(row, CGuid)
		});
	}

	/// <summary>Convierte la fila en un ParamData para aplicar; devuelve los errores encontrados.</summary>
	private ParamData ReadRow(DataGridViewRow row, List<string> errors)
	{
		RowInfo info = Info(row);
		ParamData source = info.Source;
		var d = new ParamData
		{
			Active = Bool(row, CActive),
			Name = CellText(row, CName),
			FileGroup = CellText(row, CGroup),
			IsInstance = CellText(row, CBinding) != TypeBinding,
			Visible = Bool(row, CVisible),
			UserModifiable = Bool(row, CEditable),
			Description = Convert.ToString(row.Cells[CDesc].Value) ?? string.Empty,
			FileDefinition = source?.FileDefinition,
			ProjectDefinition = source?.ProjectDefinition
		};
		d.VaryBetweenGroups = d.IsInstance && Bool(row, CVary);

		if (source != null)
		{
			d.Spec = source.Spec;
			d.Guid = source.Guid;
		}
		else
		{
			d.Spec = _specByLabel.TryGetValue(CellText(row, CSpec), out Option spec) ? spec.Id : null;
			string guid = CellText(row, CGuid);
			if (guid.Length > 0)
			{
				if (Guid.TryParse(guid, out Guid g))
				{
					d.Guid = g;
				}
				else
				{
					errors.Add("GUID no válido.");
				}
			}

			if (d.Name.Length == 0)
			{
				errors.Add("Falta el nombre.");
			}
			else if (Regex.IsMatch(d.Name, @"[\\:{}\[\]|;<>?`~]"))
			{
				errors.Add("El nombre tiene caracteres no permitidos: \\ : { } [ ] | ; < > ? ` ~");
			}

			if (d.Spec == null)
			{
				errors.Add("Elige el tipo de dato.");
			}
		}

		string group = CellText(row, CPropGroup);
		d.PropertyGroup = _groupByLabel.TryGetValue(group, out Option g2) ? g2.Id : _catalog.DefaultGroup?.Id;

		d.Categories = _catalog.ParseCategories(CellText(row, CCats), out List<string> unknown);
		if (unknown.Count > 0)
		{
			errors.Add("Categorías desconocidas: " + string.Join(", ", unknown));
		}

		if (d.Active && d.Categories.Count == 0)
		{
			errors.Add("Para activarlo elige al menos una categoría.");
		}

		return d;
	}

	/// <summary>Recalcula estado, errores y colores de todas las filas (nombres/GUID repetidos dependen de las demás).</summary>
	private void RefreshStates()
	{
		if (_loading)
		{
			return;
		}

		List<DataGridViewRow> rows = DataRows().ToList();
		var names = rows.GroupBy(r => CellText(r, CName), StringComparer.CurrentCultureIgnoreCase)
			.ToDictionary(g => g.Key, g => g.Count(), StringComparer.CurrentCultureIgnoreCase);
		var guids = rows.Select(r => CellText(r, CGuid)).Where(g => g.Length > 0)
			.GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

		int active = 0, changed = 0, errors = 0, created = 0;
		foreach (DataGridViewRow row in rows)
		{
			RowInfo info = Info(row);
			var list = new List<string>();
			ParamData d = ReadRow(row, list);
			if (info.Source == null)
			{
				if (d.Name.Length > 0 && names.GetValueOrDefault(d.Name) > 1)
				{
					list.Add("Nombre repetido en la tabla.");
				}

				string guid = CellText(row, CGuid);
				if (guid.Length > 0 && guids.GetValueOrDefault(guid) > 1)
				{
					list.Add("GUID repetido en la tabla.");
				}
			}

			info.Errors = list;
			info.Changed = info.Source == null || Signature(row) != info.Snapshot;

			bool instance = CellText(row, CBinding) != TypeBinding;
			DataGridViewCell vary = row.Cells[CVary];
			vary.ReadOnly = !instance;
			vary.Style.BackColor = instance ? Color.Empty : LockedBack;

			string state;
			Color back;
			if (info.Changed && list.Count > 0)
			{
				state = "⚠ " + list[0];
				back = ErrorBack;
				errors++;
			}
			else if (info.Source == null)
			{
				state = d.Active ? "✚ Nuevo + activar" : "✚ Nuevo (solo archivo)";
				back = NewBack;
				created++;
			}
			else if (info.Changed)
			{
				state = d.Active && !info.Source.WasBound ? "✎ Activar"
					: !d.Active && info.Source.WasBound ? "✎ Desactivar"
					: d.Active ? "✎ Modificar" : "○ Inactivo";
				back = ChangedBack;
				if (d.Active || info.Source.WasBound)
				{
					changed++;
				}
			}
			else
			{
				state = d.Active ? "● Activo" : "○ Inactivo";
				back = d.Active ? ActiveBack : Color.Empty;
			}

			if (d.Active)
			{
				active++;
			}

			row.Cells[CState].Value = state;
			row.Cells[CState].Style.BackColor = back;
			row.DefaultCellStyle.ForeColor = d.Active || info.Source == null ? Color.Black : Color.FromArgb(110, 110, 110);
		}

		int pending = created + changed;
		_status.Text = $"{rows.Count} parámetro(s) · {active} activo(s) · {created} nuevo(s) · {changed} con cambios" +
			(errors > 0 ? $" · {errors} con error" : string.Empty) +
			(_service.FileProblem.Length > 0 ? "   ⚠ " + _service.FileProblem : string.Empty);
		_status.ForeColor = errors > 0 ? Color.Firebrick : Color.Black;
		_apply.Enabled = pending + errors > 0;
		_apply.Text = pending > 0 ? $"Aplicar cambios ({pending})" : "Aplicar cambios";
	}

	private bool HasPendingChanges() => DataRows().Any(r => Info(r).Changed);

	private bool ConfirmDiscard()
	{
		_grid.EndEdit();
		if (!HasPendingChanges())
		{
			return true;
		}

		return MessageBox.Show(this, "Hay cambios sin aplicar. ¿Descartarlos?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question)
			== DialogResult.Yes;
	}

	// ======================================================================================== Edición tipo Excel

	private void OnCellValueChanged(object sender, DataGridViewCellEventArgs e)
	{
		if (_loading || e.RowIndex < 0)
		{
			return;
		}

		DataGridViewRow row = _grid.Rows[e.RowIndex];
		if (row.IsNewRow)
		{
			return;
		}

		object value = row.Cells[e.ColumnIndex].Value;
		if (_undoBatch == null && !Equals(_editOld, value))
		{
			PushUndo(new List<UndoItem> { new UndoItem(row, e.ColumnIndex, _editOld) });
			_editOld = value;
		}

		if (e.ColumnIndex == CGroup && CellText(row, CGroup).Length > 0)
		{
			_lastGroup = CellText(row, CGroup);
		}

		if (e.ColumnIndex == CCats)
		{
			// Normaliza lo escrito: "muros,puertas" → "Muros; Puertas" (lo desconocido se deja para que se vea).
			string normalized = NormalizeCategories(CellText(row, CCats));
			if (normalized != CellText(row, CCats))
			{
				_loading = true;
				row.Cells[CCats].Value = normalized;
				_loading = false;
			}
		}

		if (_undoBatch == null)
		{
			RefreshStates();
		}
	}

	private string NormalizeCategories(string text)
	{
		List<ElementId> ids = _catalog.ParseCategories(text.Replace(',', ';'), out List<string> unknown);
		IEnumerable<string> names = _catalog.CategoriesText(ids).Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries);
		return string.Join("; ", names.Concat(unknown));
	}

	private void OnGridKeyDown(object sender, KeyEventArgs e)
	{
		if (_grid.IsCurrentCellInEditMode)
		{
			return;
		}

		bool handled = true;
		if (e.Control && e.KeyCode == Keys.V)
		{
			PasteClipboard();
		}
		else if (e.Control && e.KeyCode == Keys.C)
		{
			CopySelection();
		}
		else if (e.Control && e.Shift && e.KeyCode == Keys.D)
		{
			DuplicateRows();
		}
		else if (e.Control && e.KeyCode == Keys.D)
		{
			FillDown();
		}
		else if (e.Control && e.KeyCode == Keys.Z)
		{
			Undo();
		}
		else if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back)
		{
			ClearSelection();
		}
		else if (e.KeyCode == Keys.Space && _grid.CurrentCell is DataGridViewCheckBoxCell current)
		{
			// Espacio sobre una casilla alterna todas las casillas seleccionadas de esa columna.
			bool value = !(current.Value is bool b && b);
			SetCells(_grid.SelectedCells.Cast<DataGridViewCell>().Where(c => c.ColumnIndex == current.ColumnIndex), _ => value);
		}
		else if (e.Control && e.KeyCode == Keys.Space)
		{
			bool value = !SelectedRows().All(r => Bool(r, CActive));
			SetActive(value);
		}
		else
		{
			handled = false;
		}

		if (handled)
		{
			e.Handled = true;
			e.SuppressKeyPress = true;
		}
	}

	protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
	{
		if (keyData == (Keys.Control | Keys.S))
		{
			ApplyChanges();
			return true;
		}

		if (keyData == (Keys.Control | Keys.F))
		{
			_search.Focus();
			_search.SelectAll();
			return true;
		}

		return base.ProcessCmdKey(ref msg, keyData);
	}

	private List<DataGridViewRow> SelectedRows() =>
		_grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.OwningRow)
			.Concat(_grid.CurrentCell != null ? new[] { _grid.CurrentCell.OwningRow } : Array.Empty<DataGridViewRow>())
			.Where(r => !r.IsNewRow && r.Visible)
			.Distinct()
			.OrderBy(r => r.Index)
			.ToList();

	/// <summary>Cambia varias celdas como una sola operación (un solo Ctrl+Z).</summary>
	private void SetCells(IEnumerable<DataGridViewCell> cells, Func<DataGridViewCell, object> value)
	{
		_grid.EndEdit();
		BeginBatch();
		foreach (DataGridViewCell cell in cells.ToList())
		{
			if (!cell.ReadOnly && !cell.OwningRow.IsNewRow)
			{
				SetValue(cell, value(cell));
			}
		}

		EndBatch();
	}

	private void SetValue(DataGridViewCell cell, object value)
	{
		if (Equals(cell.Value, value))
		{
			return;
		}

		_undoBatch?.Add(new UndoItem(cell.OwningRow, cell.ColumnIndex, cell.Value));
		cell.Value = value;
	}

	private void SetActive(bool value) =>
		SetCells(SelectedRows().Select(r => r.Cells[CActive]), _ => value);

	/// <summary>Copia la selección como texto separado por tabuladores (lo que espera Excel); casillas como Sí/No.</summary>
	private void CopySelection()
	{
		_grid.EndEdit();
		List<DataGridViewCell> cells = _grid.SelectedCells.Cast<DataGridViewCell>().Where(c => c.OwningRow.Visible && !c.OwningRow.IsNewRow).ToList();
		if (cells.Count == 0)
		{
			return;
		}

		List<DataGridViewColumn> columns = cells.Select(c => c.OwningColumn).Distinct().OrderBy(c => c.DisplayIndex).ToList();
		var lines = new List<string>();
		foreach (DataGridViewRow row in cells.Select(c => c.OwningRow).Distinct().OrderBy(r => r.Index))
		{
			lines.Add(string.Join("\t", columns.Select(col =>
			{
				DataGridViewCell cell = row.Cells[col.Index];
				if (!cell.Selected)
				{
					return string.Empty;
				}

				string value = CheckColumns.Contains(col.Index) ? (Bool(row, col.Index) ? "Sí" : "No") : Convert.ToString(cell.Value) ?? string.Empty;
				return value.IndexOfAny(new[] { '\t', '\n', '"' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
			})));
		}

		Clipboard.SetText(string.Join("\r\n", lines));
	}

	private void ClearSelection() =>
		SetCells(_grid.SelectedCells.Cast<DataGridViewCell>().Where(c => TextColumns.Contains(c.ColumnIndex)), _ => string.Empty);

	/// <summary>Ctrl+D: copia el valor de la primera fila seleccionada al resto, en cada columna seleccionada.</summary>
	private void FillDown()
	{
		_grid.EndEdit();
		BeginBatch();
		foreach (IGrouping<int, DataGridViewCell> column in _grid.SelectedCells.Cast<DataGridViewCell>().GroupBy(c => c.ColumnIndex))
		{
			List<DataGridViewCell> cells = column.Where(c => !c.OwningRow.IsNewRow && c.OwningRow.Visible).OrderBy(c => c.RowIndex).ToList();
			if (cells.Count < 2)
			{
				continue;
			}

			object first = cells[0].Value;
			foreach (DataGridViewCell cell in cells.Skip(1).Where(c => !c.ReadOnly))
			{
				SetValue(cell, first);
			}
		}

		EndBatch();
	}

	private void FillColumnFromFirst(int column)
	{
		List<DataGridViewRow> rows = SelectedRows();
		if (rows.Count < 2)
		{
			return;
		}

		object first = rows[0].Cells[column].Value;
		SetCells(rows.Skip(1).Select(r => r.Cells[column]), _ => first);
	}

	/// <summary>
	/// Pega lo copiado de Excel desde la celda actual hacia la derecha y abajo, creando filas si faltan. Si lo
	/// copiado trae encabezados (Nombre, Tipo de dato…), se pega por columnas con nombre, como al importar.
	/// Un único valor pegado sobre varias celdas seleccionadas las rellena todas.
	/// </summary>
	private void PasteClipboard()
	{
		if (!Clipboard.ContainsText())
		{
			return;
		}

		_grid.EndEdit();
		List<string[]> data = TableIO.ParseDelimited(Clipboard.GetText(), '\t');
		if (data.Count == 0)
		{
			return;
		}

		if (MapHeaders(data[0]).Count(m => m >= 0) >= 2 && MapHeaders(data[0]).Contains(CName))
		{
			ImportTable(data, "Pegado");
			return;
		}

		var warnings = new List<string>();
		BeginBatch();
		if (data.Count == 1 && data[0].Length == 1 && _grid.SelectedCells.Count > 1)
		{
			foreach (DataGridViewCell cell in _grid.SelectedCells.Cast<DataGridViewCell>().Where(c => !c.ReadOnly && !c.OwningRow.IsNewRow).ToList())
			{
				SetFromText(cell, data[0][0], warnings);
			}
		}
		else
		{
			List<DataGridViewColumn> columns = _grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).OrderBy(c => c.DisplayIndex).ToList();
			DataGridViewCell start = _grid.CurrentCell ?? (_grid.Rows.Count > 0 ? _grid.Rows[0].Cells[CName] : null);
			if (start == null)
			{
				EndBatch();
				return;
			}

			int firstColumn = columns.IndexOf(_grid.Columns[start.ColumnIndex]);
			int rowIndex = start.RowIndex;
			foreach (string[] line in data)
			{
				DataGridViewRow row = NextVisibleRow(ref rowIndex);
				for (int j = 0; j < line.Length && firstColumn + j < columns.Count; j++)
				{
					DataGridViewCell cell = row.Cells[columns[firstColumn + j].Index];
					if (!cell.ReadOnly)
					{
						SetFromText(cell, line[j], warnings);
					}
				}

				rowIndex = row.Index + 1;
			}
		}

		EndBatch();
		ShowWarnings(warnings);
	}

	/// <summary>Fila visible en <paramref name="index"/> o la siguiente; si se acaban, crea una nueva al final.</summary>
	private DataGridViewRow NextVisibleRow(ref int index)
	{
		while (index < _grid.Rows.Count && !_grid.Rows[index].IsNewRow && !_grid.Rows[index].Visible)
		{
			index++;
		}

		if (index >= _grid.Rows.Count || _grid.Rows[index].IsNewRow)
		{
			return NewRow();
		}

		return _grid.Rows[index];
	}

	/// <summary>Escribe un texto (pegado o importado) en una celda, interpretándolo según la columna.</summary>
	private void SetFromText(DataGridViewCell cell, string text, List<string> warnings)
	{
		text = (text ?? string.Empty).Trim();
		int col = cell.ColumnIndex;
		if (col == CState)
		{
			return;
		}

		if (CheckColumns.Contains(col))
		{
			bool? b = ParseBool(text);
			if (b.HasValue)
			{
				SetValue(cell, b.Value);
			}
			else
			{
				warnings.Add($"\"{text}\" no es Sí/No ({Headers[col]}).");
			}

			return;
		}

		switch (col)
		{
			case CSpec:
			{
				Option o = _specByLabel.TryGetValue(text, out Option exact) ? exact : _catalog.FindSpec(text);
				if (o != null)
				{
					SetValue(cell, o.Label);
				}
				else if (text.Length > 0)
				{
					warnings.Add($"Tipo de dato desconocido: \"{text}\".");
				}

				return;
			}

			case CBinding:
			{
				string n = Catalog.Normalize(text);
				if (n is "ejemplar" or "instancia" or "instance" or "e" or "i")
				{
					SetValue(cell, Instance);
				}
				else if (n is "tipo" or "type" or "t")
				{
					SetValue(cell, TypeBinding);
				}
				else if (n.Length > 0)
				{
					warnings.Add($"\"{text}\" no es Tipo ni Ejemplar.");
				}

				return;
			}

			case CPropGroup:
			{
				Option o = _groupByLabel.TryGetValue(text, out Option exact) ? exact : _catalog.FindGroup(text);
				if (o != null)
				{
					SetValue(cell, o.Label);
				}
				else if (text.Length > 0)
				{
					warnings.Add($"Grupo de propiedades desconocido: \"{text}\".");
				}

				return;
			}

			case CCats:
				SetValue(cell, NormalizeCategories(text));
				return;

			default:
				SetValue(cell, text);
				return;
		}
	}

	private static bool? ParseBool(string text)
	{
		string n = Catalog.Normalize(text);
		if (n is "si" or "s" or "yes" or "y" or "true" or "verdadero" or "1" or "x" or "✓" or "✔" or "activo" or "v")
		{
			return true;
		}

		if (n is "no" or "n" or "false" or "falso" or "0" or "" or "inactivo" or "✗")
		{
			return false;
		}

		return null;
	}

	private void ShowWarnings(List<string> warnings)
	{
		if (warnings.Count == 0)
		{
			return;
		}

		List<string> distinct = warnings.Distinct().ToList();
		string text = string.Join("\n", distinct.Take(15)) + (distinct.Count > 15 ? $"\n… y {distinct.Count - 15} más." : string.Empty);
		MessageBox.Show(this, "Algunos valores no se reconocieron y se dejaron como estaban:\n\n" + text, Text,
			MessageBoxButtons.OK, MessageBoxIcon.Information);
	}

	private void AddEmptyRow()
	{
		BeginBatch();
		DataGridViewRow row = NewRow();
		EndBatch();
		ClearFilterIfHidden(row);
		_grid.CurrentCell = row.Cells[CName];
		_grid.BeginEdit(true);
	}

	private void DuplicateRows()
	{
		List<DataGridViewRow> rows = SelectedRows();
		if (rows.Count == 0)
		{
			return;
		}

		BeginBatch();
		DataGridViewRow last = null;
		foreach (DataGridViewRow source in rows)
		{
			last = NewRow(rows[^1].Index + 1 + rows.IndexOf(source));
			foreach (int c in new[] { CActive, CGroup, CSpec, CBinding, CPropGroup, CCats, CVary, CVisible, CEditable, CDesc })
			{
				last.Cells[c].Value = source.Cells[c].Value;
			}

			last.Cells[CName].Value = CellText(source, CName) + " (copia)";
		}

		EndBatch();
		if (last != null)
		{
			_grid.CurrentCell = last.Cells[CName];
		}
	}

	private void RemoveNewRows()
	{
		_grid.EndEdit();
		List<DataGridViewRow> rows = SelectedRows().Where(r => Info(r).Source == null).ToList();
		if (rows.Count == 0)
		{
			MessageBox.Show(this,
				"Solo se pueden quitar filas nuevas (aún no creadas). Los parámetros que ya existen en el archivo no se borran desde aquí: desactívalos para quitarlos del proyecto.",
				Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		foreach (DataGridViewRow row in rows)
		{
			_grid.Rows.Remove(row);
		}

		_undo.Clear(); // Las filas quitadas invalidan el historial.
		RefreshStates();
	}

	private void PickCategories()
	{
		_grid.EndEdit();
		List<DataGridViewRow> rows = SelectedRows();
		if (rows.Count == 0)
		{
			return;
		}

		List<ElementId> initial = _catalog.ParseCategories(CellText(rows[0], CCats), out _);
		using var picker = new CategoryPickerForm(_catalog, initial, rows.Count);
		if (picker.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}

		List<ElementId> chosen = picker.Selected;
		CategoryMode mode = picker.Mode;
		SetCells(rows.Select(r => r.Cells[CCats]), cell =>
		{
			List<ElementId> current = _catalog.ParseCategories(CellText(cell.OwningRow, CCats), out List<string> unknown);
			IEnumerable<ElementId> result = mode switch
			{
				CategoryMode.Add => current.Union(chosen),
				CategoryMode.Remove => current.Except(chosen),
				_ => chosen
			};
			string known = _catalog.CategoriesText(result);
			return string.Join("; ", new[] { known }.Concat(mode == CategoryMode.Replace ? Array.Empty<string>() : unknown).Where(s => s.Length > 0));
		});
	}

	// ======================================================================================== Deshacer

	private sealed class UndoItem
	{
		public UndoItem(DataGridViewRow row, int column, object old)
		{
			Row = row;
			Column = column;
			Old = old;
		}

		public DataGridViewRow Row { get; }

		/// <summary>-1 = la fila se añadió (deshacer la quita).</summary>
		public int Column { get; }

		public object Old { get; }

		public static UndoItem Added(DataGridViewRow row) => new(row, -1, null);
	}

	private void BeginBatch() => _undoBatch = new List<UndoItem>();

	private void EndBatch()
	{
		List<UndoItem> batch = _undoBatch;
		_undoBatch = null;
		if (batch != null && batch.Count > 0)
		{
			PushUndo(batch);
		}

		RefreshStates();
	}

	private void PushUndo(List<UndoItem> items)
	{
		_undo.Push(items);
		while (_undo.Count > 200)
		{
			// Stack no permite quitar el fondo; se recorta reconstruyendo (raro: solo tras 200 operaciones).
			List<List<UndoItem>> keep = _undo.Take(150).Reverse().ToList();
			_undo.Clear();
			keep.ForEach(_undo.Push);
		}
	}

	private void Undo()
	{
		_grid.EndEdit();
		if (_undo.Count == 0)
		{
			return;
		}

		List<UndoItem> batch = _undo.Pop();
		_loading = true;
		try
		{
			foreach (UndoItem item in Enumerable.Reverse(batch))
			{
				if (item.Row.DataGridView == null)
				{
					continue;
				}

				if (item.Column < 0)
				{
					_grid.Rows.Remove(item.Row);
				}
				else
				{
					item.Row.Cells[item.Column].Value = item.Old;
				}
			}
		}
		finally
		{
			_loading = false;
		}

		RefreshStates();
	}

	// ======================================================================================== Filtro y orden

	private void ApplyFilter()
	{
		string search = Catalog.Normalize(_search.Text);
		int mode = _filter.SelectedIndex;
		_grid.CurrentCell = null;
		foreach (DataGridViewRow row in DataRows())
		{
			RowInfo info = Info(row);
			bool visible = mode switch
			{
				1 => Bool(row, CActive),
				2 => !Bool(row, CActive),
				3 => info.Source == null,
				4 => info.Changed,
				5 => info.Changed && info.Errors.Count > 0,
				_ => true
			};
			if (visible && search.Length > 0)
			{
				visible = new[] { CName, CGroup, CCats, CDesc, CSpec, CGuid }.Any(c => Catalog.Normalize(CellText(row, c)).Contains(search));
			}

			row.Visible = visible;
		}
	}

	private void ClearFilterIfHidden(DataGridViewRow row)
	{
		if (!row.Visible)
		{
			_search.Text = string.Empty;
			_filter.SelectedIndex = 0;
			ApplyFilter();
		}
	}

	private int _sortColumn = -1;
	private bool _sortAscending = true;

	private void SortBy(int column)
	{
		_grid.EndEdit();
		_sortAscending = _sortColumn != column || !_sortAscending;
		_sortColumn = column;
		List<DataGridViewRow> rows = DataRows().ToList();
		IOrderedEnumerable<DataGridViewRow> ordered = _sortAscending
			? rows.OrderBy(r => SortKey(r, column), StringComparer.CurrentCultureIgnoreCase)
			: rows.OrderByDescending(r => SortKey(r, column), StringComparer.CurrentCultureIgnoreCase);
		List<DataGridViewRow> sorted = ordered.ThenBy(r => CellText(r, CName), StringComparer.CurrentCultureIgnoreCase).ToList();

		_loading = true;
		_grid.SuspendLayout();
		_grid.CurrentCell = null;
		foreach (DataGridViewRow row in rows)
		{
			_grid.Rows.Remove(row);
		}

		for (int i = 0; i < sorted.Count; i++)
		{
			_grid.Rows.Insert(i, sorted[i]);
		}

		_grid.ResumeLayout();
		_loading = false;
		foreach (DataGridViewColumn c in _grid.Columns)
		{
			c.HeaderCell.SortGlyphDirection = SortOrder.None;
		}

		_grid.Columns[column].HeaderCell.SortGlyphDirection = _sortAscending ? SortOrder.Ascending : SortOrder.Descending;
	}

	private static string SortKey(DataGridViewRow row, int column) =>
		CheckColumns.Contains(column) ? (Bool(row, column) ? "0" : "1") : CellText(row, column);

	// ======================================================================================== Importar / exportar

	private static List<int> MapHeaders(string[] header) =>
		header.Select(h =>
		{
			string key = Regex.Replace(Catalog.Normalize(h), "[^a-z]", string.Empty);
			return HeaderAliases.TryGetValue(key, out int c) ? c : -1;
		}).ToList();

	private void ImportFile()
	{
		using var dialog = new OpenFileDialog
		{
			Title = "Importar parámetros",
			Filter = "Excel o CSV (*.xlsx;*.csv;*.txt)|*.xlsx;*.xlsm;*.csv;*.txt|Todos (*.*)|*.*"
		};
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}

		try
		{
			ImportTable(TableIO.Read(dialog.FileName), Path.GetFileName(dialog.FileName));
		}
		catch (IOException ex)
		{
			MessageBox.Show(this, "No se pudo leer el archivo (¿está abierto y bloqueado?): " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo importar: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	/// <summary>
	/// Importa una tabla con encabezados: cada fila actualiza el parámetro con el mismo GUID o nombre, o añade uno
	/// nuevo. Las celdas vacías no cambian nada (así se puede importar solo "Nombre + Categorías", por ejemplo).
	/// </summary>
	private void ImportTable(List<string[]> data, string source)
	{
		if (data.Count == 0)
		{
			return;
		}

		List<int> map = MapHeaders(data[0]);
		if (!map.Contains(CName))
		{
			MessageBox.Show(this,
				"La primera fila debe tener los encabezados, al menos \"Nombre\".\n\nColumnas reconocidas: " + string.Join(", ", Headers.Where(h => h != "Estado")) +
				".\n\nUsa \"Exportar…\" para obtener una plantilla.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
			return;
		}

		var byGuid = new Dictionary<string, DataGridViewRow>(StringComparer.OrdinalIgnoreCase);
		var byName = new Dictionary<string, DataGridViewRow>(StringComparer.CurrentCultureIgnoreCase);
		foreach (DataGridViewRow row in DataRows())
		{
			byGuid.TryAdd(CellText(row, CGuid), row);
			byName.TryAdd(CellText(row, CName), row);
		}

		int added = 0, updated = 0;
		var warnings = new List<string>();
		BeginBatch();
		foreach (string[] line in data.Skip(1))
		{
			string Get(int column)
			{
				int i = map.IndexOf(column);
				return i >= 0 && i < line.Length ? line[i]?.Trim() ?? string.Empty : string.Empty;
			}

			string name = Get(CName);
			string guid = Get(CGuid);
			if (name.Length == 0 && guid.Length == 0)
			{
				continue;
			}

			DataGridViewRow row = null;
			if (guid.Length > 0)
			{
				byGuid.TryGetValue(guid, out row);
			}

			if (row == null && name.Length > 0)
			{
				byName.TryGetValue(name, out row);
			}

			if (row == null)
			{
				row = NewRow();
				byName.TryAdd(name, row);
				added++;
			}
			else
			{
				updated++;
			}

			for (int i = 0; i < map.Count && i < line.Length; i++)
			{
				int col = map[i];
				if (col < 0 || col == CState || string.IsNullOrWhiteSpace(line[i]) && col != CActive)
				{
					continue;
				}

				DataGridViewCell cell = row.Cells[col];
				if (!cell.ReadOnly && !string.IsNullOrWhiteSpace(line[i]))
				{
					SetFromText(cell, line[i], warnings);
				}
			}
		}

		EndBatch();
		ApplyFilter();
		ShowWarnings(warnings);
		_status.Text = $"{source}: {added} nuevo(s), {updated} actualizado(s).  " + _status.Text;
	}

	private void ExportFile()
	{
		_grid.EndEdit();
		using var dialog = new SaveFileDialog
		{
			Title = "Exportar parámetros",
			Filter = "Excel (*.xlsx)|*.xlsx|CSV separado por ; (*.csv)|*.csv",
			FileName = "Parametros compartidos - " + _service.DocumentTitle
		};
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}

		int[] columns = { CActive, CName, CGroup, CSpec, CBinding, CPropGroup, CCats, CVary, CVisible, CEditable, CDesc, CGuid };
		var rows = new List<string[]> { columns.Select(c => Headers[c]).ToArray() };
		foreach (DataGridViewRow row in DataRows().Where(r => r.Visible))
		{
			rows.Add(columns.Select(c => CheckColumns.Contains(c) ? (Bool(row, c) ? "Sí" : "No") : CellText(row, c)).ToArray());
		}

		try
		{
			TableIO.Write(dialog.FileName, rows);
			_status.Text = $"Exportado: {dialog.FileName}";
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo guardar: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}
	}

	// ======================================================================================== Archivo de parámetros

	private void OpenFile()
	{
		if (!ConfirmDiscard())
		{
			return;
		}

		using var dialog = new OpenFileDialog
		{
			Title = "Archivo de parámetros compartidos",
			Filter = "Parámetros compartidos (*.txt)|*.txt|Todos (*.*)|*.*"
		};
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			ChangeFile(dialog.FileName, create: false);
		}
	}

	private void NewFile()
	{
		if (!ConfirmDiscard())
		{
			return;
		}

		using var dialog = new SaveFileDialog
		{
			Title = "Nuevo archivo de parámetros compartidos",
			Filter = "Parámetros compartidos (*.txt)|*.txt",
			FileName = "Parametros compartidos.txt",
			OverwritePrompt = true
		};
		if (dialog.ShowDialog(this) == DialogResult.OK)
		{
			if (File.Exists(dialog.FileName))
			{
				File.Delete(dialog.FileName);
			}

			ChangeFile(dialog.FileName, create: true);
		}
	}

	private void ChangeFile(string path, bool create)
	{
		try
		{
			_service.SetSharedParametersFile(path, create);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo usar el archivo: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}

		Reload();
	}

	/// <summary>Si hay filas nuevas y no hay archivo válido, ofrece crear uno.</summary>
	private bool EnsureFile()
	{
		if (_service.FileProblem.Length == 0 && File.Exists(_service.SharedParametersFile))
		{
			return true;
		}

		DialogResult answer = MessageBox.Show(this,
			"Para crear parámetros nuevos hace falta un archivo de parámetros compartidos.\n\n" +
			(_service.FileProblem.Length > 0 ? _service.FileProblem + "\n\n" : string.Empty) +
			"Sí = crear uno nuevo   ·   No = elegir uno existente",
			Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
		if (answer == DialogResult.Cancel)
		{
			return false;
		}

		using FileDialog dialog = answer == DialogResult.Yes
			? new SaveFileDialog { Filter = "Parámetros compartidos (*.txt)|*.txt", FileName = "Parametros compartidos.txt" }
			: new OpenFileDialog { Filter = "Parámetros compartidos (*.txt)|*.txt|Todos (*.*)|*.*" };
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return false;
		}

		try
		{
			if (answer == DialogResult.Yes && File.Exists(dialog.FileName))
			{
				File.Delete(dialog.FileName);
			}

			_service.SetSharedParametersFile(dialog.FileName, create: answer == DialogResult.Yes);
		}
		catch (Exception ex)
		{
			MessageBox.Show(this, "No se pudo usar el archivo: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
			return false;
		}

		UpdateFileLabel();
		return true;
	}

	// ======================================================================================== Aplicar

	private void ApplyChanges()
	{
		_grid.EndEdit();
		RefreshStates();
		List<DataGridViewRow> changed = DataRows().Where(r => Info(r).Changed).ToList();
		List<DataGridViewRow> withErrors = changed.Where(r => Info(r).Errors.Count > 0).ToList();
		if (withErrors.Count > 0)
		{
			string list = string.Join("\n", withErrors.Take(12).Select(r => $"• {(CellText(r, CName).Length > 0 ? CellText(r, CName) : $"Fila {r.Index + 1}")}: {Info(r).Errors[0]}"));
			MessageBox.Show(this, $"Corrige {withErrors.Count} fila(s) antes de aplicar:\n\n{list}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
			_filter.SelectedIndex = 5;
			return;
		}

		var data = new List<(DataGridViewRow Row, ParamData Data)>();
		foreach (DataGridViewRow row in changed)
		{
			ParamData d = ReadRow(row, new List<string>());
			// Inactivo y sin cambios relevantes en el proyecto: nada que hacer.
			if (Info(row).Source != null && !d.Active && !d.WasBound)
			{
				continue;
			}

			data.Add((row, d));
		}

		if (data.Count == 0)
		{
			RefreshStates();
			return;
		}

		if (data.Any(x => !x.Data.Exists) && !EnsureFile())
		{
			return;
		}

		List<string> removing = data.Where(x => !x.Data.Active && x.Data.WasBound).Select(x => x.Data.Name).ToList();
		if (removing.Count > 0)
		{
			string names = string.Join("\n", removing.Take(12).Select(n => "• " + n)) + (removing.Count > 12 ? $"\n… y {removing.Count - 12} más" : string.Empty);
			if (MessageBox.Show(this,
				$"Se quitarán {removing.Count} parámetro(s) del proyecto y se perderán sus valores en los elementos:\n\n{names}\n\n¿Continuar? (se puede deshacer con Ctrl+Z en Revit)",
				Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
			{
				return;
			}
		}

		ApplyReport report;
		UseWaitCursor = true;
		try
		{
			report = _service.Apply(data.Select(x => x.Data).ToList());
		}
		finally
		{
			UseWaitCursor = false;
		}

		// Las filas nuevas que no se pudieron crear (siguen sin definición) se conservan para corregirlas.
		List<object[]> failed = data.Where(x => !x.Data.Exists)
			.Select(x => x.Row.Cells.Cast<DataGridViewCell>().Select(c => c.Value).ToArray())
			.ToList();

		Reload();

		foreach (object[] values in failed)
		{
			DataGridViewRow row = NewRow();
			_loading = true;
			for (int c = 0; c < values.Length; c++)
			{
				if (c != CState)
				{
					row.Cells[c].Value = values[c];
				}
			}

			_loading = false;
		}

		_undo.Clear();
		RefreshStates();
		ApplyFilter();
		MessageBox.Show(this, report.ToString(), Text, MessageBoxButtons.OK,
			report.Errors.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
	}

	private void ShowHelp()
	{
		MessageBox.Show(this,
			"Cada fila es un parámetro compartido. Marca \"Activo\" para que exista en el proyecto con las categorías, " +
			"Tipo/Ejemplar y \"Agrupar en\" de la fila; desmárcalo para quitarlo. Nada cambia hasta \"Aplicar cambios\".\n\n" +
			"Colores de Estado: verde = activo · azul = nuevo · amarillo = con cambios · rojo = con error (pasa el ratón para verlo). " +
			"Las celdas grises no se pueden cambiar (nombre, tipo de dato y GUID quedan fijos una vez creado en el archivo).\n\n" +
			"Atajos (como en Excel):\n" +
			"  Ctrl+V   pegar desde Excel (crea filas si faltan; con encabezados pega por nombre de columna)\n" +
			"  Ctrl+C   copiar celdas\n" +
			"  Ctrl+D   rellenar hacia abajo la selección\n" +
			"  Supr      borrar texto de las celdas\n" +
			"  Ctrl+Z   deshacer\n" +
			"  Espacio  alternar las casillas seleccionadas\n" +
			"  Ctrl+Espacio  activar / desactivar las filas seleccionadas\n" +
			"  Ctrl+Shift+D  duplicar filas como nuevas\n" +
			"  Ctrl+F   buscar · Ctrl+S  aplicar cambios\n" +
			"  Doble clic en Categorías  elegir categorías (botón \"Categorías…\" para varias filas)\n\n" +
			"Categorías se pueden escribir separadas por ; (Muros; Puertas). Tipo de dato acepta el nombre en español o inglés " +
			"(Texto, Longitud, Sí/No, Integer…).\n\n" +
			"Importar: un .xlsx o .csv con encabezados (usa Exportar como plantilla). Las filas se emparejan por GUID o nombre; " +
			"las celdas vacías no cambian nada.",
			"Ayuda · Parámetros compartidos", MessageBoxButtons.OK, MessageBoxIcon.Information);
	}
}
