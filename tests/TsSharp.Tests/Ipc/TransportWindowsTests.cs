// Not from Go, where these are properties of github.com/Microsoft/go-winio.
using System;
using System.IO.Pipes;
using System.Threading.Tasks;
using TsSharp.Core;
using TsSharp.Ipc;
using Xunit;

namespace TsSharp.Tests.Ipc;

public sealed class TransportWindowsTests
{
    private const int Timeout = 5000;

    [Fact]
    public async Task ThePipeExistsFromTheStartAndBetweenClients()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "named pipes (transport_windows.go)");
        string name = "tssharp-test-" + Guid.NewGuid();
        var (transport, err) = IpcUtil.NewPipeTransport(IpcUtil.GeneratePipePath(name));
        Assert.Null(err);
        for (int i = 0; i < 3; i++)
        {
            // Nobody accepts yet, but the client finds the pipe.
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            await client.ConnectAsync(Timeout, TestContext.Current.CancellationToken);
            var (conn, acceptErr) = transport!.Accept();
            Assert.Null(acceptErr);
            Assert.Null(conn!.Close());
            Assert.NotNull(IpcUtil.NewPipeTransport(IpcUtil.GeneratePipePath(name)).err);
        }
        Assert.Null(transport!.Close());
        Assert.True(GoErrors.Is(transport.Accept().err, GoNet.ErrClosed));

        // The name is free again.
        var (second, secondErr) = IpcUtil.NewPipeTransport(IpcUtil.GeneratePipePath(name));
        Assert.Null(secondErr);
        Assert.Null(second!.Close());
    }

    [Fact]
    public async Task CloseEndsAWaitingAccept()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "named pipes (transport_windows.go)");
        var (transport, err) = IpcUtil.NewPrivatePipeTransport("tssharp-test-" + Guid.NewGuid());
        Assert.Null(err);
        var accept = Task.Run(() => transport!.Accept().err, TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Null(transport!.Close());
        Assert.True(GoErrors.Is(await accept.WaitAsync(TimeSpan.FromMilliseconds(Timeout), TestContext.Current.CancellationToken), GoNet.ErrClosed));
    }
}
