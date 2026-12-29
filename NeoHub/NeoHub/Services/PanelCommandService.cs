using DSC.TLink.ITv2;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Options;
using NeoHub.Services.Settings;

namespace NeoHub.Services
{
    public class PanelCommandService : IPanelCommandService
    {
        private readonly IMediator _mediator;
        private readonly ILogger<PanelCommandService> _logger;
        private readonly IOptionsMonitor<PanelConnectionsSettings> _connectionSettings;

        public PanelCommandService(
            IMediator mediator, 
            ILogger<PanelCommandService> logger,
            IOptionsMonitor<PanelConnectionsSettings> connectionSettings)
        {
            _mediator = mediator;
            _logger = logger;
            _connectionSettings = connectionSettings;
        }

        private ConnectionSettings? GetConnection(string sessionId) =>
            _connectionSettings.CurrentValue.FindBySessionId(sessionId);

        public async Task<PanelCommandResult> ArmAsync(string sessionId, byte partition, ArmingMode mode, string? accessCode = null)
        {
            var conn = GetConnection(sessionId);
            var code = accessCode ?? conn?.DefaultAccessCode ?? string.Empty;

            _logger.LogInformation(
                "Arm command: Partition={Partition}, Mode={Mode}, UsingDefaultCode={UsingDefault}",
                partition, mode, string.IsNullOrEmpty(accessCode) && !string.IsNullOrEmpty(conn?.DefaultAccessCode));

            var message = new PartitionArm
            {
                Partition = partition,
                ArmMode = mode,
                AccessCode = code
            };

            return await SendCommandAsync(sessionId, message);
        }

        public async Task<PanelCommandResult> DisarmAsync(string sessionId, byte partition, string? accessCode = null)
        {
            var conn = GetConnection(sessionId);
            var code = accessCode ?? conn?.DefaultAccessCode;

            if (string.IsNullOrEmpty(code))
            {
                return PanelCommandResult.Error("Access code is required to disarm");
            }

            _logger.LogInformation(
                "Disarm command: Partition={Partition}, UsingDefaultCode={UsingDefault}",
                partition, string.IsNullOrEmpty(accessCode) && !string.IsNullOrEmpty(conn?.DefaultAccessCode));

            var message = new PartitionDisarm
            {
                Partition = partition,
                AccessCode = code
            };

            return await SendCommandAsync(sessionId, message);
        }

        public async Task<PanelCommandResult> BypassZoneAsync(string sessionId, byte partition, byte zoneNumber, bool bypass, string? accessCode = null)
        {
            var conn = GetConnection(sessionId);
            var code = accessCode ?? conn?.DefaultAccessCode;

            if (string.IsNullOrEmpty(code))
                return PanelCommandResult.Error("Access code is required to bypass zones");

            _logger.LogInformation(
                "Bypass command: Partition={Partition}, Zone={Zone}, Bypass={Bypass}, UsingDefaultCode={UsingDefault}",
                partition, zoneNumber, bypass,
                string.IsNullOrEmpty(accessCode) && !string.IsNullOrEmpty(conn?.DefaultAccessCode));

            var enterResult = await SendCommandAsync(sessionId, new ConfigurationEnter
            {
                Partition = partition,
                ProgrammingMode = ProgrammingMode.UserBypassProgramming,
                AccessCode = code,
                ReadWrite = ConfigurationEnter.ReadWriteAccessEnum.ReadWriteMode
            });

            if (!enterResult.Success)
            {
                _logger.LogWarning("Bypass failed: could not enter config mode. {Error}", enterResult.ErrorMessage);
                return enterResult;
            }

            PanelCommandResult bypassResult;
            PanelCommandResult exitResult;
            try
            {
                bypassResult = await SendCommandAsync(sessionId, new SingleZoneBypassWrite
                {
                    Partition = partition,
                    ZoneNumber = zoneNumber,
                    BypassState = bypass ? BypassStatusEnum.Bypassed : BypassStatusEnum.NotBypassed,
                });
            }
            finally
            {
                exitResult = await SendCommandAsync(sessionId, new ConfigurationExit { Partition = partition });
                if (!exitResult.Success)
                    _logger.LogWarning("Failed to exit config mode after bypass. {Error}", exitResult.ErrorMessage);
            }

            return bypassResult.Success ? exitResult : bypassResult;
        }

        public async Task<PanelClockSyncResult> SyncPanelClockAsync(string sessionId, string masterCode, DateTime localTime)
        {
            if (string.IsNullOrWhiteSpace(masterCode))
                return PanelClockSyncResult.Error("Master code is required to set the panel clock");

            if (localTime.Year < 2000 || localTime.Year > 2063)
                return PanelClockSyncResult.Error(
                    $"Time {localTime:yyyy-MM-dd HH:mm:ss} is outside the panel's supported range (2000-2063)");

            // The clock is system-wide; configuration enter still requires a partition.
            const byte partition = 1;

            _logger.LogInformation("Sync panel clock: writing {Time:yyyy-MM-dd HH:mm:ss}", localTime);

            var enterResult = await SendCommandAsync(sessionId, new ConfigurationEnter
            {
                Partition = partition,
                ProgrammingMode = ProgrammingMode.UserFunctionProgramming,
                AccessCode = masterCode,
                ReadWrite = ConfigurationEnter.ReadWriteAccessEnum.ReadWriteMode
            });

            if (!enterResult.Success)
            {
                _logger.LogWarning("Clock sync failed: could not enter user function mode. {Error}", enterResult.ErrorMessage);
                return enterResult.ErrorCode.HasValue
                    ? PanelClockSyncResult.Error(enterResult.ErrorCode.Value, enterResult.ErrorMessage ?? "Failed to enter programming mode")
                    : PanelClockSyncResult.Error(enterResult.ErrorMessage ?? "Failed to enter programming mode, verify the master code is correct");
            }

            try
            {
                var writeResult = await SendCommandAsync(sessionId, new ConfigurationWriteTimeAndDate { DateTime = localTime });
                if (!writeResult.Success)
                {
                    _logger.LogWarning("Clock sync failed: write rejected. {Error}", writeResult.ErrorMessage);
                    return writeResult.ErrorCode.HasValue
                        ? PanelClockSyncResult.Error(writeResult.ErrorCode.Value, writeResult.ErrorMessage ?? "Panel rejected the clock write")
                        : PanelClockSyncResult.Error(writeResult.ErrorMessage ?? "Panel rejected the clock write");
                }

                // Read the clock back so the caller can show what the panel actually stored.
                var readBack = await SendRequestAsync<TimeAndDateResponse>(sessionId, new ConfigurationReadTimeAndDate());
                return PanelClockSyncResult.Ok(readBack?.DateTime);
            }
            finally
            {
                var exitResult = await SendCommandAsync(sessionId, new ConfigurationExit { Partition = partition });
                if (!exitResult.Success)
                    _logger.LogWarning("Failed to exit config mode after clock sync. {Error}", exitResult.ErrorMessage);
            }
        }

        private async Task<PanelCommandResult> SendCommandAsync(string sessionId, IMessageData message)
        {
            try
            {
                SessionResponse response = await _mediator.Send(new SessionCommand
                {
                    SessionID = sessionId,
                    MessageData = message
                });

                if (response.Success)
                    return PanelCommandResult.Ok();

                _logger.LogWarning("Command failed: [{Code}] {Error}", response.ErrorCode, response.ErrorMessage);

                return response.ErrorCode.HasValue
                    ? PanelCommandResult.Error(response.ErrorCode.Value, response.ErrorMessage ?? response.ErrorCode.Value.ToString())
                    : PanelCommandResult.Error(response.ErrorMessage ?? "Unknown error");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending command");
                return PanelCommandResult.Error(ex.Message);
            }
        }

        private async Task<T?> SendRequestAsync<T>(string sessionId, IMessageData message)
            where T : class, IMessageData
        {
            try
            {
                SessionResponse response = await _mediator.Send(new SessionCommand
                {
                    SessionID = sessionId,
                    MessageData = message
                });

                if (!response.Success)
                {
                    _logger.LogWarning("Request {Command} failed: {Error}", message.GetType().Name, response.ErrorMessage);
                    return null;
                }

                return response.MessageData as T;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending request");
                return null;
            }
        }
    }
}
