// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using DSC.TLink.ITv2;
using DSC.TLink.ITv2.MediatR;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DSC.TLink
{
    internal class ITv2ConnectionHandler : ConnectionHandler
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<ITv2ConnectionHandler> _log;

        internal static Dictionary<string, object> CreateLogScope(string sessionId) =>
            new() { [ConnectionSettings.LogScopeKey] = sessionId };

        public ITv2ConnectionHandler(
            IServiceProvider serviceProvider,
            ILogger<ITv2ConnectionHandler> log)
        {
            _serviceProvider = serviceProvider;
            _log = log;
        }

        public override async Task OnConnectedAsync(ConnectionContext connection)
        {
            _log.LogInformation("Connection request from {RemoteEndPoint}", connection.RemoteEndPoint);

            try
            {
                var settingsProvider = _serviceProvider.GetRequiredService<IConnectionSettingsProvider>();
                var loggerFactory = _serviceProvider.GetRequiredService<ILoggerFactory>();
                var sessionMediator = _serviceProvider.GetRequiredService<SessionMediator>();
                var sessionManager = _serviceProvider.GetRequiredService<IITv2SessionManager>();

                await using var session = await ITv2Session.CreateAsync(
                    connection.Transport, settingsProvider, loggerFactory, connection.ConnectionClosed);

                if (!session.HandshakeComplete)
                {
                    // The handshake did not complete. A reportable failure (e.g. a wrong access code,
                    // which makes the panel restart the handshake) carries a reason we surface to the
                    // UI; a cancellation (shutdown, or the panel closing the socket) does not.
                    if (session.CloseReason is { } reason && !string.IsNullOrEmpty(session.SessionId))
                    {
                        _log.LogError("Session failed to initialize for {SessionId}: {Reason}",
                            session.SessionId, reason.Message);
                        sessionManager.ReportConnectionFailed(session.SessionId, reason);
                    }
                    else
                    {
                        _log.LogInformation("Connection ended before the handshake completed");
                    }
                    return;
                }

                using var sessionScope = _log.BeginScope(
                    CreateLogScope(session.SessionId));

                sessionManager.RegisterSession(session.SessionId, session);
                try
                {
                    await foreach (var message in session.GetNotificationsAsync(connection.ConnectionClosed))
                    {
                        await sessionMediator.PublishNotificationAsync(session.SessionId, message);
                    }
                }
                finally
                {
                    sessionManager.UnregisterSession(session.SessionId);
                }
            }
            catch (OperationCanceledException) when (connection.ConnectionClosed.IsCancellationRequested)
            {
                _log.LogInformation("Connection cancelled");
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "ITv2 connection error");
            }
            finally
            {
                _log.LogInformation("TLink disconnected from {RemoteEndPoint}", connection.RemoteEndPoint);
            }
        }
    }
}
