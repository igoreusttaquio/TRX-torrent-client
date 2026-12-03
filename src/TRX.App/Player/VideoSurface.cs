using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace TRX.App.Player;

/// <summary>
/// Recebe os quadros decodificados pelo LibVLC (RV32) e os copia para um
/// <see cref="WriteableBitmap"/>. Assim o vídeo é desenhado pelo próprio Avalonia,
/// sem janela nativa por cima, igual em Windows, macOS e Linux.
/// </summary>
public sealed class VideoSurface : IDisposable
{
    // Os delegates ficam em campos: o LibVLC guarda ponteiros para eles.
    private readonly MediaPlayer.LibVLCVideoFormatCb _format;
    private readonly MediaPlayer.LibVLCVideoCleanupCb _cleanup;
    private readonly MediaPlayer.LibVLCVideoLockCb _lock;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _display;

    private readonly object _sync = new();
    private IntPtr _buffer;
    private int _width;
    private int _height;
    private int _pitch;
    private byte[] _frame = [];
    private int _uiPending;
    private bool _disposed;

    public VideoSurface(MediaPlayer player)
    {
        _format = OnFormat;
        _cleanup = OnCleanup;
        _lock = OnLock;
        _display = OnDisplay;
        player.SetVideoFormatCallbacks(_format, _cleanup);
        player.SetVideoCallbacks(_lock, null, _display);
    }

    /// <summary>O quadro atual. Troca de objeto quando o tamanho do vídeo muda.</summary>
    public WriteableBitmap? Bitmap { get; private set; }

    /// <summary>Um quadro novo foi copiado para <see cref="Bitmap"/> (na thread da interface).</summary>
    public event Action? FrameUpdated;

    private uint OnFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
        lock (_sync)
        {
            _width = (int)width;
            _height = (int)height;
            _pitch = _width * 4;
            pitches = (uint)_pitch;
            lines = (uint)_height;
            if (_buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_buffer);
            _buffer = Marshal.AllocHGlobal(_pitch * _height);
            _frame = new byte[_pitch * _height];
        }
        return 1;
    }

    private void OnCleanup(ref IntPtr opaque)
    {
        lock (_sync)
        {
            if (_buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }

    private IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, _buffer);
        return IntPtr.Zero;
    }

    private void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        lock (_sync)
        {
            if (_buffer == IntPtr.Zero)
                return;
            Marshal.Copy(_buffer, _frame, 0, _frame.Length);
        }
        // Junta quadros se a interface estiver atrasada: só um update pendente por vez.
        if (Interlocked.Exchange(ref _uiPending, 1) == 0)
            Dispatcher.UIThread.Post(UpdateBitmap, DispatcherPriority.Render);
    }

    private void UpdateBitmap()
    {
        Volatile.Write(ref _uiPending, 0);
        if (_disposed)
            return;

        lock (_sync)
        {
            if (_width == 0 || _height == 0)
                return;
            if (Bitmap is null || Bitmap.PixelSize.Width != _width || Bitmap.PixelSize.Height != _height)
            {
                Bitmap?.Dispose();
                Bitmap = new WriteableBitmap(new PixelSize(_width, _height), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }

            using var target = Bitmap.Lock();
            if (target.RowBytes == _pitch)
            {
                Marshal.Copy(_frame, 0, target.Address, _frame.Length);
            }
            else
            {
                for (var y = 0; y < _height; y++)
                    Marshal.Copy(_frame, y * _pitch, target.Address + y * target.RowBytes, _pitch);
            }
        }
        FrameUpdated?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        Bitmap?.Dispose();
        Bitmap = null;
    }
}
