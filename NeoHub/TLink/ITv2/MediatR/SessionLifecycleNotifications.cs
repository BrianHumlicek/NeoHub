using MediatR;

namespace DSC.TLink.ITv2.MediatR
{
    /// <summary>
    /// Why a session closed, for logging and UI display.
    /// </summary>
    public enum SessionCloseCategory
    {
        /// <summary>Normal end: the panel closed the connection, or NeoHub is shutting down.</summary>
        Normal,

        /// <summary>
        /// The panel abandoned the encrypted session and started a new handshake (a plaintext
        /// OpenSession arrived mid-session). Usually means the integration access code does not
        /// match the one programmed on the panel.
        /// </summary>
        PanelRestarted,

        /// <summary>A handshake response was missing, failed its CRC, or was the wrong message type.</summary>
        HandshakeRejected,
    }

    /// <summary>Human-readable reason a session closed. <see cref="Message"/> is safe to show a user.</summary>
    public record SessionCloseReason(SessionCloseCategory Category, string Message);

    public record SessionConnectedNotification(string SessionId) : INotification;

    public record SessionDisconnectedNotification(
        string SessionId,
        SessionCloseCategory Category = SessionCloseCategory.Normal,
        string? Message = null) : INotification;
}
