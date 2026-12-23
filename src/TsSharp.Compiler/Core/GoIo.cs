// The parts of Go's io, bufio and net (net.Pipe) packages that the ported ipc / jsonrpc / contentmapper
// packages use. Go's io.Reader/io.Writer/io.Closer are byte-stream interfaces with (n, err) results; they are
// kept as such (rather than System.IO.Stream) so the ported code and its tests can be compared line by line.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;

namespace TsSharp.Core;

/// <summary>Go: <c>io.Reader</c>.</summary>
public interface IGoReader
{
    (int n, Exception? err) Read(Span<byte> p);
}

/// <summary>Go: <c>io.Writer</c>.</summary>
public interface IGoWriter
{
    (int n, Exception? err) Write(ReadOnlySpan<byte> p);
}

/// <summary>Go: <c>io.Closer</c>.</summary>
public interface IGoCloser
{
    Exception? Close();
}

/// <summary>Go: <c>io.ReadWriter</c>.</summary>
public interface IGoReadWriter : IGoReader, IGoWriter;

/// <summary>Go: <c>io.ReadCloser</c>.</summary>
public interface IGoReadCloser : IGoReader, IGoCloser;

/// <summary>Go: <c>io.WriteCloser</c>.</summary>
public interface IGoWriteCloser : IGoWriter, IGoCloser;

/// <summary>Go: <c>io.ReadWriteCloser</c>.</summary>
public interface IGoReadWriteCloser : IGoReadWriter, IGoReadCloser, IGoWriteCloser;

/// <summary>Package-level values and functions of Go's io package.</summary>
public static class GoIo
{
    /// <summary>Go: <c>io.EOF</c>.</summary>
    public static readonly Exception EOF = new GoErrorString("EOF");

    /// <summary>Go: <c>io.ErrUnexpectedEOF</c>.</summary>
    public static readonly Exception ErrUnexpectedEOF = new GoErrorString("unexpected EOF");

    /// <summary>Go: <c>io.ErrClosedPipe</c>.</summary>
    public static readonly Exception ErrClosedPipe = new GoErrorString("io: read/write on closed pipe");

    /// <summary>Go: <c>io.ErrShortWrite</c>.</summary>
    public static readonly Exception ErrShortWrite = new GoErrorString("short write");

    /// <summary>Go: <c>io.ErrNoProgress</c>.</summary>
    public static readonly Exception ErrNoProgress = new GoErrorString("multiple Read calls return no data or error");

    /// <summary>Go: <c>io.Discard</c>.</summary>
    public static readonly IGoWriter Discard = new DiscardWriter();

    private sealed class DiscardWriter : IGoWriter
    {
        public (int n, Exception? err) Write(ReadOnlySpan<byte> p) => (p.Length, null);
    }

    /// <summary>Go: <c>io.ReadFull</c>.</summary>
    public static (int n, Exception? err) ReadFull(IGoReader r, Span<byte> buf)
    {
        int n = 0;
        Exception? err = null;
        while (n < buf.Length && err is null)
        {
            int nn;
            (nn, err) = r.Read(buf[n..]);
            n += nn;
        }
        if (n >= buf.Length)
        {
            err = null;
        }
        else if (n > 0 && ReferenceEquals(err, EOF))
        {
            err = ErrUnexpectedEOF;
        }
        return (n, err);
    }

    /// <summary>Go: <c>io.Copy</c>.</summary>
    public static (long written, Exception? err) Copy(IGoWriter dst, IGoReader src)
    {
        byte[] buf = new byte[32 * 1024];
        long written = 0;
        while (true)
        {
            var (nr, er) = src.Read(buf);
            if (nr > 0)
            {
                var (nw, ew) = dst.Write(buf.AsSpan(0, nr));
                if (nw < 0 || nr < nw)
                {
                    nw = 0;
                    ew ??= GoErrors.New("invalid write result");
                }
                written += nw;
                if (ew is not null)
                {
                    return (written, ew);
                }
                if (nr != nw)
                {
                    return (written, ErrShortWrite);
                }
            }
            if (er is not null)
            {
                return (written, ReferenceEquals(er, EOF) ? null : er);
            }
        }
    }
}

/// <summary>Go: <c>bufio.Reader</c> (the subset jsonrpc uses: Read and ReadBytes).</summary>
public sealed class BufioReader : IGoReader
{
    private const int defaultBufSize = 4096;
    private const int maxConsecutiveEmptyReads = 100;

    private readonly byte[] _buf = new byte[defaultBufSize];
    private readonly IGoReader _rd;
    private int _r;
    private int _w;
    private Exception? _err;

    /// <summary>Go: <c>bufio.NewReader</c>.</summary>
    public BufioReader(IGoReader rd)
    {
        _rd = rd;
    }

    private int Buffered() => _w - _r;

    private Exception? ReadErr()
    {
        Exception? err = _err;
        _err = null;
        return err;
    }

    private void Fill()
    {
        if (_r > 0)
        {
            Array.Copy(_buf, _r, _buf, 0, _w - _r);
            _w -= _r;
            _r = 0;
        }
        for (int i = maxConsecutiveEmptyReads; i > 0; i--)
        {
            var (n, err) = _rd.Read(_buf.AsSpan(_w));
            if (n < 0)
            {
                throw new InvalidOperationException("bufio: reader returned negative count from Read");
            }
            _w += n;
            if (err is not null)
            {
                _err = err;
                return;
            }
            if (n > 0)
            {
                return;
            }
        }
        _err = GoIo.ErrNoProgress;
    }

    /// <summary>Go: <c>(*bufio.Reader).Read</c>.</summary>
    public (int n, Exception? err) Read(Span<byte> p)
    {
        int n = p.Length;
        if (n == 0)
        {
            if (Buffered() > 0)
            {
                return (0, null);
            }
            return (0, ReadErr());
        }
        if (_r == _w)
        {
            if (_err is not null)
            {
                return (0, ReadErr());
            }
            if (p.Length >= _buf.Length)
            {
                (n, _err) = _rd.Read(p);
                return (n, ReadErr());
            }
            _r = 0;
            _w = 0;
            (n, _err) = _rd.Read(_buf);
            if (n == 0)
            {
                return (0, ReadErr());
            }
            _w += n;
        }
        n = Math.Min(p.Length, _w - _r);
        _buf.AsSpan(_r, n).CopyTo(p);
        _r += n;
        return (n, null);
    }

    /// <summary>Go: <c>(*bufio.Reader).ReadBytes</c> — the bytes up to and including <paramref name="delim"/>.</summary>
    public (byte[] line, Exception? err) ReadBytes(byte delim)
    {
        var acc = new List<byte>();
        while (true)
        {
            int i = Array.IndexOf(_buf, delim, _r, _w - _r);
            if (i >= 0)
            {
                acc.AddRange(_buf.AsSpan(_r, i + 1 - _r));
                _r = i + 1;
                return (acc.ToArray(), null);
            }
            if (_err is not null)
            {
                acc.AddRange(_buf.AsSpan(_r, _w - _r));
                _r = _w;
                return (acc.ToArray(), ReadErr());
            }
            if (Buffered() >= _buf.Length)
            {
                acc.AddRange(_buf.AsSpan(_r, _w - _r));
                _r = _w;
            }
            Fill();
        }
    }
}

/// <summary>Go: <c>bufio.Writer</c> (Write and Flush).</summary>
public sealed class BufioWriter : IGoWriter
{
    private const int defaultBufSize = 4096;

    private readonly byte[] _buf = new byte[defaultBufSize];
    private readonly IGoWriter _wr;
    private int _n;
    private Exception? _err;

    /// <summary>Go: <c>bufio.NewWriter</c>.</summary>
    public BufioWriter(IGoWriter wr)
    {
        _wr = wr;
    }

    private int Available() => _buf.Length - _n;

    /// <summary>Go: <c>(*bufio.Writer).Write</c>.</summary>
    public (int n, Exception? err) Write(ReadOnlySpan<byte> p)
    {
        int nn = 0;
        while (p.Length > Available() && _err is null)
        {
            int n;
            if (_n == 0)
            {
                // Large write, empty buffer. Write directly from p to avoid copy.
                (n, _err) = _wr.Write(p);
            }
            else
            {
                n = Available();
                p[..n].CopyTo(_buf.AsSpan(_n));
                _n += n;
                Flush();
            }
            nn += n;
            p = p[n..];
        }
        if (_err is not null)
        {
            return (nn, _err);
        }
        p.CopyTo(_buf.AsSpan(_n));
        _n += p.Length;
        nn += p.Length;
        return (nn, null);
    }

    /// <summary>Go: <c>(*bufio.Writer).Flush</c>.</summary>
    public Exception? Flush()
    {
        if (_err is not null)
        {
            return _err;
        }
        if (_n == 0)
        {
            return null;
        }
        var (n, err) = _wr.Write(_buf.AsSpan(0, _n));
        if (n < _n && err is null)
        {
            err = GoIo.ErrShortWrite;
        }
        if (err is not null)
        {
            if (n > 0 && n < _n)
            {
                Array.Copy(_buf, n, _buf, 0, _n - n);
            }
            _n -= n;
            _err = err;
            return err;
        }
        _n = 0;
        return null;
    }
}

/// <summary>Go: <c>net.Pipe</c> — a synchronous, in-memory, full-duplex connection.</summary>
public static class GoNet
{
    /// <summary>Go: <c>net.ErrClosed</c>.</summary>
    public static readonly Exception ErrClosed = new GoErrorString("use of closed network connection");

    /// <summary>
    /// Go: <c>net.Pipe</c>. Reads on one end are matched with writes on the other, copying data directly
    /// between the two; there is no internal buffering.
    /// </summary>
    public static (IGoReadWriteCloser a, IGoReadWriteCloser b) Pipe()
    {
        var gate = new object();
        var ab = new PipeDirection();
        var ba = new PipeDirection();
        var a = new PipeConn(gate, rd: ba, wr: ab);
        var b = new PipeConn(gate, rd: ab, wr: ba);
        a.Peer = b;
        b.Peer = a;
        return (a, b);
    }

    private sealed class PipeDirection
    {
        public byte[]? Offer;
        public int OfferStart;
        public int OfferLength;
        public bool HasOffer;
        public int Taken;
        public bool WriterActive;
    }

    private sealed class PipeConn(object gate, PipeDirection rd, PipeDirection wr) : IGoReadWriteCloser
    {
        public PipeConn Peer = null!;
        private bool _localDone;

        public (int n, Exception? err) Read(Span<byte> b)
        {
            lock (gate)
            {
                while (true)
                {
                    if (_localDone)
                    {
                        return (0, GoIo.ErrClosedPipe);
                    }
                    if (rd.HasOffer)
                    {
                        int nr = Math.Min(b.Length, rd.OfferLength);
                        rd.Offer.AsSpan(rd.OfferStart, nr).CopyTo(b);
                        rd.HasOffer = false;
                        rd.Taken = nr;
                        Monitor.PulseAll(gate);
                        return (nr, null);
                    }
                    if (Peer._localDone)
                    {
                        return (0, GoIo.EOF);
                    }
                    Monitor.Wait(gate);
                }
            }
        }

        public (int n, Exception? err) Write(ReadOnlySpan<byte> b)
        {
            lock (gate)
            {
                // Go: p.wrMu serializes writers.
                while (wr.WriterActive && !_localDone && !Peer._localDone)
                {
                    Monitor.Wait(gate);
                }
                if (_localDone || Peer._localDone)
                {
                    return (0, GoIo.ErrClosedPipe);
                }
                wr.WriterActive = true;
                try
                {
                    int n = 0;
                    bool once = true;
                    // The reader cannot be given the span. One copy, however small the parts are that it takes.
                    byte[] copy = b.ToArray();
                    while (once || n < copy.Length)
                    {
                        once = false;
                        wr.Offer = copy;
                        wr.OfferStart = n;
                        wr.OfferLength = copy.Length - n;
                        wr.HasOffer = true;
                        Monitor.PulseAll(gate);
                        while (wr.HasOffer && !_localDone && !Peer._localDone)
                        {
                            Monitor.Wait(gate);
                        }
                        if (wr.HasOffer)
                        {
                            wr.HasOffer = false;
                            wr.Offer = null;
                            return (n, GoIo.ErrClosedPipe);
                        }
                        int nw = wr.Taken;
                        wr.Offer = null;
                        n += nw;
                    }
                    return (n, null);
                }
                finally
                {
                    wr.WriterActive = false;
                    Monitor.PulseAll(gate);
                }
            }
        }

        public Exception? Close()
        {
            lock (gate)
            {
                _localDone = true;
                Monitor.PulseAll(gate);
            }
            return null;
        }
    }
}

/// <summary>Adapts .NET streams to Go's <c>io.ReadWriteCloser</c> (a read of 0 bytes is <c>io.EOF</c>).</summary>
public sealed class StreamReadWriteCloser : IGoReadWriteCloser
{
    private readonly System.IO.Stream _read;
    private readonly System.IO.Stream _write;
    private readonly Func<Exception?>? _close;
    private int _closed;

    /// <param name="read">The stream reads come from.</param>
    /// <param name="write">The stream writes go to (may be the same stream).</param>
    /// <param name="close">Runs on the first Close, after both streams are disposed.</param>
    public StreamReadWriteCloser(System.IO.Stream read, System.IO.Stream write, Func<Exception?>? close = null)
    {
        _read = read;
        _write = write;
        _close = close;
    }

    public (int n, Exception? err) Read(Span<byte> p)
    {
        if (p.Length == 0)
        {
            return (0, null);
        }
        try
        {
            int n = _read.Read(p);
            return n == 0 ? (0, GoIo.EOF) : (n, null);
        }
        catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException or InvalidOperationException)
        {
            return (0, Volatile.Read(ref _closed) != 0 ? GoNet.ErrClosed : GoErrors.Errorf(e.Message));
        }
    }

    public (int n, Exception? err) Write(ReadOnlySpan<byte> p)
    {
        try
        {
            _write.Write(p);
            _write.Flush();
            return (p.Length, null);
        }
        catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException)
        {
            return (0, Volatile.Read(ref _closed) != 0 ? GoNet.ErrClosed : GoErrors.Errorf(e.Message));
        }
    }

    public Exception? Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return GoNet.ErrClosed;
        }
        Exception? err = null;
        try
        {
            _write.Dispose();
            if (!ReferenceEquals(_read, _write))
            {
                _read.Dispose();
            }
        }
        catch (System.IO.IOException e)
        {
            err = GoErrors.Errorf(e.Message);
        }
        if (_close is not null)
        {
            err ??= _close();
        }
        return err;
    }
}

/// <summary>Go: starting goroutines (<c>go f()</c>) and <c>sync.WaitGroup</c>.</summary>
public static class GoRoutine
{
    private static int s_count;

    /// <summary>Go: <c>runtime.NumGoroutine</c>, of those that were started here.</summary>
    internal static int Count => Volatile.Read(ref s_count);

    /// <summary>Go: <c>go f()</c>. Each goroutine is a background thread, since they block on I/O and channels.</summary>
    public static void Go(Action f)
    {
        var thread = new Thread(static state =>
        {
            try
            {
                ((Action)state!)();
            }
            finally
            {
                Interlocked.Decrement(ref s_count);
            }
        }) { IsBackground = true };
        Interlocked.Increment(ref s_count);
        thread.Start(f);
    }
}

/// <summary>Go: <c>sync.WaitGroup</c>.</summary>
public sealed class GoWaitGroup
{
    private readonly object _gate = new();
    private int _count;

    public void Add(int delta)
    {
        lock (_gate)
        {
            _count += delta;
            if (_count < 0)
            {
                throw new InvalidOperationException("sync: negative WaitGroup counter");
            }
            if (_count == 0)
            {
                Monitor.PulseAll(_gate);
            }
        }
    }

    public void Done() => Add(-1);

    /// <summary>Go: <c>(*sync.WaitGroup).Go</c>.</summary>
    public void Go(Action f)
    {
        Add(1);
        GoRoutine.Go(() =>
        {
            try
            {
                f();
            }
            finally
            {
                Done();
            }
        });
    }

    public void Wait()
    {
        lock (_gate)
        {
            while (_count != 0)
            {
                Monitor.Wait(_gate);
            }
        }
    }
}

/// <summary>
/// Go: a <c>chan struct{}</c> that is only ever closed, to broadcast that something is done (<c>close(ch)</c>,
/// <c>&lt;-ch</c>, and <c>select { case &lt;-ctx.Done(): case &lt;-ch: }</c>).
/// </summary>
public sealed class GoDoneChan
{
    private readonly ManualResetEventSlim _closed = new(false);
    private int _closedFlag;

    /// <summary>Go: <c>close(ch)</c>; closing twice panics, as in Go.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closedFlag, 1) != 0)
        {
            throw new InvalidOperationException("close of closed channel");
        }
        _closed.Set();
    }

    public bool IsClosed => Volatile.Read(ref _closedFlag) != 0;

    /// <summary>Go: <c>&lt;-ch</c>.</summary>
    public void Wait() => _closed.Wait();

    /// <summary>Go: <c>select { case &lt;-ch: case &lt;-time.After(timeout): }</c> — true if the channel was closed.</summary>
    public bool Wait(TimeSpan timeout) => _closed.Wait(timeout);

    /// <summary>Waits until the channel is closed (true) or <paramref name="token"/> is cancelled (false).</summary>
    public bool Wait(CancellationToken token)
    {
        if (_closed.IsSet)
        {
            return true;
        }
        try
        {
            _closed.Wait(token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return _closed.IsSet;
        }
    }
}
