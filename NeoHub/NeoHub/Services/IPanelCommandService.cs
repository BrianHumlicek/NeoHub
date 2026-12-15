using DSC.TLink;
using DSC.TLink.ITv2.Enumerations;

namespace NeoHub.Services
{
    /// <summary>
    /// Service for sending commands to the alarm panel.
    /// Abstracts the TLink session layer from the UI and API.
    /// </summary>
    public interface IPanelCommandService
    {
        Task<PanelCommandResult> ArmAsync(string sessionId, byte partition, ArmingMode mode, string? accessCode = null);
        Task<PanelCommandResult> DisarmAsync(string sessionId, byte partition, string? accessCode = null);
        Task<PanelCommandResult> BypassZoneAsync(string sessionId, byte partition, byte zoneNumber, bool bypass, string? accessCode = null);

        /// <summary>
        /// Sets the panel clock to <paramref name="localTime"/>. Enters user function programming
        /// mode with the master code, writes the time, reads it back, then exits. The master code
        /// is not stored. <paramref name="localTime"/> is treated as the panel's local time (the
        /// panel keeps no time zone).
        /// </summary>
        Task<PanelClockSyncResult> SyncPanelClockAsync(string sessionId, string masterCode, DateTime localTime);
    }

    /// <summary>
    /// Result of <see cref="IPanelCommandService.SyncPanelClockAsync"/>. On success,
    /// <see cref="PanelTime"/> holds the clock read back from the panel after the write, when the
    /// panel returned it.
    /// </summary>
    public record PanelClockSyncResult
    {
        public bool Success { get; init; }
        public DateTime? PanelTime { get; init; }
        public TLinkErrorCode? ErrorCode { get; init; }
        public string? ErrorMessage { get; init; }

        public static PanelClockSyncResult Ok(DateTime? panelTime) =>
            new() { Success = true, PanelTime = panelTime };

        public static PanelClockSyncResult Error(TLinkErrorCode code, string message) =>
            new() { Success = false, ErrorCode = code, ErrorMessage = message };

        public static PanelClockSyncResult Error(string message) =>
            new() { Success = false, ErrorMessage = message };
    }

    public record PanelCommandResult
    {
        public bool Success { get; init; }

        /// <summary>Infrastructure error code. Null when the panel itself rejected the command.</summary>
        public TLinkErrorCode? ErrorCode { get; init; }

        /// <summary>Human-readable error detail. Set for both infrastructure and panel-level failures.</summary>
        public string? ErrorMessage { get; init; }

        public static PanelCommandResult Ok() => new() { Success = true };

        public static PanelCommandResult Error(TLinkErrorCode code, string message) =>
            new() { Success = false, ErrorCode = code, ErrorMessage = message };

        public static PanelCommandResult Error(string message) =>
            new() { Success = false, ErrorMessage = message };
    }
}
