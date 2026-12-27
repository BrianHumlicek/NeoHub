using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Api.WebSocket;
using NeoHub.Services;
using NeoHub.Services.Models;
using Xunit;

namespace NeoHub.Tests;

public class WebSocketDisconnectTests
{
    private readonly PanelStateService _state = new(NullLogger<PanelStateService>.Instance);

    // Zone broadcasts need neither panel commands nor a live session.
    private PanelWebSocketHandler CreateHandler() =>
        new(_state, null!, null!, new SessionMonitor(), NullLogger<PanelWebSocketHandler>.Instance);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Disconnecting_either_client_keeps_the_other_receiving_zone_updates(bool firstLeaves)
    {
        var handler = CreateHandler();
        using var first = new Client();
        using var second = new Client();
        var a = first.Connect(handler);
        var b = second.Connect(handler);

        var leaving = firstLeaves ? first : second;
        var remaining = firstLeaves ? second : first;
        leaving.Disconnect();
        await (firstLeaves ? a : b);

        _state.UpdateZone("test", new ZoneState { ZoneNumber = 1, IsOpen = true });
        remaining.Disconnect();
        await Task.WhenAll(a, b);

        Assert.Empty(leaving.Messages);
        Assert.Equal("zone_update", Assert.Single(remaining.Messages));
    }

    [Fact]
    public async Task Broadcast_skips_a_socket_that_closed_before_its_receive_loop_finished()
    {
        using var client = new Client();
        var connection = client.Connect(CreateHandler());
        client.Abort();

        _state.UpdateZone("test", new ZoneState { ZoneNumber = 1, IsOpen = true });
        client.Disconnect();
        await connection;

        Assert.Empty(client.Messages);
    }

    // Accept and send complete inline. Only the receive waits for a simulated close frame.
    private sealed class Client : WebSocket, IHttpWebSocketFeature
    {
        private readonly TaskCompletionSource<WebSocketReceiveResult> _receive = new();
        private WebSocketState _state = WebSocketState.Open;
        public List<string> Messages { get; } = [];

        public Task Connect(PanelWebSocketHandler handler)
        {
            var context = new DefaultHttpContext();
            context.Features.Set<IHttpWebSocketFeature>(this);
            return handler.HandleConnectionAsync(context);
        }

        public bool IsWebSocketRequest => true;
        public Task<WebSocket> AcceptAsync(WebSocketAcceptContext context) => Task.FromResult<WebSocket>(this);
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;

        public void Disconnect() => _receive.TrySetResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
        public override void Dispose() => Disconnect();
        public override void Abort() => _state = WebSocketState.Aborted;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
            => _receive.Task;

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token)
        {
            using var message = JsonDocument.Parse(buffer.AsMemory());
            Messages.Add(message.RootElement.GetProperty("type").GetString()!);
            return Task.CompletedTask;
        }

        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken token)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken token)
            => CloseAsync(status, description, token);
    }
}
