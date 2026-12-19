using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RevitAsBuilt.UI;

/// <summary>
/// Visor de imagen con zoom (rueda), desplazamiento (arrastrar el fondo) y doble clic para ajustar. Si hay un
/// <see cref="Marker"/> (el texto AS-BUILT), se puede arrastrar para moverlo: al soltar se avisa con <see cref="MarkerMoved"/>.
/// </summary>
internal sealed class ZoomPanel : Panel
{
	private Image _image;
	private float _scale = 1f;
	private PointF _offset;
	private Point _dragStart;
	private PointF _offsetStart;
	private bool _dragging;
	private bool _draggingMarker;
	private PointF _markerGrab;
	private RectangleF _markerNow;
	private Bitmap _snippet;
	private RectangleF? _marker;

	public ZoomPanel()
	{
		DoubleBuffered = true;
		ResizeRedraw = true;
		BackColor = Color.FromArgb(70, 70, 70);
		Cursor = Cursors.Hand;
	}

	public string EmptyText { get; set; } = string.Empty;

	/// <summary>Rectángulo del texto en píxeles de la imagen (null: no hay nada que mover).</summary>
	public RectangleF? Marker
	{
		get => _marker;
		set
		{
			_marker = value;
			Invalidate();
		}
	}

	/// <summary>El usuario soltó el texto: nuevo rectángulo en píxeles de la imagen.</summary>
	public event Action<RectangleF> MarkerMoved;

	public Image Image
	{
		get => _image;
		set
		{
			_image = value;
			FitToView();
		}
	}

	/// <summary>Cambia la imagen manteniendo el zoom y la posición (misma hoja, regenerada).</summary>
	public void ReplaceImage(Image image)
	{
		bool same = _image != null && image != null && _image.Size == image.Size;
		_image = image;
		if (same)
		{
			Invalidate();
		}
		else
		{
			FitToView();
		}
	}

	public void FitToView()
	{
		if (_image == null || Width <= 0 || Height <= 0)
		{
			Invalidate();
			return;
		}

		_scale = Math.Min((Width - 10f) / _image.Width, (Height - 10f) / _image.Height);
		_offset = new PointF((Width - _image.Width * _scale) / 2f, (Height - _image.Height * _scale) / 2f);
		Invalidate();
	}

	/// <summary>Encuadra un rectángulo de la imagen (en píxeles de la imagen).</summary>
	public void ZoomTo(RectangleF area)
	{
		if (_image == null || area.Width <= 0 || area.Height <= 0)
		{
			return;
		}

		_scale = Math.Min(Width / area.Width, Height / area.Height);
		_offset = new PointF(Width / 2f - (area.X + area.Width / 2f) * _scale, Height / 2f - (area.Y + area.Height / 2f) * _scale);
		Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		base.OnPaint(e);
		if (_image == null)
		{
			TextRenderer.DrawText(e.Graphics, EmptyText, Font, ClientRectangle, Color.Gainsboro,
				TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
			return;
		}

		e.Graphics.InterpolationMode = _scale < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
		e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
		e.Graphics.DrawImage(_image, _offset.X, _offset.Y, _image.Width * _scale, _image.Height * _scale);

		if (_marker is RectangleF marker)
		{
			RectangleF screen = ToScreen(_draggingMarker ? _markerNow : marker);
			if (_draggingMarker && _snippet != null)
			{
				e.Graphics.FillRectangle(Brushes.White, screen);
				e.Graphics.DrawImage(_snippet, screen);
			}

			screen.Inflate(4, 4);
			using var pen = new Pen(Color.DeepPink, 2f) { DashStyle = DashStyle.Dash };
			e.Graphics.DrawRectangle(pen, screen.X, screen.Y, screen.Width, screen.Height);
			if (!_draggingMarker)
			{
				TextRenderer.DrawText(e.Graphics, "arrastra para mover", Font, new Point((int)screen.X, (int)screen.Bottom + 2), Color.DeepPink);
			}
		}
	}

	private RectangleF ToScreen(RectangleF r) =>
		new RectangleF(_offset.X + r.X * _scale, _offset.Y + r.Y * _scale, r.Width * _scale, r.Height * _scale);

	private PointF ToImage(Point p) => new PointF((p.X - _offset.X) / _scale, (p.Y - _offset.Y) / _scale);

	private bool OverMarker(Point p)
	{
		if (!(_marker is RectangleF m))
		{
			return false;
		}

		RectangleF screen = ToScreen(m);
		screen.Inflate(8, 8);
		return screen.Contains(p);
	}

	protected override void OnResize(EventArgs eventargs)
	{
		base.OnResize(eventargs);
		if (_image != null && _scale <= 0)
		{
			FitToView();
		}
	}

	protected override void OnMouseEnter(EventArgs e)
	{
		base.OnMouseEnter(e);
		Focus();
	}

	protected override void OnMouseWheel(MouseEventArgs e)
	{
		base.OnMouseWheel(e);
		if (_image == null)
		{
			return;
		}

		float factor = e.Delta > 0 ? 1.25f : 0.8f;
		float newScale = Math.Max(0.02f, Math.Min(20f, _scale * factor));
		factor = newScale / _scale;
		_offset = new PointF(e.X - (e.X - _offset.X) * factor, e.Y - (e.Y - _offset.Y) * factor);
		_scale = newScale;
		Invalidate();
	}

	protected override void OnMouseDown(MouseEventArgs e)
	{
		base.OnMouseDown(e);
		if (e.Button == MouseButtons.Left && _image != null && OverMarker(e.Location) && _marker is RectangleF m)
		{
			_draggingMarker = true;
			_markerNow = m;
			PointF p = ToImage(e.Location);
			_markerGrab = new PointF(p.X - m.X, p.Y - m.Y);
			_snippet?.Dispose();
			_snippet = Crop(m);
			return;
		}

		_dragging = true;
		_dragStart = e.Location;
		_offsetStart = _offset;
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		if (_draggingMarker)
		{
			PointF p = ToImage(e.Location);
			_markerNow = new RectangleF(p.X - _markerGrab.X, p.Y - _markerGrab.Y, _markerNow.Width, _markerNow.Height);
			Invalidate();
			return;
		}

		Cursor = OverMarker(e.Location) ? Cursors.SizeAll : Cursors.Hand;
		if (_dragging)
		{
			_offset = new PointF(_offsetStart.X + e.X - _dragStart.X, _offsetStart.Y + e.Y - _dragStart.Y);
			Invalidate();
		}
	}

	protected override void OnMouseUp(MouseEventArgs e)
	{
		base.OnMouseUp(e);
		_dragging = false;
		if (_draggingMarker)
		{
			_draggingMarker = false;
			_marker = _markerNow;
			Invalidate();
			MarkerMoved?.Invoke(_markerNow);
		}
	}

	private Bitmap Crop(RectangleF r)
	{
		try
		{
			var rect = Rectangle.Round(r);
			rect.Intersect(new Rectangle(0, 0, _image.Width, _image.Height));
			if (rect.Width <= 0 || rect.Height <= 0)
			{
				return null;
			}

			var bmp = new Bitmap(rect.Width, rect.Height);
			using (Graphics g = Graphics.FromImage(bmp))
			{
				g.DrawImage(_image, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
			}

			return bmp;
		}
		catch (Exception)
		{
			return null;
		}
	}

	protected override void OnDoubleClick(EventArgs e)
	{
		base.OnDoubleClick(e);
		FitToView();
	}
}
