// Ported from TypeScript v7.1.2: tsc/internal/ipc/transport.go, transport_unix.go, transport_windows.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go's net.Listener is a Unix domain socket (System.Net.Sockets) on Unix and a named pipe on Windows. Go restricts the
// Windows pipe with the security descriptor "D:P(A;;GA;;;<current user SID>)"; PipeOptions.CurrentUserOnly gives the
// same access (only the current user may connect).
using System;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using TsSharp.Core;

namespace TsSharp.Ipc;

/// <summary>Transport is an interface for accepting connections from API clients.</summary>
public interface Transport
{
    /// <summary>Accept waits for and returns the next connection.</summary>
    (IGoReadWriteCloser? conn, Exception? err) Accept();

    /// <summary>Close stops the transport from accepting new connections.</summary>
    Exception? Close();
}

/// <summary>Go: <c>net.Listener</c>.</summary>
internal interface pipeListener
{
    (IGoReadWriteCloser? conn, Exception? err) Accept();

    Exception? Close();

    /// <summary>Go: <c>listener.Addr().String()</c>.</summary>
    string Addr();
}

/// <summary>PipeTransport accepts connections on a Unix domain socket or Windows named pipe.</summary>
public sealed class PipeTransport : Transport
{
    private readonly pipeListener listener;
    private readonly Func<Exception?>? cleanup;

    internal PipeTransport(pipeListener listener, Func<Exception?>? cleanup)
    {
        this.listener = listener;
        this.cleanup = cleanup;
    }

    /// <summary>Accept implements Transport.</summary>
    public (IGoReadWriteCloser? conn, Exception? err) Accept() => listener.Accept();

    /// <summary>Close implements Transport.</summary>
    public Exception? Close()
    {
        Exception? closeErr = listener.Close();
        if (cleanup is null || GoErrors.Is(closeErr, GoNet.ErrClosed))
        {
            return closeErr;
        }
        return GoErrors.Join(closeErr, cleanup());
    }

    /// <summary>Path returns the path of the pipe/socket.</summary>
    public string Path() => listener.Addr();
}

/// <summary>StdioTransport wraps stdin/stdout as a single connection transport. It only accepts one connection.</summary>
public sealed class StdioTransport : Transport
{
    private readonly IGoReadCloser stdin;
    private readonly IGoWriteCloser stdout;
    private bool used;

    internal StdioTransport(IGoReadCloser stdin, IGoWriteCloser stdout)
    {
        this.stdin = stdin;
        this.stdout = stdout;
    }

    /// <summary>Accept implements Transport.</summary>
    public (IGoReadWriteCloser? conn, Exception? err) Accept()
    {
        if (used)
        {
            return (null, GoIo.EOF);
        }
        used = true;
        return (new stdioConn(stdin, stdout), null);
    }

    /// <summary>Close implements Transport.</summary>
    public Exception? Close() => null;
}

internal sealed class stdioConn(IGoReadCloser stdin, IGoWriteCloser stdout) : IGoReadWriteCloser
{
    public (int n, Exception? err) Read(Span<byte> p) => stdin.Read(p);

    public (int n, Exception? err) Write(ReadOnlySpan<byte> p) => stdout.Write(p);

    public Exception? Close()
    {
        Exception? err1 = stdin.Close();
        Exception? err2 = stdout.Close();
        if (err1 is not null)
        {
            return err1;
        }
        return err2;
    }
}

/// <summary>A Unix domain socket listener (Go: <c>*net.UnixListener</c>).</summary>
internal sealed class unixListener(Socket socket, string path) : pipeListener
{
    private int closed;

    public (IGoReadWriteCloser? conn, Exception? err) Accept()
    {
        try
        {
            Socket accepted = socket.Accept();
            var stream = new NetworkStream(accepted, ownsSocket: true);
            return (new StreamReadWriteCloser(stream, stream), null);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
        {
            if (System.Threading.Volatile.Read(ref closed) != 0)
            {
                return (null, GoErrors.Errorf("accept unix " + path + ": " + GoNet.ErrClosed.Message, GoNet.ErrClosed));
            }
            return (null, GoErrors.Errorf("accept unix " + path + ": " + e.Message));
        }
    }

    public Exception? Close()
    {
        if (System.Threading.Interlocked.Exchange(ref closed, 1) != 0)
        {
            return GoErrors.Errorf("close unix " + path + ": " + GoNet.ErrClosed.Message, GoNet.ErrClosed);
        }
        socket.Dispose();
        return null;
    }

    public string Addr() => path;
}

/// <summary>
/// A Windows named pipe. As in go-winio, the name belongs to the listener from the start: the first instance fails if there
/// is one already, and there is always an instance that a client can find.
/// </summary>
internal sealed class namedPipeListener : pipeListener
{
    private readonly System.Threading.Lock mu = new();
    private readonly string path;
    /// <summary>The instance that the next client gets. Null if it could not be made; the next Accept tries again.</summary>
    private NamedPipeServerStream? next;
    private bool closed;

    private namedPipeListener(string path) => this.path = path;

    internal static (namedPipeListener? listener, Exception? err) Listen(string path)
    {
        var listener = new namedPipeListener(path);
        try
        {
            listener.next = listener.NewInstance(PipeOptions.FirstPipeInstance);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, GoErrors.Errorf("open " + path + ": " + e.Message, e));
        }
        return (listener, null);
    }

    private NamedPipeServerStream NewInstance(PipeOptions options) =>
        new(path.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) ? path[@"\\.\pipe\".Length..] : path, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous | options);

    public (IGoReadWriteCloser? conn, Exception? err) Accept()
    {
        NamedPipeServerStream? server = null;
        try
        {
            lock (mu)
            {
                if (closed)
                {
                    return (null, GoNet.ErrClosed);
                }
                server = next ??= NewInstance(PipeOptions.None);
            }
            server.WaitForConnection();
            lock (mu)
            {
                next = null;
                if (closed)
                {
                    server.Dispose();
                    return (null, GoNet.ErrClosed);
                }
                // Before this one can be closed, or the name would be free in between.
                try
                {
                    next = NewInstance(PipeOptions.None);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or UnauthorizedAccessException)
        {
            server?.Dispose();
            lock (mu)
            {
                if (ReferenceEquals(next, server))
                {
                    next = null;
                }
                if (closed)
                {
                    return (null, GoNet.ErrClosed);
                }
            }
            return (null, GoErrors.Errorf(e.Message));
        }
        return (new StreamReadWriteCloser(server, server), null);
    }

    public Exception? Close()
    {
        lock (mu)
        {
            if (closed)
            {
                return GoNet.ErrClosed;
            }
            closed = true;
            next?.Dispose();
            next = null;
        }
        return null;
    }

    public string Addr() => path;
}

public static partial class IpcUtil
{
    /// <summary>
    /// NewPipeTransport creates a new pipe transport. On Unix, path must not exist and is created as a private directory
    /// containing "socket". On Windows, path is the named pipe path.
    /// </summary>
    public static (PipeTransport? transport, Exception? err) NewPipeTransport(string path)
    {
        var (listener, cleanup, err) = newPipeListener(path);
        if (err is not null)
        {
            return (null, err);
        }
        return (new PipeTransport(listener!, cleanup), null);
    }

    /// <summary>NewPrivatePipeTransport creates a transport at a private, generated path.</summary>
    public static (PipeTransport? transport, Exception? err) NewPrivatePipeTransport(string name)
    {
        var (listener, cleanup, err) = newPrivatePipeListener(name);
        if (err is not null)
        {
            return (null, err);
        }
        return (new PipeTransport(listener!, cleanup), null);
    }

    /// <summary>NewStdioTransport creates a transport using the given stdin/stdout.</summary>
    public static StdioTransport NewStdioTransport(IGoReadCloser stdin, IGoWriteCloser stdout) => new(stdin, stdout);

    private static (pipeListener? listener, Func<Exception?>? cleanup, Exception? err) newPipeListener(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // transport_windows.go
            var (listener, err) = namedPipeListener.Listen(path);
            return (listener, null, err);
        }
        // transport_unix.go
        if (Directory.Exists(path) || File.Exists(path))
        {
            return (null, null, GoErrors.Errorf("create private socket directory: mkdir " + path + ": file exists"));
        }
        try
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, null, GoErrors.Errorf("create private socket directory: " + e.Message));
        }
        return listenInPrivatePipeDirectory(path);
    }

    private static (pipeListener? listener, Func<Exception?>? cleanup, Exception? err) newPrivatePipeListener(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return newPipeListener(GeneratePipePath(name));
        }
        string dir;
        try
        {
            dir = Directory.CreateTempSubdirectory("typescript-api-").FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, null, GoErrors.Errorf("create private socket directory: " + e.Message));
        }
        return listenInPrivatePipeDirectory(dir);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static (pipeListener? listener, Func<Exception?>? cleanup, Exception? err) listenInPrivatePipeDirectory(string dir)
    {
        string socketPath = System.IO.Path.Join(dir, "socket");
        Exception? cleanup()
        {
            Exception? socketErr = null;
            try
            {
                File.Delete(socketPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                socketErr = GoErrors.Errorf("remove " + socketPath + ": " + e.Message);
            }
            Exception? dirErr = null;
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                dirErr = GoErrors.Errorf("remove " + dir + ": " + e.Message);
            }
            return GoErrors.Join(socketErr, dirErr);
        }

        try
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, null, GoErrors.Join(GoErrors.Errorf("set private socket directory permissions: " + e.Message), cleanup()));
        }

        Socket socket;
        try
        {
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Bind(new UnixDomainSocketEndPoint(socketPath));
            socket.Listen();
        }
        catch (SocketException e)
        {
            return (null, null, GoErrors.Join(GoErrors.Errorf("listen on private socket: " + e.Message), cleanup()));
        }
        var listener = new unixListener(socket, socketPath);
        try
        {
            File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, null, GoErrors.Join(GoErrors.Errorf("set private socket permissions: " + e.Message), listener.Close(), cleanup()));
        }
        return (listener, cleanup, null);
    }

    /// <summary>GeneratePipePath returns a platform-appropriate pipe path for the given name.</summary>
    public static string GeneratePipePath(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return @"\\.\pipe\" + name;
        }
        return System.IO.Path.Join(System.IO.Path.GetTempPath().TrimEnd('/'), name);
    }
}
