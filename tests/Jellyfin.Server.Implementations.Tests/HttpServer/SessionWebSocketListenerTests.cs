using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Session;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Net.WebSocketMessages;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.HttpServer;

public class SessionWebSocketListenerTests
{
    // Quiet for long enough to be asked whether it is still there, and not yet for long enough to be given up on.
    private static readonly TimeSpan _quietFor = TimeSpan.FromSeconds(50);

    [Fact]
    public async Task KeepAlive_SendFailsInAnUnexpectedWay_DropsTheConnectionAndNothingEscapes()
    {
        var connection = new Mock<IWebSocketConnection>();
        connection.SetupProperty(c => c.LastKeepAliveDate);
        connection
            .SetupSequence(c => c.SendAsync(It.IsAny<OutboundWebSocketMessage<int>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .ThrowsAsync(new InvalidOperationException("There is already one outstanding 'SendAsync' call for this WebSocket instance."));
        using var listener = new SessionWebSocketListener(
            NullLogger<SessionWebSocketListener>.Instance,
            Mock.Of<ISessionManager>(),
            Mock.Of<IUserManager>(),
            NullLoggerFactory.Instance);
        await (Task)Invoke(listener, "KeepAliveWebSocket", connection.Object)!;
        connection.Object.LastKeepAliveDate = DateTime.UtcNow - _quietFor;

        Assert.Null(EscapedFrom(() => Invoke(listener, "KeepAliveSockets", null, null)));

        connection.Verify(c => c.Dispose(), Times.Once);
    }

    /// <summary>
    /// Runs an async void method and returns what it let out. With nobody to catch it, that ends the process.
    /// </summary>
    private static Exception? EscapedFrom(Action asyncVoid)
    {
        var previous = SynchronizationContext.Current;
        var context = new CatchingContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            asyncVoid();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        return context.Caught;
    }

    private static object? Invoke(SessionWebSocketListener listener, string method, params object?[] arguments)
        => typeof(SessionWebSocketListener)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(listener, arguments);

    private sealed class CatchingContext : SynchronizationContext
    {
        public Exception? Caught { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
            => Caught ??= Record.Exception(() => d(state));
    }
}
