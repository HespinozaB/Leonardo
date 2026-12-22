using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RevitAsBuilt.UI;

/// <summary>Recuadro dibujado sobre la hoja (zona de un parámetro, una tabla…). Rect en píxeles de la imagen.</summary>
#pragma warning disable CS0649 // recuadros opcionales sobre la imagen (hoy no se usan)
internal sealed class Overlay
{
	public RectangleF Rect;
	public string Label;
	public Color Color = Color.DodgerBlue;
	public bool Filled;
	public object Tag;
}

/// <summary>
/// Visor de la hoja: rueda = zoom, arrastrar el fondo = mover, doble clic = ajustar.
/// Además: la etiqueta (<see cref="Marker"/>) se arrastra para moverla y desde su esquina para cambiar su tamaño;
/// en <see cref="SelectMode"/> se dibuja un recuadro de selección; un clic sobre un <see cref="Overlay"/> lo elige.
/// </summary>
internal sealed class ZoomPanel : Panel
{
	private const float Grip = 10f;

	private enum Drag
	{
		None,
		Pan,
		Move,
		Resize,
		Select
	}

	private Image _image;
	private float _scale = 1f;
	private PointF _offset;
	private Drag _drag;
	private Point _dragStart;
	private PointF _offsetStart;
	private PointF _grab;
	private RectangleF _markerNow;
	private RectangleF _selection;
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

	public List<Overlay> Overlays { get; } = new List<Overlay>();

	/// <summary>Con el botón izquierdo se dibuja un recuadro de selección en lugar de mover la hoja.</summary>
	public bool SelectMode { get; set; }

	/// <summary>Rectángulo de la etiqueta en píxeles de la imagen (null: no hay etiqueta que mover).</summary>
	public RectangleF? Marker
	{
		get => _marker;
		set
		{
			_marker = value;
			Invalidate();
		}
	}

	/// <summary>La etiqueta se soltó en otro sitio (nuevo rectángulo en píxeles de la imagen).</summary>
	public event Action<RectangleF> MarkerMoved;

	/// <summary>La etiqueta se agrandó o achicó desde su esquina (factor de escala).</summary>
	public event Action<float> MarkerResized;

	/// <summary>Se dibujó un recuadro de selección (píxeles de la imagen).</summary>
	public event Action<RectangleF> AreaSelected;

	/// <summary>Clic sobre un recuadro.</summary>
	public event Action<Overlay> OverlayClicked;

	/// <summary>Clic donde no hay ningún recuadro.</summary>
	public event Action EmptyClicked;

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
		Graphics g = e.Graphics;
		if (_image == null)
		{
			TextRenderer.DrawText(g, EmptyText, Font, ClientRectangle, Color.Gainsboro,
				TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
			return;
		}

		g.InterpolationMode = InterpolationMode.HighQualityBicubic;
		g.PixelOffsetMode = PixelOffsetMode.Half;
		g.DrawImage(_image, _offset.X, _offset.Y, _image.Width * _scale, _image.Height * _scale);
		g.SmoothingMode = SmoothingMode.AntiAlias;

		foreach (Overlay o in Overlays)
		{
			RectangleF r = ToScreen(o.Rect);
			if (o.Filled)
			{
				using var fill = new SolidBrush(Color.FromArgb(60, o.Color));
				g.FillRectangle(fill, r);
			}

			using (var pen = new Pen(o.Color, o.Filled ? 2f : 1.5f))
			{
				g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
			}

			if (!string.IsNullOrEmpty(o.Label))
			{
				SizeF size = g.MeasureString(o.Label, Font);
				var tag = new RectangleF(r.X, r.Y - size.Height - 1, size.Width + 4, size.Height);
				using var back = new SolidBrush(o.Color);
				g.FillRectangle(back, tag);
				g.DrawString(o.Label, Font, Brushes.White, tag.X + 2, tag.Y);
			}
		}

		if (_marker is RectangleF marker)
		{
			bool active = _drag == Drag.Move || _drag == Drag.Resize;
			RectangleF screen = ToScreen(active ? _markerNow : marker);
			if (active && _snippet != null)
			{
				g.FillRectangle(Brushes.White, screen);
				g.DrawImage(_snippet, screen);
			}

			RectangleF frame = screen;
			frame.Inflate(4, 4);
			using (var pen = new Pen(Color.DeepPink, 2f) { DashStyle = DashStyle.Dash })
			{
				g.DrawRectangle(pen, frame.X, frame.Y, frame.Width, frame.Height);
			}

			using (var handle = new SolidBrush(Color.DeepPink))
			{
				g.FillRectangle(handle, frame.Right - Grip / 2, frame.Bottom - Grip / 2, Grip, Grip);
			}

			if (!active)
			{
				TextRenderer.DrawText(g, "arrastra · esquina = tamaño", Font, new Point((int)frame.X, (int)frame.Bottom + 4), Color.DeepPink);
			}
		}

		if (_drag == Drag.Select)
		{
			RectangleF r = ToScreen(_selection);
			using var fill = new SolidBrush(Color.FromArgb(40, Color.Orange));
			using var pen = new Pen(Color.Orange, 2f) { DashStyle = DashStyle.Dash };
			g.FillRectangle(fill, r);
			g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
		}
	}

	private RectangleF ToScreen(RectangleF r) =>
		new RectangleF(_offset.X + r.X * _scale, _offset.Y + r.Y * _scale, r.Width * _scale, r.Height * _scale);

	private PointF ToImage(Point p) => new PointF((p.X - _offset.X) / _scale, (p.Y - _offset.Y) / _scale);

	private RectangleF MarkerFrame()
	{
		RectangleF frame = ToScreen(_marker.Value);
		frame.Inflate(4, 4);
		return frame;
	}

	private bool OverHandle(Point p)
	{
		if (_marker == null)
		{
			return false;
		}

		RectangleF f = MarkerFrame();
		return new RectangleF(f.Right - Grip, f.Bottom - Grip, Grip * 2, Grip * 2).Contains(p);
	}

	private bool OverMarker(Point p)
	{
		if (_marker == null)
		{
			return false;
		}

		RectangleF f = MarkerFrame();
		f.Inflate(4, 4);
		return f.Contains(p);
	}

	/// <summary>El recuadro más pequeño bajo el cursor (así una tabla dentro de otra zona grande también se puede elegir).</summary>
	private Overlay OverlayAt(Point p)
	{
		Overlay best = null;
		float bestArea = float.MaxValue;
		foreach (Overlay o in Overlays)
		{
			RectangleF r = ToScreen(o.Rect);
			r.Inflate(3, 3);
			float area = r.Width * r.Height;
			if (r.Contains(p) && area < bestArea)
			{
				best = o;
				bestArea = area;
			}
		}

		return best;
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
		if (_image == null)
		{
			return;
		}

		_dragStart = e.Location;
		_offsetStart = _offset;
		if (e.Button != MouseButtons.Left)
		{
			_drag = Drag.Pan;
			return;
		}

		if (_marker is RectangleF m && (OverHandle(e.Location) || OverMarker(e.Location)))
		{
			_drag = OverHandle(e.Location) ? Drag.Resize : Drag.Move;
			_markerNow = m;
			PointF p = ToImage(e.Location);
			_grab = new PointF(p.X - m.X, p.Y - m.Y);
			_snippet?.Dispose();
			_snippet = Crop(m);
			return;
		}

		if (SelectMode)
		{
			_drag = Drag.Select;
			PointF p = ToImage(e.Location);
			_selection = new RectangleF(p, SizeF.Empty);
			return;
		}

		_drag = Drag.Pan;
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		PointF p = ToImage(e.Location);
		switch (_drag)
		{
			case Drag.Move:
				_markerNow = new RectangleF(p.X - _grab.X, p.Y - _grab.Y, _markerNow.Width, _markerNow.Height);
				Invalidate();
				return;
			case Drag.Resize:
				// Se escala proporcionalmente (el texto mantiene su forma).
				RectangleF m = _marker.Value;
				float k = Math.Max(0.15f, Math.Max((p.X - m.X) / Math.Max(1, m.Width), (p.Y - m.Y) / Math.Max(1, m.Height)));
				_markerNow = new RectangleF(m.X, m.Y, m.Width * k, m.Height * k);
				Invalidate();
				return;
			case Drag.Select:
				PointF start = ToImage(_dragStart);
				_selection = RectangleF.FromLTRB(Math.Min(start.X, p.X), Math.Min(start.Y, p.Y), Math.Max(start.X, p.X), Math.Max(start.Y, p.Y));
				Invalidate();
				return;
			case Drag.Pan:
				_offset = new PointF(_offsetStart.X + e.X - _dragStart.X, _offsetStart.Y + e.Y - _dragStart.Y);
				Invalidate();
				return;
		}

		Cursor = OverHandle(e.Location) ? Cursors.SizeNWSE
			: OverMarker(e.Location) ? Cursors.SizeAll
			: SelectMode ? Cursors.Cross
			: OverlayAt(e.Location) != null && OverlayClicked != null ? Cursors.Hand
			: Cursors.Default;
	}

	protected override void OnMouseUp(MouseEventArgs e)
	{
		base.OnMouseUp(e);
		Drag drag = _drag;
		_drag = Drag.None;
		bool click = Math.Abs(e.X - _dragStart.X) < 4 && Math.Abs(e.Y - _dragStart.Y) < 4;
		switch (drag)
		{
			case Drag.Move:
				if (!click)
				{
					_marker = _markerNow;
					MarkerMoved?.Invoke(_markerNow);
				}

				break;
			case Drag.Resize:
				if (!click && _marker is RectangleF before)
				{
					float k = _markerNow.Height / Math.Max(1f, before.Height);
					_marker = _markerNow;
					MarkerResized?.Invoke(k);
				}

				break;
			case Drag.Select:
				if (click)
				{
					Overlay hit = OverlayAt(e.Location);
					if (hit != null)
					{
						OverlayClicked?.Invoke(hit);
					}
					else
					{
						EmptyClicked?.Invoke();
					}
				}
				else
				{
					AreaSelected?.Invoke(_selection);
				}

				break;
			case Drag.Pan:
				if (click)
				{
					Overlay hit = OverlayAt(e.Location);
					if (hit != null)
					{
						OverlayClicked?.Invoke(hit);
					}
					else
					{
						EmptyClicked?.Invoke();
					}
				}

				break;
		}

		Invalidate();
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
