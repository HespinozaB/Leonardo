using System;
using System.Windows.Forms;

namespace NavisworksMcp;

/// <summary>
/// La API de Navisworks solo puede usarse desde el hilo principal. Las peticiones MCP llegan por la red en
/// otros hilos, así que cada herramienta se ejecuta aquí, en la cola de mensajes de la ventana principal.
/// </summary>
internal static class UiThread
{
	private static Control _marshal;

	/// <summary>Debe llamarse desde el hilo principal (OnLoaded del plugin).</summary>
	public static void Init()
	{
		if (_marshal != null)
		{
			return;
		}

		_marshal = new Control();
		_marshal.CreateControl();
		_ = _marshal.Handle; // fuerza la creación del handle en este hilo
	}

	public static T Run<T>(Func<T> action, TimeSpan timeout)
	{
		if (_marshal == null)
		{
			throw new InvalidOperationException("El plugin todavía no se ha inicializado en Navisworks.");
		}

		if (!_marshal.InvokeRequired)
		{
			return action();
		}

		IAsyncResult pending = _marshal.BeginInvoke(action);
		if (!pending.AsyncWaitHandle.WaitOne(timeout))
		{
			throw new TimeoutException(
				$"Navisworks no respondió en {timeout.TotalSeconds:0} s (puede haber un cuadro de diálogo abierto o una operación larga en curso).");
		}

		return (T)_marshal.EndInvoke(pending);
	}
}
