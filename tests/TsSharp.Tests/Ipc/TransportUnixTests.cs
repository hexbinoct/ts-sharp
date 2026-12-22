// Ported from TypeScript v7.1.2: tsc/internal/ipc/transport_unix_test.go
// TestPipeTransportPermissions re-runs the test binary as a helper process to set a umask (syscall.Umask); .NET has
// no umask API, so it checks the modes in-process instead. transport_windows_test.go (named pipe DACL) needs Windows
// security APIs and is not ported.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using System.Net.Sockets;
using TsSharp.Core;
using TsSharp.Ipc;
using Xunit;

namespace TsSharp.Tests.Ipc;

public sealed class TransportUnixTests
{
    [Fact]
    public void TestPipeTransportClosePreservesReplacement()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix domain sockets (transport_unix_test.go)");

        var (transport, err) = IpcUtil.NewPrivatePipeTransport("typescript-api-test");
        Assert.Null(err);
        string socketPath = transport!.Path();
        Assert.Null(transport.Close());

        var (replacement, err2) = IpcUtil.NewPipeTransport(Path.GetDirectoryName(socketPath)!);
        Assert.Null(err2);
        try
        {
            Exception? closeErr = transport.Close();
            Assert.True(GoErrors.Is(closeErr, GoNet.ErrClosed), "second Close returned " + GoErrors.Error(closeErr) + ", want net.ErrClosed");
            using var conn = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            conn.Connect(new UnixDomainSocketEndPoint(socketPath));
        }
        finally
        {
            replacement!.Close();
        }
    }

    [Fact]
    public void TestPipeTransportPermissions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix domain sockets (transport_unix_test.go)");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var (transport, err) = IpcUtil.NewPrivatePipeTransport("typescript-api-test");
        Assert.Null(err);
        try
        {
            string socketPath = transport!.Path();
            assertMode(Path.GetDirectoryName(socketPath)!, (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            assertMode(socketPath, (UnixFileMode.UserRead | UnixFileMode.UserWrite));

            string explicitDir = Path.Join(Path.GetTempPath(), "typescript-api-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var (explicitTransport, err2) = IpcUtil.NewPipeTransport(explicitDir);
            Assert.Null(err2);
            assertMode(explicitDir, (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            assertMode(Path.Join(explicitDir, "socket"), (UnixFileMode.UserRead | UnixFileMode.UserWrite));

            var (_, err3) = IpcUtil.NewPipeTransport(explicitDir);
            Assert.NotNull(err3);
            Assert.Null(explicitTransport!.Close());
            Assert.False(Directory.Exists(explicitDir), "socket directory still exists after close");
        }
        finally
        {
            transport?.Close();
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void assertMode(string path, UnixFileMode want)
    {
        UnixFileMode got = File.GetUnixFileMode(path) & (UnixFileMode)511;
        Assert.True(got == want, path + " mode = " + Convert.ToString((int)got, 8) + ", want " + Convert.ToString((int)want, 8));
    }
}
