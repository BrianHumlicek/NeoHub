using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NeoHub.Services;
using NeoHub.Services.Settings;
using Xunit;

namespace NeoHub.Tests;

public class BypassZoneTests
{
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, typeof(ConfigurationEnter))]
    [InlineData(true, typeof(SingleZoneBypassWrite))]
    [InlineData(false, typeof(SingleZoneBypassWrite), true)]
    [InlineData(true, typeof(ConfigurationExit))]
    [InlineData(false, typeof(ConfigurationExit))]
    public async Task BypassZoneAsync_requires_entry_write_and_exit(
        bool bypass, Type? failure, bool alsoFailExit = false)
    {
        var panel = new Panel(failure, alsoFailExit);
        using var services = new ServiceCollection().AddOptions()
            .AddSingleton<IRequestHandler<SessionCommand, SessionResponse>>(panel)
            .BuildServiceProvider();
        var service = new PanelCommandService(new Mediator(services), NullLogger<PanelCommandService>.Instance,
            services.GetRequiredService<IOptionsMonitor<PanelConnectionsSettings>>());

        var result = await service.BypassZoneAsync("test", 1, 8, bypass, "test");

        Assert.Equal(failure == null, result.Success);
        Assert.Equal(failure?.Name, result.ErrorMessage);
        if (failure == typeof(ConfigurationEnter))
            Assert.Equal(typeof(ConfigurationEnter), Assert.Single(panel.Commands));
        else
            Assert.Equal(new[] { typeof(ConfigurationEnter), typeof(SingleZoneBypassWrite), typeof(ConfigurationExit) },
                panel.Commands);
    }

    private sealed class Panel(Type? failure, bool alsoFailExit) : IRequestHandler<SessionCommand, SessionResponse>
    {
        public List<Type> Commands { get; } = [];

        public Task<SessionResponse> Handle(SessionCommand request, CancellationToken cancellationToken)
        {
            var command = request.MessageData.GetType();
            Commands.Add(command);
            return Task.FromResult(command == failure || (alsoFailExit && command == typeof(ConfigurationExit))
                ? new SessionResponse { ErrorMessage = command.Name }
                : new SessionResponse { Success = true });
        }
    }
}
