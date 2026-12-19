using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RevitAsBuilt.UI;

/// <summary>Visor de imagen con zoom (rueda del ratón), desplazamiento (arrastrar) y doble clic para ajustar.</summary>
internal sealed class ZoomPanel : Panel
{
	private Image _image;
	private float _scale = 1f;
	private PointF _offset;
	private Point _dragStart;
	private PointF _offsetStart;
	private bool _dragging;

	public ZoomPanel()
	{
		DoubleBuffered = true;
		ResizeRedraw = true;
		BackColor = Color.FromArgb(70, 70, 70);
		Cursor = Cursors.Hand;
	}

	public string EmptyText { get; set; } = string.Empty;

	public Image Image
	{
		get => _image;
		set
		{
			_image = value;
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
		_dragging = true;
		_dragStart = e.Location;
		_offsetStart = _offset;
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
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
	}

	protected override void OnDoubleClick(EventArgs e)
	{
		base.OnDoubleClick(e);
		FitToView();
	}
}
